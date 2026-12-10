using System;
using System.Collections.Generic;
using System.Linq;
using FluentAssertions;
using Moq;
using NLog;
using NUnit.Framework;
using NzbDrone.Core.Configuration;
using NzbDrone.Core.CustomFormats;
using NzbDrone.Core.Download;
using NzbDrone.Core.Download.Aggregation;
using NzbDrone.Core.Download.Pending;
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
using NzbDrone.Core.Tv;
using NzbDrone.Test.Common;

namespace NzbDrone.Api.Test
{
    // The real PendingReleaseService behind the queue controllers; its table, series lookup, parser and settings are stubbed
    public abstract class PendingReleaseTableTest : TestBase
    {
        protected List<PendingRelease> Table { get; private set; }
        protected PendingReleaseService PendingReleaseService { get; private set; }
        private Series _series;

        [SetUp]
        public void PendingReleaseTableSetup()
        {
            Table = new List<PendingRelease>();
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
            repository.Setup(r => r.All()).Returns(() => Table.ToList());
            repository.Setup(r => r.AllBySeriesId(It.IsAny<int>())).Returns((int id) => Table.Where(p => p.SeriesId == id).ToList());
            repository.Setup(r => r.DeleteMany(It.IsAny<IEnumerable<int>>())).Callback((IEnumerable<int> ids) => Table.RemoveAll(p => ids.Contains(p.Id)));
            repository.Setup(r => r.Delete(It.IsAny<PendingRelease>())).Callback((PendingRelease p) => Table.RemoveAll(t => t.Id == p.Id));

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

            PendingReleaseService = new PendingReleaseService(Mock.Of<IIndexerStatusService>(),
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
                                                               LogManager.GetLogger(nameof(PendingReleaseTableTest)));
        }

        protected void GivenPending(int id, string title, Quality quality, params int[] episodeNumbers)
        {
            Table.Add(new PendingRelease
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
                    EpisodeNumbers = episodeNumbers,
                    Quality = new QualityModel(quality),
                    Languages = [Language.English]
                },
                Release = new ReleaseInfo { Guid = $"guid-{id}", Title = title, PublishDate = DateTime.UtcNow, DownloadProtocol = DownloadProtocol.Torrent }
            });

            PendingReleaseService.Handle(new ApplicationStartedEvent());
        }
    }
}
