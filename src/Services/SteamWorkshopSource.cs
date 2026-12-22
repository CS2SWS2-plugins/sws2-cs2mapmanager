using Microsoft.Extensions.Logging;
using SwiftlyS2.Shared;
using SwiftlyS2.Shared.SteamAPI;
using UGC = SwiftlyS2.Shared.SteamAPI.SteamGameServerUGC;

namespace Sws2Cs2MapManager.Services;

/// <summary>Use the server Steam session. No publisher key or blocking waits.</summary>
internal sealed class SteamWorkshopSource(ISwiftlyCore core) : IWorkshopSource
{
    public IDisposable Query(string text, ulong? id, Action<IReadOnlyList<WorkshopItem>?> complete)
    {
        var request = new Request(core, text, id, complete);
        try { request.Start(); }
        catch { request.Dispose(); throw; }
        return request;
    }

    private sealed class Request(ISwiftlyCore core, string text, ulong? id,
        Action<IReadOnlyList<WorkshopItem>?> complete) : IDisposable
    {
        private readonly List<WorkshopItem> _items = [];
        private UGCQueryHandle_t _handle = UGCQueryHandle_t.Invalid;
        private CallResult<SteamUGCQueryCompleted_t>? _result;
        private CancellationTokenSource? _timer;
        private bool _finished;
        private uint _page = 1;

        public void Start()
        {
            _timer = core.Scheduler.DelayBySeconds(10, () => Finish(null));
            Send();
        }

        private void Send()
        {
            _handle = id.HasValue
                ? UGC.CreateQueryUGCDetailsRequest([new PublishedFileId_t(id.Value)], 1)
                : UGC.CreateQueryAllUGCRequest(EUGCQuery.k_EUGCQuery_RankedByTextSearch,
                    EUGCMatchingUGCType.k_EUGCMatchingUGCType_Items, AppId_t.Invalid, new AppId_t(730), _page);
            if (_handle == UGCQueryHandle_t.Invalid || (!id.HasValue &&
                (!UGC.AddRequiredTag(_handle, "Map") || !UGC.AddRequiredTag(_handle, "Cs2") || !UGC.SetSearchText(_handle, text))))
                throw new InvalidOperationException("Steam rejected the Workshop query.");
            var call = UGC.SendQueryUGCRequest(_handle);
            if (call == SteamAPICall_t.Invalid) throw new InvalidOperationException("Steam query unavailable.");
            _result = CallResult<SteamUGCQueryCompleted_t>.Create(call.m_SteamAPICall, (result, failed) =>
                core.Scheduler.NextTick(() => Read(result, failed)));
        }

        private void Read(SteamUGCQueryCompleted_t result, bool failed)
        {
            if (_finished) return;
            try
            {
                if (failed || result.m_handle != _handle || result.m_eResult != EResult.k_EResultOK)
                {
                    core.Logger.LogWarning("Workshop search failed on page {Page} ({Result})", _page, result.m_eResult);
                    Finish(null);
                    return;
                }
                for (uint i = 0; i < result.m_unNumResultsReturned; i++)
                {
                    if (!UGC.GetQueryUGCResult(_handle, i, out var row) || row.m_eResult != EResult.k_EResultOK) continue;
                    UGC.GetQueryUGCPreviewURL(_handle, i, out var preview, 2048);
                    _items.Add(new(row.m_nPublishedFileId.m_PublishedFileId, row.m_rgchTitle,
                        row.m_ulSteamIDOwner, preview, row.m_ulTotalFilesSize > 0
                            ? checked((long)row.m_ulTotalFilesSize) : row.m_nFileSize,
                        row.m_nConsumerAppID.m_AppId,
                        row.m_eFileType == EWorkshopFileType.k_EWorkshopFileTypeCommunity,
                        !row.m_bBanned && row.m_eVisibility is
                            ERemoteStoragePublishedFileVisibility.k_ERemoteStoragePublishedFileVisibilityPublic or
                            ERemoteStoragePublishedFileVisibility.k_ERemoteStoragePublishedFileVisibilityUnlisted,
                        row.m_rgchTags));
                }
                // Bound broad queries. UI paging within the result set requires no more Steam calls.
                if (!id.HasValue && result.m_unNumResultsReturned == 50 && _page * 50 < result.m_unTotalMatchingResults && _page < 4)
                {
                    Release();
                    ++_page;
                    Send();
                    return;
                }
                Finish(_items);
            }
            catch (Exception ex)
            {
                core.Logger.LogWarning(ex, "Workshop query failed");
                Finish(null);
            }
        }

        private void Finish(IReadOnlyList<WorkshopItem>? items)
        {
            if (_finished) return;
            Dispose();
            complete(items);
        }

        private void Release()
        {
            _result?.Dispose();
            _result = null;
            if (_handle == UGCQueryHandle_t.Invalid) return;
            UGC.ReleaseQueryUGCRequest(_handle);
            _handle = UGCQueryHandle_t.Invalid;
        }

        public void Dispose()
        {
            if (_finished) return;
            _finished = true;
            _timer?.Cancel();
            Release();
        }
    }
}
