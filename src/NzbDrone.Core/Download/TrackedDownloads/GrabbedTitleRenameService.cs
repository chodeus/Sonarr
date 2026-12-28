using System;
using System.Linq;
using NLog;
using NzbDrone.Common.Cache;
using NzbDrone.Common.Extensions;
using NzbDrone.Core.CustomFormats;
using NzbDrone.Core.Download.Aggregation;
using NzbDrone.Core.Messaging.Events;
using NzbDrone.Core.Parser;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Core.Qualities;

namespace NzbDrone.Core.Download.TrackedDownloads
{
    public class GrabbedTitleRenameService : IHandleAsync<TrackedDownloadRefreshedEvent>
    {
        private static readonly TimeSpan RenameRetryDelay = TimeSpan.FromMinutes(15);

        private readonly IProvideDownloadClient _downloadClientProvider;
        private readonly ICustomFormatCalculationService _formatCalculator;
        private readonly IParsingService _parsingService;
        private readonly IRemoteEpisodeAggregationService _aggregationService;
        private readonly ICached<bool> _renameAttempts;
        private readonly Logger _logger;

        public GrabbedTitleRenameService(IProvideDownloadClient downloadClientProvider,
                                         ICustomFormatCalculationService formatCalculator,
                                         IParsingService parsingService,
                                         IRemoteEpisodeAggregationService aggregationService,
                                         ICacheManager cacheManager,
                                         Logger logger)
        {
            _downloadClientProvider = downloadClientProvider;
            _formatCalculator = formatCalculator;
            _parsingService = parsingService;
            _aggregationService = aggregationService;
            _renameAttempts = cacheManager.GetCache<bool>(GetType());
            _logger = logger;
        }

        public void HandleAsync(TrackedDownloadRefreshedEvent message)
        {
            var clients = _downloadClientProvider.GetDownloadClients().ToDictionary(c => c.Definition.Id);

            // The last refresh marked the downloads of a client it couldn't reach untrackable, which spares that client a request here
            foreach (var trackedDownload in message.TrackedDownloads.Where(IsWaitingForImport))
            {
                var downloadItem = trackedDownload.DownloadItem;

                try
                {
                    if (!clients.TryGetValue(trackedDownload.DownloadClient, out var client) ||
                        !client.CanRenameItem ||
                        !ShouldRename(trackedDownload))
                    {
                        continue;
                    }

                    // Republished events still carry the old name until the next refresh, so one attempt covers them
                    _renameAttempts.Set(AttemptKey(trackedDownload), true, RenameRetryDelay);
                    client.RenameItem(downloadItem, trackedDownload.GrabbedEvent.SourceTitle);
                }
                catch (Exception e)
                {
                    _logger.Warn(e, "Couldn't rename {0} to its grabbed release title", downloadItem.Title);
                }
            }
        }

        private static bool IsWaitingForImport(TrackedDownload trackedDownload)
        {
            return trackedDownload.IsTrackable &&
                   trackedDownload.State is TrackedDownloadState.Downloading or TrackedDownloadState.ImportBlocked;
        }

        private bool ShouldRename(TrackedDownload trackedDownload)
        {
            var downloadItem = trackedDownload.DownloadItem;
            var grabbedTitle = trackedDownload.GrabbedEvent?.SourceTitle;

            if (grabbedTitle == null || trackedDownload.RemoteEpisode?.Series == null)
            {
                return false;
            }

            // A magnet is named by its hash until its metadata arrives; a rename would hide its real name
            if (downloadItem.Title.EqualsIgnoreCase(downloadItem.DownloadId) ||
                downloadItem.Title.IsSameReleaseTitle(grabbedTitle) ||
                _renameAttempts.Find(AttemptKey(trackedDownload)))
            {
                return false;
            }

            var grabbedEpisodeInfo = Parser.Parser.ParseTitle(grabbedTitle);

            if (grabbedEpisodeInfo == null)
            {
                return false;
            }

            // Not RemoteEpisode's: that one is mapped from the grabbed title when the client name leads to no series
            var clientEpisodeInfo = Parser.Parser.ParseTitle(downloadItem.Title);

            if (clientEpisodeInfo != null && !IsBetter(grabbedEpisodeInfo, clientEpisodeInfo, trackedDownload))
            {
                return false;
            }

            if (!IsForSameEpisodes(grabbedEpisodeInfo, trackedDownload.RemoteEpisode))
            {
                _logger.Debug("Not renaming {0}, its grabbed release title alone doesn't lead to the same episodes of {1}", downloadItem.Title, trackedDownload.RemoteEpisode.Series);
                return false;
            }

            return true;
        }

        private bool IsBetter(ParsedEpisodeInfo grabbedEpisodeInfo, ParsedEpisodeInfo clientEpisodeInfo, TrackedDownload trackedDownload)
        {
            var qualityProfile = trackedDownload.RemoteEpisode.Series.QualityProfile.Value;
            var qualityComparison = new QualityModelComparer(qualityProfile).Compare(grabbedEpisodeInfo.Quality, clientEpisodeInfo.Quality);

            if (qualityComparison != 0)
            {
                return qualityComparison > 0;
            }

            return Score(grabbedEpisodeInfo, trackedDownload) > Score(clientEpisodeInfo, trackedDownload);
        }

        // Only the names may decide, so both get the client's size and the same release; mirrors TrackedDownloadService's mapping
        private int Score(ParsedEpisodeInfo episodeInfo, TrackedDownload trackedDownload)
        {
            var release = trackedDownload.RemoteEpisode.Release;
            var remoteEpisode = new RemoteEpisode
            {
                ParsedEpisodeInfo = episodeInfo,
                Series = trackedDownload.RemoteEpisode.Series,
                Episodes = trackedDownload.RemoteEpisode.Episodes,
                Languages = episodeInfo.Languages,
                Release = new ReleaseInfo
                {
                    Title = episodeInfo.ReleaseTitle,
                    Indexer = release?.Indexer,
                    IndexerId = release?.IndexerId ?? 0,
                    IndexerFlags = release?.IndexerFlags ?? 0
                }
            };

            _aggregationService.Augment(remoteEpisode);

            var formats = _formatCalculator.ParseCustomFormat(remoteEpisode, trackedDownload.DownloadItem.TotalSize);

            return remoteEpisode.Series.QualityProfile.Value.CalculateCustomFormatScore(formats);
        }

        // Tracking and import find the series by the client name, so a rename must not lead them to other episodes or to none
        private bool IsForSameEpisodes(ParsedEpisodeInfo grabbedEpisodeInfo, RemoteEpisode remoteEpisode)
        {
            var mapped = _parsingService.Map(grabbedEpisodeInfo, 0, 0, null, 0);

            return mapped?.Series?.Id == remoteEpisode.Series.Id &&
                   mapped.Episodes.Any() &&
                   mapped.Episodes.Select(e => e.Id).ToHashSet().SetEquals(remoteEpisode.Episodes.Select(e => e.Id));
        }

        private static string AttemptKey(TrackedDownload trackedDownload)
        {
            return $"{trackedDownload.DownloadClient}_{trackedDownload.DownloadItem.DownloadId}";
        }
    }
}
