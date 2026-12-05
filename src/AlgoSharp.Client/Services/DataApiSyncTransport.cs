using System.Text.Json;
using AlgoSharp.Playground.Library;
using Microsoft.JSInterop;

namespace AlgoSharp.Web.Services;

/// <summary>
/// My Problems sync for the static app: each round is one call to the database function sync.sync_library through
/// Neon's Data API, with the signed-in user's token. The function takes the account from that token (row-level
/// security keeps every account to its own rows), so nothing here can choose whose library it touches.
/// </summary>
public sealed class DataApiSyncTransport(NeonAuth auth) : ILibrarySyncTransport
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public bool Available => true;
    public string? UnavailableMessage => null;
    public int MaxItemsPerSync => 100; // the function's own limit per round

    private sealed record Outcome(bool Ok, string? Value, string? Error);

    public async Task<SyncResult> SyncAsync(IReadOnlyList<SyncPush> pushes, long cursor, CancellationToken ct = default)
    {
        string body = JsonSerializer.Serialize(pushes, Json);
        var r = await CallAsync(body, cursor, ct);
        if (!r.Ok)
        {
            // Once, shortly after sign-in, the first call can be refused while the database is waking up; a round is
            // idempotent (based on revisions), so trying it once more is safe.
            await Task.Delay(1500, ct);
            r = await CallAsync(body, cursor, ct);
        }
        if (!r.Ok || r.Value is null) throw new SyncUnavailableException(r.Error ?? "The sync service didn't answer.");
        return JsonSerializer.Deserialize<SyncResult>(r.Value, Json) ?? throw new SyncUnavailableException("The sync service sent an empty answer.");
    }

    private async Task<Outcome> CallAsync(string body, long cursor, CancellationToken ct)
    {
        try
        {
            return await (await auth.Module()).InvokeAsync<Outcome>("syncLibrary", ct, body, cursor);
        }
        catch (JSException ex)
        {
            return new Outcome(false, null, "Couldn't reach the sync service: " + ex.Message);
        }
    }
}
