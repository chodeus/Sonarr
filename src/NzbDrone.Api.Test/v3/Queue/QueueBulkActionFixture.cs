using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using NUnit.Framework;
using NzbDrone.Core.Blocklisting;
using NzbDrone.Core.Download;
using NzbDrone.Core.Download.Clients;
using NzbDrone.Core.Download.Pending;
using NzbDrone.Core.Download.TrackedDownloads;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Core.Profiles.Qualities;
using NzbDrone.Core.Qualities;
using NzbDrone.Core.Queue;
using NzbDrone.SignalR;
using Sonarr.Api.V3.Queue;

namespace NzbDrone.Api.Test.v3.Queue
{
    [TestFixture]
    public class QueueBulkActionFixture
    {
        private Mock<IPendingReleaseService> _pendingReleaseService;
        private Mock<IDownloadService> _downloadService;
        private Mock<IObsoleteQueueService> _queueService;
        private Mock<ITrackedDownloadService> _trackedDownloadService;
        private Mock<IDownloadClient> _downloadClient;
        private RemoteEpisode _twoEpisodeRelease;
        private RemoteEpisode _otherRelease;

        [SetUp]
        public void Setup()
        {
            _pendingReleaseService = new Mock<IPendingReleaseService>();
            _downloadService = new Mock<IDownloadService>();
            _queueService = new Mock<IObsoleteQueueService>();
            _trackedDownloadService = new Mock<ITrackedDownloadService>();
            _downloadClient = new Mock<IDownloadClient>();

            _twoEpisodeRelease = new RemoteEpisode { Release = new ReleaseInfo { Title = "Series.S01E01E02.1080p" } };
            _otherRelease = new RemoteEpisode { Release = new ReleaseInfo { Title = "Series.S01E03.1080p" } };

            // v3's queue lists a pending release once per episode, its queue details once per release
            _pendingReleaseService.Setup(s => s.GetPendingQueueObsolete()).Returns(new List<NzbDrone.Core.Queue.Queue>
            {
                Pending(101, _twoEpisodeRelease),
                Pending(102, _twoEpisodeRelease),
                Pending(201, _otherRelease)
            });
            _pendingReleaseService.Setup(s => s.GetPendingQueue()).Returns(new List<NzbDrone.Core.Queue.Queue>
            {
                Pending(100, _twoEpisodeRelease),
                Pending(200, _otherRelease)
            });

            _downloadService.Setup(s => s.DownloadReport(It.IsAny<RemoteEpisode>(), null)).Returns(Task.CompletedTask);
        }

        [Test]
        public async Task should_grab_a_pending_release_by_an_id_the_v3_queue_lists()
        {
            await GrabController().Grab(102);

            _downloadService.Verify(s => s.DownloadReport(_twoEpisodeRelease, null), Times.Once());
        }

        [Test]
        public async Task should_grab_a_pending_release_by_an_id_the_v3_queue_details_lists()
        {
            await GrabController().Grab(100);

            _downloadService.Verify(s => s.DownloadReport(_twoEpisodeRelease, null), Times.Once());
        }

        [Test]
        public async Task should_grab_a_release_once_for_all_its_episode_rows_and_name_each_failure()
        {
            _downloadService.Setup(s => s.DownloadReport(_otherRelease, null))
                            .ThrowsAsync(new DownloadClientUnavailableException("All 'Torrent' download clients failed: qBittorrent: Connection refused"));

            var (status, message) = await Answer(() => GrabController().Grab(new QueueBulkResource { Ids = [101, 999, 102, 201] }));

            _downloadService.Verify(s => s.DownloadReport(_twoEpisodeRelease, null), Times.Once());
            status.Should().Be(HttpStatusCode.Conflict);
            message.Should().Be("Couldn't grab:\nQueue item 999: not a pending release\nSeries.S01E03.1080p: All 'Torrent' download clients failed: qBittorrent: Connection refused");
        }

        [Test]
        public async Task should_remove_a_pending_release_once_for_all_its_episode_rows_and_name_each_failure()
        {
            var failing = GivenTrackedDownload(11, "Series.S02E01.1080p");
            var removable = GivenTrackedDownload(12, "Series.S02E02.1080p");
            _downloadClient.Setup(c => c.RemoveItem(failing.DownloadItem, true))
                           .Throws(new DownloadClientException("Failed to remove torrent from qBittorrent"));

            var (status, message) = await Answer(() => Remove(101, 999, 102, 11, 12));

            _pendingReleaseService.Verify(s => s.RemovePendingQueueItemsObsolete(It.IsAny<int>()), Times.Once());
            _downloadClient.Verify(c => c.RemoveItem(removable.DownloadItem, true), Times.Once());
            _trackedDownloadService.Verify(s => s.StopTracking(It.Is<List<string>>(ids => ids.SequenceEqual(new[] { "hash-12" }))), Times.Once());
            status.Should().Be(HttpStatusCode.Conflict);
            message.Should().Be("Couldn't remove:\nQueue item 999: not in the queue\nSeries.S02E01.1080p: Failed to remove torrent from qBittorrent");
        }

        private static NzbDrone.Core.Queue.Queue Pending(int id, RemoteEpisode remoteEpisode)
        {
            return new NzbDrone.Core.Queue.Queue { Id = id, Title = remoteEpisode.Release.Title, RemoteEpisode = remoteEpisode };
        }

        private static async Task<(HttpStatusCode Status, string Message)> Answer(Func<Task> request)
        {
            try
            {
                await request();
            }
            catch (Exception exception)
            {
                return await ErrorAnswer.For(exception);
            }

            throw new AssertionException("The request succeeded");
        }

        private TrackedDownload GivenTrackedDownload(int queueId, string title)
        {
            var download = new TrackedDownload
            {
                DownloadClient = 1,
                DownloadItem = new DownloadClientItem
                {
                    DownloadId = $"hash-{queueId}",
                    Title = title,
                    DownloadClientInfo = new DownloadClientItemClientInfo { Id = 1, Name = "qBittorrent" }
                }
            };

            _queueService.Setup(s => s.Find(queueId)).Returns(new NzbDrone.Core.Queue.Queue { Id = queueId, DownloadId = download.DownloadItem.DownloadId });
            _trackedDownloadService.Setup(s => s.Find(download.DownloadItem.DownloadId)).Returns(download);

            return download;
        }

        private QueueActionController GrabController()
        {
            return new QueueActionController(_pendingReleaseService.Object, _downloadService.Object);
        }

        private Task Remove(params int[] ids)
        {
            var downloadClientProvider = new Mock<IProvideDownloadClient>();
            downloadClientProvider.Setup(p => p.Find(1)).Returns(_downloadClient.Object);

            var qualityProfileService = new Mock<IQualityProfileService>();
            qualityProfileService.Setup(s => s.GetDefaultProfile(It.IsAny<string>(), It.IsAny<Quality>(), It.IsAny<Quality[]>()))
                                 .Returns(new QualityProfile { Items = [new QualityProfileQualityItem { Quality = Quality.HDTV720p, Allowed = true }] });

            var controller = new QueueController(Mock.Of<IBroadcastSignalRMessage>(),
                                                 _queueService.Object,
                                                 _pendingReleaseService.Object,
                                                 qualityProfileService.Object,
                                                 _trackedDownloadService.Object,
                                                 Mock.Of<IFailedDownloadService>(),
                                                 Mock.Of<IIgnoredDownloadService>(),
                                                 downloadClientProvider.Object,
                                                 Mock.Of<IBlocklistService>());

            controller.RemoveMany(new QueueBulkResource { Ids = [.. ids] }, removeFromClient: true);

            return Task.CompletedTask;
        }
    }
}
