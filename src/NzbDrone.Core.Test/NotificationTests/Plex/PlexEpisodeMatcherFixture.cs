using System;
using System.Collections.Generic;
using System.Linq;
using FluentAssertions;
using NUnit.Framework;
using NzbDrone.Core.Notifications.Plex.Server;
using NzbDrone.Core.Test.Framework;
using NzbDrone.Core.Tv;

namespace NzbDrone.Core.Test.NotificationTests.Plex
{
    [TestFixture]
    public class PlexEpisodeMatcherFixture : CoreTest
    {
        private List<Episode> _episodes;

        [SetUp]
        public void Setup()
        {
            _episodes = new List<Episode>
            {
                GivenEpisode(1, "Pilot", "2010-01-05"),
                GivenEpisode(2, "Second Chances", "2010-01-12"),
                GivenEpisode(3, "The Long Night (1)", "2010-01-19"),
                GivenEpisode(4, "The Long Night (2)", "2010-01-19"),
                GivenEpisode(5, "Zeta", "2010-01-26"),
                GivenEpisode(6, "Eta", "2010-02-02"),
                GivenEpisode(7, "TBA", "2010-02-09"),
                GivenEpisode(8, "Episode 8", "2010-02-16"),
                GivenEpisode(9, "Two Weeks", "2010-02-23"),
                GivenEpisode(10, null, null),
                GivenEpisode(11, "A", "2010-03-02"),
                GivenEpisode(12, "Lost", "2010-03-09"),
                GivenEpisode(13, "Lost and Found", "2010-03-11"),
                GivenEpisode(14, "Part 1", "2010-04-05"),
                GivenEpisode(15, "Part 2", "2010-04-12"),
                GivenEpisode(16, "Saga (7)", null),
                GivenEpisode(17, "Halloween", null),
                GivenEpisode(18, "Halloween II", null)
            };
        }

        private static Episode GivenEpisode(int id, string title, string airDate)
        {
            return new Episode { Id = id, SeasonNumber = 1, EpisodeNumber = id, Title = title, AirDate = airDate };
        }

        private PlexEpisodeMatch Match(int[] fileEpisodeIds, params (string Title, string AirDate)[] plexEpisodes)
        {
            var matcher = new PlexEpisodeMatcher(_episodes);

            return matcher.MatchFile(
                _episodes.Where(e => fileEpisodeIds.Contains(e.Id)),
                plexEpisodes.Select(p => new PlexEpisode { Title = p.Title, AirDate = p.AirDate }));
        }

        [TestCase(1, "Pilot", null)]
        [TestCase(1, "PILOT", null)]
        [TestCase(11, "a", null)]
        [TestCase(1, "The Pilot", null)]
        [TestCase(1, "Pilót", null)]
        [TestCase(1, "Pilot: Extended Cut", null)]
        [TestCase(2, "Second Chances", "2011-06-01")]
        [TestCase(3, "The Long Night, Part One", null)]
        [TestCase(3, "Long Night", null)]
        [TestCase(3, "A Long Night (1)", null)]
        [TestCase(9, "2 Weeks", null)]
        [TestCase(14, "Part One", null)]
        [TestCase(16, "Saga (VII)", null)]
        [TestCase(18, "Halloween 2", null)]
        [TestCase(1, "Pilot (012345678901)", null)]
        [TestCase(1, "Unrelated Title", "2010-01-06")]
        public void should_be_right_when_title_or_unique_air_date_matches_the_files_episode(int episodeId, string title, string airDate)
        {
            Match(new[] { episodeId }, (title, airDate)).Should().Be(PlexEpisodeMatch.Right);
        }

        [TestCase(5, "Eta", null)]
        [TestCase(6, "Zeta", null)]
        [TestCase(3, "The Long Night (II)", null)]
        [TestCase(10, "Pilot", null)]
        [TestCase(13, "Lost", null)]
        [TestCase(12, "Lost and Found", null)]
        [TestCase(14, "Part Two", null)]
        [TestCase(2, "Pilot", "2010-01-12")]
        public void should_be_shifted_when_plex_shows_the_file_as_another_episode(int episodeId, string title, string airDate)
        {
            Match(new[] { episodeId }, (title, airDate)).Should().Be(PlexEpisodeMatch.Shifted);
        }

        [TestCase(2, "Second Chance", null)]
        [TestCase(6, "Eta Carinae", null)]
        [TestCase(3, "Unrelated Title", "2010-01-19")]
        [TestCase(1, "Unrelated Title", "2010-01-09")]
        [TestCase(1, "Unrelated Title", "2010-01-12")]
        [TestCase(12, "Unrelated Title", "2010-03-10")]
        [TestCase(1, "Unrelated Title", "0001-01-01")]
        [TestCase(1, "Unrelated Title", "9999-12-31")]
        public void should_differ_when_plex_title_matches_no_episode(int episodeId, string title, string airDate)
        {
            Match(new[] { episodeId }, (title, airDate)).Should().Be(PlexEpisodeMatch.Differs);
        }

        [TestCase(7, "Unrelated Title", null)]
        [TestCase(1, "Episode 8", null)]
        [TestCase(1, "TBD", null)]
        [TestCase(10, "Unrelated Title", null)]
        [TestCase(1, null, null)]
        public void should_be_unknown_when_a_title_is_a_placeholder(int episodeId, string title, string airDate)
        {
            Match(new[] { episodeId }, (title, airDate)).Should().Be(PlexEpisodeMatch.Unknown);
        }

        [Test]
        public void should_be_right_when_a_multi_episode_file_has_both_episodes_in_plex()
        {
            Match(new[] { 3, 4 }, ("The Long Night (1)", "2010-01-19"), ("The Long Night (2)", "2010-01-19")).Should().Be(PlexEpisodeMatch.Right);
        }

        [Test]
        public void should_take_the_worst_verdict_over_the_files_plex_episodes()
        {
            Match(new[] { 3, 4 }, ("The Long Night (1)", "2010-01-19"), ("Zeta", null)).Should().Be(PlexEpisodeMatch.Shifted);
        }

        [Test]
        public void should_be_unknown_when_the_file_has_no_episodes()
        {
            Match(Array.Empty<int>(), ("Pilot", null)).Should().Be(PlexEpisodeMatch.Unknown);
        }

        [Test]
        public void should_be_unknown_when_plex_lists_no_episode_for_the_file()
        {
            Match(new[] { 1 }).Should().Be(PlexEpisodeMatch.Unknown);
        }
    }
}
