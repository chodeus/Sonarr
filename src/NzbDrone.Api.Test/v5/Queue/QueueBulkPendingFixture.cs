using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using NLog;
using NUnit.Framework;
using NzbDrone.Core.Blocklisting;
using NzbDrone.Core.Configuration;
using NzbDrone.Core.CustomFormats;
using NzbDrone.Core.Download;
using NzbDrone.Core.Download.Aggregation;
using NzbDrone.Core.Download.Pending;
using NzbDrone.Core.Download.TrackedDownloads;
using NzbDrone.Core.Indexers;
using NzbDrone.Core.Jobs;
using NzbDrone.Core.Languages;
using NzbDrone.Core.Lifecycle;
using NzbDrone.Core.Messaging.Events;
using NzbDrone.Core.Parser;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Core.Profiles.Delay;
using NzbDrone.Core.Profiles.Qualities;
using NzbDrone.Core.Qualities;
using NzbDrone.Core.Queue;
using NzbDrone.Core.Tv;
using NzbDrone.SignalR;
using NzbDrone.Test.Common;
using Sonarr.Api.V5.Queue;

namespace NzbDrone.Api.Test.v5.Queue
{
    // The real PendingReleaseService behind the queue controllers; its table, series lookup, parser and settings are stubbed
    [TestFixture]
    public class QueueBulkPendingFixture : TestBase
    {
        private List<PendingRelease> _table;
        private Mock<IDownloadService> _downloadService;
        private PendingReleaseService _pendingReleaseService;
        private Series _series;

        [SetUp]
        public void Setup()
        {
            _table = new List<PendingRelease>();
            _series = new Series
            {
                Id = 1,
                Title = "Series",
                QualityProfile = new QualityProfile
                {
                    Items =
                    [
                        new QualityProfileQualityItem { Quality = Quality.HDTV720p, Allowed = true },
                        new QualityProfileQualityItem { Quality = Quality.HDTV1080p, Allowed = true }
                    ]
                }
            };

            var repository = new Mock<IPendingReleaseRepository>();
            repository.Setup(r => r.All()).Returns(() => _table.ToList());
            repository.Setup(r => r.AllBySeriesId(It.IsAny<int>())).Returns((int id) => _table.Where(p => p.SeriesId == id).ToList());
            repository.Setup(r => r.DeleteMany(It.IsAny<IEnumerable<int>>())).Callback((IEnumerable<int> ids) => _table.RemoveAll(p => ids.Contains(p.Id)));
            repository.Setup(r => r.Delete(It.IsAny<PendingRelease>())).Callback((PendingRelease p) => _table.RemoveAll(t => t.Id == p.Id));

            var seriesService = new Mock<ISeriesService>();
            seriesService.Setup(s => s.GetSeries(It.IsAny<IEnumerable<int>>())).Returns(() => new List<Series> { _series });

            var parsingService = new Mock<IParsingService>();
            parsingService.Setup(s => s.Map(It.IsAny<ParsedEpisodeInfo>(), It.IsAny<Series>()))
                          .Returns((ParsedEpisodeInfo info, Series series) => new RemoteEpisode
                          {
                              Episodes = info.EpisodeNumbers.Select(e => new Episode { Id = 100 + e, SeasonNumber = 1, EpisodeNumber = e }).ToList()
                          });

            var delayProfileService = new Mock<IDelayProfileService>();
            delayProfileService.Setup(s => s.AllForTags(It.IsAny<HashSet<int>>())).Returns(new List<DelayProfile> { new DelayProfile() });
            delayProfileService.Setup(s => s.BestForTags(It.IsAny<HashSet<int>>())).Returns(new DelayProfile());

            var taskManager = new Mock<ITaskManager>();
            taskManager.Setup(t => t.GetNextExecution(It.IsAny<Type>())).Returns(DateTime.UtcNow.AddMinutes(15));

            _pendingReleaseService = new PendingReleaseService(Mock.Of<IIndexerStatusService>(),
                                                               repository.Object,
                                                               seriesService.Object,
                                                               parsingService.Object,
                                                               delayProfileService.Object,
                                                               taskManager.Object,
                                                               Mock.Of<IConfigService>(),
                                                               Mock.Of<ICustomFormatCalculationService>(),
                                                               Mock.Of<IRemoteEpisodeAggregationService>(),
                                                               Mock.Of<IDownloadClientFactory>(),
                                                               Mock.Of<IIndexerFactory>(),
                                                               Mock.Of<IEventAggregator>(),
                                                               LogManager.GetLogger(nameof(QueueBulkPendingFixture)));

            _downloadService = new Mock<IDownloadService>();
            _downloadService.Setup(s => s.DownloadReport(It.IsAny<RemoteEpisode>(), null)).Returns(Task.CompletedTask);
        }

        [Test]
        public void should_remove_the_listed_pending_release_with_the_one_it_hides_for_the_same_episode()
        {
            GivenPending(1, "Series.S01E01.1080p.HDTV", 1, Quality.HDTV1080p);
            GivenPending(2, "Series.S01E01.720p.HDTV", 1, Quality.HDTV720p);
            var queue = _pendingReleaseService.GetPendingQueue();
            queue.Select(q => q.Title).Should().Equal("Series.S01E01.1080p.HDTV");
            var ids = queue.Select(q => q.Id).ToList();

            Action remove = () => QueueController().RemoveMany(new QueueBulkResource { Ids = ids }, QueueRemovalMethod.RemoveFromClient, QueueBlocklistMethod.DoNotBlocklist);

            remove.Should().NotThrow();
            _table.Should().BeEmpty();
        }

        [Test]
        public async Task should_name_a_release_that_left_pending_during_the_bulk_grab_and_not_grab_it()
        {
            GivenPending(1, "Series.S01E01.1080p.HDTV", 1, Quality.HDTV1080p);
            GivenPending(2, "Series.S01E02.1080p.HDTV", 2, Quality.HDTV1080p);
            var queue = _pendingReleaseService.GetPendingQueue();
            var first = queue.Single(q => q.Title == "Series.S01E01.1080p.HDTV");
            var second = queue.Single(q => q.Title == "Series.S01E02.1080p.HDTV");

            // Another grab of the second release, as pending release processing makes, lands while the first is grabbed
            _downloadService.Setup(s => s.DownloadReport(first.RemoteEpisode, null))
                            .Returns(() =>
                            {
                                _pendingReleaseService.Handle(new EpisodeGrabbedEvent(second.RemoteEpisode));

                                return Task.CompletedTask;
                            });

            var thrown = Assert.CatchAsync(() => new QueueActionController(_pendingReleaseService, _downloadService.Object).Grab(new QueueBulkResource { Ids = [first.Id, second.Id] }));
            var (status, message) = await ErrorAnswer.For(thrown);

            _downloadService.Verify(s => s.DownloadReport(It.Is<RemoteEpisode>(r => r.Release.Title == "Series.S01E02.1080p.HDTV"), null), Times.Never());
            status.Should().Be(HttpStatusCode.Conflict);
            message.Should().Be("Couldn't grab:\nSeries.S01E02.1080p.HDTV: no longer pending");
            ExceptionVerification.ExpectedWarns(1);
        }

        private void GivenPending(int id, string title, int episodeNumber, Quality quality)
        {
            _table.Add(new PendingRelease
            {
                Id = id,
                SeriesId = 1,
                Title = title,
                Reason = PendingReleaseReason.Delay,
                Added = DateTime.UtcNow,
                ParsedEpisodeInfo = new ParsedEpisodeInfo
                {
                    SeriesTitle = "Series",
                    SeasonNumbers = [1],
                    EpisodeNumbers = [episodeNumber],
                    Quality = new QualityModel(quality),
                    Languages = [Language.English]
                },
                Release = new ReleaseInfo { Guid = $"guid-{id}", Title = title, PublishDate = DateTime.UtcNow, DownloadProtocol = DownloadProtocol.Torrent }
            });

            _pendingReleaseService.Handle(new ApplicationStartedEvent());
        }

        private QueueController QueueController()
        {
            return new QueueController(Mock.Of<IBroadcastSignalRMessage>(),
                                       Mock.Of<IQueueService>(),
                                       _pendingReleaseService,
                                       Mock.Of<IQualityProfileRankService>(),
                                       Mock.Of<ITrackedDownloadService>(),
                                       Mock.Of<IFailedDownloadService>(),
                                       Mock.Of<IIgnoredDownloadService>(),
                                       Mock.Of<IProvideDownloadClient>(),
                                       Mock.Of<IBlocklistService>());
        }
    }
}
