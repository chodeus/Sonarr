using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading.Tasks;
using System.Xml.Linq;
using FluentAssertions;
using Moq;
using NUnit.Framework;
using NzbDrone.Common.Http;
using NzbDrone.Core.Download;
using NzbDrone.Core.Download.Clients;
using NzbDrone.Core.Download.Clients.RTorrent;
using NzbDrone.Core.MediaFiles.TorrentInfo;
using NzbDrone.Test.Common;

namespace NzbDrone.Core.Test.Download.DownloadClientTests.RTorrentTests
{
    [TestFixture]
    public class RTorrentFixture : DownloadClientFixtureBase<RTorrent>
    {
        protected RTorrentTorrent _downloading;
        protected RTorrentTorrent _completed;

        [SetUp]
        public void Setup()
        {
            Subject.Definition = new DownloadClientDefinition();
            Subject.Definition.Settings = new RTorrentSettings()
            {
                TvCategory = null
            };

            _downloading = new RTorrentTorrent
                    {
                        Hash = "HASH",
                        IsFinished = false,
                        IsOpen = true,
                        IsActive = true,
                        Name = _title,
                        TotalSize = 1000,
                        RemainingSize = 500,
                        Path = "somepath"
                    };

            _completed = new RTorrentTorrent
                    {
                        Hash = "HASH",
                        IsFinished = true,
                        Name = _title,
                        TotalSize = 1000,
                        RemainingSize = 0,
                        Path = "somepath"
                    };

            Mocker.GetMock<ITorrentFileInfoReader>()
                  .Setup(s => s.GetHashFromTorrentFile(It.IsAny<byte[]>()))
                  .Returns("CBC2F069FE8BB2F544EAE707D75BCD3DE9DCF951");
        }

        protected void GivenSuccessfulDownload()
        {
            Mocker.GetMock<IRTorrentProxy>()
                  .Setup(s => s.AddTorrentFromUrl(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<RTorrentPriority>(), It.IsAny<string>(), It.IsAny<RTorrentSettings>()))
                  .Callback(PrepareClientToReturnCompletedItem);

            Mocker.GetMock<IRTorrentProxy>()
                  .Setup(s => s.AddTorrentFromFile(It.IsAny<string>(), It.IsAny<byte[]>(), It.IsAny<string>(), It.IsAny<RTorrentPriority>(), It.IsAny<string>(), It.IsAny<RTorrentSettings>()))
                  .Callback(PrepareClientToReturnCompletedItem);

            Mocker.GetMock<IRTorrentProxy>()
                  .Setup(s => s.HasHashTorrent(It.IsAny<string>(), It.IsAny<RTorrentSettings>()))
                  .Returns(true);
        }

        protected virtual void GivenTorrents(List<RTorrentTorrent> torrents)
        {
            if (torrents == null)
            {
                torrents = new List<RTorrentTorrent>();
            }

            Mocker.GetMock<IRTorrentProxy>()
                .Setup(s => s.GetTorrents(It.IsAny<RTorrentSettings>()))
                .Returns(torrents);
        }

        protected void PrepareClientToReturnDownloadingItem()
        {
            GivenTorrents(new List<RTorrentTorrent>
                {
                    _downloading
                });
        }

        protected void PrepareClientToReturnCompletedItem()
        {
            GivenTorrents(new List<RTorrentTorrent>
                {
                    _completed
                });
        }

        [Test]
        public void downloading_item_should_have_required_properties()
        {
            PrepareClientToReturnDownloadingItem();
            var item = Subject.GetItems().Single();
            VerifyDownloading(item);
        }

        [Test]
        public void completed_download_should_have_required_properties()
        {
            PrepareClientToReturnCompletedItem();
            var item = Subject.GetItems().Single();
            VerifyCompleted(item);
        }

        [Test]
        public async Task Download_should_return_unique_id()
        {
            GivenSuccessfulDownload();

            var remoteEpisode = CreateRemoteEpisode();

            var id = await Subject.Download(remoteEpisode, CreateIndexer());

            id.Should().NotBeNullOrEmpty();
        }

        [Test]
        public void MarkItemAsImported_should_push_the_view_and_fail_when_rtorrent_drops_the_label_request()
        {
            Subject.Definition.Settings.As<RTorrentSettings>().TvImportedCategory = "sonarr-imported";

            var proxy = new RTorrentProxy(Mocker.Resolve<IHttpClient>());

            Mocker.GetMock<IRTorrentProxy>()
                  .Setup(s => s.SetTorrentLabel(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<RTorrentSettings>()))
                  .Callback<string, string, RTorrentSettings>(proxy.SetTorrentLabel);

            Mocker.GetMock<IRTorrentProxy>()
                  .Setup(s => s.PushTorrentUniqueView(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<RTorrentSettings>()))
                  .Callback<string, string, RTorrentSettings>(proxy.PushTorrentUniqueView);

            var methods = new List<string>();

            Mocker.GetMock<IHttpClient>()
                  .Setup(s => s.Execute(It.IsAny<HttpRequest>()))
                  .Returns<HttpRequest>(request =>
                  {
                      var method = XDocument.Parse(Encoding.UTF8.GetString(request.ContentData)).Descendants("methodName").Single().Value;
                      methods.Add(method);

                      if (method == "d.custom1.set")
                      {
                          throw new WebException("Connection refused", WebExceptionStatus.ConnectFailure);
                      }

                      return new HttpResponse(request, new HttpHeader(), "<?xml version=\"1.0\"?><methodResponse><params><param><value><i4>0</i4></value></param></params></methodResponse>");
                  });

            var exception = Assert.Catch(() => Subject.MarkItemAsImported(new DownloadClientItem { DownloadId = "HASH", Title = _title }));

            exception.Message.Should().Be("Connection refused");
            methods.Should().Equal("d.views.push_back_unique", "d.custom1.set");
        }

        [Test]
        public void MarkItemAsImported_should_set_the_label_when_rtorrent_refuses_the_view()
        {
            Subject.Definition.Settings.As<RTorrentSettings>().TvImportedCategory = "sonarr-imported";

            Mocker.GetMock<IRTorrentProxy>()
                  .Setup(s => s.PushTorrentUniqueView(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<RTorrentSettings>()))
                  .Throws(new DownloadClientException("rTorrent returned error code -501: Unsupported target type found."));

            Subject.MarkItemAsImported(new DownloadClientItem { DownloadId = "HASH", Title = _title });

            Mocker.GetMock<IRTorrentProxy>()
                  .Verify(v => v.SetTorrentLabel("hash", "sonarr-imported", It.IsAny<RTorrentSettings>()), Times.Once());
            ExceptionVerification.ExpectedWarns(1);
        }
    }
}
