using System.Collections.Generic;
using System.Linq;
using FluentAssertions;
using NLog;
using NLog.Targets;
using NUnit.Framework;
using NzbDrone.Common.Cache;
using NzbDrone.Core.Messaging.Commands;
using NzbDrone.Core.Notifications;
using NzbDrone.Core.Notifications.Plex.Server;
using NzbDrone.Core.Test.Framework;
using NzbDrone.Core.Tv;
using NzbDrone.Test.Common;

namespace NzbDrone.Core.Test.NotificationTests.Plex
{
    [TestFixture]
    public class MatchPlexEpisodeOrdersServiceFixture : DbTest<MatchPlexEpisodeOrdersService, CommandModel>
    {
        private PlexServerStub _plex;
        private MemoryTarget _logs;

        [SetUp]
        public void Setup()
        {
            _plex = new PlexServerStub(Mocker);

            Mocker.SetConstant<ICacheManager>(new CacheManager());
            Mocker.SetConstant<IPlexEpisodeFileService>(Mocker.Resolve<PlexEpisodeFileService>());
            Mocker.SetConstant<ICommandRepository>(Mocker.Resolve<CommandRepository>());
            Mocker.SetConstant<IManageCommandQueue>(Mocker.Resolve<CommandQueueManager>());
            GivenSeries(new Series { Id = 1, Path = "/tv/Series Title" }, new Series { Id = 2, Path = "/tv4k/Other Title" });

            _logs = new MemoryTarget { Name = "MatchPlexEpisodeOrdersLogs", Layout = "${level}|${message}" };
            LogManager.Configuration.AddRuleForAllLevels(_logs);
            LogManager.ReconfigExistingLoggers();
        }

        [TearDown]
        public void RemoveLogTarget()
        {
            LogManager.Configuration.RemoveTarget(_logs.Name);
            LogManager.ReconfigExistingLoggers();
        }

        private void GivenSeries(params Series[] series)
        {
            Mocker.GetMock<ISeriesService>().Setup(s => s.GetAllSeries()).Returns(series.ToList());
        }

        private void GivenConnections(params NotificationDefinition[] definitions)
        {
            Mocker.GetMock<INotificationFactory>().Setup(s => s.All()).Returns(definitions.ToList());
        }

        private static NotificationDefinition Connection(int id, string host, bool matchEpisodeOrder = true, bool onDownload = true, params int[] tags)
        {
            return new NotificationDefinition
            {
                Id = id,
                Name = $"Plex {id}",
                OnDownload = onDownload,
                Tags = tags.ToHashSet(),
                Settings = new PlexServerSettings { Host = host, Port = 32400, MatchEpisodeOrder = matchEpisodeOrder }
            };
        }

        private List<string> Queued()
        {
            return AllStoredModels.Select(c => c.Body is MatchPlexEpisodeOrderCommand check ? $"check {check.SeriesId} on {check.NotificationId} at {c.Priority}" : c.Name).ToList();
        }

        [Test]
        public void should_queue_a_low_priority_check_of_every_series_on_each_enabled_connection_with_the_option_on()
        {
            GivenConnections(Connection(5, "plex"), Connection(6, "plex", matchEpisodeOrder: false), Connection(7, "plex", onDownload: false));

            Subject.Execute(new MatchPlexEpisodeOrdersCommand());

            Queued().Should().Equal("check 1 on 5 at Low", "check 2 on 5 at Low");
        }

        [Test]
        public void should_queue_only_the_series_sharing_a_tag_with_a_tagged_connection()
        {
            GivenSeries(new Series { Id = 1, Path = "/tv/Series Title" }, new Series { Id = 2, Path = "/tv/Other Title", Tags = new HashSet<int> { 3 } });
            GivenConnections(Connection(5, "plex", tags: 3));

            Subject.Execute(new MatchPlexEpisodeOrdersCommand());

            Queued().Should().Equal("check 2 on 5 at Low");
        }

        [Test]
        public void should_not_queue_series_outside_plexs_tv_libraries()
        {
            GivenSeries(new Series { Id = 1, Path = "/tv/Series Title" }, new Series { Id = 2, Path = "/music/Other Title" }, new Series { Id = 3, Path = "/data/media/tv/Third Title" });
            GivenConnections(Connection(5, "plex"));

            Subject.Execute(new MatchPlexEpisodeOrdersCommand());

            Queued().Should().Equal("check 1 on 5 at Low");
        }

        [Test]
        public void should_warn_when_plex_holds_none_of_the_series()
        {
            GivenSeries(new Series { Id = 1, Path = "/data/media/tv/Series Title" });
            GivenConnections(Connection(5, "plex"));

            Subject.Execute(new MatchPlexEpisodeOrdersCommand());

            Queued().Should().BeEmpty();
            _logs.Logs.Where(l => l.StartsWith("Warn|")).Should().Equal("Warn|None of the 1 series is in a TV library folder of Plex on Plex 5; check the connection's Map Paths From and Map Paths To");
            ExceptionVerification.ExpectedWarns(1);
        }

        [Test]
        public void should_queue_nothing_and_not_warn_when_no_series_shares_the_connections_tag()
        {
            GivenConnections(Connection(5, "plex", tags: 9));

            Subject.Execute(new MatchPlexEpisodeOrdersCommand());

            Queued().Should().BeEmpty();
            ExceptionVerification.ExpectedWarns(0);
        }

        [Test]
        public void should_not_queue_a_second_check_of_a_series_an_import_already_queued()
        {
            GivenConnections(Connection(5, "plex"));
            Mocker.Resolve<IManageCommandQueue>().Push(new MatchPlexEpisodeOrderCommand(1, 5), CommandPriority.Low);

            Subject.Execute(new MatchPlexEpisodeOrdersCommand());

            Queued().Should().Equal("check 1 on 5 at Low", "check 2 on 5 at Low");
        }

        [Test]
        public void should_warn_once_and_queue_nothing_on_a_connection_plex_does_not_answer()
        {
            _plex.GivenDown("plex-down");
            GivenConnections(Connection(5, "plex-down"), Connection(6, "plex"));

            Subject.Execute(new MatchPlexEpisodeOrdersCommand());

            Queued().Should().Equal("check 1 on 6 at Low", "check 2 on 6 at Low");
            _logs.Logs.Where(l => l.StartsWith("Warn|")).Should().Equal("Warn|Plex episode orders not checked on Plex 5: Connection refused (plex-down:32400)");
            ExceptionVerification.ExpectedWarns(1);
        }
    }
}
