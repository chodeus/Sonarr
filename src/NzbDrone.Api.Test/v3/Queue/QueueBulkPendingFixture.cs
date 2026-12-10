using System.Linq;
using FluentAssertions;
using Moq;
using NUnit.Framework;
using NzbDrone.Core.Blocklisting;
using NzbDrone.Core.Download;
using NzbDrone.Core.Download.TrackedDownloads;
using NzbDrone.Core.Profiles.Qualities;
using NzbDrone.Core.Qualities;
using NzbDrone.Core.Queue;
using NzbDrone.SignalR;
using Sonarr.Api.V3.Queue;

namespace NzbDrone.Api.Test.v3.Queue
{
    [TestFixture]
    public class QueueBulkPendingFixture : PendingReleaseTableTest
    {
        [Test]
        public void should_remove_a_release_by_its_details_id_when_better_releases_hide_all_its_episode_rows()
        {
            GivenPending(1, "Series.S01E01E02.720p.HDTV", Quality.HDTV720p, 1, 2);
            GivenPending(2, "Series.S01E01.1080p.HDTV", Quality.HDTV1080p, 1);
            GivenPending(3, "Series.S01E02.1080p.HDTV", Quality.HDTV1080p, 2);
            PendingReleaseService.GetPendingQueueObsolete().Select(q => q.Title).Should().BeEquivalentTo("Series.S01E01.1080p.HDTV", "Series.S01E02.1080p.HDTV");
            var details = PendingReleaseService.GetPendingQueue().Single(q => q.Title == "Series.S01E01E02.720p.HDTV");

            QueueController().RemoveMany(new QueueBulkResource { Ids = [details.Id] }, removeFromClient: true);

            Table.Select(p => p.Title).Should().BeEquivalentTo("Series.S01E01.1080p.HDTV", "Series.S01E02.1080p.HDTV");
        }

        [Test]
        public void should_remove_a_selected_release_that_a_better_one_hid_before_the_request_with_that_one()
        {
            var id = GivenSelectedThenHidden();

            QueueController().RemoveMany(new QueueBulkResource { Ids = [id] }, removeFromClient: true);

            Table.Select(p => p.Title).Should().Equal("Series.S01E02.1080p.HDTV");
        }

        [Test]
        public void should_remove_by_its_own_request_a_release_that_a_better_one_hid_before_it_with_that_one()
        {
            var id = GivenSelectedThenHidden();

            QueueController().RemoveAction(id);

            Table.Select(p => p.Title).Should().Equal("Series.S01E02.1080p.HDTV");
        }

        private int GivenSelectedThenHidden()
        {
            GivenPending(1, "Series.S01E01.720p.HDTV", Quality.HDTV720p, 1);
            GivenPending(2, "Series.S01E02.1080p.HDTV", Quality.HDTV1080p, 2);
            var id = PendingReleaseService.GetPendingQueueObsolete().Single(q => q.Title == "Series.S01E01.720p.HDTV").Id;
            GivenPending(3, "Series.S01E01.1080p.HDTV", Quality.HDTV1080p, 1);
            PendingReleaseService.GetV3PendingQueue().Select(q => q.Id).Should().NotContain(id);

            return id;
        }

        private QueueController QueueController()
        {
            var qualityProfileService = new Mock<IQualityProfileService>();
            qualityProfileService.Setup(s => s.GetDefaultProfile(It.IsAny<string>(), It.IsAny<Quality>(), It.IsAny<Quality[]>()))
                                 .Returns(new QualityProfile { Items = [new QualityProfileQualityItem { Quality = Quality.HDTV720p, Allowed = true }] });

            return new QueueController(Mock.Of<IBroadcastSignalRMessage>(),
                                       Mock.Of<IObsoleteQueueService>(),
                                       PendingReleaseService,
                                       qualityProfileService.Object,
                                       Mock.Of<ITrackedDownloadService>(),
                                       Mock.Of<IFailedDownloadService>(),
                                       Mock.Of<IIgnoredDownloadService>(),
                                       Mock.Of<IProvideDownloadClient>(),
                                       Mock.Of<IBlocklistService>());
        }
    }
}
