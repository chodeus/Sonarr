using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using NzbDrone.Common.Disk;
using NzbDrone.Common.Extensions;
using NzbDrone.Core.Tv;

namespace NzbDrone.Core.Notifications.Plex.Server
{
    public interface IPlexEpisodeFileService
    {
        List<PlexShow> FindShows(int tvdbId, string seriesPath, PlexServerSettings settings);
        List<Series> SeriesInSections(IEnumerable<Series> series, PlexServerSettings settings);
        Dictionary<string, List<PlexEpisode>> WaitForEpisodeFiles(PlexShow show, IReadOnlyCollection<string> paths, PlexServerSettings settings);
        bool WaitForRefresh(PlexServerSettings settings, int fileCount);
    }

    public class PlexEpisodeFileService : IPlexEpisodeFileService
    {
        private const int MaxPolls = 12;
        private const int MaxRefreshPolls = 120;
        private const int FilesPerRefreshPoll = 10;
        private const string TmdbGuidPrefix = "tmdb://";

        private readonly IPlexServerProxy _plexServerProxy;

        public PlexEpisodeFileService(IPlexServerProxy plexServerProxy)
        {
            _plexServerProxy = plexServerProxy;
        }

        // Short on purpose: a waiting check holds one of the three command threads
        internal TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(5);

        // Polls while Plex lists no such show: a new series' first import can come before Plex's scan adds the show
        public List<PlexShow> FindShows(int tvdbId, string seriesPath, PlexServerSettings settings)
        {
            for (var poll = 1; ; poll++)
            {
                var shows = FindShowsNow(tvdbId, seriesPath, settings);

                if (shows.Any() || poll == MaxPolls)
                {
                    return shows;
                }

                Thread.Sleep(PollInterval);
            }
        }

        // Only TV sections holding the series' folder, so a copy in another library (4K) isn't waited on; all of them when none holds it, as UpdateSections does
        private List<PlexShow> FindShowsNow(int tvdbId, string seriesPath, PlexServerSettings settings)
        {
            var tvdbGuid = $"tvdb://{tvdbId}";
            var sections = _plexServerProxy.GetTvSections(settings);
            var holdingSections = HoldingSections(sections, seriesPath, settings);

            return (holdingSections.Any() ? holdingSections : sections)
                .SelectMany(section => _plexServerProxy.GetSeries(section.Id, settings)
                    .Where(show => show.Guids.Any(g => g.Id == tvdbGuid))
                    .Select(show => new PlexShow(section.Id, show.Id, TmdbId(show))))
                .ToList();
        }

        // Plex's own TMDb match for the show; 0 when it has none or lists two (a mis-match)
        private static int TmdbId(PlexSeries show)
        {
            var ids = show.Guids
                .Where(g => g.Id != null && g.Id.StartsWith(TmdbGuidPrefix, StringComparison.Ordinal))
                .Select(g => int.TryParse(g.Id.AsSpan(TmdbGuidPrefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : 0)
                .Distinct()
                .ToList();

            return ids.Count == 1 ? ids[0] : 0;
        }

        // The series whose folder a TV section holds: Plex can't list the files of the rest
        public List<Series> SeriesInSections(IEnumerable<Series> series, PlexServerSettings settings)
        {
            var sections = _plexServerProxy.GetTvSections(settings);

            return series.Where(s => HoldingSections(sections, s.Path, settings).Any()).ToList();
        }

        private static List<PlexSection> HoldingSections(List<PlexSection> sections, string seriesPath, PlexServerSettings settings)
        {
            var plexPath = new OsPath(MapPath(seriesPath, settings));

            return sections.Where(s => s.Locations.Any(l => new OsPath(l.Path).Contains(plexPath))).ToList();
        }

        // Plex's episodes keyed by Sonarr path once Plex lists every path; at the last poll, the paths it lists; null if the section is still busy.
        // Waits out the section's scans and refreshes (library.*), not jobs such as intro detection; a scan Plex hasn't begun isn't seen.
        public Dictionary<string, List<PlexEpisode>> WaitForEpisodeFiles(PlexShow show, IReadOnlyCollection<string> paths, PlexServerSettings settings)
        {
            var plexPaths = paths.ToDictionary(p => p, p => MapPath(p, settings));
            var comparer = StringComparer.FromComparison(PlexPathComparison(settings));

            for (var poll = 1; poll <= MaxPolls; poll++)
            {
                if (_plexServerProxy.GetActivities(settings).None(a => a.Context?.SectionId == show.SectionId && a.Type?.StartsWith("library.", StringComparison.Ordinal) == true))
                {
                    var episodesByPlexPath = _plexServerProxy.GetEpisodes(show.RatingKey, settings)
                        .SelectMany(e => e.Media.SelectMany(m => m.Parts).Where(p => p.File != null).Select(p => (Path: p.File.Normalize(), Episode: e)))
                        .GroupBy(p => p.Path, comparer)
                        .ToDictionary(g => g.Key, g => g.Select(p => p.Episode).ToList(), comparer);

                    var listed = plexPaths.Where(p => episodesByPlexPath.ContainsKey(p.Value)).ToDictionary(p => p.Key, p => episodesByPlexPath[p.Value]);

                    if (listed.Count == plexPaths.Count || poll == MaxPolls)
                    {
                        return listed;
                    }
                }

                if (poll < MaxPolls)
                {
                    Thread.Sleep(PollInterval);
                }
            }

            return null;
        }

        // Plex lists a show's refresh as library.update.item.metadata with no section, so any running one is waited out; false if one still runs at the last poll
        // A show's refresh grows with its files: one poll per 10 files, from a minute up to ten
        public bool WaitForRefresh(PlexServerSettings settings, int fileCount)
        {
            var polls = Math.Clamp(fileCount / FilesPerRefreshPoll, MaxPolls, MaxRefreshPolls);

            for (var poll = 1; poll <= polls; poll++)
            {
                Thread.Sleep(PollInterval);

                if (_plexServerProxy.GetActivities(settings).None(a => a.Type == "library.update.item.metadata"))
                {
                    return true;
                }
            }

            return false;
        }

        // MapFrom/MapTo as in PlexServerService.UpdateSections, for paths under MapFrom only; not by OsPath's minus, which gives "/" under a root MapFrom
        private static string MapPath(string path, PlexServerSettings settings)
        {
            var sonarrPath = new OsPath(path);
            var mapFrom = new OsPath(settings.MapFrom);

            if (settings.MapTo.IsNullOrWhiteSpace() || !mapFrom.Contains(sonarrPath))
            {
                return sonarrPath.FullPath.Normalize();
            }

            var relativePath = string.Join("/", Fragments(sonarrPath).Skip(Fragments(mapFrom).Length));

            return (new OsPath(settings.MapTo) + new OsPath(relativePath, OsPathKind.Unknown)).FullPath.Normalize();
        }

        private static string[] Fragments(OsPath path)
        {
            return path.FullPath.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
        }

        // Plex's file system decides case: a mapped Windows path matches in any case, whatever OS Sonarr runs on
        private static StringComparison PlexPathComparison(PlexServerSettings settings)
        {
            return settings.MapTo.IsNotNullOrWhiteSpace() && new OsPath(settings.MapTo).Kind == OsPathKind.Windows
                ? StringComparison.OrdinalIgnoreCase
                : DiskProviderBase.PathStringComparison;
        }
    }

    public record PlexShow(int SectionId, int RatingKey, int TmdbId = 0);
}
