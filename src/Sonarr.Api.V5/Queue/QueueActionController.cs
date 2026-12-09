using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using NzbDrone.Core.Download;
using NzbDrone.Core.Download.Pending;
using Sonarr.Http;
using Sonarr.Http.ErrorManagement;
using Sonarr.Http.REST;

namespace Sonarr.Api.V5.Queue
{
    [V5ApiController("queue")]
    public class QueueActionController : Controller
    {
        private readonly IPendingReleaseService _pendingReleaseService;
        private readonly IDownloadService _downloadService;

        public QueueActionController(IPendingReleaseService pendingReleaseService,
                                     IDownloadService downloadService)
        {
            _pendingReleaseService = pendingReleaseService;
            _downloadService = downloadService;
        }

        [HttpPost("grab/{id:int}")]
        public async Task<Results<NoContent, NotFound>> Grab([FromRoute] int id)
        {
            var pendingRelease = _pendingReleaseService.FindPendingQueueItem(id);

            if (pendingRelease == null)
            {
                throw new NotFoundException();
            }

            await _downloadService.DownloadReport(pendingRelease.RemoteEpisode, null);

            return TypedResults.NoContent();
        }

        [HttpPost("grab/bulk")]
        [Consumes("application/json")]
        public async Task<Results<NoContent, NotFound>> Grab([FromBody] QueueBulkResource resource)
        {
            var failures = new BulkFailures("grab");
            var pendingQueue = _pendingReleaseService.GetPendingQueue();
            var pendingReleases = new List<NzbDrone.Core.Queue.Queue>();

            foreach (var id in resource.Ids.Distinct())
            {
                var pendingRelease = pendingQueue.SingleOrDefault(p => p.Id == id);

                if (pendingRelease == null)
                {
                    failures.Add($"Queue item {id}", "not a pending release");
                    continue;
                }

                pendingReleases.Add(pendingRelease);
            }

            foreach (var pendingRelease in pendingReleases)
            {
                // Earlier grabs, here or elsewhere, can take it out of pending, and a better release for its episodes can replace it in the queue
                var stillPending = _pendingReleaseService.FindPendingQueueItem(pendingRelease.Id);

                if (stillPending == null)
                {
                    failures.Add(pendingRelease.Title, "no longer pending in the queue");
                    continue;
                }

                await failures.TryAsync(pendingRelease.Title, () => _downloadService.DownloadReport(stillPending.RemoteEpisode, null));
            }

            failures.ThrowIfAny();

            return TypedResults.NoContent();
        }
    }
}
