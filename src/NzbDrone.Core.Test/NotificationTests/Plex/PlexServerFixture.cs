using System.Collections.Generic;
using System.Linq;
using FluentAssertions;
using Moq;
using NUnit.Framework;
using NzbDrone.Common.Cache;
using NzbDrone.Core.MediaFiles;
using NzbDrone.Core.Messaging.Commands;
using NzbDrone.Core.Notifications;
using NzbDrone.Core.Notifications.Plex.PlexTv;
using NzbDrone.Core.Notifications.Plex.Server;
using NzbDrone.Core.Test.Framework;
using NzbDrone.Core.Tv;

namespace NzbDrone.Core.Test.NotificationTests.Plex
{
    [TestFixture]
    public class PlexServerFixture : CoreTest<PlexServer>
    {
        private Series _series;
        private List<string> _calls;

        [SetUp]
        public void Setup()
        {
            _series = new Series { Id = 1, Title = "Series Title" };
            _calls = new List<string>();

            Mocker.SetConstant<ICacheManager>(new CacheManager());
            Mocker.GetMock<IPlexServerService>()
                .Setup(s => s.UpdateLibrary(It.IsAny<IEnumerable<Series>>(), It.IsAny<PlexServerSettings>()))
                .Callback<IEnumerable<Series>, PlexServerSettings>((series, _) => _calls.Add("update " + string.Join(",", series.Select(s => s.Id))));
            Mocker.GetMock<IManageCommandQueue>()
                .Setup(s => s.Push(It.IsAny<MatchPlexEpisodeOrderCommand>(), It.IsAny<CommandPriority>(), It.IsAny<CommandTrigger>()))
                .Callback<MatchPlexEpisodeOrderCommand, CommandPriority, CommandTrigger>((c, priority, _) => _calls.Add($"check {c.SeriesId} on {c.NotificationId} at {priority}"));
        }

        private void Raise(string trigger)
        {
            switch (trigger)
            {
                case "download":
                    Subject.OnDownload(new DownloadMessage { Series = _series });
                    break;
                case "importComplete":
                    Subject.OnImportComplete(new ImportCompleteMessage { Series = _series });
                    break;
                case "rename":
                    Subject.OnRename(_series, new List<RenamedEpisodeFile>());
                    break;
                case "fileDelete":
                    Subject.OnEpisodeFileDelete(new EpisodeDeleteMessage { Series = _series });
                    break;
            }
        }

        [TestCase("download", true, true, "update 1", "check 1 on 5 at Low")]
        [TestCase("importComplete", true, true, "update 1", "check 1 on 5 at Low")]
        [TestCase("rename", true, true, "update 1", "check 1 on 5 at Low")]
        [TestCase("fileDelete", true, true, "update 1")]
        [TestCase("download", true, false, "update 1")]
        [TestCase("download", false, true, "check 1 on 5 at Low")]
        public void should_queue_an_episode_order_check_after_the_library_update(string trigger, bool updateLibrary, bool matchEpisodeOrder, params string[] calls)
        {
            Subject.Definition = new NotificationDefinition { Id = 5, Settings = new PlexServerSettings { Host = "plex", UpdateLibrary = updateLibrary, MatchEpisodeOrder = matchEpisodeOrder } };

            Raise(trigger);
            Raise(trigger);

            _calls.Should().BeEmpty();

            Subject.ProcessQueue();

            _calls.Should().Equal(calls);
        }

        [Test]
        public void should_check_with_the_connection_that_queued_it_when_another_connection_to_the_host_runs_the_queue()
        {
            Subject.Definition = new NotificationDefinition { Id = 5, Settings = new PlexServerSettings { Host = "plex", MatchEpisodeOrder = true } };
            var other = new PlexServer(Mocker.Resolve<IPlexServerService>(), Mocker.Resolve<IPlexTvService>(), Mocker.Resolve<ICacheManager>(), Mocker.Resolve<IManageCommandQueue>(), TestLogger);
            other.Definition = new NotificationDefinition { Id = 6, Settings = new PlexServerSettings { Host = "plex", UpdateLibrary = true } };

            Raise("download");
            other.ProcessQueue();

            _calls.Should().Equal("update 1", "check 1 on 5 at Low");
        }

        [Test]
        public void should_update_a_series_its_connection_asked_to_update_when_another_connection_to_the_host_runs_the_queue()
        {
            Subject.Definition = new NotificationDefinition { Id = 5, Settings = new PlexServerSettings { Host = "plex", UpdateLibrary = true, MatchEpisodeOrder = true } };
            var other = new PlexServer(Mocker.Resolve<IPlexServerService>(), Mocker.Resolve<IPlexTvService>(), Mocker.Resolve<ICacheManager>(), Mocker.Resolve<IManageCommandQueue>(), TestLogger);
            other.Definition = new NotificationDefinition { Id = 6, Settings = new PlexServerSettings { Host = "plex", UpdateLibrary = false } };

            Raise("download");
            other.ProcessQueue();

            _calls.Should().Equal("update 1", "check 1 on 5 at Low");
        }
    }
}
