using System;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Moq;
using NUnit.Framework;
using NzbDrone.Core.Blocklisting;
using NzbDrone.Core.Download;
using NzbDrone.Core.Download.TrackedDownloads;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Core.Profiles.Qualities;
using NzbDrone.Core.Qualities;
using NzbDrone.Core.Queue;
using NzbDrone.SignalR;
using NzbDrone.Test.Common;
using Sonarr.Api.V5.Queue;

namespace NzbDrone.Api.Test.v5.Queue
{
    [TestFixture]
    public class QueueBulkPendingFixture : PendingReleaseTableTest
    {
        private Mock<IDownloadService> _downloadService;

        [SetUp]
        public void Setup()
        {
            _downloadService = new Mock<IDownloadService>();
            _downloadService.Setup(s => s.DownloadReport(It.IsAny<RemoteEpisode>(), null)).Returns(Task.CompletedTask);
        }

        [Test]
        public void should_remove_the_listed_pending_release_with_the_one_it_hides_for_the_same_episode()
        {
            GivenPending(1, "Series.S01E01.1080p.HDTV", Quality.HDTV1080p, 1);
            GivenPending(2, "Series.S01E01.720p.HDTV", Quality.HDTV720p, 1);
            var queue = PendingReleaseService.GetPendingQueue();
            queue.Select(q => q.Title).Should().Equal("Series.S01E01.1080p.HDTV");
            var ids = queue.Select(q => q.Id).ToList();

            Action remove = () => QueueController().RemoveMany(new QueueBulkResource { Ids = ids }, QueueRemovalMethod.RemoveFromClient, QueueBlocklistMethod.DoNotBlocklist);

            remove.Should().NotThrow();
            Table.Should().BeEmpty();
        }

        [Test]
        public void should_remove_a_selected_release_that_a_better_one_hid_before_the_request_with_that_one()
        {
            var id = GivenSelectedThenHidden();

            Action remove = () => QueueController().RemoveMany(new QueueBulkResource { Ids = [id] }, QueueRemovalMethod.RemoveFromClient, QueueBlocklistMethod.DoNotBlocklist);

            remove.Should().NotThrow();
            Table.Select(p => p.Title).Should().Equal("Series.S01E02.1080p.HDTV");
        }

        [Test]
        public void should_remove_by_its_own_request_a_release_that_a_better_one_hid_before_it_with_that_one()
        {
            var id = GivenSelectedThenHidden();

            QueueController().RemoveAction(id, QueueRemovalMethod.RemoveFromClient, QueueBlocklistMethod.DoNotBlocklist);

            Table.Select(p => p.Title).Should().Equal("Series.S01E02.1080p.HDTV");
        }

        [Test]
        public async Task should_blocklist_a_release_once_and_name_an_episode_row_id_the_v5_queue_never_lists()
        {
            GivenPending(1, "Series.S01E01.1080p.HDTV", Quality.HDTV1080p, 1);
            var detailsId = PendingReleaseService.GetPendingQueue().Single().Id;
            var rowId = PendingReleaseService.GetPendingQueueObsolete().Single().Id;
            var blocklistService = new Mock<IBlocklistService>();
            var controller = QueueController(blocklistService.Object);
            controller.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };

            var thrown = Assert.Catch(() => controller.RemoveMany(new QueueBulkResource { Ids = [detailsId, rowId] }, QueueRemovalMethod.RemoveFromClient, QueueBlocklistMethod.BlocklistOnly));
            var (status, message) = await ErrorAnswer.For(thrown);

            blocklistService.Verify(s => s.Block(It.IsAny<RemoteEpisode>(), It.IsAny<string>(), It.IsAny<string>()), Times.Once());
            Table.Should().BeEmpty();
            status.Should().Be(HttpStatusCode.Conflict);
            message.Should().Be($"Couldn't remove:\nQueue item {rowId}: not in the queue");
            ExceptionVerification.ExpectedWarns(1);
        }

        [Test]
        public async Task should_name_a_release_that_left_pending_during_the_bulk_grab_and_not_grab_it()
        {
            GivenPending(1, "Series.S01E01.1080p.HDTV", Quality.HDTV1080p, 1);
            GivenPending(2, "Series.S01E02.1080p.HDTV", Quality.HDTV1080p, 2);
            var queue = PendingReleaseService.GetPendingQueue();
            var first = queue.Single(q => q.Title == "Series.S01E01.1080p.HDTV");
            var second = queue.Single(q => q.Title == "Series.S01E02.1080p.HDTV");

            // Another grab of the second release, as pending release processing makes, lands while the first is grabbed
            _downloadService.Setup(s => s.DownloadReport(first.RemoteEpisode, null))
                            .Returns(() =>
                            {
                                PendingReleaseService.Handle(new EpisodeGrabbedEvent(second.RemoteEpisode));

                                return Task.CompletedTask;
                            });

            var thrown = Assert.CatchAsync(() => new QueueActionController(PendingReleaseService, _downloadService.Object).Grab(new QueueBulkResource { Ids = [first.Id, second.Id] }));
            var (status, message) = await ErrorAnswer.For(thrown);

            _downloadService.Verify(s => s.DownloadReport(It.Is<RemoteEpisode>(r => r.Release.Title == "Series.S01E02.1080p.HDTV"), null), Times.Never());
            status.Should().Be(HttpStatusCode.Conflict);
            message.Should().Be("Couldn't grab:\nSeries.S01E02.1080p.HDTV: no longer pending in the queue");
            ExceptionVerification.ExpectedWarns(1);
        }

        [Test]
        public async Task should_name_a_release_a_better_one_replaced_in_the_queue_during_the_bulk_grab_and_not_grab_it()
        {
            GivenPending(1, "Series.S01E01.1080p.HDTV", Quality.HDTV1080p, 1);
            GivenPending(2, "Series.S01E02.720p.HDTV", Quality.HDTV720p, 2);
            var queue = PendingReleaseService.GetPendingQueue();
            var first = queue.Single(q => q.Title == "Series.S01E01.1080p.HDTV");
            var second = queue.Single(q => q.Title == "Series.S01E02.720p.HDTV");

            // An RSS sync adds a better release for the second one's episode while the first is grabbed
            _downloadService.Setup(s => s.DownloadReport(first.RemoteEpisode, null))
                            .Returns(() =>
                            {
                                GivenPending(3, "Series.S01E02.1080p.HDTV", Quality.HDTV1080p, 2);

                                return Task.CompletedTask;
                            });

            var thrown = Assert.CatchAsync(() => new QueueActionController(PendingReleaseService, _downloadService.Object).Grab(new QueueBulkResource { Ids = [first.Id, second.Id] }));
            var (status, message) = await ErrorAnswer.For(thrown);

            _downloadService.Verify(s => s.DownloadReport(It.Is<RemoteEpisode>(r => r.Release.Title == "Series.S01E02.720p.HDTV"), null), Times.Never());
            status.Should().Be(HttpStatusCode.Conflict);
            message.Should().Be("Couldn't grab:\nSeries.S01E02.720p.HDTV: no longer pending in the queue");
            ExceptionVerification.ExpectedWarns(1);
        }

        private int GivenSelectedThenHidden()
        {
            GivenPending(1, "Series.S01E01.720p.HDTV", Quality.HDTV720p, 1);
            GivenPending(2, "Series.S01E02.1080p.HDTV", Quality.HDTV1080p, 2);
            var id = PendingReleaseService.GetPendingQueue().Single(q => q.Title == "Series.S01E01.720p.HDTV").Id;
            GivenPending(3, "Series.S01E01.1080p.HDTV", Quality.HDTV1080p, 1);
            PendingReleaseService.GetPendingQueue().Select(q => q.Id).Should().NotContain(id);

            return id;
        }

        private QueueController QueueController(IBlocklistService blocklistService = null)
        {
            return new QueueController(Mock.Of<IBroadcastSignalRMessage>(),
                                       Mock.Of<IQueueService>(),
                                       PendingReleaseService,
                                       Mock.Of<IQualityProfileRankService>(),
                                       Mock.Of<ITrackedDownloadService>(),
                                       Mock.Of<IFailedDownloadService>(),
                                       Mock.Of<IIgnoredDownloadService>(),
                                       Mock.Of<IProvideDownloadClient>(),
                                       blocklistService ?? Mock.Of<IBlocklistService>());
        }
    }
}
