using System.Linq;
using FluentAssertions;
using NUnit.Framework;
using NzbDrone.Common.Cache;
using NzbDrone.Core.Messaging.Commands;
using NzbDrone.Core.Notifications;
using NzbDrone.Core.Notifications.Plex.PlexTv;
using NzbDrone.Core.Notifications.Plex.Server;
using NzbDrone.Core.Test.Framework;
using NzbDrone.Core.Tv;

namespace NzbDrone.Core.Test.NotificationTests.Plex
{
    [TestFixture]
    public class PlexServerCommandQueueFixture : DbTest<PlexServer, CommandModel>
    {
        [SetUp]
        public void Setup()
        {
            Mocker.SetConstant<ICacheManager>(new CacheManager());
            Mocker.SetConstant<ICommandRepository>(Mocker.Resolve<CommandRepository>());
            Mocker.SetConstant<IManageCommandQueue>(Mocker.Resolve<CommandQueueManager>());
        }

        [Test]
        public void should_save_one_queued_episode_order_check_per_series_and_connection()
        {
            var series = new Series { Id = 1, Title = "Series Title" };
            Subject.Definition = new NotificationDefinition { Id = 5, Settings = new PlexServerSettings { Host = "plex", MatchEpisodeOrder = true } };
            var other = new PlexServer(Mocker.Resolve<IPlexServerService>(), Mocker.Resolve<IPlexTvService>(), Mocker.Resolve<ICacheManager>(), Mocker.Resolve<IManageCommandQueue>(), TestLogger);
            other.Definition = new NotificationDefinition { Id = 6, Settings = new PlexServerSettings { Host = "plex", MatchEpisodeOrder = true } };

            Subject.OnDownload(new DownloadMessage { Series = series });
            Subject.ProcessQueue();
            other.OnDownload(new DownloadMessage { Series = series });
            other.ProcessQueue();
            Subject.OnDownload(new DownloadMessage { Series = series });
            Subject.ProcessQueue();

            AllStoredModels.Select(c => c.Body is MatchPlexEpisodeOrderCommand check ? $"check {check.SeriesId} on {check.NotificationId} at {c.Priority} {c.Status}" : c.Name)
                .Should().Equal("check 1 on 5 at Low Queued", "check 1 on 6 at Low Queued");
        }
    }
}
