using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using NLog;
using NUnit.Framework;
using NzbDrone.Common.Cache;
using NzbDrone.Common.Http;
using NzbDrone.Core.Download;
using NzbDrone.Core.Download.Clients;
using NzbDrone.Core.Download.Clients.Deluge;
using NzbDrone.Core.Localization;
using NzbDrone.Core.MediaFiles.TorrentInfo;
using NzbDrone.Core.Validation;
using NzbDrone.Test.Common;

namespace NzbDrone.Core.Test.Download.DownloadClientTests.DelugeTests
{
    [TestFixture]
    public class DelugeFixture : DownloadClientFixtureBase<Deluge>
    {
        protected DelugeTorrent _queued;
        protected DelugeTorrent _downloading;
        protected DelugeTorrent _failed;
        protected DelugeTorrent _completed;
        protected DelugeTorrent _seeding;

        [SetUp]
        public void Setup()
        {
            Subject.Definition = new DownloadClientDefinition();
            Subject.Definition.Settings = new DelugeSettings()
            {
                TvCategory = null
            };

            _queued = new DelugeTorrent
                    {
                        Hash = "HASH",
                        IsFinished = false,
                        State = DelugeTorrentStatus.Queued,
                        Name = _title,
                        Size = 1000,
                        BytesDownloaded = 0,
                        Progress = 0.0,
                        DownloadPath = "somepath"
                    };

            _downloading = new DelugeTorrent
                    {
                        Hash = "HASH",
                        IsFinished = false,
                        State = DelugeTorrentStatus.Downloading,
                        Name = _title,
                        Size = 1000,
                        BytesDownloaded = 100,
                        Progress = 10.0,
                        DownloadPath = "somepath"
                    };

            _failed = new DelugeTorrent
                    {
                        Hash = "HASH",
                        IsFinished = false,
                        State = DelugeTorrentStatus.Error,
                        Name = _title,
                        Size = 1000,
                        BytesDownloaded = 100,
                        Progress = 10.0,
                        Message = "Error",
                        DownloadPath = "somepath"
                    };

            _completed = new DelugeTorrent
                    {
                        Hash = "HASH",
                        IsFinished = true,
                        State = DelugeTorrentStatus.Paused,
                        Name = _title,
                        Size = 1000,
                        BytesDownloaded = 1000,
                        Progress = 100.0,
                        DownloadPath = "somepath",
                        IsAutoManaged = true,
                        StopAtRatio = true,
                        StopRatio = 1.0,
                        Ratio = 1.5
                    };

            Mocker.GetMock<ITorrentFileInfoReader>()
                  .Setup(s => s.GetHashFromTorrentFile(It.IsAny<byte[]>()))
                  .Returns("CBC2F069FE8BB2F544EAE707D75BCD3DE9DCF951");

            Mocker.GetMock<IHttpClient>()
                  .Setup(s => s.Get(It.IsAny<HttpRequest>()))
                  .Returns<HttpRequest>(r => new HttpResponse(r, new HttpHeader(), Array.Empty<byte>()));
        }

        protected void GivenFailedDownload()
        {
            Mocker.GetMock<IDelugeProxy>()
                .Setup(s => s.AddTorrentFromMagnet(It.IsAny<string>(), It.IsAny<DelugeSettings>()))
                .Throws<InvalidOperationException>();

            Mocker.GetMock<IDelugeProxy>()
                .Setup(s => s.AddTorrentFromFile(It.IsAny<string>(), It.IsAny<byte[]>(), It.IsAny<DelugeSettings>()))
                .Throws<InvalidOperationException>();
        }

        protected void GivenSuccessfulDownload()
        {
            Mocker.GetMock<IHttpClient>()
                  .Setup(s => s.Get(It.IsAny<HttpRequest>()))
                  .Returns<HttpRequest>(r => new HttpResponse(r, new HttpHeader(), new byte[1000]));

            Mocker.GetMock<IDelugeProxy>()
                .Setup(s => s.AddTorrentFromMagnet(It.IsAny<string>(), It.IsAny<DelugeSettings>()))
                .Returns("CBC2F069FE8BB2F544EAE707D75BCD3DE9DCF951".ToLower())
                .Callback(PrepareClientToReturnQueuedItem);

            Mocker.GetMock<IDelugeProxy>()
                .Setup(s => s.AddTorrentFromFile(It.IsAny<string>(), It.IsAny<byte[]>(), It.IsAny<DelugeSettings>()))
                .Returns("CBC2F069FE8BB2F544EAE707D75BCD3DE9DCF951".ToLower())
                .Callback(PrepareClientToReturnQueuedItem);
        }

        protected virtual void GivenTorrents(List<DelugeTorrent> torrents)
        {
            if (torrents == null)
            {
                torrents = new List<DelugeTorrent>();
            }

            Mocker.GetMock<IDelugeProxy>()
                .Setup(s => s.GetTorrents(It.IsAny<DelugeSettings>()))
                .Returns(torrents.ToArray());
        }

        protected void PrepareClientToReturnQueuedItem()
        {
            GivenTorrents(new List<DelugeTorrent>
                {
                    _queued
                });
        }

        protected void PrepareClientToReturnDownloadingItem()
        {
            GivenTorrents(new List<DelugeTorrent>
                {
                    _downloading
                });
        }

        protected void PrepareClientToReturnFailedItem()
        {
            GivenTorrents(new List<DelugeTorrent>
                {
                    _failed
                });
        }

        protected void PrepareClientToReturnCompletedItem()
        {
            GivenTorrents(new List<DelugeTorrent>
                {
                    _completed
                });
        }

        [Test]
        public void queued_item_should_have_required_properties()
        {
            PrepareClientToReturnQueuedItem();
            var item = Subject.GetItems().Single();
            VerifyQueued(item);
        }

        [Test]
        public void downloading_item_should_have_required_properties()
        {
            PrepareClientToReturnDownloadingItem();
            var item = Subject.GetItems().Single();
            VerifyDownloading(item);
        }

        [Test]
        public void failed_item_should_have_required_properties()
        {
            PrepareClientToReturnFailedItem();
            var item = Subject.GetItems().Single();
            VerifyWarning(item);
        }

        [Test]
        public void completed_download_should_have_required_properties()
        {
            PrepareClientToReturnCompletedItem();
            var item = Subject.GetItems().Single();
            VerifyCompleted(item);

            item.CanBeRemoved.Should().BeTrue();
            item.CanMoveFiles.Should().BeTrue();
        }

        [Test]
        public async Task Download_should_return_unique_id()
        {
            GivenSuccessfulDownload();

            var remoteEpisode = CreateRemoteEpisode();

            var id = await Subject.Download(remoteEpisode, CreateIndexer());

            id.Should().NotBeNullOrEmpty();
        }

        [TestCase("magnet:?xt=urn:btih:ZPBPA2P6ROZPKRHK44D5OW6NHXU5Z6KR&tr=udp", "CBC2F069FE8BB2F544EAE707D75BCD3DE9DCF951")]
        public async Task Download_should_get_hash_from_magnet_url(string magnetUrl, string expectedHash)
        {
            GivenSuccessfulDownload();

            var remoteEpisode = CreateRemoteEpisode();
            remoteEpisode.Release.DownloadUrl = magnetUrl;

            var id = await Subject.Download(remoteEpisode, CreateIndexer());

            id.Should().Be(expectedHash);
        }

        [TestCase(DelugeTorrentStatus.Paused, DownloadItemStatus.Paused)]
        [TestCase(DelugeTorrentStatus.Checking, DownloadItemStatus.Downloading)]
        [TestCase(DelugeTorrentStatus.Queued, DownloadItemStatus.Queued)]
        [TestCase(DelugeTorrentStatus.Downloading, DownloadItemStatus.Downloading)]
        [TestCase(DelugeTorrentStatus.Seeding, DownloadItemStatus.Downloading)]
        public void GetItems_should_return_queued_item_as_downloadItemStatus(string apiStatus, DownloadItemStatus expectedItemStatus)
        {
            _queued.State = apiStatus;

            PrepareClientToReturnQueuedItem();

            var item = Subject.GetItems().Single();

            item.Status.Should().Be(expectedItemStatus);
        }

        [TestCase(DelugeTorrentStatus.Paused, DownloadItemStatus.Paused)]
        [TestCase(DelugeTorrentStatus.Checking, DownloadItemStatus.Downloading)]
        [TestCase(DelugeTorrentStatus.Queued, DownloadItemStatus.Queued)]
        [TestCase(DelugeTorrentStatus.Downloading, DownloadItemStatus.Downloading)]
        [TestCase(DelugeTorrentStatus.Seeding, DownloadItemStatus.Downloading)]
        public void GetItems_should_return_downloading_item_as_downloadItemStatus(string apiStatus, DownloadItemStatus expectedItemStatus)
        {
            _downloading.State = apiStatus;

            PrepareClientToReturnDownloadingItem();

            var item = Subject.GetItems().Single();

            item.Status.Should().Be(expectedItemStatus);
        }

        [TestCase(DelugeTorrentStatus.Paused, DownloadItemStatus.Completed)]
        [TestCase(DelugeTorrentStatus.Checking, DownloadItemStatus.Downloading)]
        [TestCase(DelugeTorrentStatus.Queued, DownloadItemStatus.Completed)]
        [TestCase(DelugeTorrentStatus.Seeding, DownloadItemStatus.Completed)]
        public void GetItems_should_return_completed_item_as_downloadItemStatus(string apiStatus, DownloadItemStatus expectedItemStatus)
        {
            _completed.State = apiStatus;

            PrepareClientToReturnCompletedItem();

            var item = Subject.GetItems().Single();

            item.Status.Should().Be(expectedItemStatus);
        }

        [TestCase(0.5, false)]
        [TestCase(1.01, true)]
        public void GetItems_should_check_share_ratio_for_moveFiles_and_remove(double ratio, bool canBeRemoved)
        {
            _completed.State = DelugeTorrentStatus.Paused;
            _completed.IsAutoManaged = true;
            _completed.StopAtRatio = true;
            _completed.StopRatio = 1.0;
            _completed.Ratio = ratio;

            PrepareClientToReturnCompletedItem();

            var item = Subject.GetItems().Single();

            item.Status.Should().Be(DownloadItemStatus.Completed);
            item.CanMoveFiles.Should().Be(canBeRemoved);
            item.CanBeRemoved.Should().Be(canBeRemoved);
        }

        [Test]
        public void GetItems_should_ignore_items_without_hash()
        {
            _downloading.Hash = null;

            GivenTorrents(new List<DelugeTorrent>
                {
                    _downloading,
                    _queued
                });

            var items = Subject.GetItems();

            items.Should().HaveCount(1);

            items.First().Status.Should().Be(DownloadItemStatus.Queued);
        }

        [Test]
        public void should_return_status_with_outputdirs()
        {
            var configItems = new Dictionary<string, object>
            {
                { "download_location", @"C:\Downloads\Downloading\deluge".AsOsAgnostic() },
                { "move_completed_path", @"C:\Downloads\Finished\deluge".AsOsAgnostic() },
                { "move_completed", true }
            };

            Mocker.GetMock<IDelugeProxy>()
                .Setup(v => v.GetConfig(It.IsAny<DelugeSettings>()))
                .Returns(configItems);

            var result = Subject.GetStatus();

            result.IsLocalhost.Should().BeTrue();
            result.OutputRootFolders.Should().NotBeNull();
            result.OutputRootFolders.First().Should().Be(@"C:\Downloads\Finished\deluge".AsOsAgnostic());
        }

        [Test]
        public void should_return_status_with_outputdirs_for_directories_in_settings()
        {
            Subject.Definition.Settings.As<DelugeSettings>().DownloadDirectory =  @"D:\Downloads\Downloading\deluge".AsOsAgnostic();
            Subject.Definition.Settings.As<DelugeSettings>().CompletedDirectory =  @"D:\Downloads\Finished\deluge".AsOsAgnostic();

            var result = Subject.GetStatus();

            result.IsLocalhost.Should().BeTrue();
            result.OutputRootFolders.Should().NotBeNull();
            result.OutputRootFolders.First().Should().Be(@"D:\Downloads\Finished\deluge".AsOsAgnostic());
        }

        [Test]
        public void should_attempt_deluge_reconnect_after_failure()
        {
            _downloading.Hash = null;
            GivenTorrents(new List<DelugeTorrent> { _downloading });
            Subject.GetItems();
            Mocker.GetMock<IDelugeProxy>()
                  .Verify(v => v.ReconnectToDaemon(It.IsAny<DelugeSettings>()), Times.Once());
            Subject.GetItems();
            Mocker.GetMock<IDelugeProxy>()
                  .Verify(v => v.ReconnectToDaemon(It.IsAny<DelugeSettings>()), Times.Once());

            _queued.Hash = "VALID_HASH";
            _queued.Name = "Valid Title";
            GivenTorrents(new List<DelugeTorrent> { _queued });
            Subject.GetItems();
            GivenTorrents(new List<DelugeTorrent> { _downloading });
            Subject.GetItems();
            Mocker.GetMock<IDelugeProxy>()
                  .Verify(v => v.ReconnectToDaemon(It.IsAny<DelugeSettings>()), Times.Exactly(2));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void Download_should_fail_as_deluge_when_its_login_fails_after_the_indexer_redirects_to_a_magnet(bool viaAnotherUrl)
        {
            GivenIndexerRedirectsToMagnet(viaAnotherUrl);
            GivenRealDelugeProxy();

            Mocker.GetMock<IHttpClient>()
                  .Setup(s => s.Execute(It.IsAny<HttpRequest>()))
                  .Returns<HttpRequest>(r => throw new HttpException(new HttpResponse(r, new HttpHeader(), Array.Empty<byte>(), HttpStatusCode.ServiceUnavailable)));

            var exception = Assert.ThrowsAsync<DownloadClientException>(() => Subject.Download(CreateRemoteEpisode(), CreateIndexer()));

            exception.Message.Should().Be("Unable to connect to Deluge, please check your settings");
        }

        [TestCase(false)]
        [TestCase(true)]
        public void Download_should_fail_as_deluge_when_its_login_cannot_validate_its_certificate(bool viaAnotherUrl)
        {
            GivenIndexerRedirectsToMagnet(viaAnotherUrl);
            GivenRealDelugeProxy();

            Mocker.GetMock<IHttpClient>()
                  .Setup(s => s.Execute(It.IsAny<HttpRequest>()))
                  .Throws(new WebException("The remote certificate is invalid", WebExceptionStatus.TrustFailure));

            var exception = Assert.ThrowsAsync<DownloadClientUnavailableException>(() => Subject.Download(CreateRemoteEpisode(), CreateIndexer()));

            exception.Message.Should().Be("Unable to connect to Deluge, certificate validation failed.");
        }

        [TestCase(false)]
        [TestCase(true)]
        public void Download_should_not_blame_the_indexer_for_the_client_failing_after_the_indexer_redirects_to_a_magnet(bool viaAnotherUrl)
        {
            GivenIndexerRedirectsToMagnet(viaAnotherUrl);

            Mocker.GetMock<IDelugeProxy>()
                  .Setup(s => s.AddTorrentFromMagnet(It.IsAny<string>(), It.IsAny<DelugeSettings>()))
                  .Throws(new WebException("Connection refused"));

            var exception = Assert.ThrowsAsync<WebException>(() => Subject.Download(CreateRemoteEpisode(), CreateIndexer()));

            exception.Message.Should().Be("Connection refused");
        }

        [TestCase(WebExceptionStatus.ConnectionClosed, "UseSsl", "DownloadClientValidationVerifySsl", "DownloadClientValidationVerifySslDetail")]
        [TestCase(WebExceptionStatus.SecureChannelFailure, "UseSsl", "DownloadClientValidationSslConnectFailure", "DownloadClientValidationSslConnectFailureDetail")]
        [TestCase(WebExceptionStatus.ConnectFailure, "Host", "DownloadClientValidationUnableToConnect", "DownloadClientValidationUnableToConnectDetail")]
        [TestCase(WebExceptionStatus.TrustFailure, "", "DownloadClientValidationUnknownException", null)]
        public void Test_should_name_the_setting_to_check_when_deluge_cannot_be_reached_at_login(WebExceptionStatus status, string propertyName, string message, string detail)
        {
            GivenRealDelugeProxy();
            GivenLocalizedPhrases();

            Mocker.GetMock<IHttpClient>()
                  .Setup(s => s.Execute(It.IsAny<HttpRequest>()))
                  .Throws(new WebException("Login failed", status));

            var failure = Subject.Test().Errors.Should().ContainSingle().Which.As<NzbDroneValidationFailure>();

            failure.PropertyName.Should().Be(propertyName);
            failure.ErrorMessage.Should().Be(message);
            failure.DetailedDescription.Should().Be(detail);
            ExceptionVerification.ExpectedErrors(1);
        }

        [Test]
        public void MarkItemAsImported_should_fail_when_deluge_cannot_be_reached()
        {
            GivenRealDelugeProxy();

            var settings = (DelugeSettings)Subject.Definition.Settings;
            settings.TvCategory = "tv-sonarr";
            settings.TvImportedCategory = "tv-imported";

            Mocker.GetMock<IHttpClient>()
                  .Setup(s => s.Execute(It.IsAny<HttpRequest>()))
                  .Throws(new WebException("Connection refused", WebExceptionStatus.ConnectFailure));

            var exception = Assert.Throws<DownloadClientUnavailableException>(() => Subject.MarkItemAsImported(new DownloadClientItem { DownloadId = "HASH", Title = _title }));

            exception.Message.Should().Be("Unable to connect to Deluge, please check your settings");
        }

        private void GivenRealDelugeProxy()
        {
            var proxy = new DelugeProxy(new CacheManager(), Mocker.Resolve<IHttpClient>(), Mocker.Resolve<Logger>());
            var mock = Mocker.GetMock<IDelugeProxy>();

            mock.Setup(s => s.AddTorrentFromMagnet(It.IsAny<string>(), It.IsAny<DelugeSettings>()))
                .Returns<string, DelugeSettings>((magnet, settings) => proxy.AddTorrentFromMagnet(magnet, settings));

            mock.Setup(s => s.GetVersion(It.IsAny<DelugeSettings>()))
                .Returns<DelugeSettings>(proxy.GetVersion);

            mock.Setup(s => s.SetTorrentLabel(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<DelugeSettings>()))
                .Callback<string, string, DelugeSettings>(proxy.SetTorrentLabel);
        }

        private void GivenLocalizedPhrases()
        {
            var localization = Mocker.GetMock<ILocalizationService>();

            localization.Setup(s => s.GetLocalizedString(It.IsAny<string>()))
                        .Returns<string>(phrase => phrase);

            localization.Setup(s => s.GetLocalizedString(It.IsAny<string>(), It.IsAny<Dictionary<string, object>>()))
                        .Returns<string, Dictionary<string, object>>((phrase, _) => phrase);
        }

        private void GivenIndexerRedirectsToMagnet(bool viaAnotherUrl)
        {
            const string magnet = "magnet:?xt=urn:btih:ZPBPA2P6ROZPKRHK44D5OW6NHXU5Z6KR&tr=udp";
            const string anotherUrl = "http://test.sonarr.tv/redirected.torrent";

            GivenRedirect(_downloadUrl, viaAnotherUrl ? anotherUrl : magnet);
            GivenRedirect(anotherUrl, magnet);
        }

        private void GivenRedirect(string url, string location)
        {
            var httpHeader = new HttpHeader();
            httpHeader["Location"] = location;

            Mocker.GetMock<IHttpClient>()
                  .Setup(s => s.GetAsync(It.Is<HttpRequest>(r => r.Url.FullUri == url)))
                  .ReturnsAsync((HttpRequest r, CancellationToken _) => new HttpResponse(r, httpHeader, Array.Empty<byte>(), HttpStatusCode.SeeOther));
        }
    }
}
