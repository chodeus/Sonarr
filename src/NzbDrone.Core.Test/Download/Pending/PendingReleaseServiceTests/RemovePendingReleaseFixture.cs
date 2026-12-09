using System;
using System.Collections.Generic;
using System.Linq;
using FluentAssertions;
using Moq;
using NUnit.Framework;
using NzbDrone.Common.Crypto;
using NzbDrone.Core.DataAugmentation.Scene;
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
        private Dictionary<string, Episode[]> _mappedTo;

        [SetUp]
        public void Setup()
        {
            _unmappedEpisodes = new HashSet<int>();
            _mappedTo = new Dictionary<string, Episode[]>();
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
                  .Returns((ParsedEpisodeInfo info, Series series) => new RemoteEpisode
                  {
                      MappedSeasonNumber = info.SeasonNumbers.Cast<int?>().FirstOrDefault(),
                      Episodes = _mappedTo.TryGetValue(info.ReleaseTitle, out var mapped)
                          ? mapped.ToList()
                          : info.EpisodeNumbers.Where(e => !_unmappedEpisodes.Contains(e))
                                               .Select(e => new Episode { Id = (series.Id * 1000) - 900 + e, SeasonNumber = 1, EpisodeNumber = e, AbsoluteEpisodeNumber = e })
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

        [TestCaseSource(nameof(NumberOnNoEpisode))]
        public void should_keep_a_release_with_a_number_none_of_its_episodes_carries_apart_from_one_mapped_to_the_same_episodes(SeriesTypes seriesType, ParsedEpisodeInfo partlyMapped, ParsedEpisodeInfo removed, Episode[] mappedTo)
        {
            _series.SeriesType = seriesType;
            _mappedTo["Series.Partly.Mapped.720p.HDTV"] = mappedTo;
            _mappedTo["Series.Removed.1080p.HDTV"] = mappedTo;
            GivenPending("Series.Partly.Mapped.720p.HDTV", partlyMapped, Quality.HDTV720p);
            GivenPending("Series.Removed.1080p.HDTV", removed, Quality.HDTV1080p);

            Subject.RemovePendingRelease(Pending("Series.Removed.1080p.HDTV"));

            AllStoredModels.Select(p => p.Title).Should().Equal("Series.Partly.Mapped.720p.HDTV");
        }

        [TestCaseSource(nameof(EveryNumberOnTheSameEpisodes))]
        public void should_remove_releases_together_when_every_number_of_each_is_on_the_same_episodes(SeriesTypes seriesType, ParsedEpisodeInfo removed, ParsedEpisodeInfo other, Episode[] mappedTo)
        {
            _series.SeriesType = seriesType;
            _mappedTo["Series.Removed.1080p.HDTV"] = mappedTo;
            _mappedTo["Series.Other.720p.HDTV"] = mappedTo;
            GivenPending("Series.Removed.1080p.HDTV", removed, Quality.HDTV1080p);
            GivenPending("Series.Other.720p.HDTV", other, Quality.HDTV720p);

            Subject.RemovePendingRelease(Pending("Series.Removed.1080p.HDTV"));

            AllStoredModels.Should().BeEmpty();
        }

        [Test]
        public void should_keep_a_release_whose_number_maps_to_nothing_in_its_aliased_season_apart_from_one_mapped_to_the_same_episodes()
        {
            GivenRealParserWithASeasonAlias();
            GivenPending("Series.Alias.S01E01E02.720p.HDTV", Episodes(1, 2), Quality.HDTV720p);
            GivenPending("Series.Alias.S01E01.1080p.HDTV", Episodes(1), Quality.HDTV1080p);

            Subject.RemovePendingRelease(Pending("Series.Alias.S01E01.1080p.HDTV"));

            AllStoredModels.Select(p => p.Title).Should().Equal("Series.Alias.S01E01E02.720p.HDTV");
        }

        [Test]
        public void should_remove_with_a_release_mapped_through_a_season_alias_one_numbered_by_the_same_episodes()
        {
            GivenRealParserWithASeasonAlias();
            GivenPending("Series.Alias.S01E01.1080p.HDTV", Episodes(1), Quality.HDTV1080p);
            GivenPending("Series.S01E01E02.720p.HDTV", Episodes(1, 2), Quality.HDTV720p);

            Subject.RemovePendingRelease(Pending("Series.Alias.S01E01.1080p.HDTV"));

            AllStoredModels.Should().BeEmpty();
        }

        [Test]
        public void should_keep_a_season_absolute_release_whose_number_maps_to_nothing_apart_from_one_mapped_to_the_same_episodes()
        {
            GivenRealParserWithASharedSceneEpisode();
            GivenPending("Series.S02.010-011.720p.HDTV", new ParsedEpisodeInfo { SeasonNumbers = [2], AbsoluteEpisodeNumbers = [10, 11] }, Quality.HDTV720p);
            GivenPending("Series.S02E05E06.1080p.HDTV", new ParsedEpisodeInfo { SeasonNumbers = [2], EpisodeNumbers = [5, 6] }, Quality.HDTV1080p);

            Subject.RemovePendingRelease(Pending("Series.S02E05E06.1080p.HDTV"));

            AllStoredModels.Select(p => p.Title).Should().Equal("Series.S02.010-011.720p.HDTV");
        }

        [Test]
        public void should_keep_a_multi_season_pack_whose_aliased_season_maps_to_nothing_apart_from_a_pack_of_the_same_episodes()
        {
            GivenRealParserWithAPackAlias();
            GivenPending("Series.Alias.S01-S02.720p.HDTV", new ParsedEpisodeInfo { SeasonNumbers = [1, 2], FullSeason = true }, Quality.HDTV720p);
            GivenPending("Series.Alias.S01.1080p.HDTV", new ParsedEpisodeInfo { SeasonNumbers = [1], FullSeason = true }, Quality.HDTV1080p);

            Subject.RemovePendingRelease(Pending("Series.Alias.S01.1080p.HDTV"));

            AllStoredModels.Select(p => p.Title).Should().Equal("Series.Alias.S01-S02.720p.HDTV");
        }

        [Test]
        public void should_remove_a_release_that_maps_to_episodes_without_carrying_their_numbers()
        {
            _mappedTo["Series.S01.Part.1.1080p.HDTV"] = [MappedEpisode(1), MappedEpisode(2)];
            GivenPending("Series.S01.Part.1.1080p.HDTV", new ParsedEpisodeInfo { SeasonNumbers = [1] }, Quality.HDTV1080p);

            Subject.RemovePendingRelease(Pending("Series.S01.Part.1.1080p.HDTV"));

            AllStoredModels.Should().BeEmpty();
        }

        [Test]
        public void should_keep_a_release_numbered_alike_that_maps_to_another_episode()
        {
            _series.SeriesType = SeriesTypes.Anime;
            _mappedTo["Series.S01E05.030.1080p.HDTV"] = [MappedEpisode(5, absolute: 30, seasonNumber: 2)];
            GivenPending("Series.S01E05.030.1080p.HDTV", new ParsedEpisodeInfo { SeasonNumbers = [1], EpisodeNumbers = [5], AbsoluteEpisodeNumbers = [30] }, Quality.HDTV1080p);
            GivenPending("Series.S01E05.720p.HDTV", 5, Quality.HDTV720p);

            Subject.RemovePendingRelease(Pending("Series.S01E05.030.1080p.HDTV"));

            AllStoredModels.Select(p => p.Title).Should().Equal("Series.S01E05.720p.HDTV");
        }

        [Test]
        public void should_remove_with_a_daily_release_one_for_its_air_date_whose_episode_no_longer_maps()
        {
            _series.SeriesType = SeriesTypes.Daily;
            _mappedTo["Series.2026.11.30.1080p.HDTV"] = [MappedEpisode(1, airDate: "2026-11-30")];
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
        public void should_list_one_release_for_the_same_episodes_when_one_maps_an_episode_twice()
        {
            GivenTwiceMappedPending();

            Subject.GetPendingQueue().Select(q => q.Title).Should().Equal("Series.S01E01E02.1080p.HDTV");
        }

        [Test]
        public void should_remove_the_releases_for_the_same_episodes_when_one_maps_an_episode_twice()
        {
            GivenTwiceMappedPending();
            GivenPending("Series.S01E03.720p.HDTV", 3, Quality.HDTV720p);

            Subject.RemovePendingRelease(Pending("Series.S01E01E02.1080p.HDTV"));

            AllStoredModels.Select(p => p.Title).Should().Equal("Series.S01E03.720p.HDTV");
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

        private static IEnumerable<TestCaseData> NumberOnNoEpisode()
        {
            yield return new TestCaseData(SeriesTypes.Anime, new ParsedEpisodeInfo { SeasonNumbers = [1], EpisodeNumbers = [1, 2], AbsoluteEpisodeNumbers = [10, 11] }, Episodes(1, 2), new[] { MappedEpisode(1, absolute: 10), MappedEpisode(2, absolute: 10) }).SetArgDisplayNames("absolute");
            yield return new TestCaseData(SeriesTypes.Anime, new ParsedEpisodeInfo { SeasonNumbers = [1], EpisodeNumbers = [1], SpecialAbsoluteEpisodeNumbers = [1.5m] }, Episodes(1), new[] { MappedEpisode(1) }).SetArgDisplayNames("special");
            yield return new TestCaseData(SeriesTypes.Daily, new ParsedEpisodeInfo { AirDate = "2026-11-30" }, new ParsedEpisodeInfo { AirDate = "2026-12-01" }, new[] { MappedEpisode(1, airDate: "2026-12-01") }).SetArgDisplayNames("air date");
            yield return new TestCaseData(SeriesTypes.Standard, new ParsedEpisodeInfo { SeasonNumbers = [1, 2], FullSeason = true }, new ParsedEpisodeInfo { SeasonNumbers = [1], FullSeason = true }, new[] { MappedEpisode(1), MappedEpisode(2) }).SetArgDisplayNames("multi-season pack");
            yield return new TestCaseData(SeriesTypes.Standard, Episodes(1, 2), Episodes(1), new[] { MappedEpisode(1), MappedEpisode(2, seasonNumber: 2) }).SetArgDisplayNames("an episode in another season");

            // Scene episode 1 maps to two episodes, and none is season 1 episode 2
            yield return new TestCaseData(SeriesTypes.Standard, Episodes(1, 2), Episodes(1), new[] { MappedEpisode(10, sceneEpisode: 1), MappedEpisode(11, sceneEpisode: 1) }).SetArgDisplayNames("episode number");
            yield return new TestCaseData(SeriesTypes.Standard, Episodes(1, 2), Episodes(1), new[] { MappedEpisode(2, sceneEpisode: 1, seasonNumber: 2), MappedEpisode(3, sceneEpisode: 1, seasonNumber: 2) }).SetArgDisplayNames("another season's episode number");

            // Mapped without scene numbering, episode 2 is on no episode; only the scene numbering of episode 1 carries it
            yield return new TestCaseData(SeriesTypes.Standard, Episodes(1, 2), Episodes(1), new[] { MappedEpisode(1, sceneEpisode: 2) }).SetArgDisplayNames("numbers across numberings");
        }

        private static IEnumerable<TestCaseData> EveryNumberOnTheSameEpisodes()
        {
            yield return new TestCaseData(SeriesTypes.Anime, new ParsedEpisodeInfo { SeasonNumbers = [1], EpisodeNumbers = [5], AbsoluteEpisodeNumbers = [5] }, Episodes(5), new[] { MappedEpisode(5) }).SetArgDisplayNames("absolute too");
            yield return new TestCaseData(SeriesTypes.Anime, new ParsedEpisodeInfo { AbsoluteEpisodeNumbers = [5] }, Episodes(5), new[] { MappedEpisode(5) }).SetArgDisplayNames("absolute only");
            yield return new TestCaseData(SeriesTypes.Anime, new ParsedEpisodeInfo { AbsoluteEpisodeNumbers = [30] }, Episodes(5), new[] { MappedEpisode(5, sceneAbsolute: 30) }).SetArgDisplayNames("scene absolute");
            yield return new TestCaseData(SeriesTypes.Anime, new ParsedEpisodeInfo { AbsoluteEpisodeNumbers = [1, 13] }, Episodes(2, 14), new[] { MappedEpisode(2, sceneEpisode: 1, sceneAbsolute: 1), MappedEpisode(14, sceneEpisode: 1, sceneAbsolute: 13, sceneSeason: 2) }).SetArgDisplayNames("scene absolutes in two scene seasons");
            yield return new TestCaseData(SeriesTypes.Standard, Episodes(1), Episodes(10, 11), new[] { MappedEpisode(10, sceneEpisode: 1), MappedEpisode(11, sceneEpisode: 1) }).SetArgDisplayNames("scene episode");
            yield return new TestCaseData(SeriesTypes.Standard, Episodes(1), new ParsedEpisodeInfo { SeasonNumbers = [2], EpisodeNumbers = [5] }, new[] { MappedEpisode(5, sceneEpisode: 1, seasonNumber: 2) }).SetArgDisplayNames("scene season");
            yield return new TestCaseData(SeriesTypes.Daily, new ParsedEpisodeInfo { AirDate = "2026-11-30", DailyPart = 1 }, new ParsedEpisodeInfo { AirDate = "2026-11-30", DailyPart = 2 }, new[] { MappedEpisode(1, airDate: "2026-11-30") }).SetArgDisplayNames("daily parts");
            yield return new TestCaseData(SeriesTypes.Standard, new ParsedEpisodeInfo { SeasonNumbers = [1], FullSeason = true }, new ParsedEpisodeInfo { SeasonNumbers = [1], FullSeason = true }, new[] { MappedEpisode(1), MappedEpisode(2) }).SetArgDisplayNames("season pack");
        }

        private static IEnumerable<TestCaseData> OtherEpisodesWithoutEpisodeNumbers()
        {
            yield return new TestCaseData(SeriesTypes.Anime, new ParsedEpisodeInfo { AbsoluteEpisodeNumbers = [5] }, new ParsedEpisodeInfo { AbsoluteEpisodeNumbers = [6] }).SetArgDisplayNames("anime");
            yield return new TestCaseData(SeriesTypes.Anime, new ParsedEpisodeInfo { SpecialAbsoluteEpisodeNumbers = [5.5m] }, new ParsedEpisodeInfo { SpecialAbsoluteEpisodeNumbers = [6.5m] }).SetArgDisplayNames("special");
            yield return new TestCaseData(SeriesTypes.Daily, new ParsedEpisodeInfo { AirDate = "2026-11-30" }, new ParsedEpisodeInfo { AirDate = "2026-12-01" }).SetArgDisplayNames("daily");
            yield return new TestCaseData(SeriesTypes.Daily, new ParsedEpisodeInfo { AirDate = "2026-11-30", DailyPart = 1 }, new ParsedEpisodeInfo { AirDate = "2026-11-30", DailyPart = 2 }).SetArgDisplayNames("daily part");
            yield return new TestCaseData(SeriesTypes.Standard, new ParsedEpisodeInfo { SeasonNumbers = [1], FullSeason = true }, new ParsedEpisodeInfo { SeasonNumbers = [2], FullSeason = true }).SetArgDisplayNames("season pack");
        }

        // A scene episode number is in scene season 1 unless another is given
        private static Episode MappedEpisode(int episodeNumber, int? absolute = null, int? sceneEpisode = null, int? sceneAbsolute = null, string airDate = null, int seasonNumber = 1, int sceneSeason = 1)
        {
            return new Episode
            {
                Id = (seasonNumber * 100) + episodeNumber,
                SeasonNumber = seasonNumber,
                EpisodeNumber = episodeNumber,
                AbsoluteEpisodeNumber = absolute ?? episodeNumber,
                SceneSeasonNumber = sceneEpisode.HasValue ? sceneSeason : null,
                SceneEpisodeNumber = sceneEpisode,
                SceneAbsoluteEpisodeNumber = sceneAbsolute,
                AirDate = airDate
            };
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
            _mappedTo["Series.S01E01E02.720p.HDTV"] = [MappedEpisode(2), MappedEpisode(1)];
            GivenPending("Series.S01E01E02.720p.HDTV", Episodes(1, 2), Quality.HDTV720p);
            GivenPending("Series.S01E01E02.1080p.HDTV", Episodes(1, 2), Quality.HDTV1080p);
        }

        // Scene episode 1 maps to episodes 1 and 2, and episode 2, unmapped by scene, maps to episode 2 again
        private void GivenTwiceMappedPending()
        {
            _mappedTo["Series.S01E01E02.720p.HDTV"] = [MappedEpisode(1, sceneEpisode: 1), MappedEpisode(2, sceneEpisode: 1), MappedEpisode(2, sceneEpisode: 1)];
            GivenPending("Series.S01E01E02.720p.HDTV", Episodes(1, 2), Quality.HDTV720p);
            GivenPending("Series.S01E01E02.1080p.HDTV", Episodes(1, 2), Quality.HDTV1080p);
        }

        // The real ParsingService, where a scene season alias looks up season 1 numbers in scene season 2, whose episode 1 is episodes 1 and 2 and whose episode 2 is none
        private void GivenRealParserWithASeasonAlias()
        {
            var first = MappedEpisode(1, sceneEpisode: 1, sceneSeason: 2);
            var second = MappedEpisode(2, sceneEpisode: 1, sceneSeason: 2);

            _series.UseSceneNumbering = true;
            _series.SeasonType = SeasonType.Official;

            Mocker.GetMock<ISceneMappingService>()
                  .Setup(s => s.FindSceneMapping(It.IsAny<string>(), It.Is<string>(t => t.StartsWith("Series.Alias.")), 1))
                  .Returns(new SceneMapping { SeasonNumber = 2, SceneSeasonNumber = 1, SceneOrigin = "scene", Type = "ServicesProvider" });

            Mocker.GetMock<IEpisodeService>().Setup(s => s.FindEpisodesBySceneNumbering(_series.Id, 2, 1)).Returns([first, second]);
            Mocker.GetMock<IEpisodeService>().Setup(s => s.FindEpisode(_series.Id, 1, 1)).Returns(first);
            Mocker.GetMock<IEpisodeService>().Setup(s => s.FindEpisode(_series.Id, 1, 2)).Returns(second);

            Mocker.SetConstant<IParsingService>(Mocker.Resolve<ParsingService>());
        }

        // The real ParsingService, where season 2 absolute number 10 is scene episode 10, shared by episodes 5 and 6, and 11 is no episode
        private void GivenRealParserWithASharedSceneEpisode()
        {
            var fifth = MappedEpisode(5, absolute: 17, sceneEpisode: 10, sceneAbsolute: 10, seasonNumber: 2, sceneSeason: 2);
            var sixth = MappedEpisode(6, absolute: 18, sceneEpisode: 10, sceneAbsolute: 11, seasonNumber: 2, sceneSeason: 2);

            _series.SeriesType = SeriesTypes.Anime;
            _series.SeasonType = SeasonType.Official;

            Mocker.GetMock<IEpisodeService>().Setup(s => s.FindEpisodesBySceneNumbering(_series.Id, 2, 10)).Returns([fifth, sixth]);
            Mocker.GetMock<IEpisodeService>().Setup(s => s.FindEpisodesBySceneNumbering(_series.Id, 2, 11)).Returns([]);
            Mocker.GetMock<IEpisodeService>().Setup(s => s.FindEpisode(_series.Id, 2, 5)).Returns(fifth);
            Mocker.GetMock<IEpisodeService>().Setup(s => s.FindEpisode(_series.Id, 2, 6)).Returns(sixth);

            Mocker.SetConstant<IParsingService>(Mocker.Resolve<ParsingService>());
        }

        // The real ParsingService, where a scene season alias moves seasons 1 and 2 to scene seasons 2 and 3; scene season 2 holds an episode of
        // seasons 1 and 2, and scene season 3 none
        private void GivenRealParserWithAPackAlias()
        {
            var first = MappedEpisode(1, sceneEpisode: 1, sceneSeason: 2);
            var second = MappedEpisode(1, sceneEpisode: 2, seasonNumber: 2, sceneSeason: 2);
            var alias = new SceneMapping { SeasonNumber = 2, SceneSeasonNumber = 1, SceneOrigin = "scene", Type = "ServicesProvider" };

            _series.UseSceneNumbering = true;
            _series.SeasonType = SeasonType.Official;

            Mocker.GetMock<ISceneMappingService>().Setup(s => s.FindSceneMapping(It.IsAny<string>(), It.IsAny<string>(), 1)).Returns(alias);
            Mocker.GetMock<ISceneMappingService>()
                  .Setup(s => s.FindSceneMappings(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<IEnumerable<int>>()))
                  .Returns(new Dictionary<int, SceneMapping> { [1] = alias, [2] = alias });

            Mocker.GetMock<IEpisodeService>().Setup(s => s.GetEpisodesBySceneSeason(_series.Id, 2)).Returns([first, second]);
            Mocker.GetMock<IEpisodeService>().Setup(s => s.GetEpisodeBySeries(_series.Id)).Returns([first, second]);

            Mocker.SetConstant<IParsingService>(Mocker.Resolve<ParsingService>());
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
