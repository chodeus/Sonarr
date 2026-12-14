using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using NzbDrone.Common.Extensions;
using NzbDrone.Core.Tv;

namespace NzbDrone.Core.Notifications.Plex.Server
{
    public enum PlexEpisodeMatch
    {
        Right = 0,
        Unknown = 1,
        Differs = 2,
        Shifted = 3
    }

    public class PlexEpisodeMatcher
    {
        private static readonly Regex TrailingPartRegex = new(@"\(\s*(?<part>[0-9]+|[ivx]+)\s*\)\s*$", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex PartWordRegex = new(@"\b(?:part|pt)\.?\s+(?<part>[0-9]+|[ivx]+|one|two|three|four|five|six|seven|eight|nine|ten)\b", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex WordRegex = new(@"[\p{L}\p{N}]+", RegexOptions.Compiled | RegexOptions.CultureInvariant);
        private static readonly Regex RomanWordRegex = new(@"^[ivx]+$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
        private static readonly Regex PlaceholderRegex = new(@"^(?:tba|tbd|episode\s*#?\d+)?$", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static readonly Dictionary<string, string> NumberWords = new()
        {
            { "one", "1" }, { "two", "2" }, { "three", "3" }, { "four", "4" }, { "five", "5" },
            { "six", "6" }, { "seven", "7" }, { "eight", "8" }, { "nine", "9" }, { "ten", "10" }
        };

        private static readonly Dictionary<char, int> RomanDigits = new() { { 'i', 1 }, { 'v', 5 }, { 'x', 10 } };

        private static readonly HashSet<string> Articles = new() { "the", "a", "an" };

        private readonly List<SonarrEpisode> _episodes;
        private readonly Dictionary<DateOnly, List<int>> _episodeIdsByAirDate;

        public PlexEpisodeMatcher(IEnumerable<Episode> seriesEpisodes)
        {
            _episodes = seriesEpisodes.Select(e => new SonarrEpisode(e.Id, new EpisodeTitle(e.Title), ParseAirDate(e.AirDate))).ToList();
            _episodeIdsByAirDate = _episodes.Where(e => e.AirDate.HasValue)
                .GroupBy(e => e.AirDate.Value)
                .ToDictionary(g => g.Key, g => g.Select(e => e.Id).ToList());
        }

        // The worst verdict over the file's Plex episodes; Unknown when Sonarr links the file to none of the series' episodes
        public PlexEpisodeMatch MatchFile(IEnumerable<Episode> fileEpisodes, IEnumerable<PlexEpisode> plexEpisodes)
        {
            var fileEpisodeIds = fileEpisodes.Select(e => e.Id).ToHashSet();
            var own = _episodes.Where(e => fileEpisodeIds.Contains(e.Id)).ToList();
            var others = _episodes.Where(e => !fileEpisodeIds.Contains(e.Id)).ToList();

            if (own.Empty())
            {
                return PlexEpisodeMatch.Unknown;
            }

            return plexEpisodes.Select(p => MatchPlexEpisode(own, others, p))
                .DefaultIfEmpty(PlexEpisodeMatch.Unknown)
                .Max();
        }

        private PlexEpisodeMatch MatchPlexEpisode(List<SonarrEpisode> own, List<SonarrEpisode> others, PlexEpisode plexEpisode)
        {
            var title = new EpisodeTitle(plexEpisode.Title);
            var ownTitles = own.Select(e => CompareTitles(e.Title, title)).ToList();
            var otherTitles = others.Select(e => CompareTitles(e.Title, title)).ToList();

            if (ownTitles.Contains(TitleComparison.Exact))
            {
                return PlexEpisodeMatch.Right;
            }

            // Plex shows this file as another episode of the series: the order differs
            if (otherTitles.Contains(TitleComparison.Exact))
            {
                return PlexEpisodeMatch.Shifted;
            }

            var airDateEpisodeId = FindEpisodeIdByAirDate(ParseAirDate(plexEpisode.AirDate));

            if (ownTitles.Contains(TitleComparison.Contained) || own.Any(e => e.Id == airDateEpisodeId))
            {
                return PlexEpisodeMatch.Right;
            }

            // Plex dates are often a week off, so only a title says the file is another episode
            if (otherTitles.Contains(TitleComparison.Contained))
            {
                return PlexEpisodeMatch.Shifted;
            }

            return ownTitles.All(c => c == TitleComparison.Unknown) ? PlexEpisodeMatch.Unknown : PlexEpisodeMatch.Differs;
        }

        // Binge releases share a date, so a date names an episode only when no other aired within a day of it
        private int? FindEpisodeIdByAirDate(DateOnly? airDate)
        {
            if (!airDate.HasValue)
            {
                return null;
            }

            var day = airDate.Value.DayNumber;
            var episodeIds = new[] { day - 1, day, day + 1 }
                .Where(d => d >= DateOnly.MinValue.DayNumber && d <= DateOnly.MaxValue.DayNumber)
                .SelectMany(d => _episodeIdsByAirDate.GetValueOrDefault(DateOnly.FromDayNumber(d)) ?? new List<int>())
                .ToList();

            return episodeIds.Count == 1 ? episodeIds[0] : null;
        }

        private static TitleComparison CompareTitles(EpisodeTitle sonarr, EpisodeTitle plex)
        {
            if (sonarr.IsPlaceholder || plex.IsPlaceholder)
            {
                return TitleComparison.Unknown;
            }

            if (sonarr.Text == plex.Text)
            {
                return TitleComparison.Exact;
            }

            if (sonarr.Part != null && plex.Part != null && sonarr.Part != plex.Part)
            {
                return TitleComparison.Different;
            }

            if (sonarr.Words.Empty() || plex.Words.Empty())
            {
                // A title that is only a part, such as "Part 2", still names its episode
                return sonarr.Words.Empty() && plex.Words.Empty() && sonarr.Part != null && plex.Part != null ? TitleComparison.Exact : TitleComparison.Unknown;
            }

            if (sonarr.Words.SequenceEqual(plex.Words))
            {
                return TitleComparison.Exact;
            }

            var (longer, shorter) = sonarr.Words.Count > plex.Words.Count ? (sonarr.Words, plex.Words) : (plex.Words, sonarr.Words);

            if (shorter.Sum(w => w.Length) < 4)
            {
                return TitleComparison.Different;
            }

            for (var i = 0; i + shorter.Count <= longer.Count; i++)
            {
                if (longer.Skip(i).Take(shorter.Count).SequenceEqual(shorter))
                {
                    return TitleComparison.Contained;
                }
            }

            return TitleComparison.Different;
        }

        private static DateOnly? ParseAirDate(string airDate)
        {
            return DateOnly.TryParseExact(airDate, Episode.AIR_DATE_FORMAT, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;
        }

        private enum TitleComparison
        {
            Exact,
            Contained,
            Different,
            Unknown
        }

        private record SonarrEpisode(int Id, EpisodeTitle Title, DateOnly? AirDate);

        private sealed class EpisodeTitle
        {
            public EpisodeTitle(string title)
            {
                Text = (title ?? string.Empty).Trim().ToLowerInvariant();
                IsPlaceholder = PlaceholderRegex.IsMatch(Text);

                var text = Text.RemoveDiacritics().Replace("&", " and ").Replace("'", "").Replace("’", "");
                var trailingPart = TrailingPartRegex.Match(text);

                if (trailingPart.Success)
                {
                    Part = NormalizePart(trailingPart.Groups["part"].Value);
                    text = text.Substring(0, trailingPart.Index);
                }

                var partWord = PartWordRegex.Match(text);

                if (partWord.Success)
                {
                    Part = NormalizePart(partWord.Groups["part"].Value);
                    text = text.Remove(partWord.Index, partWord.Length);
                }

                Words = WordRegex.Matches(text)
                    .Select(m => NormalizeWord(m.Value))
                    .Where(w => !Articles.Contains(w))
                    .ToList();
            }

            public string Text { get; }
            public bool IsPlaceholder { get; }
            public string Part { get; }
            public List<string> Words { get; }

            // "I" stays a word: it is far more often the pronoun than a sequel number
            private static string NormalizeWord(string word)
            {
                return word != "i" && RomanWordRegex.IsMatch(word) ? NormalizePart(word) : NormalizeNumber(word);
            }

            private static string NormalizeNumber(string word)
            {
                return NumberWords.TryGetValue(word, out var digits) ? digits : word;
            }

            private static string NormalizePart(string part)
            {
                if (NumberWords.TryGetValue(part, out var digits))
                {
                    return digits;
                }

                if (part.All(char.IsAsciiDigit))
                {
                    var digitsWithoutZeros = part.TrimStart('0');

                    return digitsWithoutZeros.Length > 0 ? digitsWithoutZeros : "0";
                }

                var total = 0;

                for (var i = 0; i < part.Length; i++)
                {
                    var value = RomanDigits[part[i]];
                    total += i + 1 < part.Length && RomanDigits[part[i + 1]] > value ? -value : value;
                }

                return total.ToString(CultureInfo.InvariantCulture);
            }
        }
    }
}
