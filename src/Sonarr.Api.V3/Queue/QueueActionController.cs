using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using NzbDrone.Core.Download;
using NzbDrone.Core.Download.Pending;
using Sonarr.Http;
using Sonarr.Http.ErrorManagement;
using Sonarr.Http.REST;

namespace Sonarr.Api.V3.Queue
{
    [V3ApiController("queue")]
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
        public async Task<object> Grab([FromRoute] int id)
        {
            var pendingRelease = _pendingReleaseService.GetV3PendingQueue().FirstOrDefault(p => p.Id == id);

            if (pendingRelease == null)
            {
                throw new NotFoundException();
            }

            await _downloadService.DownloadReport(pendingRelease.RemoteEpisode, null);

            return new { };
        }

        [HttpPost("grab/bulk")]
        [Consumes("application/json")]
        public async Task<object> Grab([FromBody] QueueBulkResource resource)
        {
            var failures = new BulkFailures("grab");
            var pendingQueue = _pendingReleaseService.GetV3PendingQueue();
            var pendingReleases = new List<NzbDrone.Core.Queue.Queue>();

            foreach (var id in resource.Ids.Distinct())
            {
                var pendingRelease = pendingQueue.FirstOrDefault(p => p.Id == id);

                if (pendingRelease == null)
                {
                    failures.Add($"Queue item {id}", "not a pending release");
                    continue;
                }

                pendingReleases.Add(pendingRelease);
            }

            // Several ids can name one release (a row per episode, and its queue details row): grab it once
            foreach (var pendingRelease in pendingReleases.DistinctBy(p => p.ReleaseKey()))
            {
                // Earlier grabs can take it out of pending, and a better release can hide the episode row selected: find it by its key
                var stillPending = _pendingReleaseService.GetV3PendingQueue().FirstOrDefault(p => p.ReleaseKey() == pendingRelease.ReleaseKey());

                if (stillPending == null)
                {
                    failures.Add(pendingRelease.Title, "no longer pending in the queue");
                    continue;
                }

                await failures.TryAsync(pendingRelease.Title, () => _downloadService.DownloadReport(stillPending.RemoteEpisode, null));
            }

            failures.ThrowIfAny();

            return new { };
        }
    }
}
