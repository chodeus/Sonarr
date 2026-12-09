using System;
using System.Collections.Generic;
using System.Linq;
using FluentAssertions;
using Moq;
using NUnit.Framework;
using NzbDrone.Common.Crypto;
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
        private Series _otherSeries;
        private HashSet<int> _unmappedEpisodes;
        private Dictionary<string, int[]> _sceneEpisodes;

        [SetUp]
        public void Setup()
        {
            _unmappedEpisodes = new HashSet<int>();
            _sceneEpisodes = new Dictionary<string, int[]>();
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

            _otherSeries = new Series { Id = 2, Title = "Other", QualityProfile = _series.QualityProfile };

            Mocker.SetConstant<IPendingReleaseRepository>(Mocker.Resolve<PendingReleaseRepository>());

            Mocker.GetMock<ISeriesService>()
                  .Setup(s => s.GetSeries(It.IsAny<IEnumerable<int>>()))
                  .Returns(() => new List<Series> { _series, _otherSeries });

            Mocker.GetMock<IParsingService>()
                  .Setup(s => s.Map(It.IsAny<ParsedEpisodeInfo>(), It.IsAny<Series>()))
                  .Returns((ParsedEpisodeInfo info, Series series) =>
                  {
                      var episodes = _sceneEpisodes.GetValueOrDefault(info.ReleaseTitle, info.EpisodeNumbers)
                                                   .Where(e => !_unmappedEpisodes.Contains(e))
                                                   .Select(e => new Episode { Id = (series.Id * 1000) - 900 + e, SeasonNumber = 1, EpisodeNumber = e })
                                                   .ToList();

                      return new RemoteEpisode { Episodes = episodes };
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

        [TestCaseSource(nameof(MayNotHaveMappedEveryNumber))]
        public void should_keep_a_release_that_may_not_have_mapped_every_number_when_removing_one_for_the_episodes_it_maps(ParsedEpisodeInfo partlyMapped, ParsedEpisodeInfo removed, int[] mappedTo)
        {
            _series.SeriesType = SeriesTypes.Anime;
            _sceneEpisodes["Series.Partly.Mapped.720p.HDTV"] = mappedTo;
            _sceneEpisodes["Series.Removed.1080p.HDTV"] = mappedTo;
            GivenPending("Series.Partly.Mapped.720p.HDTV", partlyMapped, Quality.HDTV720p);
            GivenPending("Series.Removed.1080p.HDTV", removed, Quality.HDTV1080p);

            Subject.RemovePendingRelease(Pending("Series.Removed.1080p.HDTV"));

            AllStoredModels.Select(p => p.Title).Should().Equal("Series.Partly.Mapped.720p.HDTV");
        }

        [TestCaseSource(nameof(MappedToTheSameEpisodes))]
        public void should_remove_releases_mapped_to_the_same_episodes_together_only_when_the_numbers_they_share_agree(SeriesTypes seriesType, ParsedEpisodeInfo removed, ParsedEpisodeInfo other, bool together)
        {
            // As a scene number can: one maps to both episodes
            _series.SeriesType = seriesType;
            _sceneEpisodes["Series.Removed.1080p.HDTV"] = [1, 2];
            _sceneEpisodes["Series.Other.720p.HDTV"] = [1, 2];
            GivenPending("Series.Removed.1080p.HDTV", removed, Quality.HDTV1080p);
            GivenPending("Series.Other.720p.HDTV", other, Quality.HDTV720p);

            Subject.RemovePendingRelease(Pending("Series.Removed.1080p.HDTV"));

            AllStoredModels.Select(p => p.Title).Should().Equal(together ? [] : ["Series.Other.720p.HDTV"]);
        }

        [Test]
        public void should_remove_a_release_that_maps_to_episodes_without_carrying_their_numbers()
        {
            _sceneEpisodes["Series.S01.Part.1.1080p.HDTV"] = [1, 2];
            GivenPending("Series.S01.Part.1.1080p.HDTV", new ParsedEpisodeInfo { SeasonNumbers = [1] }, Quality.HDTV1080p);

            Subject.RemovePendingRelease(Pending("Series.S01.Part.1.1080p.HDTV"));

            AllStoredModels.Should().BeEmpty();
        }

        [Test]
        public void should_keep_a_release_numbered_alike_that_maps_to_another_episode()
        {
            _series.SeriesType = SeriesTypes.Anime;
            _sceneEpisodes["Series.S01E05.030.1080p.HDTV"] = [30];
            GivenPending("Series.S01E05.030.1080p.HDTV", new ParsedEpisodeInfo { SeasonNumbers = [1], EpisodeNumbers = [5], AbsoluteEpisodeNumbers = [30] }, Quality.HDTV1080p);
            GivenPending("Series.S01E05.720p.HDTV", 5, Quality.HDTV720p);

            Subject.RemovePendingRelease(Pending("Series.S01E05.030.1080p.HDTV"));

            AllStoredModels.Select(p => p.Title).Should().Equal("Series.S01E05.720p.HDTV");
        }

        [Test]
        public void should_remove_with_a_daily_release_one_for_its_air_date_whose_episode_no_longer_maps()
        {
            _series.SeriesType = SeriesTypes.Daily;
            _sceneEpisodes["Series.2026.11.30.1080p.HDTV"] = [1];
            GivenPending("Series.2026.11.30.1080p.HDTV", new ParsedEpisodeInfo { AirDate = "2026-11-30" }, Quality.HDTV1080p);
            GivenPending("Series.2026.11.30.720p.HDTV", new ParsedEpisodeInfo { AirDate = "2026-11-30" }, Quality.HDTV720p);

            Subject.RemovePendingRelease(Pending("Series.2026.11.30.1080p.HDTV"));

            AllStoredModels.Should().BeEmpty();
        }

        [Test]
        public void should_list_one_release_for_the_same_episodes_whichever_order_they_map_in()
        {
            GivenSceneSwappedPending();

            Subject.GetPendingQueue().Select(q => q.Title).Should().Equal("Series.S01E01E02.1080p.HDTV");
        }

        [Test]
        public void should_remove_the_releases_for_the_same_episodes_whichever_order_they_map_in()
        {
            GivenSceneSwappedPending();
            GivenPending("Series.S01E03.720p.HDTV", 3, Quality.HDTV720p);

            Subject.RemovePendingRelease(Pending("Series.S01E01E02.1080p.HDTV"));

            AllStoredModels.Select(p => p.Title).Should().Equal("Series.S01E03.720p.HDTV");
        }

        [Test]
        public void should_find_a_release_a_better_one_hides_from_both_queues_by_either_v3_id()
        {
            GivenPending("Series.S01E01.720p.HDTV", 1, Quality.HDTV720p);
            GivenPending("Series.S01E01.1080p.HDTV", 1, Quality.HDTV1080p);
            var id = StoredId("Series.S01E01.720p.HDTV");
            Subject.GetPendingQueue().Concat(Subject.GetPendingQueueObsolete()).Should().OnlyContain(q => q.Title == "Series.S01E01.1080p.HDTV");

            Subject.FindStoredPendingQueueItem(HashConverter.GetHashInt31($"pending-{id}")).Title.Should().Be("Series.S01E01.720p.HDTV");
            Subject.FindStoredPendingQueueItemObsolete(HashConverter.GetHashInt31($"pending-{id}-ep101")).Title.Should().Be("Series.S01E01.720p.HDTV");
        }

        [Test]
        public void should_find_by_its_details_id_only_or_by_an_episode_row_id_only()
        {
            GivenPending("Series.S01E01.720p.HDTV", 1, Quality.HDTV720p);
            var id = StoredId("Series.S01E01.720p.HDTV");

            Subject.FindStoredPendingQueueItem(HashConverter.GetHashInt31($"pending-{id}-ep101")).Should().BeNull();
            Subject.FindStoredPendingQueueItemObsolete(HashConverter.GetHashInt31($"pending-{id}")).Should().BeNull();
        }

        [Test]
        public void should_find_by_its_details_id_a_release_whose_episodes_no_longer_map()
        {
            GivenPending("Series.S01E02.1080p.HDTV", 2, Quality.HDTV1080p);
            _unmappedEpisodes.Add(2);
            Subject.Handle(new ApplicationStartedEvent());
            Subject.GetPendingQueue().Should().BeEmpty();

            Subject.FindStoredPendingQueueItem(HashConverter.GetHashInt31($"pending-{StoredId("Series.S01E02.1080p.HDTV")}")).Title.Should().Be("Series.S01E02.1080p.HDTV");
        }

        [Test]
        public void should_keep_another_series_release_for_the_same_numbers_when_removing_by_queue_id()
        {
            GivenPending("Series.S01E01.720p.HDTV", Episodes(1), Quality.HDTV720p);
            GivenPending("Other.S01E01.720p.HDTV", Episodes(1), Quality.HDTV720p, series: _otherSeries);
            _unmappedEpisodes.Add(1);
            Subject.Handle(new ApplicationStartedEvent());

            Subject.RemovePendingQueueItems(HashConverter.GetHashInt31($"pending-{StoredId("Series.S01E01.720p.HDTV")}"));

            AllStoredModels.Select(p => p.Title).Should().Equal("Other.S01E01.720p.HDTV");
        }

        [Test]
        public void should_not_find_a_fallback_release()
        {
            GivenPending("Series.S01E01.720p.HDTV", Episodes(1), Quality.HDTV720p, PendingReleaseReason.Fallback);

            var id = StoredId("Series.S01E01.720p.HDTV");

            Subject.FindStoredPendingQueueItem(HashConverter.GetHashInt31($"pending-{id}")).Should().BeNull();
            Subject.FindStoredPendingQueueItemObsolete(HashConverter.GetHashInt31($"pending-{id}-ep101")).Should().BeNull();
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

        // As one scene number can, absolute 1 maps to both episodes where a number listed apart is named
        private static IEnumerable<TestCaseData> MayNotHaveMappedEveryNumber()
        {
            yield return new TestCaseData(new ParsedEpisodeInfo { SeasonNumbers = [1], EpisodeNumbers = [1, 2], AbsoluteEpisodeNumbers = [1, 2] }, new ParsedEpisodeInfo { AbsoluteEpisodeNumbers = [1, 2] }, new[] { 1 }).SetArgDisplayNames("fewer episodes");
            yield return new TestCaseData(new ParsedEpisodeInfo { SeasonNumbers = [1], EpisodeNumbers = [1], AbsoluteEpisodeNumbers = [1, 2] }, Episodes(1), new[] { 1, 2 }).SetArgDisplayNames("absolute listed apart");
            yield return new TestCaseData(new ParsedEpisodeInfo { SeasonNumbers = [1], EpisodeNumbers = [1, 2], AbsoluteEpisodeNumbers = [1] }, new ParsedEpisodeInfo { AbsoluteEpisodeNumbers = [1] }, new[] { 1, 2 }).SetArgDisplayNames("episode numbers listed apart");
            yield return new TestCaseData(new ParsedEpisodeInfo { SeasonNumbers = [1], EpisodeNumbers = [1], SpecialAbsoluteEpisodeNumbers = [1, 2] }, Episodes(1), new[] { 1, 2 }).SetArgDisplayNames("special listed apart");
        }

        private static IEnumerable<TestCaseData> MappedToTheSameEpisodes()
        {
            yield return new TestCaseData(SeriesTypes.Anime, new ParsedEpisodeInfo { SeasonNumbers = [1], EpisodeNumbers = [5], AbsoluteEpisodeNumbers = [5] }, Episodes(5), true).SetArgDisplayNames("absolute too");
            yield return new TestCaseData(SeriesTypes.Standard, Episodes(1), Episodes(1, 2), false).SetArgDisplayNames("one scene number, two");
            yield return new TestCaseData(SeriesTypes.Standard, Episodes(1), new ParsedEpisodeInfo { SeasonNumbers = [2], EpisodeNumbers = [1] }, false).SetArgDisplayNames("another season");
            yield return new TestCaseData(SeriesTypes.Anime, new ParsedEpisodeInfo { AbsoluteEpisodeNumbers = [1] }, new ParsedEpisodeInfo { AbsoluteEpisodeNumbers = [1] }, true).SetArgDisplayNames("same absolute");
            yield return new TestCaseData(SeriesTypes.Anime, new ParsedEpisodeInfo { AbsoluteEpisodeNumbers = [1] }, new ParsedEpisodeInfo { AbsoluteEpisodeNumbers = [2] }, false).SetArgDisplayNames("other absolute");
            yield return new TestCaseData(SeriesTypes.Anime, new ParsedEpisodeInfo { SpecialAbsoluteEpisodeNumbers = [5.5m] }, new ParsedEpisodeInfo { SpecialAbsoluteEpisodeNumbers = [5.5m] }, true).SetArgDisplayNames("same special");
            yield return new TestCaseData(SeriesTypes.Anime, new ParsedEpisodeInfo { SpecialAbsoluteEpisodeNumbers = [5.5m] }, new ParsedEpisodeInfo { SpecialAbsoluteEpisodeNumbers = [6.5m] }, false).SetArgDisplayNames("other special");
            yield return new TestCaseData(SeriesTypes.Daily, new ParsedEpisodeInfo { AirDate = "2026-11-30" }, new ParsedEpisodeInfo { AirDate = "2026-11-30" }, true).SetArgDisplayNames("same air date");
            yield return new TestCaseData(SeriesTypes.Daily, new ParsedEpisodeInfo { AirDate = "2026-11-30" }, new ParsedEpisodeInfo { AirDate = "2026-12-01" }, false).SetArgDisplayNames("other air date");
            yield return new TestCaseData(SeriesTypes.Daily, new ParsedEpisodeInfo { AirDate = "2026-11-30", DailyPart = 1 }, new ParsedEpisodeInfo { AirDate = "2026-11-30", DailyPart = 2 }, false).SetArgDisplayNames("other daily part");
            yield return new TestCaseData(SeriesTypes.Standard, new ParsedEpisodeInfo { SeasonNumbers = [1], FullSeason = true }, new ParsedEpisodeInfo { SeasonNumbers = [1], FullSeason = true }, true).SetArgDisplayNames("same season pack");
            yield return new TestCaseData(SeriesTypes.Standard, new ParsedEpisodeInfo { SeasonNumbers = [1], FullSeason = true }, new ParsedEpisodeInfo { SeasonNumbers = [2], FullSeason = true }, false).SetArgDisplayNames("other season pack");
            yield return new TestCaseData(SeriesTypes.Anime, new ParsedEpisodeInfo { AbsoluteEpisodeNumbers = [1] }, Episodes(1), false).SetArgDisplayNames("no numbering in common");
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

        private void GivenPending(string title, ParsedEpisodeInfo episodes, Quality quality, PendingReleaseReason reason = PendingReleaseReason.Delay, Series series = null)
        {
            Db.Insert(new PendingRelease
            {
                SeriesId = (series ?? _series).Id,
                Title = title,
                Reason = reason,
                Added = PublishDate,
                ParsedEpisodeInfo = new ParsedEpisodeInfo
                {
                    SeriesTitle = "Series",
                    ReleaseTitle = title,
                    SeasonNumbers = episodes.SeasonNumbers,
                    EpisodeNumbers = episodes.EpisodeNumbers,
                    AbsoluteEpisodeNumbers = episodes.AbsoluteEpisodeNumbers,
                    SpecialAbsoluteEpisodeNumbers = episodes.SpecialAbsoluteEpisodeNumbers,
                    AirDate = episodes.AirDate,
                    DailyPart = episodes.DailyPart,
                    FullSeason = episodes.FullSeason,
                    Quality = new QualityModel(quality),
                    Languages = [Language.English]
                },
                Release = new ReleaseInfo { Guid = $"guid-{title}", Title = title, Indexer = "Indexer", PublishDate = PublishDate, DownloadProtocol = DownloadProtocol.Torrent }
            });

            Subject.Handle(new ApplicationStartedEvent());
        }

        // Scene numbering can swap two episodes, so a release can map to them in the other order
        private void GivenSceneSwappedPending()
        {
            _sceneEpisodes["Series.S01E01E02.720p.HDTV"] = [2, 1];
            GivenPending("Series.S01E01E02.720p.HDTV", Episodes(1, 2), Quality.HDTV720p);
            GivenPending("Series.S01E01E02.1080p.HDTV", Episodes(1, 2), Quality.HDTV1080p);
        }

        private int StoredId(string title)
        {
            return AllStoredModels.Single(p => p.Title == title).Id;
        }

        private RemoteEpisode Pending(string title)
        {
            return Subject.GetPendingRemoteEpisodes(_series.Id).Single(r => r.Release.Title == title);
        }
    }
}
