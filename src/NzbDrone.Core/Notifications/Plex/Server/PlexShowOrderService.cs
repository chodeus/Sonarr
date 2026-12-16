using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using NLog;
using NzbDrone.Common.Cache;
using NzbDrone.Common.Extensions;
using NzbDrone.Core.Tv;

namespace NzbDrone.Core.Notifications.Plex.Server
{
    public interface IPlexShowOrderService
    {
        PlexShowOrderTry FindOrderToTry(Series series, PlexShow show, PlexEpisodeScore score, PlexServerSettings settings);
        void SetOrder(PlexShow show, string order, PlexServerSettings settings);
        void RememberTried(Series series, PlexShow show, PlexShowOrderTry orderTry);
    }

    public class PlexShowOrderService : IPlexShowOrderService
    {
        private const string ShowOrdering = "showOrdering";
        private const string LibraryDefault = "";
        private const string TvdbOrderPrefix = "tvdb";
        private const string TmdbOrderPrefix = "tmdb";

        private static readonly Regex LabelOrderNameRegex = new(@"\(([^()]+)\)\s*$", RegexOptions.Compiled);

        private readonly IPlexServerProxy _plexServerProxy;
        private readonly IPlexOrderScorer _plexOrderScorer;
        private readonly ICached<PlexTriedOrders> _triedOrders;
        private readonly Logger _logger;

        public PlexShowOrderService(IPlexServerProxy plexServerProxy, IPlexOrderScorer plexOrderScorer, ICacheManager cacheManager, Logger logger)
        {
            _plexServerProxy = plexServerProxy;
            _plexOrderScorer = plexOrderScorer;
            _triedOrders = cacheManager.GetCache<PlexTriedOrders>(GetType());
            _logger = logger;
        }

        // The order that would match the most files, if more than match now, skipping those tried with these files; else, on Sonarr's order with the library default unscored, the library default
        // Null when the series is continuing or upcoming in Sonarr, or there's nothing to try
        public PlexShowOrderTry FindOrderToTry(Series series, PlexShow show, PlexEpisodeScore score, PlexServerSettings settings)
        {
            if (series.Status is SeriesStatusType.Continuing or SeriesStatusType.Upcoming)
            {
                _logger.Info("{0} is {1} in Sonarr; Plex episode order not changed", series.Title, series.Status.ToString().ToLowerInvariant());
                return null;
            }

            var preference = _plexServerProxy.GetItemPreferences(show.RatingKey, settings).FirstOrDefault(p => p.Id == ShowOrdering);

            if (preference == null)
            {
                _logger.Info("Plex has no episode ordering setting for {0}; episode order not changed", series.Title);
                return null;
            }

            var orders = ParseOrders(preference.EnumValues);
            var current = preference.Value ?? LibraryDefault;
            var sectionDefault = SectionDefault(show, settings);
            var target = SonarrOrder(series, orders);

            // The library default is the section's order, so each order is scored once
            string Effective(string order) => order.Length == 0 ? sectionDefault : order;

            var others = orders.Keys.Select(Effective).Where(o => o != Effective(current)).Distinct().ToList();
            var scores = _plexOrderScorer.Score(series, show, score.Files, others, target, settings.TmdbToken);

            // A tie goes to TMDB, kept up to date, then to Plex's order, which lists TMDB's aired order before its groups
            var candidates = scores.Where(s => s.Value > score.Right)
                .OrderByDescending(s => s.Value)
                .ThenBy(s => s.Key.StartsWith(TmdbOrderPrefix, StringComparison.Ordinal) ? 0 : 1)
                .Select(s => s.Key == sectionDefault ? LibraryDefault : s.Key)
                .ToList();

            if (current == target && sectionDefault != target && !scores.ContainsKey(sectionDefault))
            {
                candidates.Add(LibraryDefault);
            }

            if (candidates.Empty())
            {
                var message = scores.Any()
                    ? "No other Plex episode order Sonarr compared for {0} would match more than {1} of {2} files; episode order not changed"
                    : "No other Plex episode order for {0} could be compared; episode order not changed";

                _logger.Info(message, series.Title, score.Right, score.Files.Count);
                return null;
            }

            // A failed try moves the next check on to the next order; the library default's order is part of the state, as "" names it
            var state = $"{current}:{sectionDefault}:{string.Join(",", score.Shifted.Select(f => f.FileId).Order())}";
            var tried = TriedOrders(series, show, state);
            var candidate = candidates.FirstOrDefault(c => !tried.Contains(c));

            if (candidate == null)
            {
                _logger.Debug("Plex episode orders {0} were already tried for {1} with these files", string.Join(", ", candidates.Select(c => orders.GetValueOrDefault(c, c))), series.Title);
                return null;
            }

            return new PlexShowOrderTry(current, orders.GetValueOrDefault(current, current), candidate, orders.GetValueOrDefault(candidate, candidate), state);
        }

        public void SetOrder(PlexShow show, string order, PlexServerSettings settings)
        {
            _plexServerProxy.SetItemPreference(show.RatingKey, ShowOrdering, order, settings);
            _plexServerProxy.RefreshItem(show.RatingKey, settings);
        }

        public void RememberTried(Series series, PlexShow show, PlexShowOrderTry orderTry)
        {
            _triedOrders.Set(CacheKey(series, show), new PlexTriedOrders(orderTry.State, TriedOrders(series, show, orderTry.State).Append(orderTry.Candidate).ToHashSet()));
        }

        // The orders tried while the show and library were on the same orders with the same shifted files
        private HashSet<string> TriedOrders(Series series, PlexShow show, string state)
        {
            return _triedOrders.Find(CacheKey(series, show)) is { } tried && tried.State == state ? tried.Orders : new HashSet<string>();
        }

        // A section's "aired" is TheTVDB's aired order, a show's tvdbAiring; the library default itself when Plex doesn't say
        private string SectionDefault(PlexShow show, PlexServerSettings settings)
        {
            var value = _plexServerProxy.GetSectionPreferences(show.SectionId, settings).FirstOrDefault(p => p.Id == ShowOrdering)?.Value;

            return value == "aired" ? "tvdbAiring" : value ?? LibraryDefault;
        }

        // enumValues: "key:label|key:label", the library default's key empty
        private static Dictionary<string, string> ParseOrders(string enumValues)
        {
            return (enumValues ?? string.Empty).Split('|', StringSplitOptions.RemoveEmptyEntries)
                .Select(v => v.Split(':', 2))
                .Where(v => v.Length == 2)
                .GroupBy(v => v[0])
                .ToDictionary(g => g.Key, g => g.First()[1]);
        }

        // Plex labels TheTVDB's "Aired Order" as "Deprecated - TheTVDB (Aired)"
        private static string LabelOrderName(string label)
        {
            var match = LabelOrderNameRegex.Match(label);

            return match.Success ? match.Groups[1].Value.Trim() : null;
        }

        // The one TheTVDB order Plex labels with the series' Sonarr episode order name, else null
        private string SonarrOrder(Series series, Dictionary<string, string> orders)
        {
            var name = SonarrOrderName(series);

            if (string.IsNullOrWhiteSpace(name))
            {
                _logger.Info("Sonarr has no episode order name for {0}; TheTVDB orders not compared", series.Title);
                return null;
            }

            var targets = orders.Keys.Where(k => k.StartsWith(TvdbOrderPrefix, StringComparison.Ordinal) && string.Equals(LabelOrderName(orders[k]), name, StringComparison.OrdinalIgnoreCase)).ToList();

            if (targets.Count != 1)
            {
                var message = targets.Count == 0
                    ? "Plex offers no TheTVDB order named {0} for {1}; TheTVDB orders not compared"
                    : "Plex offers more than one TheTVDB order named {0} for {1}; TheTVDB orders not compared";

                _logger.Info(message, name, series.Title);
                return null;
            }

            return targets[0];
        }

        private static string SonarrOrderName(Series series)
        {
            var name = series.SeasonTypes?.FirstOrDefault(t => t.Type == series.SeasonType)?.Name?.Trim();

            return name != null && name.EndsWith(" Order", StringComparison.OrdinalIgnoreCase) ? name[..^" Order".Length] : name;
        }

        private static string CacheKey(Series series, PlexShow show)
        {
            return $"{series.Id}:{show.SectionId}:{show.RatingKey}";
        }
    }

    public record PlexShowOrderTry(string Current, string CurrentLabel, string Candidate, string CandidateLabel, string State);

    public record PlexTriedOrders(string State, HashSet<string> Orders);
}
