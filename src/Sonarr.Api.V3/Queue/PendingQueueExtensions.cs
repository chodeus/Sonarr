using System.Collections.Generic;
using System.Linq;
using NzbDrone.Core.Download.Pending;

namespace Sonarr.Api.V3.Queue
{
    public static class PendingQueueExtensions
    {
        // v3's queue lists a pending release once per episode, its queue details once per release: take either id
        public static List<NzbDrone.Core.Queue.Queue> GetV3PendingQueue(this IPendingReleaseService pendingReleaseService)
        {
            return pendingReleaseService.GetPendingQueueObsolete().Concat(pendingReleaseService.GetPendingQueue()).ToList();
        }

        // Either id, among the stored pending releases the queue can show, listed or hidden
        public static NzbDrone.Core.Queue.Queue FindV3StoredPendingQueueItem(this IPendingReleaseService pendingReleaseService, int id)
        {
            return pendingReleaseService.FindStoredPendingQueueItemObsolete(id) ?? pendingReleaseService.FindStoredPendingQueueItem(id);
        }

        // The rows of one release are rebuilt as new objects when the pending releases reload; two indexers can share a guid
        public static (int IndexerId, string Guid, string Title) ReleaseKey(this NzbDrone.Core.Queue.Queue pendingRelease)
        {
            return (pendingRelease.RemoteEpisode.Release.IndexerId, pendingRelease.RemoteEpisode.Release.Guid, pendingRelease.Title);
        }
    }
}
