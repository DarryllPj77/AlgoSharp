namespace AlgoSharp.Playground.Library;

/// <summary>The two kinds of synchronized record: an imported problem, and a problem's progress (status and draft).</summary>
public static class SyncKinds
{
    public const string Problem = "problem", Progress = "progress";
}

/// <summary>One local change to upload, based on the cloud revision this device last saw (0 = never synced). Null payload = deleted.</summary>
public sealed record SyncPush(string Kind, string Key, long BaseRevision, string? Payload);

public sealed record SyncChange(string Kind, string Key, long Revision, string? Payload, bool Deleted);

public sealed record SyncAccepted(string Kind, string Key, long Revision);

public sealed record SyncRejected(string Kind, string Key, string Reason);

public sealed record SyncUsage(int Problems, int MaxProblems, long Bytes, long MaxBytes, bool NearLimit);

/// <summary>
/// One sync round: what was accepted, what changed elsewhere first (conflicts), what was refused (and why), and the
/// next page of changes since the device's cursor.
/// </summary>
public sealed record SyncResult(
    IReadOnlyList<SyncAccepted> Accepted,
    IReadOnlyList<SyncChange> Conflicts,
    IReadOnlyList<SyncRejected> Rejected,
    IReadOnlyList<SyncChange> Changes,
    long Cursor,
    bool HasMore,
    SyncUsage Usage);

/// <summary>
/// Where a signed-in account's library syncs to. The static app uses Neon's Data API (the sync.sync_library function);
/// a host without a sync backend reports itself unavailable and the library stays on the device.
/// </summary>
public interface ILibrarySyncTransport
{
    bool Available { get; }

    /// <summary>Shown when <see cref="Available"/> is false.</summary>
    string? UnavailableMessage { get; }

    /// <summary>Records accepted per round; the engine sends the rest in the next one.</summary>
    int MaxItemsPerSync { get; }

    /// <exception cref="SyncUnavailableException">The sync backend couldn't be reached or refused the request.</exception>
    Task<SyncResult> SyncAsync(IReadOnlyList<SyncPush> pushes, long cursor, CancellationToken ct = default);
}

public sealed class SyncUnavailableException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>For hosts with no sync backend yet: libraries stay on the device.</summary>
public sealed class UnavailableSyncTransport(string message) : ILibrarySyncTransport
{
    public bool Available => false;
    public string? UnavailableMessage => message;
    public int MaxItemsPerSync => 0;

    public Task<SyncResult> SyncAsync(IReadOnlyList<SyncPush> pushes, long cursor, CancellationToken ct = default) =>
        throw new SyncUnavailableException(message);
}
