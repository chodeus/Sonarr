using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NLog;
using NzbDrone.Common.Extensions;
using NzbDrone.Core.MediaFiles;
using NzbDrone.Core.Messaging.Commands;
using NzbDrone.Core.Tv;

namespace NzbDrone.Core.Notifications.Plex.Server
{
    public class PlexEpisodeOrderService : IExecute<MatchPlexEpisodeOrderCommand>
    {
        private const int MaxRounds = 3;

        private readonly INotificationFactory _notificationFactory;
        private readonly ISeriesService _seriesService;
        private readonly IEpisodeService _episodeService;
        private readonly IMediaFileService _mediaFileService;
        private readonly IPlexEpisodeFileService _plexEpisodeFileService;
        private readonly Logger _logger;

        public PlexEpisodeOrderService(INotificationFactory notificationFactory, ISeriesService seriesService, IEpisodeService episodeService, IMediaFileService mediaFileService, IPlexEpisodeFileService plexEpisodeFileService, Logger logger)
        {
            _notificationFactory = notificationFactory;
            _seriesService = seriesService;
            _episodeService = episodeService;
            _mediaFileService = mediaFileService;
            _plexEpisodeFileService = plexEpisodeFileService;
            _logger = logger;
        }

        public void Execute(MatchPlexEpisodeOrderCommand message)
        {
            // The connection can be deleted or the option turned off while the command is queued
            if (!_notificationFactory.Exists(message.NotificationId) ||
                _notificationFactory.Get(message.NotificationId).Settings is not PlexServerSettings { MatchEpisodeOrder: true } settings)
            {
                return;
            }

            var series = _seriesService.GetSeries(message.SeriesId);
            var files = _mediaFileService.GetFilesBySeries(series.Id);

            if (files.Empty())
            {
                return;
            }

            var shows = _plexEpisodeFileService.FindShows(series.TvdbId, series.Path, settings);

            if (shows.Empty())
            {
                _logger.Warn("Plex has no show with TVDB id {0} for {1}; check the show's match in Plex", series.TvdbId, series.Title);
                return;
            }

            foreach (var show in shows)
            {
                var (checkedFiles, plexEpisodesByPath) = WaitForPlex(series, files, show, settings);

                if (plexEpisodesByPath == null)
                {
                    _logger.Info("Plex is still scanning {0}; episode order not checked", series.Title);
                    continue;
                }

                LogMatch(series, checkedFiles, plexEpisodesByPath);
            }
        }

        // Re-reads the files after each wait: Push drops a check queued for a file imported meanwhile as a duplicate of this running one
        private (List<EpisodeFile> Files, Dictionary<string, List<PlexEpisode>> PlexEpisodesByPath) WaitForPlex(Series series, List<EpisodeFile> files, PlexShow show, PlexServerSettings settings)
        {
            for (var round = 1; ; round++)
            {
                var plexEpisodesByPath = _plexEpisodeFileService.WaitForEpisodeFiles(show, files.Select(f => FilePath(series, f)).Distinct().ToList(), settings);
                var filesNow = _mediaFileService.GetFilesBySeries(series.Id);

                if (plexEpisodesByPath == null || round == MaxRounds || filesNow.Select(f => (f.Id, f.RelativePath)).ToHashSet().SetEquals(files.Select(f => (f.Id, f.RelativePath))))
                {
                    return (files, plexEpisodesByPath);
                }

                files = filesNow;
            }
        }

        private void LogMatch(Series series, List<EpisodeFile> files, Dictionary<string, List<PlexEpisode>> plexEpisodesByPath)
        {
            var episodes = _episodeService.GetEpisodeBySeries(series.Id);
            var episodesByFile = episodes.ToLookup(e => e.EpisodeFileId);
            var matcher = new PlexEpisodeMatcher(episodes);
            var unmatched = 0;
            var notListed = 0;
            var verdicts = new Dictionary<PlexEpisodeMatch, int>();
            var shifted = new List<string>();

            foreach (var file in files)
            {
                if (!plexEpisodesByPath.TryGetValue(FilePath(series, file), out var plexEpisodes))
                {
                    notListed++;
                    continue;
                }

                if (plexEpisodes.Any(e => e.Guid?.StartsWith("local://", StringComparison.Ordinal) == true))
                {
                    unmatched++;
                    continue;
                }

                var verdict = matcher.MatchFile(episodesByFile[file.Id], plexEpisodes);
                verdicts[verdict] = verdicts.GetValueOrDefault(verdict) + 1;

                if (verdict == PlexEpisodeMatch.Shifted)
                {
                    shifted.Add($"{file.RelativePath} as '{string.Join(" / ", plexEpisodes.Select(e => e.Title))}'");
                    _logger.Debug("Plex shows {0}", shifted.Last());
                }
            }

            _logger.Info("Plex episode check for {0}: {1} match, {2} shifted, {3} differ, {4} undecided, {5} unmatched in Plex, {6} not listed in Plex",
                series.Title,
                verdicts.GetValueOrDefault(PlexEpisodeMatch.Right),
                shifted.Count,
                verdicts.GetValueOrDefault(PlexEpisodeMatch.Differs),
                verdicts.GetValueOrDefault(PlexEpisodeMatch.Unknown),
                unmatched,
                notListed);

            if (shifted.Any())
            {
                _logger.Warn("Plex's episode order for {0} differs from Sonarr's: it shows {1} of {2} files as other episodes (first: {3})", series.Title, shifted.Count, files.Count, shifted[0]);
            }

            if (unmatched > 0)
            {
                _logger.Warn("Plex hasn't matched {0} of {1} files of {2} to episodes; check the show's match in Plex", unmatched, files.Count, series.Title);
            }
        }

        private static string FilePath(Series series, EpisodeFile file)
        {
            return Path.Combine(series.Path, file.RelativePath);
        }
    }
}
