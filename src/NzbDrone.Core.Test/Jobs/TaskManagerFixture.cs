using FluentAssertions;
using NUnit.Framework;
using NzbDrone.Common.Cache;
using NzbDrone.Core.Jobs;
using NzbDrone.Core.Lifecycle;
using NzbDrone.Core.Notifications.Plex.Server;
using NzbDrone.Core.Test.Framework;

namespace NzbDrone.Core.Test.Jobs
{
    [TestFixture]
    public class TaskManagerFixture : DbTest<TaskManager, ScheduledTask>
    {
        [SetUp]
        public void Setup()
        {
            Mocker.SetConstant<ICacheManager>(new CacheManager());
            Mocker.SetConstant<IScheduledTaskRepository>(Mocker.Resolve<ScheduledTaskRepository>());
        }

        [Test]
        public void should_schedule_the_plex_episode_order_check_weekly()
        {
            Subject.Handle(new ApplicationStartedEvent());

            AllStoredModels.Should().ContainSingle(t => t.TypeName == typeof(MatchPlexEpisodeOrdersCommand).FullName)
                .Which.Interval.Should().Be(7 * 24 * 60);
        }
    }
}
