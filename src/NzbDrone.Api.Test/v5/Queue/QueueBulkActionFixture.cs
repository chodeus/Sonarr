using System;
using System.Collections.Generic;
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
using NzbDrone.Core.Download.Clients;
using NzbDrone.Core.Download.Pending;
using NzbDrone.Core.Download.TrackedDownloads;
using NzbDrone.Core.Exceptions;
using NzbDrone.Core.History;
using NzbDrone.Core.Messaging.Events;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Core.Profiles.Qualities;
using NzbDrone.Core.Queue;
using NzbDrone.Core.Tv;
using NzbDrone.SignalR;
using NzbDrone.Test.Common;
using Sonarr.Api.V5.Queue;

namespace NzbDrone.Api.Test.v5.Queue
{
    [TestFixture]
    public class QueueBulkActionFixture : TestBase
    {
        private Mock<IPendingReleaseService> _pendingReleaseService;
        private Mock<IDownloadService> _downloadService;
        private Mock<IQueueService> _queueService;
        private Mock<ITrackedDownloadService> _trackedDownloadService;
        private Mock<IProvideDownloadClient> _downloadClientProvider;
        private Mock<IDownloadClient> _downloadClient;
        private List<NzbDrone.Core.Queue.Queue> _pending;
        private Mock<IHistoryService> _historyService;
        private Mock<IEventAggregator> _eventAggregator;

        [SetUp]
        public void Setup()
        {
            _pendingReleaseService = new Mock<IPendingReleaseService>();
            _downloadService = new Mock<IDownloadService>();
            _queueService = new Mock<IQueueService>();
            _trackedDownloadService = new Mock<ITrackedDownloadService>();
            _downloadClientProvider = new Mock<IProvideDownloadClient>();
            _downloadClient = new Mock<IDownloadClient>();
            _pending = new List<NzbDrone.Core.Queue.Queue>();
            _historyService = new Mock<IHistoryService>();
            _eventAggregator = new Mock<IEventAggregator>();
            _historyService.Setup(h => h.Find(It.IsAny<string>(), EpisodeHistoryEventType.Grabbed)).Returns(new List<EpisodeHistory>());

            _pendingReleaseService.Setup(s => s.GetPendingQueue()).Returns(() => _pending.ToList());
            _pendingReleaseService.Setup(s => s.FindPendingQueueItem(It.IsAny<int>())).Returns((int id) => _pending.SingleOrDefault(p => p.Id == id));
            _pendingReleaseService.Setup(s => s.FindStoredPendingQueueItem(It.IsAny<int>())).Returns((int id) => _pending.SingleOrDefault(p => p.Id == id));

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
            ExceptionVerification.ExpectedWarns(1);
        }

        [Test]
        public async Task should_grab_each_release_once_and_the_others_when_an_id_is_not_pending()
        {
            var releases = GivenPendingReleases("Series.S01E01.1080p", "Series.S01E02.1080p");

            var (status, message) = await Answer(() => GrabController().Grab(new QueueBulkResource { Ids = [1, 99, 2, 1] }));

            _downloadService.Verify(s => s.DownloadReport(releases[0].RemoteEpisode, null), Times.Once());
            _downloadService.Verify(s => s.DownloadReport(releases[1].RemoteEpisode, null), Times.Once());
            status.Should().Be(HttpStatusCode.Conflict);
            message.Should().Be("Couldn't grab:\nQueue item 99: not a pending release");
            ExceptionVerification.ExpectedWarns(1);
        }

        [Test]
        public async Task should_remove_every_other_item_when_one_fails_and_stop_tracking_only_the_removed_downloads()
        {
            var pending = GivenPendingReleases("Series.S02E01.1080p");
            var downloads = GivenTrackedDownloads("Series.S01E01.1080p", "Series.S01E02.1080p", "Series.S01E03.1080p");
            _downloadClient.Setup(c => c.RemoveItem(downloads[1].DownloadItem, true))
                           .Throws(new DownloadClientException("Failed to remove torrent from qBittorrent"));

            var (status, message) = await Answer(() => Remove(1, 11, 12, 13));

            _pendingReleaseService.Verify(s => s.RemovePendingRelease(pending[0].RemoteEpisode), Times.Once());
            _downloadClient.Verify(c => c.RemoveItem(downloads[0].DownloadItem, true), Times.Once());
            _downloadClient.Verify(c => c.RemoveItem(downloads[2].DownloadItem, true), Times.Once());
            _trackedDownloadService.Verify(s => s.StopTracking(It.Is<List<string>>(ids => ids.SequenceEqual(new[] { "hash-11", "hash-13" }))), Times.Once());
            status.Should().Be(HttpStatusCode.Conflict);
            message.Should().Be("Couldn't remove:\nSeries.S01E02.1080p: Failed to remove torrent from qBittorrent");
            ExceptionVerification.ExpectedWarns(1);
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
            ExceptionVerification.ExpectedWarns(1);
        }

        [Test]
        public async Task should_not_remove_a_download_it_cannot_blocklist_and_remove_and_blocklist_the_others()
        {
            var downloads = GivenTrackedDownloads("Series.S01E01.1080p", "Series.S01E02.1080p");
            GivenGrabbed(downloads[0]);

            var (status, message) = await Answer(() => Remove(QueueBlocklistMethod.BlocklistAndSearch, 11, 12));

            _downloadClient.Verify(c => c.RemoveItem(downloads[0].DownloadItem, true), Times.Once());
            _downloadClient.Verify(c => c.RemoveItem(downloads[1].DownloadItem, true), Times.Never());
            _eventAggregator.Verify(e => e.PublishEvent(It.Is<DownloadFailedEvent>(f => f.DownloadId == "hash-11")), Times.Once());
            _trackedDownloadService.Verify(s => s.StopTracking(It.Is<List<string>>(ids => ids.SequenceEqual(new[] { "hash-11" }))), Times.Once());
            status.Should().Be(HttpStatusCode.Conflict);
            message.Should().Be("Couldn't remove:\nSeries.S01E02.1080p: Can't blocklist a download Sonarr has no record of grabbing");
            ExceptionVerification.ExpectedWarns(1);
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

            _pending.AddRange(releases);

            return releases;
        }

        [Test]
        public async Task should_name_a_download_it_cannot_ignore_keep_tracking_it_and_ignore_the_others()
        {
            var downloads = GivenTrackedDownloads("Series.S01E01.1080p", "Series.S01E02.1080p");
            downloads[0].RemoteEpisode = KnownSeries();

            var (status, message) = await Answer(() => Remove(QueueRemovalMethod.Ignore, QueueBlocklistMethod.DoNotBlocklist, 11, 12));

            _eventAggregator.Verify(e => e.PublishEvent(It.Is<DownloadIgnoredEvent>(i => i.DownloadId == "hash-11")), Times.Once());
            _trackedDownloadService.Verify(s => s.StopTracking(It.Is<List<string>>(ids => ids.SequenceEqual(new[] { "hash-11" }))), Times.Once());
            status.Should().Be(HttpStatusCode.Conflict);
            message.Should().Be("Couldn't remove:\nSeries.S01E02.1080p: Can't ignore a download for an unknown series");
            ExceptionVerification.ExpectedWarns(2);
        }

        [Test]
        public async Task should_refuse_to_ignore_a_single_download_for_an_unknown_series_and_keep_tracking_it()
        {
            GivenTrackedDownloads("Series.S01E01.1080p");

            var (status, message) = await Answer(() =>
            {
                QueueController().RemoveAction(11, QueueRemovalMethod.Ignore, QueueBlocklistMethod.DoNotBlocklist);

                return Task.CompletedTask;
            });

            _trackedDownloadService.Verify(s => s.StopTracking(It.IsAny<string>()), Times.Never());
            status.Should().Be(HttpStatusCode.BadRequest);
            message.Should().Be("BadRequest: Can't ignore a download for an unknown series");
            ExceptionVerification.ExpectedWarns(2);
        }

        private static RemoteEpisode KnownSeries()
        {
            return new RemoteEpisode { Series = new Series { Id = 1 }, Episodes = new List<Episode>(), ParsedEpisodeInfo = new ParsedEpisodeInfo() };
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

            return downloads;
        }

        private void GivenGrabbed(TrackedDownload download)
        {
            _historyService.Setup(h => h.Find(download.DownloadItem.DownloadId, EpisodeHistoryEventType.Grabbed))
                           .Returns(new List<EpisodeHistory> { new EpisodeHistory { DownloadId = download.DownloadItem.DownloadId, SourceTitle = download.DownloadItem.Title } });
        }

        private QueueActionController GrabController()
        {
            return new QueueActionController(_pendingReleaseService.Object, _downloadService.Object);
        }

        private Task Remove(params int[] ids)
        {
            return Remove(QueueBlocklistMethod.DoNotBlocklist, ids);
        }

        private Task Remove(QueueBlocklistMethod blocklistMethod, params int[] ids)
        {
            return Remove(QueueRemovalMethod.RemoveFromClient, blocklistMethod, ids);
        }

        private Task Remove(QueueRemovalMethod removalMethod, QueueBlocklistMethod blocklistMethod, params int[] ids)
        {
            QueueController().RemoveMany(new QueueBulkResource { Ids = [.. ids] }, removalMethod, blocklistMethod);

            return Task.CompletedTask;
        }

        private QueueController QueueController()
        {
            var controller = new QueueController(Mock.Of<IBroadcastSignalRMessage>(),
                                                 _queueService.Object,
                                                 _pendingReleaseService.Object,
                                                 Mock.Of<IQualityProfileRankService>(),
                                                 _trackedDownloadService.Object,
                                                 new FailedDownloadService(_historyService.Object, _trackedDownloadService.Object, _eventAggregator.Object),
                                                 new IgnoredDownloadService(_eventAggregator.Object, TestLogger),
                                                 _downloadClientProvider.Object,
                                                 Mock.Of<IBlocklistService>());

            controller.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };

            return controller;
        }
    }
}
