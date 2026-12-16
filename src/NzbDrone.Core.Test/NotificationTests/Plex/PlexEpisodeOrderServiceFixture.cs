using System;
using System.Collections.Generic;
using System.Linq;
using FluentAssertions;
using Moq;
using NLog;
using NLog.Targets;
using NUnit.Framework;
using NzbDrone.Common.Cache;
using NzbDrone.Core.MediaFiles;
using NzbDrone.Core.Notifications;
using NzbDrone.Core.Notifications.Plex;
using NzbDrone.Core.Notifications.Plex.Server;
using NzbDrone.Core.Test.Framework;
using NzbDrone.Core.Tv;
using NzbDrone.Test.Common;

namespace NzbDrone.Core.Test.NotificationTests.Plex
{
    [TestFixture]
    public class PlexEpisodeOrderServiceFixture : CoreTest<PlexEpisodeOrderService>
    {
        private PlexServerSettings _settings;
        private bool _onDownload;
        private PlexServerStub _plex;
        private Series _series;
        private MemoryTarget _logs;

        [SetUp]
        public void Setup()
        {
            _settings = new PlexServerSettings { Host = "plex", Port = 32400, AuthToken = "0123456789abcdefghij", MatchEpisodeOrder = true };
            _onDownload = true;
            _plex = new PlexServerStub(Mocker);

            var plexEpisodeFileService = Mocker.Resolve<PlexEpisodeFileService>();
            plexEpisodeFileService.PollInterval = TimeSpan.Zero;
            Mocker.SetConstant<IPlexEpisodeFileService>(plexEpisodeFileService);
            Mocker.SetConstant<ICacheManager>(new CacheManager());
            Mocker.SetConstant<IPlexOrderScorer>(Mocker.Resolve<PlexOrderScorer>());
            Mocker.SetConstant<IPlexShowOrderService>(Mocker.Resolve<PlexShowOrderService>());

            Mocker.GetMock<INotificationFactory>().Setup(s => s.Exists(5)).Returns(true);
            Mocker.GetMock<INotificationFactory>().Setup(s => s.Get(5)).Returns(() => new NotificationDefinition { Id = 5, OnDownload = _onDownload, Settings = _settings });
            _series = new Series
            {
                Id = 1,
                TvdbId = 12345,
                Title = "Series Title",
                Path = "/tv/Series Title",
                Status = SeriesStatusType.Ended,
                SeasonType = "official",
                SeasonTypes = new List<SeasonType> { new SeasonType { Name = "Aired Order", Type = "official" } }
            };
            Mocker.GetMock<ISeriesService>().Setup(s => s.FindSeries(It.Is<IEnumerable<int>>(ids => ids.SequenceEqual(new[] { 1 })))).Returns(new List<Series> { _series });
            Mocker.GetMock<IEpisodeService>().Setup(s => s.GetEpisodeBySeries(1)).Returns(new List<Episode>
            {
                new Episode { Id = 11, SeriesId = 1, SeasonNumber = 1, EpisodeNumber = 1, Title = "Pilot", AirDate = "2010-01-05", EpisodeFileId = 21 },
                new Episode { Id = 12, SeriesId = 1, SeasonNumber = 1, EpisodeNumber = 2, Title = "Second Night", AirDate = "2010-01-12", EpisodeFileId = 22 }
            });
            Mocker.GetMock<IMediaFileService>().Setup(s => s.GetFilesBySeries(1)).Returns(new List<EpisodeFile>
            {
                new EpisodeFile { Id = 21, SeriesId = 1, RelativePath = "Season 01/Series Title - S01E01.mkv" },
                new EpisodeFile { Id = 22, SeriesId = 1, RelativePath = "Season 01/Series Title - S01E02.mkv" }
            });

            _logs = new MemoryTarget { Name = "PlexEpisodeOrderLogs", Layout = "${level}|${message}" };
            LogManager.Configuration.AddRuleForAllLevels(_logs);
            LogManager.ReconfigExistingLoggers();
        }

        [TearDown]
        public void RemoveLogTarget()
        {
            LogManager.Configuration.RemoveTarget(_logs.Name);
            LogManager.ReconfigExistingLoggers();
        }

        private void Execute()
        {
            Subject.Execute(new MatchPlexEpisodeOrderCommand(1, 5));
        }

        private static readonly (string, string, string)[] Shifted = { ("plex://episode/1", "Second Night", PlexServerStub.File1), ("plex://episode/2", "Third Day", PlexServerStub.File2) };
        private static readonly (string, string, string)[] Right = { ("plex://episode/1", "Pilot", PlexServerStub.File1), ("plex://episode/2", "Second Night", PlexServerStub.File2) };

        private void GivenLeavesPerRead(params (string, string, string)[][] reads)
        {
            _plex.Given("/library/metadata/1001/allLeaves", reads.Select(PlexServerStub.Leaves).ToArray());
        }

        private List<string> Logged(LogLevel level)
        {
            return _logs.Logs.Where(l => l.StartsWith(level.Name + "|")).Select(l => l.Substring(level.Name.Length + 1)).ToList();
        }

        [Test]
        public void should_log_counts_and_no_warning_when_plex_shows_every_file_as_its_episode()
        {
            Execute();

            Logged(LogLevel.Info).Should().Equal("Plex episode check for Series Title: 2 match, 0 shifted, 0 differ, 0 undecided, 0 unmatched in Plex, 0 not listed in Plex");
            Logged(LogLevel.Warn).Should().BeEmpty();
        }

        [Test]
        public void should_warn_with_the_first_file_plex_shows_as_another_episode_when_the_library_default_is_sonarrs_order()
        {
            _plex.GivenLeaves(Shifted);
            _plex.GivenSectionOrdering("aired");

            Execute();

            _plex.Puts.Should().BeEmpty();
            Logged(LogLevel.Info).Should().Equal(
                "No other Plex episode order for Series Title could be compared; episode order not changed",
                "Plex episode check for Series Title: 0 match, 1 shifted, 1 differ, 0 undecided, 0 unmatched in Plex, 0 not listed in Plex");
            Logged(LogLevel.Warn).Should().Equal("Plex's episode order for Series Title differs from Sonarr's: it shows 1 of 2 files as other episodes (first: Season 01/Series Title - S01E01.mkv as 'Second Night')");
            ExceptionVerification.ExpectedWarns(1);
        }

        [Test]
        public void should_warn_and_score_nothing_when_plex_has_not_matched_a_file_to_an_episode()
        {
            _plex.GivenLeaves(("plex://episode/1", "Pilot", PlexServerStub.File1), ("local://1012", "Series Title - S01E02", PlexServerStub.File2));

            Execute();

            Logged(LogLevel.Info).Should().Equal("Plex episode check for Series Title: 1 match, 0 shifted, 0 differ, 0 undecided, 1 unmatched in Plex, 0 not listed in Plex");
            Logged(LogLevel.Warn).Should().Equal("Plex hasn't matched 1 of 2 files of Series Title to episodes; check the show's match in Plex");
            ExceptionVerification.ExpectedWarns(1);
        }

        [Test]
        public void should_warn_and_stop_when_plex_has_no_show_with_the_series_tvdb_id()
        {
            _plex.GivenShowGuid("tvdb://54321");

            Execute();

            Logged(LogLevel.Warn).Should().Equal("Plex has no show with TVDB id 12345 for Series Title; check the show's match in Plex");
            _plex.Requests.Should().OnlyContain(r => r == "/library/sections" || r == "/library/sections/2/all");
            ExceptionVerification.ExpectedWarns(1);
        }

        [Test]
        public void should_score_the_files_plex_lists_and_count_the_rest()
        {
            _plex.GivenLeaves(("plex://episode/1", "Pilot", PlexServerStub.File1));

            Execute();

            Logged(LogLevel.Info).Should().Equal("Plex episode check for Series Title: 1 match, 0 shifted, 0 differ, 0 undecided, 0 unmatched in Plex, 1 not listed in Plex");
        }

        [Test]
        public void should_log_that_the_check_was_skipped_while_plex_is_still_scanning_the_section()
        {
            _plex.Given("/activities", """
                {"MediaContainer": {"size": 1, "Activity": [{"uuid": "00000000-0000-0000-0000-000000000001", "type": "library.update.section", "title": "Scanning", "progress": 50, "Context": {"librarySectionID": "2"}}]}}
                """);

            Execute();

            Logged(LogLevel.Info).Should().Equal("Plex is still scanning Series Title; episode order not checked");
            Logged(LogLevel.Warn).Should().BeEmpty();
        }

        [Test]
        public void should_check_a_file_imported_while_the_check_waits_for_plex()
        {
            var reads = new Queue<List<EpisodeFile>>(new[]
            {
                new List<EpisodeFile> { new EpisodeFile { Id = 21, SeriesId = 1, RelativePath = "Season 01/Series Title - S01E01.mkv" } },
                new List<EpisodeFile>
                {
                    new EpisodeFile { Id = 21, SeriesId = 1, RelativePath = "Season 01/Series Title - S01E01.mkv" },
                    new EpisodeFile { Id = 22, SeriesId = 1, RelativePath = "Season 01/Series Title - S01E02.mkv" }
                }
            });
            Mocker.GetMock<IMediaFileService>().Setup(s => s.GetFilesBySeries(1)).Returns(() => reads.Count > 1 ? reads.Dequeue() : reads.Peek());

            Execute();

            Logged(LogLevel.Info).Should().Equal("Plex episode check for Series Title: 2 match, 0 shifted, 0 differ, 0 undecided, 0 unmatched in Plex, 0 not listed in Plex");
        }

        [Test]
        public void should_check_each_file_when_two_files_share_a_path()
        {
            Mocker.GetMock<IMediaFileService>().Setup(s => s.GetFilesBySeries(1)).Returns(new List<EpisodeFile>
            {
                new EpisodeFile { Id = 21, SeriesId = 1, RelativePath = "Season 01/Series Title - S01E01.mkv" },
                new EpisodeFile { Id = 22, SeriesId = 1, RelativePath = "Season 01/Series Title - S01E02.mkv" },
                new EpisodeFile { Id = 23, SeriesId = 1, RelativePath = "Season 01/Series Title - S01E02.mkv" }
            });

            Execute();

            Logged(LogLevel.Info).Should().Equal("Plex episode check for Series Title: 2 match, 0 shifted, 0 differ, 1 undecided, 0 unmatched in Plex, 0 not listed in Plex");
        }

        [Test]
        public void should_send_nothing_when_match_episode_order_is_off()
        {
            _settings.MatchEpisodeOrder = false;

            Execute();

            _plex.Requests.Should().BeEmpty();
        }

        [Test]
        public void should_send_nothing_when_the_connection_has_every_trigger_off()
        {
            _onDownload = false;

            Execute();

            _plex.Requests.Should().BeEmpty();
        }

        [Test]
        public void should_send_nothing_when_the_series_has_no_files()
        {
            Mocker.GetMock<IMediaFileService>().Setup(s => s.GetFilesBySeries(1)).Returns(new List<EpisodeFile>());

            Execute();

            _plex.Requests.Should().BeEmpty();
        }

        [Test]
        public void should_send_nothing_when_the_series_was_deleted()
        {
            Mocker.GetMock<ISeriesService>().Setup(s => s.FindSeries(It.IsAny<IEnumerable<int>>())).Returns(new List<Series>());

            Execute();

            _plex.Requests.Should().BeEmpty();
            ExceptionVerification.ExpectedErrors(0);
        }

        [Test]
        public void should_send_nothing_when_the_connection_was_deleted()
        {
            Mocker.GetMock<INotificationFactory>().Setup(s => s.Exists(5)).Returns(false);

            Execute();

            _plex.Requests.Should().BeEmpty();
        }

        [TestCase(SeriesStatusType.Ended)]
        [TestCase(SeriesStatusType.Deleted)]
        public void should_change_to_the_tvdb_order_named_as_sonarrs_when_more_files_match(SeriesStatusType status)
        {
            _series.Status = status;
            GivenLeavesPerRead(Shifted, Right);

            Execute();

            _plex.Puts.Should().Equal("/library/metadata/1001/prefs?showOrdering=tvdbAiring", "/library/metadata/1001/refresh");
            Logged(LogLevel.Info).Should().Equal(
                "Changed Plex episode order for Series Title to Deprecated - TheTVDB (Aired): 2 of 2 files match, 0 before",
                "Plex episode check for Series Title: 2 match, 0 shifted, 0 differ, 0 undecided, 0 unmatched in Plex, 0 not listed in Plex");
            Logged(LogLevel.Warn).Should().BeEmpty();
        }

        [Test]
        public void should_read_plexs_episodes_only_after_the_refresh_ends()
        {
            GivenLeavesPerRead(Shifted, Right);
            _plex.Given("/activities", PlexServerStub.NotRefreshing, PlexServerStub.NotRefreshing, PlexServerStub.Refreshing, PlexServerStub.Refreshing, PlexServerStub.NotRefreshing);

            Execute();

            _plex.Requests.SkipWhile(r => r != "/library/metadata/1001/refresh").Should().Equal(
                "/library/metadata/1001/refresh", "/activities", "/activities", "/activities", "/activities", "/library/metadata/1001/allLeaves");
            Logged(LogLevel.Info).First().Should().StartWith("Changed Plex episode order for Series Title to Deprecated - TheTVDB (Aired)");
        }

        [Test]
        public void should_restore_the_order_and_warn_when_the_try_matches_no_more_files()
        {
            GivenLeavesPerRead(Shifted);

            Execute();

            _plex.Puts.Should().Equal("/library/metadata/1001/prefs?showOrdering=tvdbAiring", "/library/metadata/1001/refresh", "/library/metadata/1001/prefs?showOrdering=", "/library/metadata/1001/refresh");
            Logged(LogLevel.Info).Should().Equal(
                "Kept Plex episode order Library default for Series Title: 0 of 2 files match, 0 with Deprecated - TheTVDB (Aired)",
                "Plex episode check for Series Title: 0 match, 1 shifted, 1 differ, 0 undecided, 0 unmatched in Plex, 0 not listed in Plex");
            Logged(LogLevel.Warn).Should().ContainSingle().Which.Should().StartWith("Plex's episode order for Series Title differs from Sonarr's");
            ExceptionVerification.ExpectedWarns(1);
        }

        [Test]
        public void should_keep_sonarrs_order_when_the_library_default_matches_as_many_files()
        {
            _plex.GivenShowOrdering("tvdbAiring", PlexServerStub.ShowOrders);
            GivenLeavesPerRead(Shifted);

            Execute();

            _plex.Puts.Should().Equal("/library/metadata/1001/prefs?showOrdering=", "/library/metadata/1001/refresh", "/library/metadata/1001/prefs?showOrdering=tvdbAiring", "/library/metadata/1001/refresh");
            Logged(LogLevel.Info).First().Should().Be("Kept Plex episode order Deprecated - TheTVDB (Aired) for Series Title: 0 of 2 files match, 0 with Library default");
            ExceptionVerification.ExpectedWarns(1);
        }

        [Test]
        public void should_not_try_an_order_again_while_the_same_files_are_shifted()
        {
            GivenLeavesPerRead(Shifted);

            Execute();
            Execute();

            _plex.Puts.Should().HaveCount(4);
            ExceptionVerification.ExpectedWarns(2);
        }

        [TestCase(SeriesStatusType.Continuing, "continuing")]
        [TestCase(SeriesStatusType.Upcoming, "upcoming")]
        public void should_leave_plexs_order_of_a_continuing_or_upcoming_series(SeriesStatusType status, string shown)
        {
            _series.Status = status;
            GivenLeavesPerRead(Shifted);

            Execute();

            _plex.Puts.Should().BeEmpty();
            Logged(LogLevel.Info).Should().Equal(
                $"Series Title is {shown} in Sonarr; Plex episode order not changed",
                "Plex episode check for Series Title: 0 match, 1 shifted, 1 differ, 0 undecided, 0 unmatched in Plex, 0 not listed in Plex");
            Logged(LogLevel.Warn).Should().ContainSingle().Which.Should().StartWith("Plex's episode order for Series Title differs from Sonarr's");
            ExceptionVerification.ExpectedWarns(1);
        }

        [Test]
        public void should_restore_the_order_when_plex_is_still_refreshing_after_the_try()
        {
            GivenLeavesPerRead(Shifted);
            _plex.Given("/activities", PlexServerStub.NotRefreshing, PlexServerStub.NotRefreshing, PlexServerStub.Refreshing);

            Execute();

            _plex.Puts.Should().Equal("/library/metadata/1001/prefs?showOrdering=tvdbAiring", "/library/metadata/1001/refresh", "/library/metadata/1001/prefs?showOrdering=", "/library/metadata/1001/refresh");
            Logged(LogLevel.Info).First().Should().Be("Plex was still busy with Series Title after the episode order change; Library default restored");
            ExceptionVerification.ExpectedWarns(1);
        }

        [Test]
        public void should_not_try_an_order_while_plex_is_refreshing_metadata()
        {
            GivenLeavesPerRead(Shifted);
            _plex.Given("/activities", PlexServerStub.Refreshing);

            Execute();

            _plex.Puts.Should().BeEmpty();
            Logged(LogLevel.Info).Should().Equal(
                "Plex is busy refreshing metadata; episode order for Series Title not tried",
                "Plex episode check for Series Title: 0 match, 1 shifted, 1 differ, 0 undecided, 0 unmatched in Plex, 0 not listed in Plex");
            ExceptionVerification.ExpectedWarns(1);
        }

        [Test]
        public void should_wait_longer_for_the_refresh_of_a_series_with_more_files()
        {
            var extras = Enumerable.Range(1, 478).Select(i => (Guid: $"plex://episode/x{i}", Title: $"Extra {i}", File: $"/tv/Series Title/Season 02/Series Title - S02E{i:D3}.mkv")).ToArray();
            Mocker.GetMock<IMediaFileService>().Setup(s => s.GetFilesBySeries(1)).Returns(new List<EpisodeFile>
            {
                new EpisodeFile { Id = 21, SeriesId = 1, RelativePath = "Season 01/Series Title - S01E01.mkv" },
                new EpisodeFile { Id = 22, SeriesId = 1, RelativePath = "Season 01/Series Title - S01E02.mkv" }
            }.Concat(extras.Select((e, i) => new EpisodeFile { Id = 1000 + i, SeriesId = 1, RelativePath = e.File.Substring("/tv/Series Title/".Length) })).ToList());
            GivenLeavesPerRead(Shifted.Concat(extras).ToArray(), Right.Concat(extras).ToArray());
            _plex.Given("/activities", new[] { PlexServerStub.NotRefreshing, PlexServerStub.NotRefreshing }.Concat(Enumerable.Repeat(PlexServerStub.Refreshing, 20)).Append(PlexServerStub.NotRefreshing).ToArray());

            Execute();

            _plex.Puts.Should().Equal("/library/metadata/1001/prefs?showOrdering=tvdbAiring", "/library/metadata/1001/refresh");
            Logged(LogLevel.Info).First().Should().Be("Changed Plex episode order for Series Title to Deprecated - TheTVDB (Aired): 2 of 480 files match, 0 before");
        }

        [Test]
        public void should_restore_the_order_and_fail_when_plex_fails_during_the_try()
        {
            _plex.Given("/library/metadata/1001/allLeaves", PlexServerStub.Leaves(Shifted), "");

            Assert.Throws<PlexException>(Execute);

            _plex.Puts.Should().Equal("/library/metadata/1001/prefs?showOrdering=tvdbAiring", "/library/metadata/1001/refresh", "/library/metadata/1001/prefs?showOrdering=", "/library/metadata/1001/refresh");
        }

        [Test]
        public void should_warn_that_the_tried_order_is_left_when_restoring_it_fails()
        {
            _plex.Given("/library/metadata/1001/allLeaves", PlexServerStub.Leaves(Shifted), "");
            _plex.Given("/library/metadata/1001/prefs", "", """{"MediaContainer": {"error": "Unauthorized"}}""");

            Assert.Throws<PlexException>(Execute);

            Logged(LogLevel.Warn).Should().Equal("Plex episode order for Series Title may be left at Deprecated - TheTVDB (Aired): restoring Library default failed");
            ExceptionVerification.ExpectedWarns(1);
        }

        [Test]
        public void should_warn_that_the_tried_order_is_left_and_still_log_the_check_when_restoring_it_after_no_gain_fails()
        {
            GivenLeavesPerRead(Shifted);
            _plex.Given("/library/metadata/1001/prefs", "", """{"MediaContainer": {"error": "Unauthorized"}}""");

            Execute();

            Logged(LogLevel.Warn).First().Should().Be("Plex episode order for Series Title may be left at Deprecated - TheTVDB (Aired): restoring Library default failed");
            Logged(LogLevel.Info).Should().Equal("Plex episode check for Series Title: 0 match, 1 shifted, 1 differ, 0 undecided, 0 unmatched in Plex, 0 not listed in Plex");
            ExceptionVerification.ExpectedWarns(2);
        }
    }
}
