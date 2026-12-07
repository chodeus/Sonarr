using System;
using NLog;
using NzbDrone.Common.Cache;
using NzbDrone.Common.Extensions;
using NzbDrone.Core.Parser.Model;

namespace NzbDrone.Core.Download
{
    public interface IDuplicateReleaseCache
    {
        void Remember(ReleaseInfo release, string infoHash, int downloadClientId);
        string Find(ReleaseInfo release);
    }

    public class DuplicateReleaseCache : IDuplicateReleaseCache
    {
        // HistorySpecification's window for a recent grab
        private static readonly TimeSpan Lifetime = TimeSpan.FromHours(12);

        private readonly IProvideDownloadClient _downloadClientProvider;
        private readonly ICached<DuplicateRelease> _cache;
        private readonly Logger _logger;

        // Remember's writes and Find's removal; never held across the client check
        private readonly object _lock = new object();

        public DuplicateReleaseCache(IProvideDownloadClient downloadClientProvider, ICacheManager cacheManager, Logger logger)
        {
            _downloadClientProvider = downloadClientProvider;
            _cache = cacheManager.GetCache<DuplicateRelease>(GetType());
            _logger = logger;
        }

        public void Remember(ReleaseInfo release, string infoHash, int downloadClientId)
        {
            var duplicate = new DuplicateRelease(downloadClientId, infoHash);
            var listingKey = ListingKey(release);

            lock (_lock)
            {
                if (infoHash.IsNotNullOrWhiteSpace())
                {
                    _cache.Set(HashKey(infoHash), duplicate, Lifetime);
                }

                if (listingKey != null)
                {
                    _cache.Set(listingKey, duplicate, Lifetime);
                }
            }
        }

        // A known hash decides; otherwise only the same listing matches, never another one sharing its title
        public string Find(ReleaseInfo release)
        {
            var key = release is TorrentInfo torrentInfo && torrentInfo.InfoHash.IsNotNullOrWhiteSpace()
                ? HashKey(torrentInfo.InfoHash)
                : ListingKey(release);

            var duplicate = key == null ? null : _cache.Find(key);

            if (duplicate == null)
            {
                return null;
            }

            var heldBy = HeldBy(duplicate);

            if (heldBy != null)
            {
                return heldBy;
            }

            // A refusal remembered during the check replaced this entry, and it stays
            lock (_lock)
            {
                if (ReferenceEquals(_cache.Find(key), duplicate))
                {
                    _cache.Remove(key);
                }
            }

            return null;
        }

        // A check that can't be made lets the grab through; the name is read now, so a rename shows
        private string HeldBy(DuplicateRelease duplicate)
        {
            try
            {
                if (duplicate.InfoHash.IsNullOrWhiteSpace())
                {
                    return null;
                }

                var client = _downloadClientProvider.Get(duplicate.DownloadClientId);

                return client is ITorrentPresenceCheck presence && presence.HasTorrent(duplicate.InfoHash) ? client.Definition.Name : null;
            }
            catch (Exception ex)
            {
                _logger.Debug(ex, "Unable to check whether download client {0} still has {1}", duplicate.DownloadClientId, duplicate.InfoHash);

                return null;
            }
        }

        private static string HashKey(string infoHash)
        {
            return $"hash:{infoHash.ToLowerInvariant()}";
        }

        private static string ListingKey(ReleaseInfo release)
        {
            return release.Guid.IsNullOrWhiteSpace() ? null : $"guid:{release.DownloadProtocol}:{release.IndexerId}:{release.Guid}";
        }

        private class DuplicateRelease
        {
            public DuplicateRelease(int downloadClientId, string infoHash)
            {
                DownloadClientId = downloadClientId;
                InfoHash = infoHash;
            }

            public int DownloadClientId { get; }
            public string InfoHash { get; }
        }
    }
}
