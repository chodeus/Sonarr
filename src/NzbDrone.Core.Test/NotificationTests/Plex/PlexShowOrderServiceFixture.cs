using System.Collections.Generic;
using System.Linq;
using FluentAssertions;
using Moq;
using NLog;
using NLog.Targets;
using NUnit.Framework;
using NzbDrone.Common.Cache;
using NzbDrone.Core.MediaFiles;
using NzbDrone.Core.Notifications.Plex.Server;
using NzbDrone.Core.Test.Framework;
using NzbDrone.Core.Tv;
using NzbDrone.Test.Common;

namespace NzbDrone.Core.Test.NotificationTests.Plex
{
    [TestFixture]
    public class PlexShowOrderServiceFixture : CoreTest<PlexShowOrderService>
    {
        private const string GroupOrder = $"tmdbGroup-{PlexTmdbJson.GroupId}";
        private const string OrdersWithGroup = PlexServerStub.ShowOrders + "|" + GroupOrder + ":Alternate Order";

        private static readonly PlexShow Show = new(2, 1001, 1001);

        private PlexServerSettings _settings;
        private PlexServerStub _plex;
        private Series _series;
        private MemoryTarget _logs;

        [SetUp]
        public void Setup()
        {
            _settings = new PlexServerSettings { Host = "plex", Port = 32400, AuthToken = "0123456789abcdefghij", MatchEpisodeOrder = true };
            _plex = new PlexServerStub(Mocker);
            Mocker.SetConstant<ICacheManager>(new CacheManager());
            Mocker.SetConstant<IPlexTmdbProxy>(Mocker.Resolve<PlexTmdbProxy>());
            Mocker.SetConstant<IPlexOrderScorer>(Mocker.Resolve<PlexOrderScorer>());
            Mocker.GetMock<IEpisodeService>().Setup(s => s.GetEpisodeBySeries(It.IsAny<int>())).Returns(new List<Episode>
            {
                new Episode { Id = 11, SeriesId = 1, SeasonNumber = 1, EpisodeNumber = 1, Title = "Pilot", AirDate = "2010-01-05", EpisodeFileId = 21 },
                new Episode { Id = 12, SeriesId = 1, SeasonNumber = 1, EpisodeNumber = 2, Title = "Second Night", AirDate = "2010-01-12", EpisodeFileId = 22 }
            });

            _series = new Series
            {
                Id = 1,
                TvdbId = 12345,
                Title = "Series Title",
                Status = SeriesStatusType.Ended,
                SeasonType = "official",
                SeasonTypes = new List<SeasonType>
                {
                    new SeasonType { Name = "Aired Order", Type = "official" },
                    new SeasonType { Name = "DVD Order", Type = "dvd" },
                    new SeasonType { Name = "Absolute Order", Type = "absolute" },
                    new SeasonType { Name = "SkyShowtime", Type = "alternate" }
                }
            };

            _logs = new MemoryTarget { Name = "PlexShowOrderLogs", Layout = "${level}|${message}" };
            LogManager.Configuration.AddRuleForAllLevels(_logs);
            LogManager.ReconfigExistingLoggers();
        }

        [TearDown]
        public void RemoveLogTarget()
        {
            LogManager.Configuration.RemoveTarget(_logs.Name);
            LogManager.ReconfigExistingLoggers();
        }

        // Two files, one shown as its episode
        private static PlexEpisodeScore Score(params int[] shiftedFileIds)
        {
            var score = new PlexEpisodeScore(new List<EpisodeFile> { new() { Id = 21, SeriesId = 1 }, new() { Id = 22, SeriesId = 1 } });
            score.Verdicts[PlexEpisodeMatch.Right] = 1;
            score.Shifted.AddRange(shiftedFileIds.DefaultIfEmpty(22).Select(id => (id, $"file {id}")));

            return score;
        }

        private PlexShowOrderTry FindOrderToTry(params int[] shiftedFileIds)
        {
            return Subject.FindOrderToTry(_series, Show, Score(shiftedFileIds), _settings);
        }

        // TMDB's aired order and the group would show the files as the given titles
        private void GivenTmdb(string[] aired, string[] group)
        {
            _settings.TmdbToken = "eyJhbGciOiJIUzI1NiJ9.0123456789abcdef";
            _plex.Given("/3/tv/1001", PlexTmdbJson.Show(1));
            _plex.Given("/3/tv/1001/season/1", PlexTmdbJson.Season(1, aired.Select(t => (t, (string)null)).ToArray()));
            _plex.Given($"/3/tv/episode_group/{PlexTmdbJson.GroupId}", PlexTmdbJson.Group((1, group.Select((t, i) => (i, 1, i + 1, t)).ToArray())));
        }

        private List<string> Logged(LogLevel level)
        {
            return _logs.Logs.Where(l => l.StartsWith(level.Name + "|")).Select(l => l.Substring(level.Name.Length + 1)).ToList();
        }

        [Test]
        public void should_try_the_tvdb_order_named_as_sonarrs_when_the_show_is_on_the_library_default()
        {
            var orderTry = FindOrderToTry();

            orderTry.Should().BeEquivalentTo(new { Current = "", CurrentLabel = "Library default", Candidate = "tvdbAiring", CandidateLabel = "Deprecated - TheTVDB (Aired)" });
            _plex.Puts.Should().BeEmpty();
        }

        [Test]
        public void should_find_the_tvdb_order_by_its_label_not_its_key()
        {
            _series.SeasonType = "alternate";
            _plex.GivenShowOrdering("", PlexServerStub.ShowOrders.Replace("(DVD)", "(SkyShowtime)"));

            FindOrderToTry().Candidate.Should().Be("tvdbDvd");
        }

        [Test]
        public void should_try_the_library_default_when_the_show_is_on_sonarrs_order()
        {
            _plex.GivenShowOrdering("tvdbAiring", PlexServerStub.ShowOrders);

            FindOrderToTry().Should().BeEquivalentTo(new { Current = "tvdbAiring", Candidate = "", CandidateLabel = "Library default" });
        }

        [Test]
        public void should_try_sonarrs_order_from_a_tmdb_group_without_a_tmdb_token()
        {
            _plex.GivenShowOrdering("tmdbGroup-123", PlexServerStub.ShowOrders + "|tmdbGroup-123:Story Order");

            FindOrderToTry().Should().BeEquivalentTo(new { Current = "tmdbGroup-123", CurrentLabel = "Story Order", Candidate = "tvdbAiring" });
        }

        [Test]
        public void should_try_the_tmdb_order_that_would_match_the_most_files()
        {
            _plex.GivenShowOrdering("tvdbAiring", OrdersWithGroup);
            GivenTmdb(aired: new[] { "Pilot", "Third Day" }, group: new[] { "Pilot", "Second Night" });

            FindOrderToTry().Should().BeEquivalentTo(new { Current = "tvdbAiring", Candidate = GroupOrder, CandidateLabel = "Alternate Order" });
            _plex.Requests.Count(r => r == "/3/tv/1001").Should().Be(1);
        }

        [Test]
        public void should_try_a_tmdb_group_before_sonarrs_order_when_both_would_match_every_file()
        {
            _plex.GivenShowOrdering("tvdbDvd", OrdersWithGroup);
            GivenTmdb(aired: new[] { "Pilot", "Third Day" }, group: new[] { "Pilot", "Second Night" });

            FindOrderToTry().Candidate.Should().Be(GroupOrder);
        }

        [Test]
        public void should_try_tmdbs_aired_order_before_a_group_when_both_would_match_every_file()
        {
            _plex.GivenShowOrdering("", OrdersWithGroup);
            _plex.GivenSectionOrdering("aired");
            GivenTmdb(aired: new[] { "Pilot", "Second Night" }, group: new[] { "Pilot", "Second Night" });

            FindOrderToTry().Should().BeEquivalentTo(new { Current = "", Candidate = "tmdbAiring", CandidateLabel = "The Movie Database (Aired)" });
        }

        [Test]
        public void should_try_the_library_default_when_its_tmdb_order_would_match_more_files()
        {
            _plex.GivenShowOrdering("tvdbAiring", OrdersWithGroup);
            GivenTmdb(aired: new[] { "Pilot", "Second Night" }, group: new[] { "Pilot", "Third Day" });

            FindOrderToTry().Should().BeEquivalentTo(new { Current = "tvdbAiring", Candidate = "", CandidateLabel = "Library default" });
        }

        [Test]
        public void should_leave_the_order_when_no_other_would_match_more_files()
        {
            _plex.GivenShowOrdering("tvdbAiring", OrdersWithGroup);
            GivenTmdb(aired: new[] { "Pilot", "Third Day" }, group: new[] { "Pilot" });

            FindOrderToTry().Should().BeNull();
            Logged(LogLevel.Info).Should().Equal("No other Plex episode order Sonarr compared for Series Title would match more than 1 of 2 files; episode order not changed");
        }

        [Test]
        public void should_try_the_library_default_on_sonarrs_order_when_plex_does_not_say_which_order_it_is()
        {
            _plex.GivenShowOrdering("tvdbAiring", PlexServerStub.ShowOrders);
            _plex.Given("/library/sections/2/prefs", """{"MediaContainer": {"size": 1, "Setting": [{"id": "episodeSort", "label": "Episodes", "type": "text", "default": "0", "value": "0", "enumValues": "0:Oldest first|1:Newest first"}]}}""");

            FindOrderToTry().Should().BeEquivalentTo(new { Current = "tvdbAiring", Candidate = "", CandidateLabel = "Library default" });
        }

        [Test]
        public void should_try_the_library_default_on_sonarrs_order_when_tmdb_cannot_be_reached()
        {
            _plex.GivenShowOrdering("tvdbAiring", OrdersWithGroup);
            GivenTmdb(aired: new[] { "Pilot", "Third Day" }, group: new[] { "Pilot" });
            _plex.GivenDown("api.themoviedb.org");

            FindOrderToTry().Candidate.Should().Be("");
            ExceptionVerification.ExpectedWarns(1);
        }

        [Test]
        public void should_try_sonarrs_order_when_the_show_is_on_another_tvdb_order()
        {
            _plex.GivenShowOrdering("tvdbDvd", PlexServerStub.ShowOrders);

            FindOrderToTry().Should().BeEquivalentTo(new { Current = "tvdbDvd", CurrentLabel = "Deprecated - TheTVDB (DVD)", Candidate = "tvdbAiring" });
        }

        [Test]
        public void should_try_the_library_default_rather_than_sonarrs_order_when_it_is_sonarrs_order()
        {
            _plex.GivenShowOrdering("tvdbDvd", PlexServerStub.ShowOrders);
            _plex.GivenSectionOrdering("aired");

            FindOrderToTry().Should().BeEquivalentTo(new { Current = "tvdbDvd", Candidate = "", CandidateLabel = "Library default" });
        }

        [Test]
        public void should_leave_the_order_when_plex_offers_no_tvdb_order_named_as_sonarrs()
        {
            _series.SeasonType = "absolute";

            FindOrderToTry().Should().BeNull();
            Logged(LogLevel.Info).Should().Equal(
                "Plex offers no TheTVDB order named Absolute for Series Title; TheTVDB orders not compared",
                "No other Plex episode order for Series Title could be compared; episode order not changed");
        }

        [Test]
        public void should_leave_the_order_when_sonarr_has_no_episode_order_name()
        {
            _series.SeasonType = null;
            _series.SeasonTypes = new List<SeasonType>();
            _plex.GivenShowOrdering("", ":Library default|tmdbAiring:The Movie Database|tvdbAiring:TheTVDB");

            FindOrderToTry().Should().BeNull();
            Logged(LogLevel.Info).Should().Equal(
                "Sonarr has no episode order name for Series Title; TheTVDB orders not compared",
                "No other Plex episode order for Series Title could be compared; episode order not changed");
        }

        [Test]
        public void should_leave_the_order_when_plex_offers_two_tvdb_orders_named_as_sonarrs()
        {
            _plex.GivenShowOrdering("", PlexServerStub.ShowOrders + "|tvdbAbsolute:Deprecated - TheTVDB (Aired)");

            FindOrderToTry().Should().BeNull();
            Logged(LogLevel.Info).Should().Equal(
                "Plex offers more than one TheTVDB order named Aired for Series Title; TheTVDB orders not compared",
                "No other Plex episode order for Series Title could be compared; episode order not changed");
        }

        [Test]
        public void should_have_nothing_to_try_on_sonarrs_order_when_the_library_default_is_sonarrs_order()
        {
            _plex.GivenShowOrdering("tvdbAiring", PlexServerStub.ShowOrders);
            _plex.GivenSectionOrdering("aired");

            FindOrderToTry().Should().BeNull();
        }

        [Test]
        public void should_have_nothing_to_try_when_the_library_default_is_sonarrs_order()
        {
            _plex.GivenSectionOrdering("aired");

            FindOrderToTry().Should().BeNull();
            Logged(LogLevel.Info).Should().Equal("No other Plex episode order for Series Title could be compared; episode order not changed");
        }

        [Test]
        public void should_leave_the_order_when_plex_has_no_episode_ordering_setting()
        {
            _plex.Given("/library/metadata/1001", """
                {"MediaContainer": {"size": 1, "librarySectionID": 2, "Metadata": [{"ratingKey": "1001", "type": "show", "title": "Series Title",
                  "Preferences": {"Setting": [{"id": "episodeSort", "label": "Episode sorting", "type": "text", "default": "-1", "value": "-1", "enumValues": "-1:Library default|0:Oldest first|1:Newest first"}]}}]}}
                """);

            FindOrderToTry().Should().BeNull();
            Logged(LogLevel.Info).Should().Equal("Plex has no episode ordering setting for Series Title; episode order not changed");
        }

        [Test]
        public void should_try_an_order_again_only_when_other_files_are_shifted()
        {
            Subject.RememberTried(_series, Show, FindOrderToTry(21, 22));

            FindOrderToTry(22, 21).Should().BeNull();
            FindOrderToTry(21, 23).Should().NotBeNull();
        }

        [Test]
        public void should_try_the_next_order_after_the_one_that_would_match_the_most_files_was_tried()
        {
            _plex.GivenShowOrdering("tvdbAiring", OrdersWithGroup);
            GivenTmdb(aired: new[] { "Pilot", "Second Night" }, group: new[] { "Pilot", "Second Night" });

            var first = FindOrderToTry();
            Subject.RememberTried(_series, Show, first);
            var second = FindOrderToTry();
            Subject.RememberTried(_series, Show, second);

            new[] { first.Candidate, second.Candidate }.Should().Equal("", GroupOrder);
            FindOrderToTry().Should().BeNull();
        }

        [Test]
        public void should_try_the_library_default_on_sonarrs_order_after_a_tmdb_order_was_tried()
        {
            _series.SeasonType = "dvd";
            _plex.GivenShowOrdering("tvdbDvd", OrdersWithGroup);
            _plex.GivenSectionOrdering("aired");
            GivenTmdb(aired: new[] { "Pilot", "Third Day" }, group: new[] { "Pilot", "Second Night" });

            var tried = new List<string>();

            for (var orderTry = FindOrderToTry(); orderTry != null && tried.Count < 3; orderTry = FindOrderToTry())
            {
                tried.Add(orderTry.Candidate);
                Subject.RememberTried(_series, Show, orderTry);
            }

            tried.Should().Equal(GroupOrder, "");
        }

        [Test]
        public void should_try_sonarrs_order_once_the_library_default_becomes_it()
        {
            _plex.GivenShowOrdering("tvdbDvd", OrdersWithGroup);
            GivenTmdb(aired: new[] { "Pilot", "Second Night" }, group: new[] { "Pilot" });
            Subject.RememberTried(_series, Show, FindOrderToTry());
            _plex.GivenSectionOrdering("aired");

            var tried = new List<string>();

            for (var orderTry = FindOrderToTry(); orderTry != null && tried.Count < 3; orderTry = FindOrderToTry())
            {
                tried.Add(orderTry.Candidate);
                Subject.RememberTried(_series, Show, orderTry);
            }

            tried.Should().Contain("");
        }

        [Test]
        public void should_remember_a_tried_order_only_for_its_series_and_show()
        {
            Subject.RememberTried(_series, Show, FindOrderToTry(21, 22));
            _plex.GivenShowOrdering("", PlexServerStub.ShowOrders, 4, 2001);
            _plex.GivenSectionOrdering("tmdbAiring", 4);

            Subject.FindOrderToTry(new Series { Id = 2, Title = "Other Series", Status = SeriesStatusType.Ended, SeasonType = _series.SeasonType, SeasonTypes = _series.SeasonTypes }, Show, Score(21, 22), _settings).Should().NotBeNull();
            Subject.FindOrderToTry(_series, new PlexShow(4, 2001), Score(21, 22), _settings).Should().NotBeNull();
        }

        [Test]
        public void should_set_the_order_and_refresh_the_show()
        {
            Subject.SetOrder(Show, "tvdbAiring", _settings);

            _plex.Puts.Should().Equal("/library/metadata/1001/prefs?showOrdering=tvdbAiring", "/library/metadata/1001/refresh");
        }
    }
}
