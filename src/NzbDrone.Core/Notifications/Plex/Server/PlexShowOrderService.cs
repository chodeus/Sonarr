using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using NLog;
using NzbDrone.Common.Cache;
using NzbDrone.Core.Tv;

namespace NzbDrone.Core.Notifications.Plex.Server
{
    public interface IPlexShowOrderService
    {
        PlexShowOrderTry FindOrderToTry(Series series, PlexShow show, IReadOnlyCollection<int> shiftedFileIds, PlexServerSettings settings);
        void SetOrder(PlexShow show, string order, PlexServerSettings settings);
        void RememberTried(Series series, PlexShow show, PlexShowOrderTry orderTry);
    }

    public class PlexShowOrderService : IPlexShowOrderService
    {
        private const string ShowOrdering = "showOrdering";
        private const string LibraryDefault = "";
        private const string TvdbOrderPrefix = "tvdb";

        private static readonly Regex LabelOrderNameRegex = new(@"\(([^()]+)\)\s*$", RegexOptions.Compiled);

        private readonly IPlexServerProxy _plexServerProxy;
        private readonly ICached<string> _triedOrders;
        private readonly Logger _logger;

        public PlexShowOrderService(IPlexServerProxy plexServerProxy, ICacheManager cacheManager, Logger logger)
        {
            _plexServerProxy = plexServerProxy;
            _triedOrders = cacheManager.GetCache<string>(GetType());
            _logger = logger;
        }

        // Moves only between the library default and TheTVDB orders: to the one named as the series' Sonarr episode order, or from it to the library default; null when there's nothing to try
        public PlexShowOrderTry FindOrderToTry(Series series, PlexShow show, IReadOnlyCollection<int> shiftedFileIds, PlexServerSettings settings)
        {
            var preference = _plexServerProxy.GetItemPreferences(show.RatingKey, settings).FirstOrDefault(p => p.Id == ShowOrdering);

            if (preference == null)
            {
                _logger.Info("Plex has no episode ordering setting for {0}; episode order not changed", series.Title);
                return null;
            }

            var sonarrOrder = SonarrOrderName(series);

            if (string.IsNullOrWhiteSpace(sonarrOrder))
            {
                _logger.Info("Sonarr has no episode order name for {0}; Plex episode order not changed", series.Title);
                return null;
            }

            var orders = ParseOrders(preference.EnumValues);
            var targets = orders.Keys.Where(k => IsTvdbOrder(k) && string.Equals(LabelOrderName(orders[k]), sonarrOrder, StringComparison.OrdinalIgnoreCase)).ToList();
            var current = preference.Value ?? LibraryDefault;

            if (targets.Count != 1)
            {
                var message = targets.Count == 0
                    ? "Plex offers no TheTVDB order named {0} for {1}; episode order not changed"
                    : "Plex offers more than one TheTVDB order named {0} for {1}; episode order not changed";

                _logger.Info(message, sonarrOrder, series.Title);
                return null;
            }

            var target = targets[0];

            if (current.Length != 0 && !IsTvdbOrder(current))
            {
                _logger.Info("Plex episode order for {0} is {1}, not the library default or a TheTVDB order; not changed", series.Title, orders.GetValueOrDefault(current, current));
                return null;
            }

            // On the library default or Sonarr's order, the other one is the same order when the library default is Sonarr's
            if ((current.Length == 0 || current == target) && SectionDefault(show, settings) == target)
            {
                _logger.Info("Plex's library default for {0} is Sonarr's episode order ({1}); no other order to try", series.Title, orders[target]);
                return null;
            }

            var candidate = current == target ? LibraryDefault : target;
            var memo = $"{current}>{candidate}:{string.Join(",", shiftedFileIds.Order())}";

            if (_triedOrders.Find(CacheKey(series, show)) == memo)
            {
                _logger.Debug("Plex episode order {0} was already tried for {1} with these files", orders.GetValueOrDefault(candidate, candidate), series.Title);
                return null;
            }

            return new PlexShowOrderTry(current, orders.GetValueOrDefault(current, current), candidate, orders.GetValueOrDefault(candidate, candidate), memo);
        }

        public void SetOrder(PlexShow show, string order, PlexServerSettings settings)
        {
            _plexServerProxy.SetItemPreference(show.RatingKey, ShowOrdering, order, settings);
            _plexServerProxy.RefreshItem(show.RatingKey, settings);
        }

        public void RememberTried(Series series, PlexShow show, PlexShowOrderTry orderTry)
        {
            _triedOrders.Set(CacheKey(series, show), orderTry.Memo);
        }

        private static bool IsTvdbOrder(string order)
        {
            return order.StartsWith(TvdbOrderPrefix, StringComparison.Ordinal);
        }

        // A section's "aired" is TheTVDB's aired order, a show's tvdbAiring
        private string SectionDefault(PlexShow show, PlexServerSettings settings)
        {
            var value = _plexServerProxy.GetSectionPreferences(show.SectionId, settings).FirstOrDefault(p => p.Id == ShowOrdering)?.Value;

            return value == "aired" ? "tvdbAiring" : value;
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

    public record PlexShowOrderTry(string Current, string CurrentLabel, string Candidate, string CandidateLabel, string Memo)
    {
        public bool ToLibraryDefault => Candidate.Length == 0;
    }
}
