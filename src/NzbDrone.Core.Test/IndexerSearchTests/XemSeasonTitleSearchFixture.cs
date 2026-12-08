using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FizzWare.NBuilder;
using FluentAssertions;
using Moq;
using NUnit.Framework;
using NzbDrone.Common.Cache;
using NzbDrone.Core.DataAugmentation.Scene;
using NzbDrone.Core.DecisionEngine;
using NzbDrone.Core.DecisionEngine.Specifications;
using NzbDrone.Core.DecisionEngine.Specifications.Search;
using NzbDrone.Core.Indexers;
using NzbDrone.Core.IndexerSearch;
using NzbDrone.Core.IndexerSearch.Definitions;
using NzbDrone.Core.Parser;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Core.Test.Framework;
using NzbDrone.Core.Tv;

namespace NzbDrone.Core.Test.IndexerSearchTests
{
    // Search to decision through the real search, scene mapping, parsing and decision services; the indexer matches titles only
    [TestFixture]
    public class XemSeasonTitleSearchFixture : CoreTest<ReleaseSearchService>
    {
        private Series _series;
        private Episode _scene24E58;
        private Episode _e58;
        private Episode _e59;
        private List<Episode> _episodes;
        private Dictionary<string, List<string>> _releasesByQueryTitle;
        private List<SearchCriteriaBase> _criteria;

        [SetUp]
        public void SetUp()
        {
            _series = Builder<Series>.CreateNew()
                .With(s => s.Id = 1)
                .With(s => s.TvdbId = 100)
                .With(s => s.Title = "Amareto")
                .With(s => s.CleanTitle = "amareto")
                .With(s => s.SeriesType = SeriesTypes.Standard)
                .With(s => s.SeasonType = SeasonType.Official)
                .With(s => s.UseSceneNumbering = true)
                .With(s => s.Tags = new HashSet<int>())
                .Build();

            _scene24E58 = new Episode { Id = 2, SeriesId = 1, SeasonNumber = 19, EpisodeNumber = 58, SceneSeasonNumber = 24, SceneEpisodeNumber = 58, AirDateUtc = DateTime.UtcNow.AddDays(-400) };
            _e58 = new Episode { Id = 3, SeriesId = 1, SeasonNumber = 20, EpisodeNumber = 58, SceneSeasonNumber = 25, SceneEpisodeNumber = 58, AirDateUtc = DateTime.UtcNow.AddDays(-14) };
            _e59 = new Episode { Id = 4, SeriesId = 1, SeasonNumber = 20, EpisodeNumber = 59, SceneSeasonNumber = 25, SceneEpisodeNumber = 59, AirDateUtc = DateTime.UtcNow.AddDays(-7) };

            _releasesByQueryTitle = new Dictionary<string, List<string>>();
            _criteria = new List<SearchCriteriaBase>();

            var indexer = Mocker.GetMock<IIndexer>();
            indexer.SetupGet(s => s.Definition).Returns(new IndexerDefinition { Id = 1 });
            indexer.SetupGet(s => s.SupportsSearch).Returns(true);
            indexer.Setup(s => s.Fetch(It.IsAny<SingleEpisodeSearchCriteria>())).ReturnsAsync((SingleEpisodeSearchCriteria c) => Fetch(c));
            indexer.Setup(s => s.Fetch(It.IsAny<SeasonSearchCriteria>())).ReturnsAsync((SeasonSearchCriteria c) => Fetch(c));
            indexer.Setup(s => s.Fetch(It.IsAny<AnimeSeasonSearchCriteria>())).ReturnsAsync((AnimeSeasonSearchCriteria c) => Fetch(c));

            Mocker.GetMock<IIndexerFactory>()
                  .Setup(s => s.AutomaticSearchEnabled(true))
                  .Returns(new List<IIndexer> { indexer.Object });

            var seriesService = Mocker.GetMock<ISeriesService>();
            seriesService.Setup(s => s.GetSeries(1)).Returns(_series);
            seriesService.Setup(s => s.FindAllByTitle(It.IsAny<string>())).Returns(new List<Series>());
            seriesService.Setup(s => s.FindAllByTitle(It.IsAny<string>(), It.IsAny<int>())).Returns(new List<Series>());

            _episodes = new List<Episode> { _scene24E58, _e58, _e59 };
            var episodeService = Mocker.GetMock<IEpisodeService>();
            episodeService.Setup(s => s.GetEpisodeBySeries(1)).Returns(_episodes);
            episodeService.Setup(s => s.GetEpisodesBySeason(1, It.IsAny<int>()))
                          .Returns<int, int>((_, season) => _episodes.Where(e => e.SeasonNumber == season).ToList());
            episodeService.Setup(s => s.GetEpisodesBySceneSeason(1, It.IsAny<int>()))
                          .Returns<int, int>((_, season) => _episodes.Where(e => e.SceneSeasonNumber == season).ToList());
            episodeService.Setup(s => s.FindEpisodesBySceneNumbering(1, It.IsAny<int>(), It.IsAny<int>()))
                          .Returns<int, int, int>((_, season, episode) => _episodes.Where(e => e.SceneSeasonNumber == season && e.SceneEpisodeNumber == episode).ToList());

            Mocker.SetConstant<ICacheManager>(Mocker.Resolve<CacheManager>());
            Mocker.SetConstant<ISceneMappingService>(Mocker.Resolve<SceneMappingService>());
            Mocker.SetConstant<IParsingService>(Mocker.Resolve<ParsingService>());
            Mocker.SetConstant<IEnumerable<IDownloadDecisionEngineSpecification>>(new IDownloadDecisionEngineSpecification[]
            {
                Mocker.Resolve<SeasonMatchSpecification>(),
                Mocker.Resolve<SingleEpisodeSearchMatchSpecification>(),
                Mocker.Resolve<EpisodeRequestedSpecification>()
            });
            Mocker.SetConstant<IMakeDownloadDecision>(Mocker.Resolve<DownloadDecisionMaker>());
        }

        private IList<ReleaseInfo> Fetch(SearchCriteriaBase criteria)
        {
            _criteria.Add(criteria);

            return criteria.SceneTitles
                           .Where(_releasesByQueryTitle.ContainsKey)
                           .SelectMany(t => _releasesByQueryTitle[t])
                           .Select(title => new ReleaseInfo { Title = title, Guid = title, Indexer = "Indexer", IndexerId = 1, DownloadProtocol = DownloadProtocol.Usenet })
                           .ToList();
        }

        private void GivenMappings(params SceneMapping[] mappings)
        {
            foreach (var mapping in mappings)
            {
                mapping.TvdbId = _series.TvdbId;
                mapping.SearchTerm = mapping.Title;
                mapping.ParseTerm = mapping.Title.CleanSeriesTitle();
            }

            Mocker.GetMock<ISceneMappingRepository>().Setup(s => s.All()).Returns(mappings.ToList());
        }

        private void GivenReleases(string queryTitle, params string[] releaseTitles)
        {
            _releasesByQueryTitle[queryTitle] = releaseTitles.ToList();
        }

        private static SceneMapping Xem(string title, int sceneSeasonNumber)
        {
            return new SceneMapping { Title = title, SceneSeasonNumber = sceneSeasonNumber, Type = "XemService" };
        }

        private List<int> SearchedSeasons(string title)
        {
            return _criteria.Where(c => c.SceneTitles.Contains(title))
                            .Select(c => c switch
                            {
                                SeasonSearchCriteria s => s.SeasonNumber,
                                AnimeSeasonSearchCriteria a => a.SeasonNumber,
                                _ => ((SingleEpisodeSearchCriteria)c).SeasonNumber
                            })
                            .Distinct()
                            .Order()
                            .ToList();
        }

        private static DownloadDecision Decision(List<DownloadDecision> decisions, string releaseTitle)
        {
            return decisions.Should().ContainSingle(d => d.RemoteEpisode.Release.Title == releaseTitle).Subject;
        }

        private RemoteEpisode Map(string releaseTitle)
        {
            return Mocker.Resolve<IParsingService>().Map(Parser.Parser.ParseTitle(releaseTitle), _series);
        }

        private static SceneMapping[] InOrder(bool swap, SceneMapping first, SceneMapping second)
        {
            return swap ? [second, first] : [first, second];
        }

        [Test]
        public async Task episode_search_sends_S01_beside_the_scene_season_for_a_name_under_one_scene_season()
        {
            GivenMappings(Xem("Amareto Next", 25));
            GivenReleases("Amareto Next", "Amareto.Next.S01E58.1080p.WEB-DL-GRP", "Amareto.Next.S25E58.720p.HDTV-GRP");

            var decisions = await Subject.EpisodeSearch(_e58, false, false);

            SearchedSeasons("Amareto Next").Should().Equal(1, 25);
            SearchedSeasons("Amareto").Should().Equal(25);
            _criteria.OfType<SingleEpisodeSearchCriteria>().Should().OnlyContain(c => c.EpisodeNumber == 58);

            foreach (var title in new[] { "Amareto.Next.S01E58.1080p.WEB-DL-GRP", "Amareto.Next.S25E58.720p.HDTV-GRP" })
            {
                var decision = Decision(decisions, title);
                decision.Rejections.Should().BeEmpty(title);
                decision.RemoteEpisode.Episodes.Should().Equal(new[] { _e58 }, title);
            }
        }

        [Test]
        public async Task episode_search_rejects_the_title_releases_for_the_pack_or_episode_not_the_season()
        {
            GivenMappings(Xem("Amareto Next", 25));
            GivenReleases("Amareto Next", "Amareto.Next.S01.1080p.WEB-DL-GRP", "[Group] Amareto Next (WEB 1080p)", "Amareto.Next.S01E59.1080p.WEB-DL-GRP");

            var decisions = await Subject.EpisodeSearch(_e58, false, false);

            foreach (var title in new[] { "Amareto.Next.S01.1080p.WEB-DL-GRP", "[Group] Amareto Next (WEB 1080p)" })
            {
                Decision(decisions, title).Rejections.Select(r => r.Reason).Should().Equal(new[] { DownloadRejectionReason.FullSeason }, title);
            }

            Decision(decisions, "Amareto.Next.S01E59.1080p.WEB-DL-GRP").Rejections.Select(r => r.Reason).Should().NotBeEmpty().And.OnlyContain(r => r == DownloadRejectionReason.WrongEpisode);
        }

        [Test]
        public async Task season_search_sends_S01_beside_the_scene_season_for_a_name_under_one_scene_season()
        {
            GivenMappings(Xem("Amareto Next", 25));
            GivenReleases("Amareto Next", "Amareto.Next.S01.1080p.WEB-DL-GRP", "[Group] Amareto Next (WEB 1080p)");

            var decisions = await Subject.SeasonSearch(1, 20, false, false, false, false);

            SearchedSeasons("Amareto Next").Should().Equal(1, 25);
            SearchedSeasons("Amareto").Should().Equal(25);

            foreach (var title in new[] { "Amareto.Next.S01.1080p.WEB-DL-GRP", "[Group] Amareto Next (WEB 1080p)" })
            {
                var decision = Decision(decisions, title);
                decision.Rejections.Should().BeEmpty(title);
                decision.RemoteEpisode.Episodes.Should().Equal(new[] { _e58, _e59 }, title);
            }
        }

        [TestCase("XemService")]
        [TestCase("ServicesProvider")]
        public async Task season_search_maps_each_name_S01_release_to_its_own_scene_season_in_one_tvdb_season(string type)
        {
            var origins = new Episode { Id = 5, SeriesId = 1, SeasonNumber = 1, EpisodeNumber = 1, SceneSeasonNumber = 1, SceneEpisodeNumber = 1, AirDateUtc = DateTime.UtcNow.AddDays(-21) };
            var next = new Episode { Id = 6, SeriesId = 1, SeasonNumber = 1, EpisodeNumber = 2, SceneSeasonNumber = 2, SceneEpisodeNumber = 1, AirDateUtc = DateTime.UtcNow.AddDays(-14) };
            _episodes.AddRange(new[] { origins, next });

            var nextMapping = type == "XemService"
                ? Xem("Amareto Next", 2)
                : new SceneMapping { Title = "Amareto Next", SceneSeasonNumber = 1, SeasonNumber = 2, Type = type };

            GivenMappings(Xem("Amareto Origins", 1), nextMapping);
            GivenReleases("Amareto Origins", "Amareto.Origins.S01E01.1080p.WEB-DL-GRP");
            GivenReleases("Amareto Next", "Amareto.Next.S01E01.1080p.WEB-DL-GRP");

            var decisions = await Subject.SeasonSearch(1, 1, false, false, false, false);

            SearchedSeasons("Amareto Next").Should().Contain(1);

            var originsDecision = Decision(decisions, "Amareto.Origins.S01E01.1080p.WEB-DL-GRP");
            originsDecision.Rejections.Should().BeEmpty();
            originsDecision.RemoteEpisode.Episodes.Should().Equal(origins);

            var nextDecision = Decision(decisions, "Amareto.Next.S01E01.1080p.WEB-DL-GRP");
            nextDecision.Rejections.Should().BeEmpty();
            nextDecision.RemoteEpisode.Episodes.Should().Equal(next);
        }

        [Test]
        public async Task anime_season_search_keeps_the_scene_season_for_a_name_under_one_scene_season()
        {
            _series.SeriesType = SeriesTypes.Anime;
            GivenMappings(Xem("Amareto Next", 25));

            await Subject.SeasonSearch(1, 20, false, false, false, false);

            _criteria.Should().ContainSingle().Which.Should().BeOfType<AnimeSeasonSearchCriteria>();
            SearchedSeasons("Amareto Next").Should().Equal(25);
            SearchedSeasons("Amareto").Should().Equal(25);
        }

        [Test]
        public async Task episode_search_keeps_the_scene_season_for_a_series_not_in_official_order()
        {
            _series.SeasonType = "alternate";
            GivenMappings(Xem("Amareto Next", 25));

            await Subject.EpisodeSearch(_e58, false, false);

            SearchedSeasons("Amareto Next").Should().Equal(25);
        }

        [Test]
        public async Task episode_search_keeps_the_scene_season_for_the_series_own_title_under_one_scene_season()
        {
            GivenMappings(Xem("Amareto", 25));

            await Subject.EpisodeSearch(_e58, false, false);

            SearchedSeasons("Amareto").Should().Equal(25);
        }

        [TestCase(false)]
        [TestCase(true)]
        public async Task episode_search_sends_the_release_season_of_a_title_under_several_scene_seasons(bool swap)
        {
            GivenMappings(InOrder(swap, Xem("Amareto Next", 24), Xem("Amareto Next", 25)));
            GivenReleases("Amareto Next", "Amareto.Next.S02E58.1080p.WEB-DL-GRP", "Amareto.Next.S01E58.1080p.WEB-DL-GRP");

            var decisions = await Subject.EpisodeSearch(_e58, false, false);

            SearchedSeasons("Amareto Next").Should().Equal(2, 25);

            var season2 = Decision(decisions, "Amareto.Next.S02E58.1080p.WEB-DL-GRP");
            season2.Rejections.Should().BeEmpty();
            season2.RemoteEpisode.Episodes.Should().Equal(_e58);

            var season1 = Decision(decisions, "Amareto.Next.S01E58.1080p.WEB-DL-GRP");
            season1.RemoteEpisode.Episodes.Should().Equal(_scene24E58);
            season1.Rejections.Select(r => r.Reason).Should().Contain(DownloadRejectionReason.WrongSeason);
        }

        [TestCase(false)]
        [TestCase(true)]
        public async Task episode_search_rejects_a_release_season_pack_or_other_episode_for_what_it_is(bool swap)
        {
            GivenMappings(InOrder(swap, Xem("Amareto Next", 24), Xem("Amareto Next", 25)));
            GivenReleases("Amareto Next", "Amareto.Next.S02.1080p.WEB-DL-GRP", "Amareto.Next.S02E59.1080p.WEB-DL-GRP");

            var decisions = await Subject.EpisodeSearch(_e58, false, false);

            Decision(decisions, "Amareto.Next.S02.1080p.WEB-DL-GRP").Rejections.Select(r => r.Reason).Should().Equal(DownloadRejectionReason.FullSeason);
            Decision(decisions, "Amareto.Next.S02E59.1080p.WEB-DL-GRP").Rejections.Select(r => r.Reason).Should().NotBeEmpty().And.OnlyContain(r => r == DownloadRejectionReason.WrongEpisode);
        }

        [TestCase(false)]
        [TestCase(true)]
        public async Task season_search_sends_the_release_season_of_a_title_under_several_scene_seasons(bool swap)
        {
            GivenMappings(InOrder(swap, Xem("Amareto Next", 24), Xem("Amareto Next", 25)));
            GivenReleases("Amareto Next", "Amareto.Next.S02.1080p.WEB-DL-GRP", "Amareto.Next.S01.1080p.WEB-DL-GRP");

            var decisions = await Subject.SeasonSearch(1, 20, false, false, false, false);

            SearchedSeasons("Amareto Next").Should().Equal(2, 25);

            var season2 = Decision(decisions, "Amareto.Next.S02.1080p.WEB-DL-GRP");
            season2.Rejections.Should().BeEmpty();
            season2.RemoteEpisode.Episodes.Should().Equal(_e58, _e59);

            var season1 = Decision(decisions, "Amareto.Next.S01.1080p.WEB-DL-GRP");
            season1.RemoteEpisode.Episodes.Should().Equal(_scene24E58);
            season1.Rejections.Select(r => r.Reason).Should().Contain(DownloadRejectionReason.WrongSeason);
        }

        [TestCase(false)]
        [TestCase(true)]
        public async Task a_title_under_scene_seasons_2_and_3_maps_S01_to_2_and_keeps_S02_and_S03(bool swap)
        {
            var scene2 = new Episode { Id = 5, SeriesId = 1, SeasonNumber = 2, EpisodeNumber = 1, SceneSeasonNumber = 2, SceneEpisodeNumber = 1, AirDateUtc = DateTime.UtcNow.AddDays(-900) };
            var scene3 = new Episode { Id = 6, SeriesId = 1, SeasonNumber = 3, EpisodeNumber = 1, SceneSeasonNumber = 3, SceneEpisodeNumber = 1, AirDateUtc = DateTime.UtcNow.AddDays(-800) };
            _episodes.AddRange([scene2, scene3]);
            GivenMappings(InOrder(swap, Xem("Amareto Next", 2), Xem("Amareto Next", 3)));

            Map("Amareto.Next.S01E01.1080p.WEB-DL-GRP").Episodes.Should().Equal(scene2);
            Map("Amareto.Next.S02E01.1080p.WEB-DL-GRP").Episodes.Should().Equal(scene2);
            Map("Amareto.Next.S03E01.1080p.WEB-DL-GRP").Episodes.Should().Equal(scene3);

            await Subject.EpisodeSearch(scene3, false, false);

            SearchedSeasons("Amareto Next").Should().Equal(3);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void a_multi_season_pack_of_a_title_under_several_scene_seasons_maps_each_season(bool swap)
        {
            GivenMappings(InOrder(swap, Xem("Amareto Next", 24), Xem("Amareto Next", 25)));

            var remoteEpisode = Map("Amareto.Next.S01-S02.1080p.WEB-DL-GRP");

            remoteEpisode.MappedSeasonNumber.Should().Be(24);
            remoteEpisode.Episodes.Should().BeEquivalentTo(new[] { _scene24E58, _e58, _e59 });
        }

        [TestCase(false)]
        [TestCase(true)]
        public void a_release_season_the_title_cannot_have_maps_to_no_season(bool swap)
        {
            var season3 = new Episode { Id = 7, SeriesId = 1, SeasonNumber = 3, EpisodeNumber = 58, SceneSeasonNumber = 3, SceneEpisodeNumber = 58, AirDateUtc = DateTime.UtcNow.AddDays(-5000) };
            _episodes.Add(season3);
            GivenMappings(InOrder(swap, Xem("Amareto Next", 24), Xem("Amareto Next", 25)));

            var remoteEpisode = Map("Amareto.Next.S03E58.1080p.WEB-DL-GRP");

            remoteEpisode.MappedSeasonNumber.Should().BeNull();
            remoteEpisode.Episodes.Should().BeEmpty();
            Map("Amareto.Next.S02-S03.1080p.WEB-DL-GRP").Episodes.Should().BeEquivalentTo(new[] { _e58, _e59 });
            Map("Amareto.Next.S23-S24.1080p.WEB-DL-GRP").Episodes.Should().Equal(_scene24E58);
            Map("Amareto.Next.S03-S04.1080p.WEB-DL-GRP").Episodes.Should().BeEmpty();
            Map("Amareto.Next.S23E58.S24E58.1080p.WEB-DL-GRP").Episodes.Should().BeEmpty();
            Map("Amareto.Next.S26E58.1080p.WEB-DL-GRP").MappedSeasonNumber.Should().Be(26);
        }

        [Test]
        public void a_title_under_one_scene_season_maps_a_season_before_it_to_no_season()
        {
            GivenMappings(Xem("Amareto Next", 25));

            Map("Amareto.Next.S02E58.1080p.WEB-DL-GRP").MappedSeasonNumber.Should().BeNull();
            Map("Amareto.Next.S01E58.1080p.WEB-DL-GRP").Episodes.Should().Equal(_e58);
            Map("Amareto.Next.S25E58.1080p.WEB-DL-GRP").Episodes.Should().Equal(_e58);
            Map("Amareto.Next.S26E58.1080p.WEB-DL-GRP").MappedSeasonNumber.Should().Be(26);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void S01_of_a_title_with_an_unnumbered_services_row_maps_to_its_xem_season(bool swap)
        {
            GivenMappings(InOrder(swap, Xem("Amareto Next", 25), new SceneMapping { Title = "Amareto Next", SceneSeasonNumber = -1, SeasonNumber = -1, Type = "ServicesProvider" }));

            Map("Amareto.Next.S01E58.1080p.WEB-DL-GRP").Episodes.Should().Equal(_e58);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void S01_of_a_title_with_an_all_seasons_row_stays_season_1(bool swap)
        {
            GivenMappings(InOrder(swap, Xem("Amareto Next", 25), Xem("Amareto Next", -1)));

            var remoteEpisode = Map("Amareto.Next.S01E58.1080p.WEB-DL-GRP");

            remoteEpisode.MappedSeasonNumber.Should().Be(1);
            remoteEpisode.Episodes.Should().BeEmpty();
        }

        [Test]
        public async Task episode_search_keeps_the_scene_season_for_a_name_with_an_all_seasons_row()
        {
            GivenMappings(Xem("Amareto Next", 25), Xem("Amareto Next", -1));

            await Subject.EpisodeSearch(_e58, false, false);

            SearchedSeasons("Amareto Next").Should().Equal(25);
        }

        [Test]
        public async Task episode_search_keeps_the_scene_season_for_a_services_season_title()
        {
            GivenMappings(new SceneMapping { Title = "Amareto Next", SceneSeasonNumber = 25, SeasonNumber = -1, Type = "ServicesProvider" });

            await Subject.EpisodeSearch(_e58, false, false);

            SearchedSeasons("Amareto Next").Should().Equal(25);
        }
    }
}
