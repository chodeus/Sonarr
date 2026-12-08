using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using NLog;
using NzbDrone.Core.Download.TrackedDownloads;

namespace NzbDrone.Core.Download
{
    public interface IMarkAsImportedService
    {
        void Mark(TrackedDownload trackedDownload, IDownloadClient downloadClient);
        void RetryFailed(IDownloadClient downloadClient);
    }

    public class MarkAsImportedService : IMarkAsImportedService
    {
        private const int MaxRetries = 5;

        private readonly ITrackedDownloadService _trackedDownloadService;
        private readonly Logger _logger;
        private readonly ConcurrentDictionary<string, FailedMark> _failedMarks = new();
        private readonly object _retryLock = new();

        public MarkAsImportedService(ITrackedDownloadService trackedDownloadService, Logger logger)
        {
            _trackedDownloadService = trackedDownloadService;
            _logger = logger;
        }

        public void Mark(TrackedDownload trackedDownload, IDownloadClient downloadClient)
        {
            var item = trackedDownload.DownloadItem;

            try
            {
                _logger.Debug("[{0}] Marking download as imported from {1}", item.Title, item.DownloadClientInfo.Name);
                downloadClient.MarkItemAsImported(item);
                _failedMarks.TryRemove(item.DownloadId, out _);
            }
            catch (NotSupportedException e)
            {
                _logger.Debug(e.Message);
            }
            catch (Exception e)
            {
                _failedMarks[item.DownloadId] = new FailedMark(downloadClient.Definition.Id, item.Title, 0);
                _logger.Warn(e, "Couldn't mark {0} as imported in {1}. Sonarr will try again each time {1} answers, up to {2} times.", item.Title, downloadClient.Definition.Name, MaxRetries);
            }
        }

        // Call only after the client answered: StopTrackingMissing has then dropped what it no longer lists.
        public void RetryFailed(IDownloadClient downloadClient)
        {
            var clientId = downloadClient.Definition.Id;

            lock (_retryLock)
            {
                foreach (var failedMark in _failedMarks.Where(f => f.Value.DownloadClientId == clientId).ToList())
                {
                    RetryOrForget(downloadClient, failedMark);
                }
            }
        }

        private void RetryOrForget(IDownloadClient downloadClient, KeyValuePair<string, FailedMark> failedMark)
        {
            var trackedDownload = _trackedDownloadService.Find(failedMark.Key);

            if (trackedDownload is not { State: TrackedDownloadState.Imported })
            {
                _failedMarks.TryRemove(failedMark);
                _logger.Info("Stopped trying to mark {0} as imported in {1}: {2}",
                    failedMark.Value.Title,
                    downloadClient.Definition.Name,
                    trackedDownload == null ? "the client no longer lists it" : "Sonarr no longer counts it as imported");
                return;
            }

            Retry(downloadClient, trackedDownload.DownloadItem, failedMark);
        }

        private void Retry(IDownloadClient downloadClient, DownloadClientItem item, KeyValuePair<string, FailedMark> failedMark)
        {
            var retry = failedMark.Value.Retries + 1;

            try
            {
                downloadClient.MarkItemAsImported(item);
                _failedMarks.TryRemove(failedMark);
                _logger.Info("Marked {0} as imported in {1} on retry {2}", item.Title, downloadClient.Definition.Name, retry);
            }
            catch (Exception e)
            {
                if (retry < MaxRetries)
                {
                    _failedMarks.TryUpdate(failedMark.Key, new FailedMark(failedMark.Value.DownloadClientId, failedMark.Value.Title, retry), failedMark.Value);
                    _logger.Warn(e, "Couldn't mark {0} as imported in {1} (retry {2} of {3})", item.Title, downloadClient.Definition.Name, retry, MaxRetries);
                    return;
                }

                _failedMarks.TryRemove(failedMark);
                _logger.Error(e, "Couldn't mark {0} as imported in {1} after {2} retries. Set its post-import category or tags in {1} by hand.", item.Title, downloadClient.Definition.Name, MaxRetries);
            }
        }

        // A class, not a record: TryUpdate and TryRemove must match this instance, never an equal one a later Mark stored.
        private sealed class FailedMark
        {
            public FailedMark(int downloadClientId, string title, int retries)
            {
                DownloadClientId = downloadClientId;
                Title = title;
                Retries = retries;
            }

            public int DownloadClientId { get; }
            public string Title { get; }
            public int Retries { get; }
        }
    }
}
