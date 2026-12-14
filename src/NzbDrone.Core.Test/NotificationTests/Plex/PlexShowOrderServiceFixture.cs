using System.Collections.Generic;
using System.Linq;
using FluentAssertions;
using NLog;
using NLog.Targets;
using NUnit.Framework;
using NzbDrone.Common.Cache;
using NzbDrone.Core.Notifications.Plex.Server;
using NzbDrone.Core.Test.Framework;
using NzbDrone.Core.Tv;

namespace NzbDrone.Core.Test.NotificationTests.Plex
{
    [TestFixture]
    public class PlexShowOrderServiceFixture : CoreTest<PlexShowOrderService>
    {
        private static readonly PlexShow Show = new(2, 1001);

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

            _series = new Series
            {
                Id = 1,
                TvdbId = 12345,
                Title = "Series Title",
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

        private PlexShowOrderTry FindOrderToTry(params int[] shiftedFileIds)
        {
            return Subject.FindOrderToTry(_series, Show, shiftedFileIds.DefaultIfEmpty(21).ToList(), _settings);
        }

        private List<string> Logged(LogLevel level)
        {
            return _logs.Logs.Where(l => l.StartsWith(level.Name + "|")).Select(l => l.Substring(level.Name.Length + 1)).ToList();
        }

        [Test]
        public void should_try_the_tvdb_order_named_as_sonarrs_when_the_show_is_on_the_library_default()
        {
            var orderTry = FindOrderToTry();

            orderTry.Should().BeEquivalentTo(new { Current = "", CurrentLabel = "Library default", Candidate = "tvdbAiring", CandidateLabel = "Deprecated - TheTVDB (Aired)", ToLibraryDefault = false });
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

            FindOrderToTry().Should().BeEquivalentTo(new { Current = "tvdbAiring", Candidate = "", CandidateLabel = "Library default", ToLibraryDefault = true });
        }

        [Test]
        public void should_leave_an_order_other_than_the_library_default_or_a_tvdb_order()
        {
            _plex.GivenShowOrdering("tmdbGroup-123", PlexServerStub.ShowOrders + "|tmdbGroup-123:Story Order");

            FindOrderToTry().Should().BeNull();
            Logged(LogLevel.Info).Should().Equal("Plex episode order for Series Title is Story Order, not the library default or a TheTVDB order; not changed");
        }

        [Test]
        public void should_try_sonarrs_order_when_the_show_is_on_another_tvdb_order()
        {
            _plex.GivenShowOrdering("tvdbDvd", PlexServerStub.ShowOrders);
            _plex.GivenSectionOrdering("aired");

            FindOrderToTry().Should().BeEquivalentTo(new { Current = "tvdbDvd", CurrentLabel = "Deprecated - TheTVDB (DVD)", Candidate = "tvdbAiring", ToLibraryDefault = false });
        }

        [Test]
        public void should_leave_the_order_when_plex_offers_no_tvdb_order_named_as_sonarrs()
        {
            _series.SeasonType = "absolute";

            FindOrderToTry().Should().BeNull();
            Logged(LogLevel.Info).Should().Equal("Plex offers no TheTVDB order named Absolute for Series Title; episode order not changed");
        }

        [Test]
        public void should_leave_the_order_when_sonarr_has_no_episode_order_name()
        {
            _series.SeasonType = null;
            _series.SeasonTypes = new List<SeasonType>();
            _plex.GivenShowOrdering("", ":Library default|tmdbAiring:The Movie Database|tvdbAiring:TheTVDB");

            FindOrderToTry().Should().BeNull();
            Logged(LogLevel.Info).Should().Equal("Sonarr has no episode order name for Series Title; Plex episode order not changed");
        }

        [Test]
        public void should_leave_the_order_when_plex_offers_two_tvdb_orders_named_as_sonarrs()
        {
            _plex.GivenShowOrdering("", PlexServerStub.ShowOrders + "|tvdbAbsolute:Deprecated - TheTVDB (Aired)");

            FindOrderToTry().Should().BeNull();
            Logged(LogLevel.Info).Should().Equal("Plex offers more than one TheTVDB order named Aired for Series Title; episode order not changed");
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
            Logged(LogLevel.Info).Should().Equal("Plex's library default for Series Title is Sonarr's episode order (Deprecated - TheTVDB (Aired)); no other order to try");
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
        public void should_remember_a_tried_order_only_for_its_series_and_show()
        {
            Subject.RememberTried(_series, Show, FindOrderToTry(21, 22));
            _plex.GivenShowOrdering("", PlexServerStub.ShowOrders, 4, 2001);
            _plex.GivenSectionOrdering("tmdbAiring", 4);

            Subject.FindOrderToTry(new Series { Id = 2, Title = "Other Series", SeasonType = _series.SeasonType, SeasonTypes = _series.SeasonTypes }, Show, new List<int> { 21, 22 }, _settings).Should().NotBeNull();
            Subject.FindOrderToTry(_series, new PlexShow(4, 2001), new List<int> { 21, 22 }, _settings).Should().NotBeNull();
        }

        [Test]
        public void should_set_the_order_and_refresh_the_show()
        {
            Subject.SetOrder(Show, "tvdbAiring", _settings);

            _plex.Puts.Should().Equal("/library/metadata/1001/prefs?showOrdering=tvdbAiring", "/library/metadata/1001/refresh");
        }
    }
}
