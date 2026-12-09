using System;
using System.Collections.Generic;
using System.Linq;
using FluentAssertions;
using Moq;
using NUnit.Framework;
using NzbDrone.Core.Download.Pending;
using NzbDrone.Core.Indexers;
using NzbDrone.Core.Jobs;
using NzbDrone.Core.Languages;
using NzbDrone.Core.Lifecycle;
using NzbDrone.Core.Parser;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Core.Profiles.Delay;
using NzbDrone.Core.Profiles.Qualities;
using NzbDrone.Core.Qualities;
using NzbDrone.Core.Test.Framework;
using NzbDrone.Core.Tv;

namespace NzbDrone.Core.Test.Download.Pending.PendingReleaseServiceTests
{
    [TestFixture]
    public class RemovePendingReleaseFixture : DbTest<PendingReleaseService, PendingRelease>
    {
        private static readonly DateTime PublishDate = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);

        private Series _series;
        private HashSet<int> _unmappedEpisodes;

        [SetUp]
        public void Setup()
        {
            _unmappedEpisodes = new HashSet<int>();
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

            Mocker.SetConstant<IPendingReleaseRepository>(Mocker.Resolve<PendingReleaseRepository>());

            Mocker.GetMock<ISeriesService>()
                  .Setup(s => s.GetSeries(It.IsAny<IEnumerable<int>>()))
                  .Returns(() => new List<Series> { _series });

            Mocker.GetMock<IParsingService>()
                  .Setup(s => s.Map(It.IsAny<ParsedEpisodeInfo>(), It.IsAny<Series>()))
                  .Returns((ParsedEpisodeInfo info, Series series) => new RemoteEpisode
                  {
                      Episodes = info.EpisodeNumbers.Where(e => !_unmappedEpisodes.Contains(e))
                                                    .Select(e => new Episode { Id = 100 + e, SeasonNumber = 1, EpisodeNumber = e })
                                                    .ToList()
                  });

            Mocker.GetMock<IDelayProfileService>()
                  .Setup(s => s.AllForTags(It.IsAny<HashSet<int>>()))
                  .Returns(new List<DelayProfile> { new DelayProfile() });

            Mocker.GetMock<IDelayProfileService>()
                  .Setup(s => s.BestForTags(It.IsAny<HashSet<int>>()))
                  .Returns(new DelayProfile());

            Mocker.GetMock<ITaskManager>()
                  .Setup(t => t.GetNextExecution(It.IsAny<Type>()))
                  .Returns(PublishDate.AddMinutes(15));
        }

        [Test]
        public void should_remove_a_release_a_better_one_hides_from_the_v3_queue_with_the_others_for_its_episode_and_keep_the_rest()
        {
            GivenPending("Series.S01E01.1080p.HDTV", 1, Quality.HDTV1080p);
            GivenPending("Series.S01E01.720p.HDTV", 1, Quality.HDTV720p);
            GivenPending("Series.S01E02.720p.HDTV", 2, Quality.HDTV720p);
            var hidden = Pending("Series.S01E01.720p.HDTV");
            Subject.GetPendingQueueObsolete().Select(q => q.Title).Should().BeEquivalentTo("Series.S01E01.1080p.HDTV", "Series.S01E02.720p.HDTV");

            Subject.RemovePendingRelease(hidden);

            AllStoredModels.Select(p => p.Title).Should().Equal("Series.S01E02.720p.HDTV");
        }

        [Test]
        public void should_list_only_the_best_release_for_each_set_of_episodes_in_the_queue()
        {
            GivenPending("Series.S01E01.720p.HDTV", 1, Quality.HDTV720p);
            GivenPending("Series.S01E01.1080p.HDTV", 1, Quality.HDTV1080p);
            GivenPending("Series.S01E01E02.720p.HDTV", Episodes(1, 2), Quality.HDTV720p);

            Subject.GetPendingQueue().Select(q => q.Title).Should().BeEquivalentTo("Series.S01E01.1080p.HDTV", "Series.S01E01E02.720p.HDTV");
        }

        [TestCaseSource(nameof(OtherEpisodesWithoutEpisodeNumbers))]
        public void should_keep_the_releases_for_other_episodes_when_neither_has_season_or_episode_numbers(SeriesTypes seriesType, ParsedEpisodeInfo removed, ParsedEpisodeInfo kept)
        {
            _series.SeriesType = seriesType;
            GivenPending("Removed.1080p", removed, Quality.HDTV1080p);
            GivenPending("Removed.720p", removed, Quality.HDTV720p);
            GivenPending("Kept.1080p", kept, Quality.HDTV1080p);

            Subject.RemovePendingRelease(Pending("Removed.1080p"));

            AllStoredModels.Select(p => p.Title).Should().Equal("Kept.1080p");
        }

        [Test]
        public void should_remove_a_release_whose_episodes_no_longer_map_after_the_pending_releases_reload()
        {
            GivenPending("Series.S01E01.1080p.HDTV", 1, Quality.HDTV1080p);
            GivenPending("Series.S01E02.1080p.HDTV", 2, Quality.HDTV1080p);
            var selected = Pending("Series.S01E02.1080p.HDTV");
            _unmappedEpisodes.Add(2);
            Subject.Handle(new ApplicationStartedEvent());
            Subject.GetPendingQueue().Select(q => q.Title).Should().Equal("Series.S01E01.1080p.HDTV");

            Subject.RemovePendingRelease(selected);

            AllStoredModels.Select(p => p.Title).Should().Equal("Series.S01E01.1080p.HDTV");
        }

        [Test]
        public void should_remove_nothing_more_for_a_release_an_earlier_remove_took_with_it()
        {
            GivenPending("Series.S01E01.1080p.HDTV", 1, Quality.HDTV1080p);
            GivenPending("Series.S01E01.720p.HDTV", 1, Quality.HDTV720p);
            GivenPending("Series.S01E02.720p.HDTV", 2, Quality.HDTV720p);
            var first = Pending("Series.S01E01.1080p.HDTV");
            var second = Pending("Series.S01E01.720p.HDTV");
            Subject.RemovePendingRelease(first);

            Subject.RemovePendingRelease(second);

            AllStoredModels.Select(p => p.Title).Should().Equal("Series.S01E02.720p.HDTV");
        }

        private static IEnumerable<TestCaseData> OtherEpisodesWithoutEpisodeNumbers()
        {
            yield return new TestCaseData(SeriesTypes.Anime, new ParsedEpisodeInfo { AbsoluteEpisodeNumbers = [5] }, new ParsedEpisodeInfo { AbsoluteEpisodeNumbers = [6] }).SetArgDisplayNames("anime");
            yield return new TestCaseData(SeriesTypes.Anime, new ParsedEpisodeInfo { SpecialAbsoluteEpisodeNumbers = [5.5m] }, new ParsedEpisodeInfo { SpecialAbsoluteEpisodeNumbers = [6.5m] }).SetArgDisplayNames("special");
            yield return new TestCaseData(SeriesTypes.Daily, new ParsedEpisodeInfo { AirDate = "2026-11-30" }, new ParsedEpisodeInfo { AirDate = "2026-12-01" }).SetArgDisplayNames("daily");
            yield return new TestCaseData(SeriesTypes.Daily, new ParsedEpisodeInfo { AirDate = "2026-11-30", DailyPart = 1 }, new ParsedEpisodeInfo { AirDate = "2026-11-30", DailyPart = 2 }).SetArgDisplayNames("daily part");
        }

        private static ParsedEpisodeInfo Episodes(params int[] episodeNumbers)
        {
            return new ParsedEpisodeInfo { SeasonNumbers = [1], EpisodeNumbers = episodeNumbers };
        }

        private void GivenPending(string title, int episodeNumber, Quality quality)
        {
            GivenPending(title, Episodes(episodeNumber), quality);
        }

        private void GivenPending(string title, ParsedEpisodeInfo episodes, Quality quality)
        {
            Db.Insert(new PendingRelease
            {
                SeriesId = _series.Id,
                Title = title,
                Reason = PendingReleaseReason.Delay,
                Added = PublishDate,
                ParsedEpisodeInfo = new ParsedEpisodeInfo
                {
                    SeriesTitle = "Series",
                    SeasonNumbers = episodes.SeasonNumbers,
                    EpisodeNumbers = episodes.EpisodeNumbers,
                    AbsoluteEpisodeNumbers = episodes.AbsoluteEpisodeNumbers,
                    SpecialAbsoluteEpisodeNumbers = episodes.SpecialAbsoluteEpisodeNumbers,
                    AirDate = episodes.AirDate,
                    DailyPart = episodes.DailyPart,
                    Quality = new QualityModel(quality),
                    Languages = [Language.English]
                },
                Release = new ReleaseInfo { Guid = $"guid-{title}", Title = title, Indexer = "Indexer", PublishDate = PublishDate, DownloadProtocol = DownloadProtocol.Torrent }
            });

            Subject.Handle(new ApplicationStartedEvent());
        }

        private RemoteEpisode Pending(string title)
        {
            return Subject.GetPendingRemoteEpisodes(_series.Id).Single(r => r.Release.Title == title);
        }
    }
}
