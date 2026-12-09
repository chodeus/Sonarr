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
using NzbDrone.Core.Exceptions;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Core.Profiles.Qualities;
using NzbDrone.Core.Queue;
using NzbDrone.SignalR;
using Sonarr.Api.V5.Queue;

namespace NzbDrone.Api.Test.v5.Queue
{
    [TestFixture]
    public class QueueBulkActionFixture
    {
        private Mock<IPendingReleaseService> _pendingReleaseService;
        private Mock<IDownloadService> _downloadService;
        private Mock<IQueueService> _queueService;
        private Mock<ITrackedDownloadService> _trackedDownloadService;
        private Mock<IProvideDownloadClient> _downloadClientProvider;
        private Mock<IDownloadClient> _downloadClient;

        [SetUp]
        public void Setup()
        {
            _pendingReleaseService = new Mock<IPendingReleaseService>();
            _downloadService = new Mock<IDownloadService>();
            _queueService = new Mock<IQueueService>();
            _trackedDownloadService = new Mock<ITrackedDownloadService>();
            _downloadClientProvider = new Mock<IProvideDownloadClient>();
            _downloadClient = new Mock<IDownloadClient>();

            _downloadService.Setup(s => s.DownloadReport(It.IsAny<RemoteEpisode>(), null)).Returns(Task.CompletedTask);
            _downloadClientProvider.Setup(p => p.Find(1)).Returns(_downloadClient.Object);
        }

        [Test]
        public async Task should_grab_every_other_release_when_one_fails_and_name_it()
        {
            var releases = GivenPendingReleases("Series.S01E01.1080p", "Series.S01E02.1080p", "Series.S01E03.1080p");
            _downloadService.Setup(s => s.DownloadReport(releases[1].RemoteEpisode, null))
                            .ThrowsAsync(new ReleaseUnavailableException(releases[1].RemoteEpisode.Release, "Indexer answered 404"));

            var (status, message) = await Answer(() => GrabController().Grab(new QueueBulkResource { Ids = [1, 2, 3] }));

            _downloadService.Verify(s => s.DownloadReport(releases[0].RemoteEpisode, null), Times.Once());
            _downloadService.Verify(s => s.DownloadReport(releases[2].RemoteEpisode, null), Times.Once());
            status.Should().Be(HttpStatusCode.Conflict);
            message.Should().Be("Couldn't grab:\nSeries.S01E02.1080p: Getting release from indexer failed: Indexer answered 404");
        }

        [Test]
        public async Task should_grab_the_others_when_an_id_is_not_pending()
        {
            var releases = GivenPendingReleases("Series.S01E01.1080p", "Series.S01E02.1080p");

            var (status, message) = await Answer(() => GrabController().Grab(new QueueBulkResource { Ids = [1, 99, 2] }));

            _downloadService.Verify(s => s.DownloadReport(releases[0].RemoteEpisode, null), Times.Once());
            _downloadService.Verify(s => s.DownloadReport(releases[1].RemoteEpisode, null), Times.Once());
            status.Should().Be(HttpStatusCode.Conflict);
            message.Should().Be("Couldn't grab:\nQueue item 99: not a pending release");
        }

        [Test]
        public async Task should_remove_every_other_download_when_one_fails_and_stop_tracking_only_those()
        {
            var downloads = GivenTrackedDownloads("Series.S01E01.1080p", "Series.S01E02.1080p", "Series.S01E03.1080p");
            _downloadClient.Setup(c => c.RemoveItem(downloads[1].DownloadItem, true))
                           .Throws(new DownloadClientException("Failed to remove torrent from qBittorrent"));

            var (status, message) = await Answer(() => Remove(11, 12, 13));

            _downloadClient.Verify(c => c.RemoveItem(downloads[0].DownloadItem, true), Times.Once());
            _downloadClient.Verify(c => c.RemoveItem(downloads[2].DownloadItem, true), Times.Once());
            _trackedDownloadService.Verify(s => s.StopTracking(It.Is<List<string>>(ids => ids.SequenceEqual(new[] { "hash-11", "hash-13" }))), Times.Once());
            status.Should().Be(HttpStatusCode.Conflict);
            message.Should().Be("Couldn't remove:\nSeries.S01E02.1080p: Failed to remove torrent from qBittorrent");
        }

        [Test]
        public async Task should_name_an_id_not_in_the_queue_and_a_download_whose_client_is_unavailable()
        {
            GivenTrackedDownloads("Series.S01E01.1080p");
            _downloadClientProvider.Setup(p => p.Find(1)).Returns((IDownloadClient)null);

            var (status, message) = await Answer(() => Remove(99, 11));

            _trackedDownloadService.Verify(s => s.StopTracking(It.Is<List<string>>(ids => ids.Count == 0)), Times.Once());
            status.Should().Be(HttpStatusCode.Conflict);
            message.Should().Be("Couldn't remove:\nQueue item 99: not in the queue\nSeries.S01E01.1080p: Download client qBittorrent is disabled, deleted or has invalid settings");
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

        private List<NzbDrone.Core.Queue.Queue> GivenPendingReleases(params string[] titles)
        {
            var releases = new List<NzbDrone.Core.Queue.Queue>();

            for (var i = 0; i < titles.Length; i++)
            {
                var remoteEpisode = new RemoteEpisode { Release = new ReleaseInfo { Title = titles[i] } };
                releases.Add(new NzbDrone.Core.Queue.Queue { Id = i + 1, Title = titles[i], RemoteEpisode = remoteEpisode });
            }

            _pendingReleaseService.Setup(s => s.GetPendingQueue()).Returns(releases);

            return releases;
        }

        private List<TrackedDownload> GivenTrackedDownloads(params string[] titles)
        {
            var downloads = new List<TrackedDownload>();

            for (var i = 0; i < titles.Length; i++)
            {
                var queueId = 11 + i;
                var download = new TrackedDownload
                {
                    DownloadClient = 1,
                    DownloadItem = new DownloadClientItem
                    {
                        DownloadId = $"hash-{queueId}",
                        Title = titles[i],
                        DownloadClientInfo = new DownloadClientItemClientInfo { Id = 1, Name = "qBittorrent" }
                    }
                };

                _queueService.Setup(s => s.Find(queueId)).Returns(new NzbDrone.Core.Queue.Queue { Id = queueId, DownloadId = download.DownloadItem.DownloadId });
                _trackedDownloadService.Setup(s => s.Find(download.DownloadItem.DownloadId)).Returns(download);
                downloads.Add(download);
            }

            _pendingReleaseService.Setup(s => s.GetPendingQueue()).Returns(new List<NzbDrone.Core.Queue.Queue>());

            return downloads;
        }

        private QueueActionController GrabController()
        {
            return new QueueActionController(_pendingReleaseService.Object, _downloadService.Object);
        }

        private Task Remove(params int[] ids)
        {
            var controller = new QueueController(Mock.Of<IBroadcastSignalRMessage>(),
                                                 _queueService.Object,
                                                 _pendingReleaseService.Object,
                                                 Mock.Of<IQualityProfileRankService>(),
                                                 _trackedDownloadService.Object,
                                                 Mock.Of<IFailedDownloadService>(),
                                                 Mock.Of<IIgnoredDownloadService>(),
                                                 _downloadClientProvider.Object,
                                                 Mock.Of<IBlocklistService>());

            controller.RemoveMany(new QueueBulkResource { Ids = [.. ids] }, QueueRemovalMethod.RemoveFromClient, QueueBlocklistMethod.DoNotBlocklist);

            return Task.CompletedTask;
        }
    }
}
