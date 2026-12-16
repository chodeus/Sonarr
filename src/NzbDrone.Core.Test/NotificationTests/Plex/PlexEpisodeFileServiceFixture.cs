using System;
using System.Linq;
using FluentAssertions;
using NUnit.Framework;
using NzbDrone.Core.Notifications.Plex.Server;
using NzbDrone.Core.Test.Framework;

namespace NzbDrone.Core.Test.NotificationTests.Plex
{
    [TestFixture]
    public class PlexEpisodeFileServiceFixture : CoreTest<PlexEpisodeFileService>
    {
        private static readonly PlexShow Show = new(2, 1001);

        private PlexServerSettings _settings;
        private PlexServerStub _plex;

        [SetUp]
        public void Setup()
        {
            _settings = new PlexServerSettings { Host = "plex", Port = 32400, AuthToken = "0123456789abcdefghij" };
            _plex = new PlexServerStub(Mocker);

            Subject.PollInterval = TimeSpan.Zero;
        }

        private ILookup<string, string> WaitForTitles()
        {
            return Subject.WaitForEpisodeFiles(Show, new[] { PlexServerStub.File1, PlexServerStub.File2 }, _settings)
                ?.SelectMany(p => p.Value.Select(e => (p.Key, e.Title)))
                .ToLookup(p => p.Key, p => p.Title);
        }

        [Test]
        public void should_find_the_show_with_the_tvdb_id_in_the_sections_holding_the_series()
        {
            Subject.FindShows(12345, "/tv/Series Title", _settings).Should().Equal(new PlexShow(2, 1001));

            _plex.Requests.Should().Equal("/library/sections", "/library/sections/2/all");
        }

        [TestCase("""{"id": "tmdb://67890"}""", 67890)]
        [TestCase("""{"id": "tmdb://"}""", 0)]
        [TestCase("""{"id": "tmdb://tt67890"}""", 0)]
        [TestCase("""{"id": "tmdb://-67890"}""", 0)]
        [TestCase("{}", 0)]
        [TestCase("""{"id": "tmdb://67890"}, {"id": "tmdb://67890"}""", 67890)]
        [TestCase("""{"id": "tmdb://67890"}, {"id": "tmdb://11111"}""", 0)]
        public void should_take_the_tmdb_id_plex_matched_the_show_to(string tmdbGuid, int tmdbId)
        {
            _plex.Given("/library/sections/2/all", $$$"""
                {"MediaContainer": {"size": 1, "librarySectionID": 2, "title1": "TV Shows", "viewGroup": "show", "Metadata": [
                  {"ratingKey": "1001", "guid": "plex://show/0123456789abcdef01234567", "type": "show", "title": "Series Title", "Guid": [{"id": "imdb://tt0000001"}, {{{tmdbGuid}}}, {"id": "tvdb://12345"}]}
                ]}}
                """);

            Subject.FindShows(12345, "/tv/Series Title", _settings).Should().Equal(new PlexShow(2, 1001, tmdbId));
        }

        [Test]
        public void should_look_in_every_tv_section_when_none_holds_the_series()
        {
            Subject.FindShows(12345, "/other/Series Title", _settings).Should().Equal(new PlexShow(2, 1001), new PlexShow(4, 2001));
        }

        [Test]
        public void should_find_the_section_holding_the_series_at_its_mapped_path()
        {
            _settings.MapFrom = "/data/";
            _settings.MapTo = "/";

            Subject.FindShows(12345, "/data/tv4k/Series Title", _settings).Should().Equal(new PlexShow(4, 2001));
        }

        [Test]
        public void should_find_no_show_when_none_has_the_tvdb_id()
        {
            _plex.GivenShowGuid("tvdb://54321");

            Subject.FindShows(12345, "/tv/Series Title", _settings).Should().BeEmpty();

            _plex.Requests.Count(r => r == "/library/sections/2/all").Should().Be(12);
        }

        [Test]
        public void should_find_a_new_show_once_plex_adds_it()
        {
            _plex.GivenShowGuid("tvdb://54321", "tvdb://54321", "tvdb://12345");

            Subject.FindShows(12345, "/tv/Series Title", _settings).Should().Equal(new PlexShow(2, 1001));

            _plex.Requests.Count(r => r == "/library/sections/2/all").Should().Be(3);
        }

        [Test]
        public void should_give_plex_episodes_by_sonarr_path_once_plex_lists_every_file()
        {
            var titles = WaitForTitles();

            titles[PlexServerStub.File1].Should().Equal("Pilot");
            titles[PlexServerStub.File2].Should().Equal("Second Night");
            _plex.Requests.Should().Equal("/activities", "/library/metadata/1001/allLeaves");
        }

        [Test]
        public void should_read_episodes_only_once_plex_has_no_activity_on_the_section()
        {
            _plex.GivenActivities("2", "2");

            WaitForTitles().Should().HaveCount(2);

            _plex.Requests.Should().Equal("/activities", "/activities", "/activities", "/library/metadata/1001/allLeaves");
        }

        [Test]
        public void should_wait_only_for_scans_and_refreshes_of_the_section()
        {
            _plex.Given("/activities", """
                {"MediaContainer": {"size": 3, "Activity": [
                  {"uuid": "00000000-0000-0000-0000-000000000001", "type": "library.update.section", "title": "Scanning", "progress": 50, "Context": {"librarySectionID": "3"}},
                  {"uuid": "00000000-0000-0000-0000-000000000002", "type": "media.generate.intros", "title": "Detecting intros", "progress": 10, "Context": {"librarySectionID": "2"}},
                  {"uuid": "00000000-0000-0000-0000-000000000003", "type": "provider.subscriptions.process", "title": "Processing subscriptions", "progress": 0}
                ]}}
                """);

            WaitForTitles().Should().HaveCount(2);

            _plex.Requests.Should().Equal("/activities", "/library/metadata/1001/allLeaves");
        }

        [Test]
        public void should_skip_a_part_plex_lists_without_a_file()
        {
            _plex.GivenLeaves(("plex://episode/1", "Pilot", PlexServerStub.File1), ("plex://episode/2", "Second Night", PlexServerStub.File2), ("plex://episode/3", "Third Day", null));

            WaitForTitles().Select(t => t.Key).Should().Equal(PlexServerStub.File1, PlexServerStub.File2);
        }

        [Test]
        public void should_give_the_files_plex_lists_when_it_never_lists_every_file()
        {
            _plex.GivenLeaves(("plex://episode/1", "Pilot", PlexServerStub.File1));

            WaitForTitles().Select(t => t.Key).Should().Equal(PlexServerStub.File1);

            _plex.Requests.Count(r => r.EndsWith("/allLeaves")).Should().Be(12);
        }

        [Test]
        public void should_give_nothing_when_the_section_is_still_busy_at_the_last_poll()
        {
            _plex.Given("/activities", """
                {"MediaContainer": {"size": 1, "Activity": [{"uuid": "00000000-0000-0000-0000-000000000001", "type": "library.update.section", "title": "Scanning", "progress": 50, "Context": {"librarySectionID": "2"}}]}}
                """);

            WaitForTitles().Should().BeNull();

            _plex.Requests.Should().NotContain("/library/metadata/1001/allLeaves");
        }

        [Test]
        public void should_keep_paths_outside_map_from_as_they_are()
        {
            _settings.MapFrom = "/tv/";
            _settings.MapTo = "/data/media/tv/";
            _plex.GivenLeaves(("plex://episode/1", "Pilot", "/anime/Series Title/S01E01.mkv"));

            Subject.WaitForEpisodeFiles(Show, new[] { "/anime/Series Title/S01E01.mkv" }, _settings).Should().ContainKey("/anime/Series Title/S01E01.mkv");
        }

        [Test]
        public void should_match_a_mapped_windows_path_in_any_case()
        {
            _settings.MapFrom = "/tv/";
            _settings.MapTo = @"D:\TV\";
            _plex.GivenLeaves(("plex://episode/1", "Pilot", @"d:\\tv\\Series Title\\Season 01\\Series Title - S01E01.mkv"));

            Subject.WaitForEpisodeFiles(Show, new[] { PlexServerStub.File1 }, _settings).Should().ContainKey(PlexServerStub.File1);
        }

        [Test]
        public void should_find_files_at_their_mapped_paths()
        {
            _settings.MapFrom = "/tv/";
            _settings.MapTo = "/data/media/tv/";
            _plex.GivenLeaves(("plex://episode/1", "Pilot", "/data/media" + PlexServerStub.File1), ("plex://episode/2", "Second Night", "/data/media" + PlexServerStub.File2));

            var titles = WaitForTitles();

            titles[PlexServerStub.File1].Should().Equal("Pilot");
            titles[PlexServerStub.File2].Should().Equal("Second Night");
        }

        [Test]
        public void should_map_paths_under_a_root_map_from()
        {
            _settings.MapFrom = "/";
            _settings.MapTo = "/data/media/";
            _plex.GivenLeaves(("plex://episode/1", "Pilot", "/data/media" + PlexServerStub.File1), ("plex://episode/2", "Second Night", "/data/media" + PlexServerStub.File2));

            var titles = WaitForTitles();

            titles[PlexServerStub.File1].Should().Equal("Pilot");
            titles[PlexServerStub.File2].Should().Equal("Second Night");
        }

        [TestCase(2, 12)]
        [TestCase(129, 12)]
        [TestCase(130, 13)]
        [TestCase(480, 48)]
        [TestCase(2000, 120)]
        public void should_give_up_on_a_refresh_after_one_poll_per_ten_files_from_12_polls_to_120(int fileCount, int polls)
        {
            _plex.Given("/activities", PlexServerStub.Refreshing);

            Subject.WaitForRefresh(_settings, fileCount).Should().BeFalse();

            _plex.Requests.Should().HaveCount(polls).And.OnlyContain(r => r == "/activities");
        }

        [Test]
        public void should_see_a_big_shows_refresh_end_after_the_first_12_polls()
        {
            _plex.Given("/activities", Enumerable.Repeat(PlexServerStub.Refreshing, 20).Append(PlexServerStub.NotRefreshing).ToArray());

            Subject.WaitForRefresh(_settings, 480).Should().BeTrue();

            _plex.Requests.Should().HaveCount(21);
        }
    }
}
