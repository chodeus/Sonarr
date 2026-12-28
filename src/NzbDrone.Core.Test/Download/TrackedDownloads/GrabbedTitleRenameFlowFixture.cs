using System;
using System.Collections.Generic;
using System.Linq;
using FluentAssertions;
using Moq;
using NUnit.Framework;
using NzbDrone.Common.Cache;
using NzbDrone.Core.CustomFormats;
using NzbDrone.Core.Datastore;
using NzbDrone.Core.Download;
using NzbDrone.Core.Download.Aggregation;
using NzbDrone.Core.Download.Aggregation.Aggregators;
using NzbDrone.Core.Download.TrackedDownloads;
using NzbDrone.Core.History;
using NzbDrone.Core.Indexers;
using NzbDrone.Core.Languages;
using NzbDrone.Core.Messaging.Events;
using NzbDrone.Core.Parser;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Core.Profiles;
using NzbDrone.Core.Profiles.Qualities;
using NzbDrone.Core.Qualities;
using NzbDrone.Core.Test.Framework;
using NzbDrone.Core.Tv;

namespace NzbDrone.Core.Test.Download.TrackedDownloads
{
    [TestFixture]
    public class GrabbedTitleRenameFlowFixture : DbTest<GrabbedTitleRenameService, Episode>
    {
        private const string Hash = "CBC2F069FE8BB2F544EAE707D75BCD3DE9DCF951";

        private SeriesRepository _seriesRepository;
        private EpisodeRepository _episodeRepository;
        private TrackedDownloadService _tracked;
        private QualityProfile _profile;
        private string _clientTitle;
        private int _renames;

        [SetUp]
        public void Setup()
        {
            _renames = 0;

            var formats = new List<CustomFormat> { new CustomFormat("Atmos", new ReleaseTitleSpecification { Value = "DDPA" }) { Id = 1 } };
            Mocker.GetMock<ICustomFormatService>().Setup(s => s.All()).Returns(formats);
            Mocker.SetConstant<ICacheManager>(Mocker.Resolve<CacheManager>());

            _seriesRepository = new SeriesRepository(Mocker.Resolve<IMainDatabase>(), Mocker.Resolve<IEventAggregator>());
            _episodeRepository = new EpisodeRepository(Mocker.Resolve<IMainDatabase>(), Mocker.Resolve<IEventAggregator>(), TestLogger);
            Mocker.SetConstant<ISeriesRepository>(_seriesRepository);
            Mocker.SetConstant<IEpisodeRepository>(_episodeRepository);
            Mocker.SetConstant<IEpisodeService>(Mocker.Resolve<EpisodeService>());
            Mocker.SetConstant<ISeriesService>(Mocker.Resolve<SeriesService>());
            Mocker.SetConstant<IParsingService>(Mocker.Resolve<ParsingService>());
            Mocker.SetConstant<IHistoryRepository>(Mocker.Resolve<HistoryRepository>());
            Mocker.SetConstant<IHistoryService>(Mocker.Resolve<HistoryService>());
            Mocker.SetConstant<ICustomFormatCalculationService>(Mocker.Resolve<CustomFormatCalculationService>());
            Mocker.SetConstant<IEnumerable<IAggregateRemoteEpisode>>(new[] { Mocker.Resolve<AggregateLanguages>() });
            Mocker.SetConstant<IRemoteEpisodeAggregationService>(Mocker.Resolve<RemoteEpisodeAggregationService>());
            _tracked = Mocker.Resolve<TrackedDownloadService>();

            _profile = Mocker.Resolve<QualityProfileRepository>().Insert(new QualityProfile
            {
                Name = "Any",
                Cutoff = Quality.Bluray1080p.Id,
                Items = Qualities.QualityFixture.GetDefaultQualities(),
                FormatItems = new List<ProfileFormatItem> { new() { Format = formats[0], Score = 1250 } }
            });

            var client = new Mock<IDownloadClient>();
            client.Setup(c => c.CanRenameItem).Returns(true);
            client.Setup(c => c.Definition).Returns(new DownloadClientDefinition { Id = 1 });
            client.Setup(c => c.RenameItem(It.IsAny<DownloadClientItem>(), It.IsAny<string>()))
                  .Callback<DownloadClientItem, string>((_, title) =>
                  {
                      _clientTitle = title;
                      _renames++;
                  });

            Mocker.GetMock<IProvideDownloadClient>().Setup(s => s.GetDownloadClients(It.IsAny<bool>())).Returns(new[] { client.Object });
        }

        private Series GivenSeries(string title, int tvdbId, SeriesTypes type = SeriesTypes.Standard)
        {
            var series = _seriesRepository.Insert(new Series
            {
                Title = title,
                CleanTitle = title.CleanSeriesTitle(),
                TitleSlug = title,
                Path = "/tv/" + title,
                TvdbId = tvdbId,
                SeriesType = type,
                QualityProfileId = _profile.Id,
                OriginalLanguage = Language.English
            });

            var episodes = new List<Episode>();

            for (var season = 0; season <= 2; season++)
            {
                for (var number = 1; number <= 5; number++)
                {
                    episodes.Add(new Episode
                    {
                        SeriesId = series.Id,
                        SeasonNumber = season,
                        EpisodeNumber = number,
                        AbsoluteEpisodeNumber = season == 0 ? null : ((season - 1) * 5) + number,
                        AirDate = $"202{season}-01-0{number}",
                        Title = season == 0 ? $"Making Of Part {number}" : $"Part {number}"
                    });
                }
            }

            _episodeRepository.InsertMany(episodes);

            return series;
        }

        private List<Episode> Episodes(Series series, int season, params int[] numbers)
        {
            return _episodeRepository.GetEpisodes(series.Id, season).Where(e => numbers.Contains(e.EpisodeNumber)).ToList();
        }

        private void Grab(string title, Series series, List<Episode> episodes)
        {
            var remoteEpisode = new RemoteEpisode
            {
                ParsedEpisodeInfo = Parser.Parser.ParseTitle(title),
                Series = series,
                Episodes = episodes,
                Languages = new List<Language> { Language.English },
                SeriesMatchType = SeriesMatchType.Title,
                Release = new ReleaseInfo { Title = title, Indexer = "Indexer", DownloadProtocol = DownloadProtocol.Torrent, PublishDate = DateTime.UtcNow }
            };

            ((HistoryService)Mocker.Resolve<IHistoryService>()).Handle(new EpisodeGrabbedEvent(remoteEpisode) { DownloadId = Hash });
        }

        private TrackedDownload Track()
        {
            var definition = new DownloadClientDefinition { Id = 1, Protocol = DownloadProtocol.Torrent };

            return _tracked.TrackDownload(definition, new DownloadClientItem
            {
                Title = _clientTitle,
                DownloadId = Hash,
                Status = DownloadItemStatus.Downloading,
                DownloadClientInfo = new DownloadClientItemClientInfo { Protocol = DownloadProtocol.Torrent, Id = 1, Name = "client" }
            });
        }

        private TrackedDownload TrackRenameAndTrackAgain()
        {
            Subject.HandleAsync(new TrackedDownloadRefreshedEvent(new List<TrackedDownload> { Track() }));

            return Track();
        }

        [Test]
        public void should_keep_the_series_the_user_picked_over_the_one_in_the_title()
        {
            var uk = GivenSeries("Series Title", 1);
            var us = GivenSeries("Series Title US", 2);
            Grab("Series.Title.S01E01.1080p.WEB-DL.H.264-Group", us, Episodes(us, 1, 1));
            _clientTitle = "Series.Title.US.S01E01.720p.WEB-DL.H.264-Group";

            Track().RemoteEpisode.Series.Id.Should().Be(us.Id);

            TrackRenameAndTrackAgain().RemoteEpisode.Series.Id.Should().Be(us.Id, "renames: {0}, uk is {1}", _renames, uk.Id);
        }

        [Test]
        public void should_keep_the_special_the_user_picked_over_the_episode_in_the_title()
        {
            var series = GivenSeries("Series Title", 1);
            Grab("Series.Title.S01E05.Making.Of.1080p.WEB-DL.H.264-Group", series, Episodes(series, 0, 1));
            _clientTitle = "Making Of - Its Title!.mkv";

            Track().RemoteEpisode.Episodes.Single().SeasonNumber.Should().Be(0);

            TrackRenameAndTrackAgain().RemoteEpisode.Episodes.Single().SeasonNumber.Should().Be(0, "renames: {0}", _renames);
        }

        [TestCase("Series.Title.S01.1080p.WEB-DL.H.264-Group", "Series.Title.S01.720p.WEB-DL.H.264-Group", 1, "1,2,3,4,5", SeriesTypes.Standard)]
        [TestCase("Series.Title.S01E01E02.1080p.WEB-DL.H.264-Group", "Series.Title.S01E01-E02.720p.WEB-DL.H.264-Group", 1, "1,2", SeriesTypes.Standard)]
        [TestCase("Series.Title.S00E03.1080p.WEB-DL.H.264-Group", "Series.Title.S00E03.720p.WEB-DL.H.264-Group", 0, "3", SeriesTypes.Standard)]
        [TestCase("Series.Title.2021.01.02.1080p.WEB-DL.H.264-Group", "Series.Title.S01E02.720p.WEB-DL.H.264-Group", 1, "2", SeriesTypes.Daily)]
        [TestCase("[Group] Series Title - 07 [1080p]", "Series.Title.S02E02.480p.WEB-DL.H.264-Group", 2, "2", SeriesTypes.Anime)]
        [TestCase("Series.Title.S01E01.1080p.WEB-DL.DDPA5.1.H.264-Group", "Series.Title.S01E01.1080p.WEB-DL.DDP5.1.H.264-Group", 1, "1", SeriesTypes.Standard)]
        [TestCase("SERIES.TITLE.S01E01.1080p.WEB-DL.DDPA5.1.H.264-Group", "Xyz123", 1, "1", SeriesTypes.Standard)]
        public void should_rename_once_and_keep_the_series_and_episodes(string grabbed, string client, int season, string numbers, SeriesTypes type)
        {
            var series = GivenSeries("Series Title", 1, type);
            var episodes = Episodes(series, season, numbers.Split(',').Select(int.Parse).ToArray());
            Grab(grabbed, series, episodes);
            _clientTitle = client;

            var after = TrackRenameAndTrackAgain();

            _renames.Should().Be(1);
            after.DownloadItem.Title.Should().Be(grabbed);
            after.RemoteEpisode.Series.Id.Should().Be(series.Id);
            after.RemoteEpisode.Episodes.Select(e => e.Id).Should().BeEquivalentTo(episodes.Select(e => e.Id));

            Subject.HandleAsync(new TrackedDownloadRefreshedEvent(new List<TrackedDownload> { after }));
            _renames.Should().Be(1);
        }

        [Test]
        public void should_score_a_blocked_download_by_its_new_name()
        {
            var series = GivenSeries("Series Title", 1);
            Grab("Series.Title.S01E01.1080p.WEB-DL.DDPA5.1.H.264-Group", series, Episodes(series, 1, 1));
            _clientTitle = "Series.Title.S01E01.1080p.WEB-DL.DDP5.1.H.264-Group";

            Track().State = TrackedDownloadState.ImportBlocked;
            _tracked.Find(Hash).RemoteEpisode.CustomFormats.Should().BeEmpty();

            TrackRenameAndTrackAgain().RemoteEpisode.CustomFormats.Select(f => f.Name).Should().Equal("Atmos");
        }

        [Test]
        public void should_keep_the_grabbed_episodes_of_a_pack_when_the_season_grew()
        {
            var series = GivenSeries("Series Title", 1);
            Grab("Series.Title.S01.1080p.WEB-DL.H.264-Group", series, Episodes(series, 1, 1, 2, 3, 4, 5));
            _episodeRepository.Insert(new Episode { SeriesId = series.Id, SeasonNumber = 1, EpisodeNumber = 6, Title = "Part 6" });
            _clientTitle = "Xyz123";

            Track().RemoteEpisode.Episodes.Should().HaveCount(5);

            TrackRenameAndTrackAgain().RemoteEpisode.Episodes.Should().HaveCount(5, "renames: {0}", _renames);
        }
    }
}
