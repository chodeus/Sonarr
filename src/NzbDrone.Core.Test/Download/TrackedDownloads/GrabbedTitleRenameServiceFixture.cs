using System.Collections.Generic;
using System.Linq;
using Moq;
using NUnit.Framework;
using NzbDrone.Common.Cache;
using NzbDrone.Common.Extensions;
using NzbDrone.Core.CustomFormats;
using NzbDrone.Core.Download;
using NzbDrone.Core.Download.Aggregation;
using NzbDrone.Core.Download.Aggregation.Aggregators;
using NzbDrone.Core.Download.Clients;
using NzbDrone.Core.Download.TrackedDownloads;
using NzbDrone.Core.History;
using NzbDrone.Core.Indexers;
using NzbDrone.Core.Indexers.Torznab;
using NzbDrone.Core.IndexerSearch.Definitions;
using NzbDrone.Core.Languages;
using NzbDrone.Core.Parser;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Core.Profiles;
using NzbDrone.Core.Profiles.Qualities;
using NzbDrone.Core.Test.Framework;
using NzbDrone.Core.Tv;
using NzbDrone.Test.Common;

namespace NzbDrone.Core.Test.Download.TrackedDownloads
{
    [TestFixture]
    public class GrabbedTitleRenameServiceFixture : CoreTest<GrabbedTitleRenameService>
    {
        private const string GrabbedTitle = "Series.Title.S01E01.1080p.WEB-DL.DDPA5.1.H.264-Group";
        private const string ClientTitle = "Series.Title.S01E01.1080p.WEB-DL.DDP5.1.H.264-Group";
        private const string UnparseableTitle = "XY100 - XYSP00 - A Special – Its Title!.mkv";

        private Series _series;
        private List<CustomFormat> _formats;
        private Mock<IDownloadClient> _downloadClient;
        private Mock<IDownloadClient> _otherClient;
        private List<Mock<IDownloadClient>> _enabledClients;

        [SetUp]
        public void Setup()
        {
            _formats = new List<CustomFormat>();
            Mocker.GetMock<ICustomFormatService>().Setup(s => s.All()).Returns(_formats);

            Mocker.SetConstant<ICacheManager>(Mocker.Resolve<CacheManager>());
            Mocker.SetConstant<ICustomFormatCalculationService>(Mocker.Resolve<CustomFormatCalculationService>());
            Mocker.SetConstant<IEnumerable<IAggregateRemoteEpisode>>(new[] { Mocker.Resolve<AggregateLanguages>() });
            Mocker.SetConstant<IRemoteEpisodeAggregationService>(Mocker.Resolve<RemoteEpisodeAggregationService>());

            _series = new Series
            {
                Id = 1,
                Title = "Series Title",
                OriginalLanguage = Language.English,
                QualityProfile = new QualityProfile
                {
                    Items = Qualities.QualityFixture.GetDefaultQualities(),
                    FormatItems = new List<ProfileFormatItem>()
                }
            };

            GivenFormat(1250, new ReleaseTitleSpecification { Value = "DDPA" });
            GivenGrabbedTitleLeadsTo(1, 1);

            _downloadClient = GivenClient(1);
            _otherClient = GivenClient(2);
            _enabledClients = new List<Mock<IDownloadClient>> { _downloadClient, _otherClient };

            Mocker.GetMock<IProvideDownloadClient>()
                  .Setup(s => s.GetDownloadClients(It.IsAny<bool>()))
                  .Returns(() => _enabledClients.Select(c => c.Object));
        }

        private static Mock<IDownloadClient> GivenClient(int id)
        {
            var client = new Mock<IDownloadClient>();
            client.Setup(c => c.CanRenameItem).Returns(true);
            client.Setup(c => c.Definition).Returns(new DownloadClientDefinition { Id = id });

            return client;
        }

        private void GivenFormat(int score, ICustomFormatSpecification specification)
        {
            var format = new CustomFormat($"Format {score}", specification) { Id = _formats.Count + 1 };

            _formats.Add(format);
            _series.QualityProfile.Value.FormatItems.Add(new ProfileFormatItem { Format = format, Score = score });
        }

        // GrabbedTitleRenameFlowFixture runs the real mapping
        private void GivenGrabbedTitleLeadsTo(int? seriesId, params int[] episodeIds)
        {
            Mocker.GetMock<IParsingService>()
                  .Setup(s => s.Map(It.IsAny<ParsedEpisodeInfo>(), 0, 0, null, 0, null))
                  .Returns<ParsedEpisodeInfo, int, int, string, int, SearchCriteriaBase>((info, _, _, _, _, _) => new RemoteEpisode
                  {
                      ParsedEpisodeInfo = info,
                      Series = seriesId.HasValue ? new Series { Id = seriesId.Value } : null,
                      Episodes = episodeIds.Select(id => new Episode { Id = id }).ToList()
                  });
        }

        // Mapped from the client name, as TrackedDownloadService does when that name leads to the series
        private TrackedDownload GivenTrackedDownload(string clientTitle = ClientTitle, string grabbedTitle = GrabbedTitle, int downloadClientId = 1, string downloadId = "HASH1")
        {
            var trackedDownload = new TrackedDownload
            {
                DownloadClient = downloadClientId,
                Protocol = DownloadProtocol.Torrent,
                State = TrackedDownloadState.Downloading,
                IsTrackable = true,
                DownloadItem = new DownloadClientItem { Title = clientTitle, DownloadId = downloadId },
                GrabbedEvent = new EpisodeHistory
                {
                    SourceTitle = grabbedTitle,
                    Quality = Parser.Parser.ParseTitle(grabbedTitle)?.Quality,
                    Languages = new List<Language> { Language.English },
                    Data = new Dictionary<string, string> { { "size", 10.Gigabytes().ToString() } }
                }
            };

            MapFrom(trackedDownload, Parser.Parser.ParseTitle(clientTitle) == null ? grabbedTitle : clientTitle);

            return trackedDownload;
        }

        private void MapFrom(TrackedDownload trackedDownload, string title)
        {
            trackedDownload.RemoteEpisode = new RemoteEpisode
            {
                Series = _series,
                Episodes = new List<Episode> { new() { Id = 1, Title = "Pilot" } },
                ParsedEpisodeInfo = Parser.Parser.ParseTitle(title),
                Languages = new List<Language> { Language.English }
            };

            if (trackedDownload.RemoteEpisode.ParsedEpisodeInfo != null)
            {
                trackedDownload.RemoteEpisode.CustomFormats = Mocker.Resolve<ICustomFormatCalculationService>().ParseCustomFormat(trackedDownload.RemoteEpisode, 0);
            }
        }

        private void Refresh(params TrackedDownload[] trackedDownloads)
        {
            Subject.HandleAsync(new TrackedDownloadRefreshedEvent(trackedDownloads.ToList()));
        }

        // Release builds never fail a test on an unexpected warning, so a swallowed exception must be ruled out here
        private void VerifyRenamed(Times times)
        {
            _downloadClient.Verify(c => c.RenameItem(It.IsAny<DownloadClientItem>(), It.IsAny<string>()), times);
            ExceptionVerification.ExpectedWarns(0);
        }

        [Test]
        public void should_rename_when_the_grabbed_title_has_a_higher_custom_format_score()
        {
            Refresh(GivenTrackedDownload());

            _downloadClient.Verify(c => c.RenameItem(It.Is<DownloadClientItem>(i => i.DownloadId == "HASH1"), GrabbedTitle), Times.Once());
            ExceptionVerification.ExpectedWarns(0);
        }

        [TestCase("Series.Title.S01E01.1080p.WEB-DL.DDPA5.1.H.264-Other", Description = "Same score")]
        [TestCase("Series.Title.S01E01.2160p.WEB-DL.DDP5.1.H.265-Group", Description = "Higher quality, lower score")]
        public void should_not_rename_when_the_grabbed_title_is_not_better(string clientTitle)
        {
            Refresh(GivenTrackedDownload(clientTitle));

            VerifyRenamed(Times.Never());
        }

        [Test]
        public void should_not_rename_when_the_download_title_scores_higher()
        {
            Refresh(GivenTrackedDownload(clientTitle: GrabbedTitle, grabbedTitle: ClientTitle));

            VerifyRenamed(Times.Never());
        }

        [TestCase("Series.Title.S01E01.720p.WEB-DL.DDPA5.1.H.264-Group", Description = "Lower quality, higher score")]
        [TestCase(UnparseableTitle, Description = "Can't be parsed")]
        public void should_rename_when_the_grabbed_title_has_a_higher_quality_or_is_the_only_one_that_parses(string clientTitle)
        {
            const string grabbedTitle = "Series.Title.S01E01.1080p.WEB-DL.DDP5.1.H.264-Group";

            Refresh(GivenTrackedDownload(clientTitle, grabbedTitle));

            _downloadClient.Verify(c => c.RenameItem(It.Is<DownloadClientItem>(i => i.DownloadId == "HASH1"), grabbedTitle), Times.Once());
            ExceptionVerification.ExpectedWarns(0);
        }

        [Test]
        public void should_not_rename_when_neither_title_can_be_parsed()
        {
            Refresh(GivenTrackedDownload(UnparseableTitle, "XY101 - XYSP01 - Another Special!"));

            VerifyRenamed(Times.Never());
        }

        [Test]
        public void should_not_rename_an_unparseable_download_when_the_grabbed_title_leads_to_other_episodes()
        {
            GivenGrabbedTitleLeadsTo(1, 2);

            Refresh(GivenTrackedDownload(UnparseableTitle));

            VerifyRenamed(Times.Never());
        }

        [Test]
        public void should_score_the_download_title_itself_when_only_the_grab_history_leads_to_the_series()
        {
            var trackedDownload = GivenTrackedDownload("Working.Title.S01E01.1080p.WEB-DL.DDP5.1.H.264-Group");
            MapFrom(trackedDownload, GrabbedTitle);

            Refresh(trackedDownload);

            VerifyRenamed(Times.Once());
        }

        [Test]
        public void should_count_the_languages_of_an_indexer_known_only_by_name()
        {
            GivenFormat(2000, new LanguageSpecification { Value = Language.French.Id });

            Mocker.GetMock<IIndexerFactory>()
                  .Setup(f => f.FindByName("Indexer"))
                  .Returns(new IndexerDefinition { Settings = new TorznabSettings { MultiLanguages = new List<int> { Language.French.Id } } });

            var trackedDownload = GivenTrackedDownload("Series.Title.S01E01.MULTi.1080p.WEB-DL.DDP5.1.H.264-Group");
            trackedDownload.RemoteEpisode.Release = new ReleaseInfo { Indexer = "Indexer" };

            Refresh(trackedDownload);

            VerifyRenamed(Times.Never());
        }

        [Test]
        public void should_not_let_the_size_the_indexer_gave_decide()
        {
            GivenFormat(5000, new SizeSpecification { Min = 5, Max = 15 });

            Refresh(GivenTrackedDownload(clientTitle: GrabbedTitle, grabbedTitle: ClientTitle));

            VerifyRenamed(Times.Never());
        }

        [Test]
        public void should_not_rename_a_magnet_still_named_by_its_hash()
        {
            const string hash = "CBC2F069FE8BB2F544EAE707D75BCD3DE9DCF951";

            Refresh(GivenTrackedDownload(hash.ToLowerInvariant(), downloadId: hash));

            VerifyRenamed(Times.Never());
        }

        [Test]
        public void should_rename_when_the_download_is_blocked_from_importing()
        {
            var trackedDownload = GivenTrackedDownload();
            trackedDownload.State = TrackedDownloadState.ImportBlocked;

            Refresh(trackedDownload);

            VerifyRenamed(Times.Once());
        }

        [TestCase(TrackedDownloadState.ImportPending)]
        [TestCase(TrackedDownloadState.Importing)]
        [TestCase(TrackedDownloadState.FailedPending)]
        public void should_not_rename_once_the_download_has_moved_on(TrackedDownloadState state)
        {
            var trackedDownload = GivenTrackedDownload();
            trackedDownload.State = state;

            Refresh(trackedDownload);

            VerifyRenamed(Times.Never());
        }

        [Test]
        public void should_still_rename_for_other_clients_while_one_cannot_be_reached()
        {
            _downloadClient.Setup(c => c.CanRenameItem).Throws(new DownloadClientUnavailableException("Failed to connect to qBittorrent"));

            var trackedDownload = GivenTrackedDownload();
            trackedDownload.IsTrackable = false;

            Refresh(trackedDownload, GivenTrackedDownload(downloadClientId: 2));

            VerifyRenamed(Times.Never());
            _otherClient.Verify(c => c.RenameItem(It.IsAny<DownloadClientItem>(), GrabbedTitle), Times.Once());
        }

        [Test]
        public void should_not_rename_without_grab_history()
        {
            var trackedDownload = GivenTrackedDownload();
            trackedDownload.GrabbedEvent = null;

            Refresh(trackedDownload);

            VerifyRenamed(Times.Never());
        }

        [Test]
        public void should_not_rename_when_the_grabbed_title_leads_to_no_series()
        {
            GivenGrabbedTitleLeadsTo(null);

            Refresh(GivenTrackedDownload());

            VerifyRenamed(Times.Never());
        }

        [TestCase(true)]
        [TestCase(false)]
        public void should_not_rename_a_download_without_a_series(bool isMapped)
        {
            var trackedDownload = GivenTrackedDownload();
            trackedDownload.RemoteEpisode = isMapped ? new RemoteEpisode() : null;

            Refresh(trackedDownload);

            VerifyRenamed(Times.Never());
        }

        [Test]
        public void should_not_rename_when_the_names_already_match()
        {
            // Only a name with dots fits the format, so the scores alone would rename it
            GivenFormat(100, new ReleaseTitleSpecification { Value = @"DDPA5\.1\.H" });

            Refresh(GivenTrackedDownload("Series Title S01E01 1080p WEB-DL DDPA5 1 H 264-Group"));

            VerifyRenamed(Times.Never());
        }

        [TestCase(1, new[] { 2 }, new[] { 1 })]
        [TestCase(2, new[] { 1 }, new[] { 1 })]
        [TestCase(1, new[] { 1, 2 }, new[] { 1 })]
        [TestCase(1, new[] { 1 }, new[] { 1, 2 })]
        [TestCase(1, new int[0], new int[0])]
        public void should_not_rename_when_the_grabbed_title_leads_to_other_episodes(int seriesId, int[] episodeIds, int[] downloadEpisodeIds)
        {
            GivenGrabbedTitleLeadsTo(seriesId, episodeIds);

            var trackedDownload = GivenTrackedDownload();
            trackedDownload.RemoteEpisode.Episodes = downloadEpisodeIds.Select(id => new Episode { Id = id, Title = "Pilot" }).ToList();

            Refresh(trackedDownload);

            VerifyRenamed(Times.Never());
        }

        [Test]
        public void should_rename_a_multi_episode_download_when_the_grabbed_title_leads_to_the_same_episodes()
        {
            GivenGrabbedTitleLeadsTo(1, 2, 1);

            var trackedDownload = GivenTrackedDownload();
            trackedDownload.RemoteEpisode.Episodes = new List<Episode> { new() { Id = 1, Title = "Pilot" }, new() { Id = 2, Title = "Second" } };

            Refresh(trackedDownload);

            VerifyRenamed(Times.Once());
        }

        [Test]
        public void should_rename_once_while_the_event_is_republished_with_the_old_name()
        {
            var trackedDownload = GivenTrackedDownload();

            Refresh(trackedDownload);
            Refresh(trackedDownload);

            VerifyRenamed(Times.Once());
        }

        [Test]
        public void should_track_attempts_per_download_client()
        {
            Refresh(GivenTrackedDownload(), GivenTrackedDownload(downloadClientId: 2));

            VerifyRenamed(Times.Once());
            _otherClient.Verify(c => c.RenameItem(It.IsAny<DownloadClientItem>(), GrabbedTitle), Times.Once());
        }

        [Test]
        public void should_rename_once_the_client_can_after_it_could_not()
        {
            var trackedDownload = GivenTrackedDownload();

            _downloadClient.Setup(c => c.CanRenameItem).Returns(false);
            Refresh(trackedDownload);

            VerifyRenamed(Times.Never());
            Mocker.GetMock<IParsingService>().Verify(s => s.Map(It.IsAny<ParsedEpisodeInfo>(), 0, 0, null, 0, null), Times.Never());

            _downloadClient.Setup(c => c.CanRenameItem).Returns(true);
            Refresh(trackedDownload);

            VerifyRenamed(Times.Once());
        }

        [Test]
        public void should_not_warn_about_downloads_of_a_client_that_was_disabled()
        {
            _enabledClients.Remove(_downloadClient);

            Refresh(GivenTrackedDownload());

            VerifyRenamed(Times.Never());
        }

        [Test]
        public void should_wait_before_retrying_a_failed_rename_and_still_check_other_downloads()
        {
            _downloadClient.Setup(c => c.RenameItem(It.IsAny<DownloadClientItem>(), It.IsAny<string>()))
                           .Throws(new DownloadClientException("Incorrect torrent name"));

            var trackedDownloads = new[] { GivenTrackedDownload(), GivenTrackedDownload(downloadClientId: 2) };

            Refresh(trackedDownloads);
            Refresh(trackedDownloads);

            _downloadClient.Verify(c => c.RenameItem(It.IsAny<DownloadClientItem>(), It.IsAny<string>()), Times.Once());
            _otherClient.Verify(c => c.RenameItem(It.IsAny<DownloadClientItem>(), GrabbedTitle), Times.Once());
            ExceptionVerification.ExpectedWarns(1);
        }
    }
}
