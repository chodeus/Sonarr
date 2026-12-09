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

        [TestCaseSource(nameof(PartlyMapped))]
        public void should_keep_a_release_that_maps_only_some_of_its_numbers_when_removing_one_for_the_episodes_it_maps(ParsedEpisodeInfo partlyMapped)
        {
            _series.SeriesType = SeriesTypes.Anime;
            _sceneEpisodes["Series.Partly.Mapped.720p.HDTV"] = [1];
            GivenPending("Series.Partly.Mapped.720p.HDTV", partlyMapped, Quality.HDTV720p);
            GivenPending("Series.S01E01.1080p.HDTV", 1, Quality.HDTV1080p);

            Subject.RemovePendingRelease(Pending("Series.S01E01.1080p.HDTV"));

            AllStoredModels.Select(p => p.Title).Should().Equal("Series.Partly.Mapped.720p.HDTV");
        }

        [Test]
        public void should_remove_a_release_whose_one_scene_number_maps_to_both_episodes_with_one_numbered_for_both()
        {
            _sceneEpisodes["Series.S01E01.Scene.1080p.HDTV"] = [1, 2];
            GivenPending("Series.S01E01.Scene.1080p.HDTV", 1, Quality.HDTV1080p);
            GivenPending("Series.S01E01E02.720p.HDTV", Episodes(1, 2), Quality.HDTV720p);
            GivenPending("Series.S01E03.720p.HDTV", 3, Quality.HDTV720p);

            Subject.RemovePendingRelease(Pending("Series.S01E01.Scene.1080p.HDTV"));

            AllStoredModels.Select(p => p.Title).Should().Equal("Series.S01E03.720p.HDTV");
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

        [Test]
        public void should_remove_the_releases_mapped_to_the_same_episodes_whatever_numbers_they_carry()
        {
            _series.SeriesType = SeriesTypes.Anime;
            GivenPending("Series.S01E05.005.1080p", new ParsedEpisodeInfo { SeasonNumbers = [1], EpisodeNumbers = [5], AbsoluteEpisodeNumbers = [5] }, Quality.HDTV1080p);
            GivenPending("Series.S01E05.720p", Episodes(5), Quality.HDTV720p);
            GivenPending("Series.S01E06.1080p", Episodes(6), Quality.HDTV1080p);

            Subject.RemovePendingRelease(Pending("Series.S01E05.005.1080p"));

            AllStoredModels.Select(p => p.Title).Should().Equal("Series.S01E06.1080p");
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

        private static IEnumerable<TestCaseData> PartlyMapped()
        {
            yield return new TestCaseData(new ParsedEpisodeInfo { SeasonNumbers = [1], EpisodeNumbers = [1, 2] }).SetArgDisplayNames("episode numbers");
            yield return new TestCaseData(new ParsedEpisodeInfo { AbsoluteEpisodeNumbers = [1, 2] }).SetArgDisplayNames("absolute");
            yield return new TestCaseData(new ParsedEpisodeInfo { SpecialAbsoluteEpisodeNumbers = [1, 2] }).SetArgDisplayNames("special");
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
