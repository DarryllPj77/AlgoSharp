using System.Text.Json;
using AlgoSharp.Playground.Library;
using Microsoft.JSInterop;

namespace AlgoSharp.Web.Services;

public enum SyncStatus { Off, Synced, Syncing, Offline, Pending, Failed, Conflict }

public sealed record SyncConflictInfo(string Id, string Kind, string Key, bool Deleted, bool LocalMissing, string Title, string? CloudJson);

/// <summary>
/// Cross-device sync for the signed-in account's personal library, one per circuit. Local-first: IndexedDB stays the
/// working copy; this uploads the outbox of local changes and pulls changes made on other devices, in small
/// incremental rounds. It runs when a library page opens, a few seconds after local edits, when the browser comes
/// back online, and on "Sync now"; it never polls. Where the changes go is the host's <see cref="ILibrarySyncTransport"/>
/// (Neon's Data API in the static app); the account is always the signed-in one, never a value from this class.
/// </summary>
public sealed class LibrarySync(LocalLibrary library, ILibrarySyncTransport transport, ILogger<LibrarySync> log) : IAsyncDisposable
{
    private const int MaxRounds = 25, MaxUploadChars = 1_000_000;
    private static readonly TimeSpan Debounce = TimeSpan.FromSeconds(4);

    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly Dictionary<string, long> rejectedSeq = [];
    private IJSObjectReference? watcher;
    private DotNetObjectReference<LibrarySync>? self;
    private CancellationTokenSource? pendingTimer;
    private bool started, rerun, browserOnline = true;

    public SyncStatus Status { get; private set; } = SyncStatus.Off;
    public int Pending { get; private set; }
    public IReadOnlyList<SyncConflictInfo> Conflicts { get; private set; } = [];
    public IReadOnlyDictionary<string, string> Rejected => rejected;
    public SyncUsage? Usage { get; private set; }
    public string? Message { get; private set; }
    public DateTimeOffset? LastSynced { get; private set; }
    public event Action? Changed;
    /// <summary>False where the host has no sync backend: the library then stays on this device.</summary>
    public bool Available => transport.Available;
    private readonly Dictionary<string, string> rejected = [];

    private sealed record Collected(List<Item> Items, long Cursor, int Pending);
    private sealed record Item(string Kind, string Key, long Seq, long Base, string? Json);
    private sealed record JsOutcome(bool Ok, string? Value, string? Error);
    private sealed record LocalState(int Pending, long Cursor, List<SyncConflictInfo> Conflicts);

    private static string Id(string kind, string key) => $"{kind}:{key}";

    /// <summary>Starts sync for this circuit (once) and runs a first round. Safe to call from every library page.</summary>
    public async Task StartAsync()
    {
        if (started) return;
        started = true;
        var owner = await library.OwnerAsync();
        if (owner.IsGuest) { Status = SyncStatus.Off; return; } // guest libraries never leave the browser
        if (!transport.Available)
        {
            Status = SyncStatus.Off;
            Message = transport.UnavailableMessage ?? "Sync isn't available here, so your library stays on this device.";
            Notify();
            return;
        }
        library.Changed += OnLocalChange;
        try
        {
            var mod = await library.ModuleAsync();
            self = DotNetObjectReference.Create(this);
            watcher = await mod.InvokeAsync<IJSObjectReference>("watchOnline", self);
            browserOnline = await mod.InvokeAsync<bool>("isOnline");
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException or InvalidOperationException) { }
        await SyncNowAsync();
    }

    private void OnLocalChange()
    {
        if (Status is SyncStatus.Synced) Status = SyncStatus.Pending;
        Notify();
        pendingTimer?.Cancel();
        var cts = pendingTimer = new CancellationTokenSource();
        _ = Task.Delay(Debounce, cts.Token).ContinueWith(t => { if (!t.IsCanceled) _ = SyncNowAsync(); }, TaskScheduler.Default);
    }

    [JSInvokable]
    public Task OnConnectivity(bool online)
    {
        browserOnline = online;
        if (online) return SyncNowAsync();
        Status = SyncStatus.Offline;
        Message = "You're offline. Changes are saved on this device and will sync when you're back online.";
        Notify();
        return Task.CompletedTask;
    }

    public async Task SyncNowAsync()
    {
        if (!started) { await StartAsync(); return; }
        if (Status == SyncStatus.Off && !transport.Available) return;
        if (!await gate.WaitAsync(0)) { rerun = true; return; } // a sync is running; run once more afterwards
        try
        {
            do
            {
                rerun = false;
                await RunAsync();
            } while (rerun);
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task RunAsync()
    {
        var owner = await library.OwnerAsync();
        if (owner.IsGuest) return;
        if (!browserOnline)
        {
            Status = SyncStatus.Offline;
            Message = "You're offline. Changes are saved on this device and will sync when you're back online.";
            await RefreshLocalAsync(owner.DbName);
            return;
        }
        Status = SyncStatus.Syncing;
        Notify();
        try
        {
            var mod = await library.ModuleAsync();
            for (int round = 0; round < MaxRounds; round++)
            {
                var collected = await CollectAsync(mod, owner.DbName);
                var pushes = collected.Items
                    .Where(i => !(rejectedSeq.TryGetValue(Id(i.Kind, i.Key), out long s) && s == i.Seq)) // unchanged since refused
                    .Select(i => new SyncPush(i.Kind, i.Key, i.Base, i.Json)).ToList();

                var result = await transport.SyncAsync(pushes, collected.Cursor);

                var seqs = collected.Items.ToDictionary(i => Id(i.Kind, i.Key), i => i.Seq);
                foreach (var a in result.Accepted) { rejected.Remove(Id(a.Kind, a.Key)); rejectedSeq.Remove(Id(a.Kind, a.Key)); }
                foreach (var r in result.Rejected)
                {
                    string id = Id(r.Kind, r.Key);
                    rejected[id] = r.Reason;
                    if (seqs.TryGetValue(id, out long seq)) rejectedSeq[id] = seq;
                }
                string apply = JsonSerializer.Serialize(new
                {
                    acks = result.Accepted.Where(a => seqs.ContainsKey(Id(a.Kind, a.Key))).Select(a => new { kind = a.Kind, key = a.Key, seq = seqs[Id(a.Kind, a.Key)], rev = a.Revision }),
                    conflicts = result.Conflicts.Select(c => new { kind = c.Kind, key = c.Key, rev = c.Revision, json = c.Payload, deleted = c.Deleted }),
                    changes = result.Changes.Select(c => new { kind = c.Kind, key = c.Key, rev = c.Revision, json = c.Payload, deleted = c.Deleted }),
                    cursor = result.Cursor,
                });
                var applied = await mod.InvokeAsync<JsOutcome>("syncApply", owner.DbName, apply);
                if (!applied.Ok) throw new InvalidOperationException(applied.Error ?? "Couldn't update the local library.");
                Usage = result.Usage;

                bool morePending = collected.Pending > collected.Items.Count && result.Accepted.Count > 0;
                if (!result.HasMore && !morePending) break;
            }
            LastSynced = DateTimeOffset.Now;
            Message = null;
            await RefreshLocalAsync(owner.DbName);
        }
        catch (Exception ex) when (ex is SyncUnavailableException or TimeoutException or HttpRequestException)
        {
            log.LogWarning("Library sync couldn't reach the database ({Type}).", ex.GetType().Name);
            Status = SyncStatus.Failed;
            Message = "Couldn't reach the sync server. Your changes are safe on this device and will sync later.";
            await RefreshLocalAsync(owner.DbName, keepStatus: true);
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException or InvalidOperationException or JsonException or OperationCanceledException)
        {
            log.LogWarning("Library sync failed ({Type}).", ex.GetType().Name);
            Status = SyncStatus.Failed;
            Message = "Sync failed. Your changes are safe on this device; try Sync now in a moment.";
            await RefreshLocalAsync(owner.DbName, keepStatus: true);
        }
    }

    private async Task<Collected> CollectAsync(IJSObjectReference mod, string db)
    {
        var stream = await mod.InvokeAsync<IJSStreamReference>("syncCollect", db, transport.MaxItemsPerSync, MaxUploadChars);
        await using var data = await stream.OpenReadStreamAsync(8 * 1024 * 1024);
        using var doc = await JsonDocument.ParseAsync(data);
        var root = doc.RootElement;
        if (!root.GetProperty("ok").GetBoolean()) throw new InvalidOperationException(root.TryGetProperty("error", out var e) ? e.GetString() : "Couldn't read local changes.");
        var v = root.GetProperty("value");
        var items = v.GetProperty("items").EnumerateArray().Select(i => new Item(
            i.GetProperty("kind").GetString()!, i.GetProperty("key").GetString()!, i.GetProperty("seq").GetInt64(), i.GetProperty("base").GetInt64(),
            i.GetProperty("json").ValueKind == JsonValueKind.String ? i.GetProperty("json").GetString() : null)).ToList();
        return new(items, v.GetProperty("cursor").GetInt64(), v.GetProperty("pending").GetInt32());
    }

    private async Task RefreshLocalAsync(string db, bool keepStatus = false)
    {
        try
        {
            var mod = await library.ModuleAsync();
            var r = await mod.InvokeAsync<JsOutcome>("syncState", db);
            if (!r.Ok || r.Value is null) throw new InvalidOperationException(r.Error ?? "Couldn't read the local sync state.");
            var s = JsonSerializer.Deserialize<LocalState>(r.Value, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
            Pending = s.Pending;
            Conflicts = s.Conflicts;
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException or JsonException or InvalidOperationException)
        {
            // Never report "Synced" from stale numbers.
            log.LogWarning("Reading the local sync state failed ({Type}).", ex.GetType().Name);
            Status = SyncStatus.Failed;
            Message = "Couldn't read this device's sync state. Your data is unchanged; try Sync now.";
            Notify();
            return;
        }
        if (!keepStatus && Status != SyncStatus.Offline)
        {
            Status = Conflicts.Count > 0 ? SyncStatus.Conflict
                : rejected.Count > 0 ? SyncStatus.Failed
                : Pending > 0 ? SyncStatus.Pending
                : SyncStatus.Synced;
            if (Status == SyncStatus.Failed) Message = "Some items couldn't sync (see below). They stay on this device.";
        }
        Notify();
    }

    /// <summary>Resolves one conflict ("local", "cloud" or "both"), then syncs the outcome.</summary>
    public async Task ResolveAsync(SyncConflictInfo conflict, string choice)
    {
        var owner = await library.OwnerAsync();
        if (owner.IsGuest || choice is not ("local" or "cloud" or "both")) return;
        string? copy = null;
        if (choice == "both")
        {
            if (conflict.Kind != SyncKinds.Problem || conflict.Deleted || conflict.CloudJson is null) return;
            var cloud = JsonSerializer.Deserialize<UserProblem>(conflict.CloudJson, LibraryJson.Options);
            if (cloud is null) return;
            copy = JsonSerializer.Serialize(cloud with
            {
                Id = Guid.NewGuid().ToString("N"),
                Title = cloud.Title + " (cloud copy)",
                Revision = 1,
                UpdatedAt = DateTimeOffset.UtcNow,
                Owner = owner.Tag,
            }, LibraryJson.Options);
        }
        try
        {
            var mod = await library.ModuleAsync();
            var r = await mod.InvokeAsync<JsOutcome>("syncResolve", owner.DbName, conflict.Id, choice, copy);
            if (!r.Ok) throw new InvalidOperationException(r.Error);
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException or InvalidOperationException or JsonException)
        {
            // Never take the page down: the conflict stays listed and nothing local is lost.
            log.LogWarning("Resolving a sync conflict failed ({Type}).", ex.GetType().Name);
            Status = SyncStatus.Failed;
            Message = "Couldn't apply that choice. Nothing was lost; please try again.";
            Notify();
            return;
        }
        await SyncNowAsync();
    }

    private void Notify() => Changed?.Invoke();

    public async ValueTask DisposeAsync()
    {
        library.Changed -= OnLocalChange;
        pendingTimer?.Cancel();
        try { if (watcher is not null) { await watcher.InvokeVoidAsync("dispose"); await watcher.DisposeAsync(); } }
        catch (JSDisconnectedException) { }
        self?.Dispose();
    }
}
