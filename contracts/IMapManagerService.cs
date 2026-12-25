namespace Sws2Cs2MapManager.Contracts;

/// <summary>Identifies where a map is loaded from.</summary>
public enum MapKind
{
    Local,
    Workshop
}

/// <summary>A configured map available for administration or voting.</summary>
public sealed record MapInfo(string Id, string Name, MapKind Kind, string Value)
{
    /// <summary>Legacy CKZ rating without a run type. Never used as a NUB or PRO fallback.</summary>
    public int? CkzTier { get; init; }

    /// <summary>Legacy VNL rating without a run type. Never used as a NUB or PRO fallback.</summary>
    public int? VnlTier { get; init; }

    /// <summary>CKZ with checkpoints (NUB); null when unknown.</summary>
    public int? CkzNubTier { get; init; }

    /// <summary>CKZ without checkpoints (PRO); null when unknown.</summary>
    public int? CkzProTier { get; init; }

    /// <summary>VNL with checkpoints (NUB); null when unknown.</summary>
    public int? VnlNubTier { get; init; }

    /// <summary>VNL without checkpoints (PRO); null when unknown.</summary>
    public int? VnlProTier { get; init; }
}

/// <summary>Outcome of a request to change the server map.</summary>
public enum MapChangeRequestStatus
{
    ChangeStarted,
    DownloadStarted,
    DownloadAlreadyPending,
    Busy,
    MapNotFound,
    InvalidMap,
    WorkshopDownloadDisabled,
    Failed,
    Scheduled,
    Paused
}

/// <summary>Result returned immediately when requesting a map change.</summary>
public sealed record MapChangeRequestResult(
    MapChangeRequestStatus Status,
    MapInfo? Map = null,
    string? Error = null);

/// <summary>Stages reported while a map change is being processed.</summary>
public enum MapChangeProgress
{
    DownloadStarted,
    ChangeIssued,
    Failed,
    CountdownStarted,
    Cancelled,
    WorkshopCommandIssued
}

/// <summary>Progress notification for a map change request.</summary>
public sealed class MapChangeProgressEventArgs : EventArgs
{
    public MapChangeProgressEventArgs(MapInfo map, MapChangeProgress progress, string? error = null)
        : this(map, progress, error, 0)
    {
    }

    public MapChangeProgressEventArgs(MapInfo map, MapChangeProgress progress, string? error, int delaySeconds)
    {
        Map = map;
        Progress = progress;
        Error = error;
        DelaySeconds = delaySeconds;
    }

    public MapInfo Map { get; }

    public MapChangeProgress Progress { get; }

    public string? Error { get; }

    public int DelaySeconds { get; }
}

/// <summary>Current cancellable workflow. Pause remains until explicitly resumed or the map unloads.</summary>
public sealed record MapChangeState(bool IsPaused, string? PausedBy, MapInfo? PendingMap,
    string? Source, DateTimeOffset? ScheduledAt, bool IsDownloading)
{
    /// <summary>The current request supersedes votes, reservations and normal map changes.</summary>
    public bool IsForced { get; init; }
}

/// <summary>Choice for a specific search. Pass the original choice back on click.</summary>
public sealed record MapChoice(MapInfo Map, bool Configured, ulong AuthorId = 0, string? PreviewUrl = null);

public enum SearchStatus { Success, LocalOnly, Unavailable, Busy, Invalid }

public sealed record MapSearchResult(SearchStatus Status, IReadOnlyList<MapChoice> Choices);

public enum MapAddStatus { Added, DuplicateName, DuplicateId, Invalid, Busy, Failed }

public sealed record MapAddResult(MapAddStatus Status, string Name, string Value);

/// <summary>Shared map catalog and map-change service.</summary>
public interface IMapManagerService
{
    /// <summary>Shared-interface registration key.</summary>
    public const string InterfaceKey = "sws2-cs2mapmanager";

    /// <summary>Raised when a request starts downloading, issues a change, or fails.</summary>
    event EventHandler<MapChangeProgressEventArgs>? MapChangeProgressed;

    /// <summary>Returns the configured map catalog in configuration order.</summary>
    IReadOnlyList<MapInfo> GetMaps();

    /// <summary>Append a configured Workshop map. Completion runs on the game thread.</summary>
    void AddWorkshopMap(string name, string workshopId, Action<MapAddResult> completed);

    /// <summary>Immediately issue host_workshop_map without changing the catalog. Callers authorize the operator.</summary>
    MapChangeRequestResult ForceWorkshopChange(string workshopId, string source);

    /// <summary>Compatibility API for configured maps only. Never contacts Steam.</summary>
    void SearchMaps(string query, int playerId, Action<MapSearchResult> completed);

    /// <summary>Resolve a HUD click against the live configured catalog.</summary>
    MapInfo? SelectMap(MapChoice choice);

    /// <summary>Look up a configured map by stable ID.</summary>
    MapInfo? FindMap(string id);

    event EventHandler? MapChangeControlChanged;

    MapChangeState GetChangeState();

    /// <summary>Schedules one cancellable change on the game thread. Delay is clamped to 0–300 seconds.</summary>
    MapChangeRequestResult ScheduleChange(string mapId, int delaySeconds, string source);

    /// <summary>Immediately supersede any pending target, even during a pause. Callers must authorize the operator.</summary>
    MapChangeRequestResult ForceChange(string mapId, string source);

    /// <summary>Cancel countdown or download-followed-by-change; a Steam download itself may finish.</summary>
    bool CancelPendingChange();

    /// <summary>Pause cancels pending work and blocks ordinary requests. Resume does not revive old work.</summary>
    void SetChangesPaused(bool paused, string actor);

    /// <summary>Requests a map change using an ID returned by <see cref="GetMaps"/>.</summary>
    MapChangeRequestResult RequestChange(string mapId);
}
