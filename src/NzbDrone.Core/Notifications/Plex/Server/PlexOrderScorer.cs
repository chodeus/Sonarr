using System;
using System.Collections.Generic;
using System.Linq;
using NLog;
using NzbDrone.Common.Extensions;
using NzbDrone.Core.MediaFiles;
using NzbDrone.Core.Tv;

namespace NzbDrone.Core.Notifications.Plex.Server
{
    public interface IPlexOrderScorer
    {
        Dictionary<string, int> Score(Series series, PlexShow show, IReadOnlyCollection<EpisodeFile> files, IReadOnlyCollection<string> orders, string sonarrOrder, string tmdbToken);
    }

    // Counts, without changing Plex, the files each order would show as their Sonarr episodes: Sonarr's own order from Sonarr's episodes, TMDB orders from TMDb; an order it can't score is left out
    public class PlexOrderScorer : IPlexOrderScorer
    {
        private const string TmdbAiring = "tmdbAiring";
        private const string TmdbGroupPrefix = "tmdbGroup-";

        private readonly IEpisodeService _episodeService;
        private readonly IPlexTmdbProxy _plexTmdbProxy;
        private readonly Logger _logger;

        public PlexOrderScorer(IEpisodeService episodeService, IPlexTmdbProxy plexTmdbProxy, Logger logger)
        {
            _episodeService = episodeService;
            _plexTmdbProxy = plexTmdbProxy;
            _logger = logger;
        }

        public Dictionary<string, int> Score(Series series, PlexShow show, IReadOnlyCollection<EpisodeFile> files, IReadOnlyCollection<string> orders, string sonarrOrder, string tmdbToken)
        {
            var episodes = _episodeService.GetEpisodeBySeries(series.Id);
            var episodesByFile = episodes.ToLookup(e => e.EpisodeFileId);
            var matcher = new PlexEpisodeMatcher(episodes);
            var scores = new Dictionary<string, int>();

            // An episode the order lacks is left out: Plex shows a file with none of its episodes unmatched
            int CountRight(Func<Episode, PlexEpisode> shownAs) => files.Count(f =>
                matcher.MatchFile(episodesByFile[f.Id], episodesByFile[f.Id].Select(shownAs).Where(p => p != null)) == PlexEpisodeMatch.Right);

            if (sonarrOrder != null && orders.Contains(sonarrOrder))
            {
                scores[sonarrOrder] = CountRight(e => new PlexEpisode { Title = e.Title, AirDate = e.AirDate });
            }

            if (tmdbToken.IsNullOrWhiteSpace())
            {
                return scores;
            }

            if (show.TmdbId == 0)
            {
                _logger.Debug("Plex has no single TMDb match for {0}; TMDB episode orders not scored", series.Title);
                return scores;
            }

            var tmdbOrders = orders.Where(o => o == TmdbAiring || o.StartsWith(TmdbGroupPrefix, StringComparison.Ordinal)).ToList();
            var seasonNumbers = files.SelectMany(f => episodesByFile[f.Id]).Select(e => e.SeasonNumber).Distinct().ToList();

            try
            {
                foreach (var order in tmdbOrders)
                {
                    var tmdbEpisodes = order == TmdbAiring
                        ? AiredEpisodes(show.TmdbId, seasonNumbers, tmdbToken)
                        : GroupEpisodes(order[TmdbGroupPrefix.Length..], tmdbToken);

                    if (tmdbEpisodes == null)
                    {
                        _logger.Debug("TMDb has no {0} for {1}; not scored", order, series.Title);
                        continue;
                    }

                    scores[order] = CountRight(e => tmdbEpisodes.TryGetValue((e.SeasonNumber, e.EpisodeNumber), out var t) ? new PlexEpisode { Title = t.Name, AirDate = t.AirDate } : null);
                }
            }
            catch (PlexTmdbException e)
            {
                _logger.Warn("TMDb lookup for {0} failed, so its TMDB episode orders are not compared: {1}", series.Title, e.Message);
                tmdbOrders.ForEach(o => scores.Remove(o));
            }

            return scores;
        }

        // TMDb's own numbering; a season TMDb doesn't list leaves its files unmatched
        private Dictionary<(int Season, int Episode), PlexTmdbEpisodeResource> AiredEpisodes(int tmdbId, List<int> seasonNumbers, string tmdbToken)
        {
            var show = _plexTmdbProxy.GetShow(tmdbId, tmdbToken);

            if (show == null)
            {
                return null;
            }

            var listed = show.Seasons.Select(s => s.SeasonNumber).ToHashSet();

            return ByPlace(seasonNumbers.Where(listed.Contains)
                .Select(n => (Number: n, Season: _plexTmdbProxy.GetSeason(tmdbId, n, tmdbToken)))
                .Where(s => s.Season != null)
                .SelectMany(s => s.Season.Episodes.Select(e => ((s.Number, e.EpisodeNumber), e))));
        }

        // As Plex shows a group: each season numbered by its group's order, its episodes by their place in TMDb's list, whose orders can skip
        private Dictionary<(int Season, int Episode), PlexTmdbEpisodeResource> GroupEpisodes(string groupId, string tmdbToken)
        {
            var episodeGroup = _plexTmdbProxy.GetEpisodeGroup(groupId, tmdbToken);

            return episodeGroup == null ? null : ByPlace(episodeGroup.Groups.SelectMany(g => g.Episodes.Select((e, i) => ((g.Order, i + 1), e))));
        }

        // TMDb's lists are user-edited, so two groups can share an order: the first listed keeps each place
        private static Dictionary<(int Season, int Episode), PlexTmdbEpisodeResource> ByPlace(IEnumerable<((int Season, int Episode) Place, PlexTmdbEpisodeResource Episode)> episodes)
        {
            var byPlace = new Dictionary<(int Season, int Episode), PlexTmdbEpisodeResource>();

            foreach (var (place, episode) in episodes)
            {
                byPlace.TryAdd(place, episode);
            }

            return byPlace;
        }
    }
}
