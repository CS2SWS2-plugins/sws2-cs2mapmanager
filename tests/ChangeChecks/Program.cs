using SwiftlyS2.Shared;
using Sws2Cs2MapManager.Configuration;
using Sws2Cs2MapManager.Contracts;
using Sws2Cs2MapManager.Services;

var checks = 0;
var core = new FakeCore();
core.Engine.Installed.Add("de_dust2");
using var service = new MapManagerService(core, new MapManagerSettings(),
    [new ConfiguredMap { MapName = "de_dust2" }, new ConfiguredMap { Name = "KZ", WorkshopId = "123" }]);
var events = new List<MapChangeProgress>();
service.MapChangeProgressed += (_, args) => events.Add(args.Progress);
Check(service.ScheduleChange("map:de_dust2", 5, "rtv").Status == MapChangeRequestStatus.Scheduled, "RTV countdown is owned by mapmanager");
Check(core.Engine.Commands.Count == 0 && service.GetChangeState().Source == "rtv", "No map command before the deadline");
Check(service.CancelPendingChange(), "Administrator cancels pending countdown");
core.Scheduler.RunNext(ignoreCancellation: true);
Check(core.Engine.Commands.Count == 0, "Even an already-queued cancelled timer cannot change the map");
Check(events.Contains(MapChangeProgress.Cancelled), "Consumers receive cancellation for vote cleanup");
service.ScheduleChange("map:de_dust2", 3, "admin");
service.SetChangesPaused(true, "Owner");
core.Scheduler.RunNext(ignoreCancellation: true);
Check(core.Engine.Commands.Count == 0 && service.GetChangeState().IsPaused, "Pause cancels pending admin countdown");
Check(service.RequestChange("map:de_dust2").Status == MapChangeRequestStatus.Paused, "Pause blocks direct requests from other plugins");
Check(service.ScheduleChange("workshop:123", 3, "rtv").Status == MapChangeRequestStatus.Paused, "Pause blocks new RTV countdowns");
service.SetChangesPaused(false, "Owner");
Check(service.GetChangeState().PendingMap is null, "Resume never revives a cancelled change");
Check(service.RequestChange("workshop:123").Status == MapChangeRequestStatus.DownloadStarted, "Missing map starts a managed download");
Check(core.Engine.Commands.Single() == "mm_download_addon 123" && service.GetChangeState().IsDownloading, "Download stage remains cancellable");
service.CancelPendingChange();
core.Event.Downloaded("123");
core.Scheduler.RunNext(ignoreCancellation: true);
Check(core.Engine.Commands.Count == 1, "Completion of a cancelled download cannot switch maps");
service.RequestChange("workshop:123");
core.Event.Downloaded("123"); // Queued callback for old request.
service.CancelPendingChange();
service.RequestChange("workshop:123");
core.Scheduler.RunNext(ignoreCancellation: true); // old polling timer
core.Scheduler.RunNext(ignoreCancellation: true); // old forced completion
Check(core.Engine.Commands.Count == 3, "Old completion callback cannot execute a replacement request");
service.CancelPendingChange();
core.Scheduler.Work.Clear();
service.ScheduleChange("map:de_dust2", 2, "rtv");
core.Scheduler.RunNext();
Check(core.Engine.Commands.Last() == "changelevel de_dust2", "Uncancelled countdown changes exactly once");
Check(service.GetChangeState().PendingMap is null, "Issued map command clears pending state");
Check(!service.CancelPendingChange(), "An engine command already issued is not reported as cancelled");
service.SetChangesPaused(true, "Owner");
core.Event.Unload();
Check(!service.GetChangeState().IsPaused, "Map unload resets temporary pause");
service.ScheduleChange("map:de_dust2", 5, "rtv");
service.Dispose();
var before = core.Engine.Commands.Count;
core.Scheduler.RunNext(ignoreCancellation: true);
Check(core.Engine.Commands.Count == before, "Plugin unload prevents queued map changes");
// Isolate replacement requests to verify stale pollers cannot disturb their timer.
var replacementCore = new FakeCore();
using var replacement = new MapManagerService(replacementCore, new MapManagerSettings(),
    [new ConfiguredMap { WorkshopId = "123" }]);
replacement.RequestChange("workshop:123");
replacement.CancelPendingChange();
replacement.RequestChange("workshop:123");
var replacementTimer = replacementCore.Scheduler.Work[1].Token;
replacementCore.Scheduler.RunNext(ignoreCancellation: true);
Check(replacementCore.Scheduler.Work.Count == 1 && !replacementTimer.IsCancellationRequested,
    "A stale poll cannot clear, cancel or duplicate the replacement polling timer");
replacement.CancelPendingChange();
Check(replacementTimer.IsCancellationRequested, "Cancellation still reaches the replacement timer");
replacementCore.Scheduler.Work.Clear();
replacement.RequestChange("workshop:123");
replacementCore.Event.Downloaded("1123");
Check(replacementCore.Scheduler.Work.Count == 1, "Another workshop ID cannot trigger completion by substring");
replacementCore.Event.Downloaded("123");
var pollingToken = replacementCore.Scheduler.Work[0].Token;
replacementCore.Scheduler.Work[1].Action();
Check(pollingToken.IsCancellationRequested, "Forced completion retires the existing polling timer");
Check(replacementCore.Engine.Commands.Last() == "host_workshop_map 123", "Matching download completion changes maps normally");
var delivered = 0;
replacement.MapChangeControlChanged += (_, _) => throw new Exception("Consumer failure");
replacement.MapChangeControlChanged += (_, _) => delivered++;
replacement.SetChangesPaused(true, "Owner");
replacement.SetChangesPaused(false, "Owner");
Check(delivered == 2 && !replacement.GetChangeState().IsPaused,
    "A throwing consumer cannot prevent pause/resume or notifications to other consumers");
var removedCore = new FakeCore();
using var removed = new MapManagerService(removedCore, new MapManagerSettings(), [new ConfiguredMap { MapName = "de_dust2" }]);
var failures = 0;
removed.MapChangeProgressed += (_, args) => { if (args.Progress == MapChangeProgress.Failed) failures++; };
removed.ScheduleChange("map:de_dust2", 5, "rtv");
removed.ApplySettings(new MapManagerSettings(), []);
removedCore.Scheduler.RunNext();
Check(failures == 1 && removed.GetChangeState().PendingMap is null && removedCore.Engine.Commands.Count == 0,
    "Removing a map during countdown reports failure and releases the request");
removed.ApplySettings(new MapManagerSettings(), [new ConfiguredMap { MapName = "de_dust2" }]);
removedCore.Scheduler.ThrowOnSchedule = true;
Check(removed.ScheduleChange("map:de_dust2", 5, "rtv").Status == MapChangeRequestStatus.Failed
    && removed.GetChangeState().PendingMap is null, "Scheduler failure reports failure without leaving a stuck countdown");
replacementCore.Scheduler.ThrowOnSchedule = true;
Check(replacement.RequestChange("workshop:123").Status == MapChangeRequestStatus.Failed
    && replacement.GetChangeState().PendingMap is null, "Failed download polling releases the request and returns failure");
var delayedCore = new FakeCore();
using var delayed = new MapManagerService(delayedCore, new MapManagerSettings(),
    [new ConfiguredMap { WorkshopId = "456" }, new ConfiguredMap { MapName = "de_dust2" }]);
delayed.ScheduleChange("workshop:456", 5, "rtv");
Check(delayedCore.Scheduler.Work[0].Seconds == 5 && delayedCore.Engine.Commands.Count == 0,
    "Five-second RTV countdown does not start downloading early");
delayedCore.Scheduler.RunNext();
Check(delayedCore.Engine.Commands.SequenceEqual(["mm_download_addon 456"]) && delayed.GetChangeState().IsDownloading,
    "Countdown expiry starts the missing-map download without changing maps");
delayedCore.Event.Downloaded("456");
delayedCore.Scheduler.RunNext(); // Poll without a file available yet.
delayedCore.Scheduler.RunNext(); // Workshop completion notification.
Check(delayedCore.Engine.Commands.SequenceEqual(["mm_download_addon 456", "host_workshop_map 456"]),
    "Map switch happens only after download completion");
delayedCore.Scheduler.Work.Clear();
delayedCore.Engine.Installed.Add("de_dust2");
delayed.ScheduleChange("map:de_dust2", 3, "admin");
Check(delayedCore.Scheduler.Work[0].Seconds == 3, "Administrator countdown can independently remain three seconds");
delayedCore.Scheduler.RunNext();
Check(delayedCore.Engine.Commands.Last() == "changelevel de_dust2", "Installed administrator map switches at its countdown deadline");
var forceCore = new FakeCore();
using var force = new MapManagerService(forceCore, new MapManagerSettings(),
    [new ConfiguredMap { WorkshopId = "789" }, new ConfiguredMap { MapName = "de_dust2" }]);
force.ScheduleChange("workshop:789", 0, "rtv");
var existing = forceCore.Scheduler.Work.Single().Token;
var noticed = false;
force.MapChangeControlChanged += (_, _) =>
{
    if (force.GetChangeState() is { IsForced: true, Source: "admin:123" }) noticed = true;
};
Check(force.ForceChange("missing", "admin:123").Status == MapChangeRequestStatus.MapNotFound
    && !noticed && !existing.IsCancellationRequested, "Unknown force target leaves existing requests intact");
Check(force.ForceChange("workshop:789", "admin:123").Status == MapChangeRequestStatus.DownloadAlreadyPending
    && noticed && !existing.IsCancellationRequested && forceCore.Engine.Commands.Count == 1,
    "Same-map takeover notifies RTV, transfers ownership and keeps the download");
Check(force.RequestChange("map:de_dust2").Status == MapChangeRequestStatus.Busy,
    "An ordinary request cannot replace a forced download");
force.SetChangesPaused(true, "Owner");
forceCore.Scheduler.Work.Clear();
Check(force.ForceChange("workshop:789", "admin:123").Status == MapChangeRequestStatus.DownloadStarted
    && force.RequestChange("map:de_dust2").Status == MapChangeRequestStatus.Paused,
    "Only forced changes can start during a pause");
forceCore.Event.Downloaded("789");
forceCore.Scheduler.RunNext();
forceCore.Scheduler.RunNext();
Check(forceCore.Engine.Commands.Last() == "host_workshop_map 789"
    && force.GetChangeState() is { IsPaused: true, IsForced: false, PendingMap: null },
    "Forced completion preserves pause until map unload");
force.ForceChange("workshop:789", "admin:123");
force.SetChangesPaused(false, "Owner");
Check(force.GetChangeState() is { IsForced: true, IsPaused: false, IsDownloading: true },
    "Resuming ordinary requests does not cancel an ongoing forced download");
forceCore.Event.Unload();
Check(force.GetChangeState() is { IsForced: false, PendingMap: null }, "Unloading invalidates the forced request");
var searchCore = new FakeCore();
var source = new FakeWorkshop();
var config = new MapManagerSettings { WorkshopSearchCooldownSeconds = 0 };
using var search = new MapManagerService(searchCore, config,
    [new ConfiguredMap { Name = "KZ_Test", WorkshopId = "100", CkzNubTier = 3 },
     new ConfiguredMap { Name = "kz_test", MapName = "kz_test" }], source);
MapSearchResult? first = null, second = null;
search.SearchMaps("kz_test", 1, result => first = result);
search.SearchMaps("KZ_TEST", 2, result => second = result);
Check(first == null && source.Count == 1, "Exact local matches still query Steam and players share one request");
var item = new WorkshopItem(100, "kz_test", 7642, "cover", 5000, 730, true, true, "Cs2, Map, Custom");
source.Complete(Enumerable.Range(100, 22).Select(n => item with { Id = (ulong)n }).Append(item).ToArray());
Check(first?.Choices.Count == 23 && second?.Choices.Count == 23 && first.Choices.Select(c => c.Map.Id).Distinct().Count() == 23,
    "Same names with distinct IDs and local map retained, duplicates merged");
Check(ReferenceEquals(first, second), "Concurrent listeners share one merged result");
Check(first!.Choices[0] is { Configured: true, AuthorId: 7642, PreviewUrl: "cover", Map.CkzNubTier: 3 },
    "Merged entry preserves configured rating and Workshop author and cover");
search.SearchMaps("kz_test", 3, result => second = result);
Check(source.Count == 1 && second?.Choices.Count == 23, "Repeated search hits shared cache");
Check(ReferenceEquals(first, second) && first.Choices is IList<MapChoice> { IsReadOnly: true },
    "Cached results are shared and cannot be edited by another listener");
var originalCatalog = search.GetMaps();
Check(ReferenceEquals(originalCatalog, search.GetMaps()) && originalCatalog is IList<MapInfo> { IsReadOnly: true },
    "Read-only catalog is reused across menu opens");
var pick = first.Choices[^1];
Check(search.GetMaps().Count == 2 && search.FindMap(pick.Map.Id) == null && searchCore.Engine.Commands.Count == 0,
    "Searching causes no registration, download, or map change");
Check(search.SelectMap(pick with { Map = pick.Map with { Value = "123;quit" } }) == null,
    "A forged map choice cannot become a temporary map");
Check(search.SelectMap(pick) == pick.Map && search.FindMap(pick.Map.Id) == pick.Map && search.GetMaps().Count == 2,
    "Selection stays outside the rotation");
Check(search.ScheduleChange(pick.Map.Id, 5, "rtv").Status == MapChangeRequestStatus.Scheduled &&
    searchCore.Engine.Commands.Count == 0, "A temporary reservation waits for the countdown");
searchCore.Scheduler.RunNext();
Check(searchCore.Engine.Commands.SequenceEqual(["mm_download_addon 121"]), "Download only the chosen ID after quorum");
search.CancelPendingChange();
searchCore.Event.Unload();
Check(search.FindMap(pick.Map.Id) == null && search.SelectMap(pick) == null, "Unload invalidates old selections and pending choices");
search.ApplySettings(config, []);
Check(originalCatalog.Count == 2 && search.GetMaps().Count == 0,
    "Reload replaces the catalog without altering an open menu's snapshot");
search.SearchMaps("3798986356", 1, result => first = result);
Check(source.Id == 3798986356, "ID above signed Int32 remains exact");
source.Complete([item, item with { Id = 3798986356 }]);
var only = first!.Choices.Single();
Check(only.Map.Id == "workshop:3798986356" && search.GetMaps().Count == 0 && search.SelectMap(only) == only.Map,
    "One result in an empty catalog is selectable by ID");
Check(search.ForceChange(only.Map.Id, "admin:123").Status == MapChangeRequestStatus.DownloadStarted
    && searchCore.Engine.Commands.Last() == "mm_download_addon 3798986356", "Forced change accepts a verified temporary selection");
search.CancelPendingChange();
search.SearchMaps("reject", 1, result => first = result);
source.Complete([item with { AppId = 440 }, item with { Tags = "Map" }, item with { Tags = "Cs2,Weapon" },
    item with { CommunityFile = false }, item with { Accessible = false }, item with { Bytes = 1073741825 }]);
Check(first.Choices.Count == 0, "Reject other games, legacy items, non-maps, collections, inaccessible and oversized files");
search.ApplySettings(config, [new ConfiguredMap { Name = "old_KZ_TEST", WorkshopId = "1234" }]);
Check(search.SelectMap(only) is null, "Config reload invalidates old verified Workshop choices");
var previousQueries = source.Count;
search.SearchMaps("3798986356", 1, result => first = result);
Check(source.Count == previousQueries + 1, "Config reload also invalidates the previous successful search");
source.Complete([]);
search.SearchMaps("z_te", 1, result => first = result);
source.Complete(null);
Check(first.Status == SearchStatus.Unavailable && first.Choices.Single().Map.Value == "1234",
    "Offline search keeps configured partial matches");
search.SearchMaps("0", 1, result => first = result);
Check(first.Status == SearchStatus.Invalid, "Invalid ID is rejected");
foreach (var invalid in new[] { "", "   ", "map\u0085name", "kz\nother", new string('a', 129), "18446744073709551616" })
{
    first = null;
    search.SearchMaps(invalid, 1, result => first = result);
    Check(first?.Status == SearchStatus.Invalid, "Bad name or overflowing ID is rejected before contacting Steam");
}
search.SearchMaps("late", 1, result => first = result);
searchCore.Event.Unload();
source.Complete([item]);
Check(first?.Status == SearchStatus.Invalid, "Late response after map unload cannot repopulate the UI");
config.WorkshopSearchCooldownSeconds = 3;
search.SearchMaps("repeat", 1, result => first = result);
search.SearchMaps("repeat", 1, result => second = result);
search.SearchMaps("different", 1, result => first = result);
Check(first?.Status == SearchStatus.Busy, "Cooldown blocks a second query from one player");
source.Complete([item]);
Check(first?.Status == SearchStatus.Busy && second!.Choices.Single().Map.Value == "100",
    "Repeating a pending search delivers the newest listener");
config.WorkshopSearchEnabled = false;
search.ApplySettings(config, [new ConfiguredMap { MapName = "de_nuke" }]);
var queriesBefore = source.Count;
search.SearchMaps("NUKE", 1, result => first = result);
Check(first?.Status == SearchStatus.LocalOnly && first.Choices.Single().Configured && source.Count == queriesBefore,
    "Local-only mode keeps the picker without contacting Steam");
Console.WriteLine($"Passed {checks} shared map change checks.");
void Check(bool condition, string message)
{
    if (!condition) throw new Exception(message);
    checks++; Console.WriteLine("PASS: " + message);
}

sealed class FakeWorkshop : IWorkshopSource, IDisposable
{
    public int Count;
    public ulong? Id;
    public Action<IReadOnlyList<WorkshopItem>?> Complete = null!;
    public IDisposable Query(string text, ulong? id, Action<IReadOnlyList<WorkshopItem>?> complete)
    {
        Count++;
        Id = id;
        Complete = complete;
        return this;
    }
    public void Dispose() { }
}
