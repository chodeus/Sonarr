using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using NLog;
using NLog.Config;
using NLog.Targets;
using NUnit.Framework;
using NzbDrone.Common.Cache;
using NzbDrone.Core.Download;
using NzbDrone.Core.Download.Clients;
using NzbDrone.Core.Download.History;
using NzbDrone.Core.Download.TrackedDownloads;
using NzbDrone.Core.Indexers;
using NzbDrone.Core.MediaFiles;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Core.Test.Framework;
using NzbDrone.Core.Tv;
using NzbDrone.Test.Common;

namespace NzbDrone.Core.Test.Download.TrackedDownloads
{
    [TestFixture]
    public class MarkAsImportedRetryFixture : CoreTest<DownloadMonitoringService>
    {
        private const string Title = "Series.Title.S01E01.720p.HDTV-Sonarr";

        private Mock<IDownloadClient> _client;
        private DownloadClientItem _item;
        private bool _online;
        private bool _listed;
        private int _markFailures;
        private LogFactory _logFactory;
        private MemoryTarget _logs;

        [SetUp]
        public void Setup()
        {
            Mocker.SetConstant<ICacheManager>(new CacheManager());
            Mocker.SetConstant<ITrackedDownloadService>(Mocker.Resolve<TrackedDownloadService>());

            _logFactory = new LogFactory();
            _logs = new MemoryTarget { Layout = "${level}|${message}" };
            var logConfig = new LoggingConfiguration(_logFactory);
            logConfig.AddRule(LogLevel.Info, LogLevel.Fatal, _logs);
            _logFactory.Configuration = logConfig;

            Mocker.SetConstant<IMarkAsImportedService>(new MarkAsImportedService(Mocker.Resolve<ITrackedDownloadService>(), _logFactory.GetLogger(nameof(MarkAsImportedService))));

            _online = true;
            _listed = true;
            _markFailures = 0;

            _item = new DownloadClientItem
            {
                DownloadId = "HASH1",
                Title = Title,
                Status = DownloadItemStatus.Completed,
                DownloadClientInfo = new DownloadClientItemClientInfo { Id = 1, Name = "Seedbox qBit", Protocol = DownloadProtocol.Torrent, HasPostImportCategory = true }
            };

            _client = GivenClient(1, "Seedbox qBit", () => _online
                ? _listed ? new List<DownloadClientItem> { _item } : new List<DownloadClientItem>()
                : throw new DownloadClientUnavailableException("Seedbox qBit is unreachable"));

            _client.Setup(c => c.MarkItemAsImported(It.IsAny<DownloadClientItem>()))
                   .Callback(() =>
                   {
                       if (_markFailures-- > 0)
                       {
                           throw new DownloadClientException("qBittorrent refused to set category \"tv-imported\"");
                       }
                   });

            var otherClient = GivenClient(2, "Home NAS", () => new List<DownloadClientItem>());

            Mocker.GetMock<IDownloadClientFactory>()
                  .Setup(f => f.DownloadHandlingEnabled(It.IsAny<bool>()))
                  .Returns(new List<IDownloadClient> { _client.Object, otherClient.Object });

            Mocker.GetMock<IProvideDownloadClient>()
                  .Setup(p => p.Get(1))
                  .Returns(_client.Object);

            GivenLatestHistory(DownloadHistoryEventType.DownloadImported);
        }

        [TearDown]
        public void TearDown()
        {
            _logFactory.Dispose();
        }

        private static Mock<IDownloadClient> GivenClient(int id, string name, Func<List<DownloadClientItem>> items)
        {
            var client = new Mock<IDownloadClient>();

            client.SetupGet(c => c.Definition).Returns(new DownloadClientDefinition { Id = id, Name = name, Protocol = DownloadProtocol.Torrent });
            client.Setup(c => c.GetItems()).Returns(() => items());

            return client;
        }

        private void GivenLatestHistory(DownloadHistoryEventType eventType)
        {
            Mocker.GetMock<IDownloadHistoryService>()
                  .Setup(s => s.GetLatestDownloadHistoryItem("HASH1"))
                  .Returns(new DownloadHistory { DownloadId = "HASH1", EventType = eventType });
        }

        private void Refresh()
        {
            Subject.Execute(new RefreshMonitoredDownloadsCommand());
        }

        private void Import()
        {
            var trackedDownload = Mocker.Resolve<ITrackedDownloadService>().Find("HASH1");

            Mocker.Resolve<DownloadEventHub>().Handle(new DownloadCompletedEvent(trackedDownload, new Series(), new List<Episode>(), new List<EpisodeFile>(), null));
        }

        private void VerifyMarked(int times)
        {
            _client.Verify(c => c.MarkItemAsImported(It.Is<DownloadClientItem>(i => i.DownloadId == "HASH1")), Times.Exactly(times));
        }

        private List<string> Logged(string level)
        {
            return _logs.Logs.Where(l => l.StartsWith(level + "|")).ToList();
        }

        [Test]
        public void should_mark_a_download_whose_mark_failed_when_its_client_next_answers()
        {
            _markFailures = 1;
            Refresh();
            Import();

            VerifyMarked(1);
            Logged("Warn").Should().Equal("Warn|Couldn't mark Series.Title.S01E01.720p.HDTV-Sonarr as imported in Seedbox qBit. Sonarr will try again, up to 5 times, as Seedbox qBit answers later refreshes.");

            Refresh();

            VerifyMarked(2);
            Logged("Info").Should().Equal("Info|Marked Series.Title.S01E01.720p.HDTV-Sonarr as imported in Seedbox qBit on retry 1");

            Refresh();

            VerifyMarked(2);
        }

        [Test]
        public void should_stop_after_five_retries_and_say_to_set_the_category_by_hand()
        {
            _markFailures = int.MaxValue;
            Refresh();
            Import();

            for (var i = 0; i < 4; i++)
            {
                Refresh();
            }

            VerifyMarked(5);
            Logged("Warn").Should().HaveCount(5);
            Logged("Warn").Last().Should().Be("Warn|Couldn't mark Series.Title.S01E01.720p.HDTV-Sonarr as imported in Seedbox qBit (retry 4 of 5)");
            Logged("Error").Should().BeEmpty();

            Refresh();

            VerifyMarked(6);
            Logged("Error").Should().Equal("Error|Couldn't mark Series.Title.S01E01.720p.HDTV-Sonarr as imported in Seedbox qBit after 5 retries. Set its post-import category or tags in Seedbox qBit by hand.");

            Refresh();

            VerifyMarked(6);
        }

        [Test]
        public void should_not_retry_while_its_client_does_not_answer()
        {
            _markFailures = 1;
            Refresh();
            Import();

            _online = false;
            Refresh();

            VerifyMarked(1);

            _online = true;
            Refresh();

            VerifyMarked(2);
            Logged("Info").Should().Equal("Info|Marked Series.Title.S01E01.720p.HDTV-Sonarr as imported in Seedbox qBit on retry 1");
            ExceptionVerification.ExpectedWarns(1);
        }

        [Test]
        public void should_forget_a_download_its_client_no_longer_lists()
        {
            _markFailures = int.MaxValue;
            Refresh();
            Import();

            _listed = false;
            Refresh();

            Logged("Info").Should().Equal("Info|Stopped trying to mark Series.Title.S01E01.720p.HDTV-Sonarr as imported in Seedbox qBit: the client no longer lists it");

            _listed = true;
            Refresh();

            VerifyMarked(1);
            Logged("Warn").Should().HaveCount(1);
        }

        [Test]
        public void should_not_mark_a_download_that_was_grabbed_again()
        {
            _markFailures = int.MaxValue;
            Refresh();
            Import();

            ((TrackedDownloadService)Mocker.Resolve<ITrackedDownloadService>()).Handle(new EpisodeGrabbedEvent(new RemoteEpisode()) { DownloadId = "HASH1" });
            GivenLatestHistory(DownloadHistoryEventType.DownloadGrabbed);
            Refresh();

            VerifyMarked(1);
            Logged("Warn").Should().HaveCount(1);
            Logged("Info").Should().Equal("Info|Stopped trying to mark Series.Title.S01E01.720p.HDTV-Sonarr as imported in Seedbox qBit: Sonarr no longer counts it as imported");
        }

        [Test]
        public void should_keep_a_failure_that_another_import_records_while_a_retry_runs()
        {
            var calls = 0;
            _client.Setup(c => c.MarkItemAsImported(It.IsAny<DownloadClientItem>()))
                   .Callback(() =>
                   {
                       var call = ++calls;

                       if (call == 2)
                       {
                           Import();
                       }

                       if (call is 1 or 3)
                       {
                           throw new DownloadClientException("qBittorrent refused to set category \"tv-imported\"");
                       }
                   });

            Refresh();
            Import();
            Refresh();

            VerifyMarked(3);
            Logged("Info").Should().Equal("Info|Marked Series.Title.S01E01.720p.HDTV-Sonarr as imported in Seedbox qBit on retry 1");

            Refresh();

            VerifyMarked(4);
        }

        [Test]
        public void should_not_retry_a_download_from_two_refreshes_at_once_when_the_first_retry_works()
        {
            Task otherRefresh = null;
            var otherRefreshEndedDuringRetry = false;
            var calls = 0;
            _client.Setup(c => c.MarkItemAsImported(It.IsAny<DownloadClientItem>()))
                   .Callback(() =>
                   {
                       var call = ++calls;

                       if (call == 1)
                       {
                           throw new DownloadClientException("qBittorrent refused to set category \"tv-imported\"");
                       }

                       if (call == 2)
                       {
                           otherRefresh = Task.Run(Refresh);
                           otherRefreshEndedDuringRetry = otherRefresh.Wait(5000);
                       }
                   });

            Refresh();
            Import();
            Refresh();
            otherRefresh.Wait(5000).Should().BeTrue();
            otherRefreshEndedDuringRetry.Should().BeTrue();

            VerifyMarked(2);
        }

        [Test]
        public void should_not_retry_a_download_from_two_refreshes_at_once_when_the_first_retry_fails()
        {
            Task otherRefresh = null;
            var otherRefreshEndedDuringRetry = false;
            var calls = 0;
            _client.Setup(c => c.MarkItemAsImported(It.IsAny<DownloadClientItem>()))
                   .Callback(() =>
                   {
                       var call = ++calls;

                       if (call == 2)
                       {
                           otherRefresh = Task.Run(Refresh);
                           otherRefreshEndedDuringRetry = otherRefresh.Wait(5000);
                       }

                       throw new DownloadClientException("qBittorrent refused to set category \"tv-imported\"");
                   });

            Refresh();
            Import();
            Refresh();
            otherRefresh.Wait(5000).Should().BeTrue();
            otherRefreshEndedDuringRetry.Should().BeTrue();

            VerifyMarked(2);
            Logged("Warn").Last().Should().Be("Warn|Couldn't mark Series.Title.S01E01.720p.HDTV-Sonarr as imported in Seedbox qBit (retry 1 of 5)");
        }

        [Test]
        public void should_not_say_set_it_by_hand_when_an_import_marks_it_during_the_last_retry()
        {
            var calls = 0;
            _client.Setup(c => c.MarkItemAsImported(It.IsAny<DownloadClientItem>()))
                   .Callback(() =>
                   {
                       var call = ++calls;

                       if (call == 6)
                       {
                           Import();
                       }

                       if (call <= 6)
                       {
                           throw new DownloadClientException("qBittorrent refused to set category \"tv-imported\"");
                       }
                   });

            Refresh();
            Import();

            for (var i = 0; i < 5; i++)
            {
                Refresh();
            }

            VerifyMarked(7);
            Logged("Warn").Should().HaveCount(5);
            Logged("Error").Should().BeEmpty();

            Refresh();

            VerifyMarked(7);
        }

        [Test]
        public void should_forget_a_download_once_its_client_has_no_post_import_category()
        {
            _markFailures = int.MaxValue;
            Refresh();
            Import();

            _item.DownloadClientInfo.HasPostImportCategory = false;
            Refresh();

            VerifyMarked(1);
            Logged("Info").Should().Equal("Info|Stopped trying to mark Series.Title.S01E01.720p.HDTV-Sonarr as imported in Seedbox qBit: the client has no post-import category or tags now");
        }

        [Test]
        public void should_not_say_it_stopped_trying_when_an_import_records_a_newer_failure_meanwhile()
        {
            var trackedDownloads = new Mock<ITrackedDownloadService>();
            var service = new MarkAsImportedService(trackedDownloads.Object, _logFactory.GetLogger(nameof(MarkAsImportedService)));
            var trackedDownload = new TrackedDownload { DownloadClient = 1, DownloadItem = _item, State = TrackedDownloadState.Imported };
            var finds = 0;
            _markFailures = int.MaxValue;

            trackedDownloads.Setup(t => t.Find("HASH1"))
                            .Callback(() =>
                            {
                                if (finds++ == 0)
                                {
                                    service.Mark(trackedDownload, _client.Object);
                                }
                            })
                            .Returns((TrackedDownload)null);

            service.Mark(trackedDownload, _client.Object);
            service.RetryFailed(_client.Object);

            Logged("Warn").Should().HaveCount(2);
            Logged("Info").Should().BeEmpty();

            service.RetryFailed(_client.Object);

            Logged("Info").Should().Equal("Info|Stopped trying to mark Series.Title.S01E01.720p.HDTV-Sonarr as imported in Seedbox qBit: the client no longer lists it");
        }

        [Test]
        public void should_not_retry_once_a_later_import_marks_it()
        {
            _markFailures = 1;
            Refresh();
            Import();
            Import();
            Refresh();

            VerifyMarked(2);
            Logged("Info").Should().BeEmpty();
        }

        [Test]
        public void should_not_retry_a_client_that_cannot_mark_downloads()
        {
            _client.Setup(c => c.MarkItemAsImported(It.IsAny<DownloadClientItem>()))
                   .Throws(new NotSupportedException("Sabnzbd does not support marking items as imported"));

            Refresh();
            Import();
            Refresh();

            VerifyMarked(1);
            Logged("Warn").Should().BeEmpty();
        }
    }
}
