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
using NzbDrone.Core.History;
using NzbDrone.Core.Messaging.Events;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Core.Profiles.Qualities;
using NzbDrone.Core.Qualities;
using NzbDrone.Core.Queue;
using NzbDrone.Core.Tv;
using NzbDrone.SignalR;
using NzbDrone.Test.Common;
using Sonarr.Api.V3.Queue;

namespace NzbDrone.Api.Test.v3.Queue
{
    [TestFixture]
    public class QueueBulkActionFixture : TestBase
    {
        private Mock<IPendingReleaseService> _pendingReleaseService;
        private Mock<IDownloadService> _downloadService;
        private Mock<IObsoleteQueueService> _queueService;
        private Mock<ITrackedDownloadService> _trackedDownloadService;
        private Mock<IDownloadClient> _downloadClient;
        private RemoteEpisode _twoEpisodeRelease;
        private RemoteEpisode _otherRelease;
        private List<NzbDrone.Core.Queue.Queue> _queue;
        private List<NzbDrone.Core.Queue.Queue> _details;
        private Mock<IHistoryService> _historyService;
        private Mock<IEventAggregator> _eventAggregator;

        [SetUp]
        public void Setup()
        {
            _pendingReleaseService = new Mock<IPendingReleaseService>();
            _downloadService = new Mock<IDownloadService>();
            _queueService = new Mock<IObsoleteQueueService>();
            _trackedDownloadService = new Mock<ITrackedDownloadService>();
            _downloadClient = new Mock<IDownloadClient>();

            _historyService = new Mock<IHistoryService>();
            _eventAggregator = new Mock<IEventAggregator>();
            _historyService.Setup(h => h.Find(It.IsAny<string>(), EpisodeHistoryEventType.Grabbed)).Returns(new List<EpisodeHistory>());

            _twoEpisodeRelease = Release("Series.S01E01E02.1080p");
            _otherRelease = Release("Series.S01E03.1080p");

            // v3's queue lists a pending release once per episode, its queue details once per release, each built anew
            _queue = new List<NzbDrone.Core.Queue.Queue> { Pending(101, _twoEpisodeRelease), Pending(102, _twoEpisodeRelease), Pending(201, _otherRelease) };
            _details = new List<NzbDrone.Core.Queue.Queue> { Pending(100, Release("Series.S01E01E02.1080p")), Pending(200, Release("Series.S01E03.1080p")) };

            _pendingReleaseService.Setup(s => s.GetPendingQueueObsolete()).Returns(() => _queue.ToList());
            _pendingReleaseService.Setup(s => s.GetPendingQueue()).Returns(() => _details.ToList());
            _pendingReleaseService.Setup(s => s.FindStoredPendingQueueItemObsolete(It.IsAny<int>())).Returns((int id) => _queue.FirstOrDefault(p => p.Id == id));
            _pendingReleaseService.Setup(s => s.FindStoredPendingQueueItem(It.IsAny<int>())).Returns((int id) => _details.FirstOrDefault(p => p.Id == id));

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

            _downloadService.Verify(s => s.DownloadReport(It.Is<RemoteEpisode>(r => r.Release.Title == "Series.S01E01E02.1080p"), null), Times.Once());
        }

        [Test]
        public async Task should_grab_a_release_once_for_all_its_episode_rows_and_name_each_failure()
        {
            _downloadService.Setup(s => s.DownloadReport(_otherRelease, null))
                            .ThrowsAsync(new DownloadClientUnavailableException("All 'Torrent' download clients failed: qBittorrent: Connection refused"));

            var (status, message) = await Answer(() => GrabController().Grab(new QueueBulkResource { Ids = [101, 999, 100, 102, 201] }));

            _downloadService.Verify(s => s.DownloadReport(It.Is<RemoteEpisode>(r => r.Release.Title == "Series.S01E01E02.1080p"), null), Times.Once());
            status.Should().Be(HttpStatusCode.Conflict);
            message.Should().Be("Couldn't grab:\nQueue item 999: not a pending release\nSeries.S01E03.1080p: All 'Torrent' download clients failed: qBittorrent: Connection refused");
            ExceptionVerification.ExpectedWarns(1);
        }

        [Test]
        public async Task should_remove_a_pending_release_once_for_all_its_episode_rows_and_name_each_failure()
        {
            var failing = GivenTrackedDownload(11, "Series.S02E01.1080p");
            var removable = GivenTrackedDownload(12, "Series.S02E02.1080p");
            _downloadClient.Setup(c => c.RemoveItem(failing.DownloadItem, true))
                           .Throws(new DownloadClientException("Failed to remove torrent from qBittorrent"));

            var (status, message) = await Answer(() => Remove(101, 999, 100, 102, 11, 12));

            _pendingReleaseService.Verify(s => s.RemovePendingRelease(_twoEpisodeRelease), Times.Once());
            _pendingReleaseService.Verify(s => s.RemovePendingRelease(It.IsAny<RemoteEpisode>()), Times.Once());
            _downloadClient.Verify(c => c.RemoveItem(removable.DownloadItem, true), Times.Once());
            _trackedDownloadService.Verify(s => s.StopTracking(It.Is<List<string>>(ids => ids.SequenceEqual(new[] { "hash-12" }))), Times.Once());
            status.Should().Be(HttpStatusCode.Conflict);
            message.Should().Be("Couldn't remove:\nQueue item 999: not in the queue\nSeries.S02E01.1080p: Failed to remove torrent from qBittorrent");
            ExceptionVerification.ExpectedWarns(1);
        }

        [Test]
        public async Task should_name_a_release_that_left_pending_during_the_bulk_grab_and_not_grab_it()
        {
            _downloadService.Setup(s => s.DownloadReport(_twoEpisodeRelease, null))
                            .Returns(() =>
                            {
                                GivenLeftPending(201, 200);

                                return Task.CompletedTask;
                            });

            var (status, message) = await Answer(() => GrabController().Grab(new QueueBulkResource { Ids = [101, 201] }));

            _downloadService.Verify(s => s.DownloadReport(_otherRelease, null), Times.Never());
            status.Should().Be(HttpStatusCode.Conflict);
            message.Should().Be("Couldn't grab:\nSeries.S01E03.1080p: no longer pending in the queue");
            ExceptionVerification.ExpectedWarns(1);
        }

        [Test]
        public void should_remove_a_pending_release_by_an_id_the_v3_queue_details_lists()
        {
            QueueController().RemoveAction(200);

            _pendingReleaseService.Verify(s => s.RemovePendingRelease(It.Is<RemoteEpisode>(r => r.Release.Title == "Series.S01E03.1080p")), Times.Once());
        }

        [Test]
        public async Task should_grab_a_release_whose_selected_episode_row_a_better_release_hid_meanwhile()
        {
            // A better pending release for E01, added while the first grab runs, hides the two-episode release's E01 row
            _downloadService.Setup(s => s.DownloadReport(_otherRelease, null))
                            .Returns(() =>
                            {
                                _queue.RemoveAll(p => p.Id == 101);

                                return Task.CompletedTask;
                            });

            await GrabController().Grab(new QueueBulkResource { Ids = [201, 101] });

            _downloadService.Verify(s => s.DownloadReport(_twoEpisodeRelease, null), Times.Once());
        }

        [Test]
        public async Task should_not_remove_a_download_it_cannot_blocklist_and_remove_and_blocklist_the_others()
        {
            var first = GivenTrackedDownload(11, "Series.S01E01.1080p");
            var second = GivenTrackedDownload(12, "Series.S01E02.1080p");
            GivenGrabbed(first);

            var (status, message) = await Answer(() => Remove(true, 11, 12));

            _downloadClient.Verify(c => c.RemoveItem(first.DownloadItem, true), Times.Once());
            _downloadClient.Verify(c => c.RemoveItem(second.DownloadItem, true), Times.Never());
            _eventAggregator.Verify(e => e.PublishEvent(It.Is<DownloadFailedEvent>(f => f.DownloadId == "hash-11")), Times.Once());
            _trackedDownloadService.Verify(s => s.StopTracking(It.Is<List<string>>(ids => ids.SequenceEqual(new[] { "hash-11" }))), Times.Once());
            status.Should().Be(HttpStatusCode.Conflict);
            message.Should().Be("Couldn't remove:\nSeries.S01E02.1080p: Can't blocklist a download Sonarr has no record of grabbing");
            ExceptionVerification.ExpectedWarns(1);
        }

        [Test]
        public async Task should_grab_both_releases_when_two_indexers_give_one_guid_and_title()
        {
            var first = Release("Series.S01E04.1080p", indexerId: 1);
            var second = Release("Series.S01E04.1080p", indexerId: 2);
            _queue.Add(Pending(301, first));
            _queue.Add(Pending(401, second));

            await GrabController().Grab(new QueueBulkResource { Ids = [301, 401] });

            _downloadService.Verify(s => s.DownloadReport(first, null), Times.Once());
            _downloadService.Verify(s => s.DownloadReport(second, null), Times.Once());
        }

        private void GivenLeftPending(int queueId, int detailsId)
        {
            _queue.RemoveAll(p => p.Id == queueId);
            _details.RemoveAll(p => p.Id == detailsId);
        }

        [Test]
        public async Task should_name_a_download_it_cannot_ignore_keep_tracking_it_and_ignore_the_others()
        {
            var known = GivenTrackedDownload(11, "Series.S02E01.1080p");
            GivenTrackedDownload(12, "Series.S02E02.1080p");
            known.RemoteEpisode = new RemoteEpisode { Series = new Series { Id = 1 }, Episodes = new List<Episode>(), ParsedEpisodeInfo = new ParsedEpisodeInfo() };

            var (status, message) = await Answer(() =>
            {
                QueueController().RemoveMany(new QueueBulkResource { Ids = [11, 12] }, removeFromClient: false);

                return Task.CompletedTask;
            });

            _eventAggregator.Verify(e => e.PublishEvent(It.Is<DownloadIgnoredEvent>(i => i.DownloadId == "hash-11")), Times.Once());
            _trackedDownloadService.Verify(s => s.StopTracking(It.Is<List<string>>(ids => ids.SequenceEqual(new[] { "hash-11" }))), Times.Once());
            status.Should().Be(HttpStatusCode.Conflict);
            message.Should().Be("Couldn't remove:\nSeries.S02E02.1080p: Can't ignore a download for an unknown series");
            ExceptionVerification.ExpectedWarns(2);
        }

        [Test]
        public async Task should_refuse_to_ignore_a_single_download_for_an_unknown_series_and_keep_tracking_it()
        {
            GivenTrackedDownload(11, "Series.S02E01.1080p");

            var (status, message) = await Answer(() =>
            {
                QueueController().RemoveAction(11, removeFromClient: false);

                return Task.CompletedTask;
            });

            _trackedDownloadService.Verify(s => s.StopTracking(It.IsAny<string>()), Times.Never());
            status.Should().Be(HttpStatusCode.BadRequest);
            message.Should().Be("BadRequest: Can't ignore a download for an unknown series");
            ExceptionVerification.ExpectedWarns(2);
        }

        private void GivenGrabbed(TrackedDownload download)
        {
            _historyService.Setup(h => h.Find(download.DownloadItem.DownloadId, EpisodeHistoryEventType.Grabbed))
                           .Returns(new List<EpisodeHistory> { new EpisodeHistory { DownloadId = download.DownloadItem.DownloadId, SourceTitle = download.DownloadItem.Title } });
        }

        private static RemoteEpisode Release(string title, int indexerId = 1)
        {
            return new RemoteEpisode { Release = new ReleaseInfo { Guid = $"guid-{title}", Title = title, IndexerId = indexerId } };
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
            return Remove(false, ids);
        }

        private Task Remove(bool blocklist, params int[] ids)
        {
            QueueController().RemoveMany(new QueueBulkResource { Ids = [.. ids] }, removeFromClient: true, blocklist: blocklist);

            return Task.CompletedTask;
        }

        private QueueController QueueController()
        {
            var downloadClientProvider = new Mock<IProvideDownloadClient>();
            downloadClientProvider.Setup(p => p.Find(1)).Returns(_downloadClient.Object);

            var qualityProfileService = new Mock<IQualityProfileService>();
            qualityProfileService.Setup(s => s.GetDefaultProfile(It.IsAny<string>(), It.IsAny<Quality>(), It.IsAny<Quality[]>()))
                                 .Returns(new QualityProfile { Items = [new QualityProfileQualityItem { Quality = Quality.HDTV720p, Allowed = true }] });

            return new QueueController(Mock.Of<IBroadcastSignalRMessage>(),
                                       _queueService.Object,
                                       _pendingReleaseService.Object,
                                       qualityProfileService.Object,
                                       _trackedDownloadService.Object,
                                       new FailedDownloadService(_historyService.Object, _trackedDownloadService.Object, _eventAggregator.Object),
                                       new IgnoredDownloadService(_eventAggregator.Object, TestLogger),
                                       downloadClientProvider.Object,
                                       Mock.Of<IBlocklistService>());
        }
    }
}
