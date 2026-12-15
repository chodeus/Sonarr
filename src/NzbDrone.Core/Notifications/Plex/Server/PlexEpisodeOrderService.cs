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
        private readonly IPlexShowOrderService _plexShowOrderService;
        private readonly Logger _logger;

        public PlexEpisodeOrderService(INotificationFactory notificationFactory, ISeriesService seriesService, IEpisodeService episodeService, IMediaFileService mediaFileService, IPlexEpisodeFileService plexEpisodeFileService, IPlexShowOrderService plexShowOrderService, Logger logger)
        {
            _notificationFactory = notificationFactory;
            _seriesService = seriesService;
            _episodeService = episodeService;
            _mediaFileService = mediaFileService;
            _plexEpisodeFileService = plexEpisodeFileService;
            _plexShowOrderService = plexShowOrderService;
            _logger = logger;
        }

        public void Execute(MatchPlexEpisodeOrderCommand message)
        {
            // The connection can be deleted, disabled or the option turned off while the command is queued
            if (!_notificationFactory.Exists(message.NotificationId) ||
                MatchingSettings(_notificationFactory.Get(message.NotificationId)) is not { } settings)
            {
                return;
            }

            // The series can be deleted while the check is queued
            var series = _seriesService.FindSeries(new[] { message.SeriesId }).SingleOrDefault();

            if (series == null)
            {
                return;
            }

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
                var score = CheckShow(series, files, show, settings);

                if (score == null)
                {
                    _logger.Info("Plex is still scanning {0}; episode order not checked", series.Title);
                    continue;
                }

                if (score.Shifted.Any())
                {
                    score = MatchOrder(series, show, settings, score);
                }

                LogScore(series, score);
            }
        }

        // The settings of a connection the UI shows as enabled (a trigger on) with the option on, else null
        internal static PlexServerSettings MatchingSettings(NotificationDefinition definition)
        {
            return definition.Enable && definition.Settings is PlexServerSettings { MatchEpisodeOrder: true } settings ? settings : null;
        }

        // Re-reads the files after each wait: Push drops a check queued for a file imported meanwhile as a duplicate of this running one
        private PlexEpisodeScore CheckShow(Series series, List<EpisodeFile> files, PlexShow show, PlexServerSettings settings)
        {
            for (var round = 1; ; round++)
            {
                var plexEpisodesByPath = _plexEpisodeFileService.WaitForEpisodeFiles(show, FilePaths(series, files), settings);

                if (plexEpisodesByPath == null)
                {
                    return null;
                }

                var filesNow = _mediaFileService.GetFilesBySeries(series.Id);

                if (round == MaxRounds || filesNow.Select(f => (f.Id, f.RelativePath)).ToHashSet().SetEquals(files.Select(f => (f.Id, f.RelativePath))))
                {
                    return Score(series, files, plexEpisodesByPath);
                }

                files = filesNow;
            }
        }

        // Keeps the tried order only if more files match; scores the same files so the counts compare
        private PlexEpisodeScore MatchOrder(Series series, PlexShow show, PlexServerSettings settings, PlexEpisodeScore score)
        {
            var orderTry = _plexShowOrderService.FindOrderToTry(series, show, score.Shifted.Select(s => s.FileId).ToList(), settings);

            if (orderTry == null)
            {
                return score;
            }

            var tried = TryOrder(series, show, settings, score.Files, orderTry);

            if (tried != null && tried.Right > score.Right)
            {
                _logger.Info("Changed Plex episode order for {0} to {1}: {2} of {3} files match, {4} before", series.Title, orderTry.CandidateLabel, tried.Right, tried.Files.Count, score.Right);
                return tried;
            }

            if (!Restore(series, show, settings, orderTry))
            {
                return score;
            }

            if (tried == null)
            {
                _logger.Info("Plex was still busy with {0} after the episode order change; {1} restored", series.Title, orderTry.CurrentLabel);
                return score;
            }

            _plexShowOrderService.RememberTried(series, show, orderTry);
            _logger.Info("Kept Plex episode order {0} for {1}: {2} of {3} files match, {4} with {5}", orderTry.CurrentLabel, series.Title, score.Right, score.Files.Count, tried.Right, orderTry.CandidateLabel);

            return score;
        }

        private PlexEpisodeScore TryOrder(Series series, PlexShow show, PlexServerSettings settings, List<EpisodeFile> files, PlexShowOrderTry orderTry)
        {
            try
            {
                _plexShowOrderService.SetOrder(show, orderTry.Candidate, settings);

                if (!_plexEpisodeFileService.WaitForRefresh(settings))
                {
                    return null;
                }

                var plexEpisodesByPath = _plexEpisodeFileService.WaitForEpisodeFiles(show, FilePaths(series, files), settings);

                return plexEpisodesByPath == null ? null : Score(series, files, plexEpisodesByPath);
            }
            catch (Exception)
            {
                Restore(series, show, settings, orderTry);
                throw;
            }
        }

        // False after a warning: Plex may still be on the tried order
        private bool Restore(Series series, PlexShow show, PlexServerSettings settings, PlexShowOrderTry orderTry)
        {
            try
            {
                _plexShowOrderService.SetOrder(show, orderTry.Current, settings);
                return true;
            }
            catch (Exception e)
            {
                _logger.Warn(e, "Plex episode order for {0} may be left at {1}: restoring {2} failed", series.Title, orderTry.CandidateLabel, orderTry.CurrentLabel);
                return false;
            }
        }

        private PlexEpisodeScore Score(Series series, List<EpisodeFile> files, Dictionary<string, List<PlexEpisode>> plexEpisodesByPath)
        {
            var episodes = _episodeService.GetEpisodeBySeries(series.Id);
            var episodesByFile = episodes.ToLookup(e => e.EpisodeFileId);
            var matcher = new PlexEpisodeMatcher(episodes);
            var score = new PlexEpisodeScore(files);

            foreach (var file in files)
            {
                if (!plexEpisodesByPath.TryGetValue(FilePath(series, file), out var plexEpisodes))
                {
                    score.NotListed++;
                    continue;
                }

                if (plexEpisodes.Any(e => e.Guid?.StartsWith("local://", StringComparison.Ordinal) == true))
                {
                    score.Unmatched++;
                    continue;
                }

                var verdict = matcher.MatchFile(episodesByFile[file.Id], plexEpisodes);
                score.Verdicts[verdict]++;

                if (verdict == PlexEpisodeMatch.Shifted)
                {
                    score.Shifted.Add((file.Id, $"{file.RelativePath} as '{string.Join(" / ", plexEpisodes.Select(e => e.Title))}'"));
                    _logger.Debug("Plex shows {0}", score.Shifted.Last().Shown);
                }
            }

            return score;
        }

        private void LogScore(Series series, PlexEpisodeScore score)
        {
            _logger.Info("Plex episode check for {0}: {1} match, {2} shifted, {3} differ, {4} undecided, {5} unmatched in Plex, {6} not listed in Plex",
                series.Title,
                score.Right,
                score.Shifted.Count,
                score.Verdicts.GetValueOrDefault(PlexEpisodeMatch.Differs),
                score.Verdicts.GetValueOrDefault(PlexEpisodeMatch.Unknown),
                score.Unmatched,
                score.NotListed);

            if (score.Shifted.Any())
            {
                _logger.Warn("Plex's episode order for {0} differs from Sonarr's: it shows {1} of {2} files as other episodes (first: {3})", series.Title, score.Shifted.Count, score.Files.Count, score.Shifted[0].Shown);
            }

            if (score.Unmatched > 0)
            {
                _logger.Warn("Plex hasn't matched {0} of {1} files of {2} to episodes; check the show's match in Plex", score.Unmatched, score.Files.Count, series.Title);
            }
        }

        private static List<string> FilePaths(Series series, List<EpisodeFile> files)
        {
            return files.Select(f => FilePath(series, f)).Distinct().ToList();
        }

        private static string FilePath(Series series, EpisodeFile file)
        {
            return Path.Combine(series.Path, file.RelativePath);
        }

        private class PlexEpisodeScore
        {
            public PlexEpisodeScore(List<EpisodeFile> files)
            {
                Files = files;
            }

            public List<EpisodeFile> Files { get; }
            public Dictionary<PlexEpisodeMatch, int> Verdicts { get; } = Enum.GetValues<PlexEpisodeMatch>().ToDictionary(v => v, _ => 0);
            public List<(int FileId, string Shown)> Shifted { get; } = new();
            public int Unmatched { get; set; }
            public int NotListed { get; set; }
            public int Right => Verdicts[PlexEpisodeMatch.Right];
        }
    }
}
