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
        // When the database has just woken from scale-to-zero, the first request can reach it before the Data API has
        // set the signed-in user on the connection, and sync_library answers "Sign in to sync." for a valid token.
        // Only that answer (and a failed connection) is tried again, after a short wait; a round is based on
        // revisions, so repeating it is safe. Any other refusal is reported at once.
        foreach (int wait in RetryWaitsMs)
        {
            if (r.Ok || !Transient(r.Error)) break;
            await Task.Delay(wait, ct);
            r = await CallAsync(body, cursor, ct);
        }
        if (!r.Ok || r.Value is null) throw new SyncUnavailableException(r.Error ?? "The sync service didn't answer.");
        return JsonSerializer.Deserialize<SyncResult>(r.Value, Json) ?? throw new SyncUnavailableException("The sync service sent an empty answer.");
    }

    private static readonly int[] RetryWaitsMs = [1000, 2500];

    private const string Unreachable = "Couldn't reach the sync service";

    /// <summary>A cold-start refusal from sync_library, or no answer at all; never a quota, conflict or validation error.</summary>
    internal static bool Transient(string? error) =>
        error is not null &&
        (error.Contains("Sign in to sync", StringComparison.Ordinal) ||
         error.StartsWith(Unreachable, StringComparison.Ordinal) ||
         error.Contains("Failed to fetch", StringComparison.OrdinalIgnoreCase));

    private async Task<Outcome> CallAsync(string body, long cursor, CancellationToken ct)
    {
        try
        {
            return await (await auth.Module()).InvokeAsync<Outcome>("syncLibrary", ct, body, cursor);
        }
        catch (JSException ex)
        {
            return new Outcome(false, null, Unreachable + ": " + ex.Message);
        }
    }
}
