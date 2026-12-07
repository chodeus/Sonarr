using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using NLog;
using NLog.Targets;
using NUnit.Framework;
using NzbDrone.Core.Download;
using NzbDrone.Core.Download.Clients;
using NzbDrone.Core.Exceptions;
using NzbDrone.Core.Indexers;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Test.Common;
using Sonarr.Http.ErrorManagement;

namespace Sonarr.Http.Test.ErrorManagement
{
    [TestFixture]
    public class SonarrErrorPipelineFixture : TestBase
    {
        private const string QueueGrabPath = "/api/v5/queue/grab/1";
        private const string ReleaseGrabPath = "/api/v5/release";

        private readonly ReleaseInfo _release = new() { Title = "Show.Name.S01E05.1080p.WEB-DL-Group" };
        private MemoryTarget _logs;

        [SetUp]
        public void CaptureLogs()
        {
            _logs = new MemoryTarget { Layout = "${level}|${message}" };
            LogManager.Configuration.AddRuleForAllLevels(_logs);
            LogManager.ReconfigExistingLoggers();
        }

        [TearDown]
        public void StopCapturingLogs()
        {
            LogManager.Configuration.LoggingRules.Remove(LogManager.Configuration.LoggingRules.Single(r => r.Targets.Contains(_logs)));
            LogManager.ReconfigExistingLoggers();
        }

        private IEnumerable<string> Logged() => _logs.Logs.Where(l => !l.StartsWith("Trace|"));

        private static async Task<(HttpStatusCode Status, string Message)> Handle(Exception exception, string path = QueueGrabPath)
        {
            var context = new DefaultHttpContext();
            context.Request.Method = "POST";
            context.Request.Path = path;
            context.Response.Body = new MemoryStream();
            context.Features.Set<IExceptionHandlerPathFeature>(new ExceptionHandlerFeature { Error = exception, Path = path });

            await new SonarrErrorPipeline(TestLogger).HandleException(context);

            context.Response.Body.Position = 0;
            using var body = await JsonDocument.ParseAsync(context.Response.Body);

            return ((HttpStatusCode)context.Response.StatusCode, body.RootElement.GetProperty("message").GetString());
        }

        [Test]
        public async Task should_answer_a_duplicate_the_client_refused_with_its_message_at_info()
        {
            var result = await Handle(new DownloadClientDuplicateReleaseException(_release, "QBittorrent rejected the magnet link due to a conflict", new Exception("Conflict")));

            result.Should().Be((HttpStatusCode.Conflict, "QBittorrent rejected the magnet link due to a conflict"));
            Logged().Should().Equal("Info|Couldn't grab release: QBittorrent rejected the magnet link due to a conflict");
        }

        [Test]
        public async Task should_answer_a_blocklisted_release_with_its_message_at_info()
        {
            var result = await Handle(new ReleaseBlockedException(_release, "Release previously added to blocklist"));

            result.Should().Be((HttpStatusCode.Conflict, "Release previously added to blocklist"));
            Logged().Should().Equal("Info|Couldn't grab release: Release previously added to blocklist");
        }

        [Test]
        public async Task should_name_the_indexer_when_the_release_is_no_longer_available()
        {
            var result = await Handle(new ReleaseUnavailableException(_release, "Downloading torrent failed", new Exception("Not Found")));

            result.Should().Be((HttpStatusCode.Conflict, "Getting release from indexer failed: Downloading torrent failed"));
            Logged().Should().Equal("Debug|Couldn't grab release: Downloading torrent failed");
        }

        [Test]
        public async Task should_name_the_indexer_when_it_answered_the_download_with_an_http_error()
        {
            var indexerRequest = new NzbDrone.Common.Http.HttpRequest("http://indexer.example/download/1");
            var indexerError = new NzbDrone.Common.Http.HttpException(new NzbDrone.Common.Http.HttpResponse(indexerRequest, new NzbDrone.Common.Http.HttpHeader(), "", HttpStatusCode.InternalServerError));

            var result = await Handle(new ReleaseDownloadException(_release, "Downloading torrent failed", indexerError));

            result.Should().Be((HttpStatusCode.Conflict, "Getting release from indexer failed: Downloading torrent failed"));
            Logged().Should().Equal("Debug|Couldn't grab release: Downloading torrent failed");
        }

        [Test]
        public async Task should_name_the_indexer_when_it_could_not_be_reached()
        {
            var result = await Handle(new ReleaseDownloadException(_release, "Downloading nzb failed", new WebException("The operation has timed out")));

            result.Should().Be((HttpStatusCode.Conflict, "Getting release from indexer failed: Downloading nzb failed"));
            Logged().Should().Equal("Debug|Couldn't grab release: Downloading nzb failed");
        }

        [Test]
        public async Task should_not_name_the_indexer_when_the_download_client_did_not_add_the_torrent()
        {
            var result = await Handle(new ReleaseDownloadException(_release, "Downloading torrent failed"));

            result.Should().Be((HttpStatusCode.Conflict, "Downloading torrent failed"));
            Logged().Should().Equal("Warn|Couldn't grab release: Downloading torrent failed");
            ExceptionVerification.ExpectedWarns(1);
        }

        [Test]
        public async Task should_keep_braces_from_a_release_title_in_the_message()
        {
            var exception = new ReleaseDownloadException(_release, "Failed to parse magnetlink for episode '{0}': '{1}'", new FormatException("Invalid magnet"), "Show {tvdb-123} S01E05", "magnet:?xt=urn:btih:abc");

            var result = await Handle(exception);

            result.Should().Be((HttpStatusCode.Conflict, "Failed to parse magnetlink for episode 'Show {tvdb-123} S01E05': 'magnet:?xt=urn:btih:abc'"));
            Logged().Should().Equal("Warn|Couldn't grab release: Failed to parse magnetlink for episode 'Show {tvdb-123} S01E05': 'magnet:?xt=urn:btih:abc'");
            ExceptionVerification.ExpectedWarns(1);
        }

        [Test]
        public async Task should_answer_an_invalid_nzb_with_its_message()
        {
            var result = await Handle(new InvalidNzbException("Invalid NZB: Contains indexer error: {0} - {1}", 100, "Incorrect user credentials"));

            result.Should().Be((HttpStatusCode.Conflict, "Invalid NZB: Contains indexer error: 100 - Incorrect user credentials"));
            Logged().Should().Equal("Warn|Couldn't grab release: Invalid NZB: Contains indexer error: 100 - Incorrect user credentials");
            ExceptionVerification.ExpectedWarns(1);
        }

        [Test]
        public async Task should_answer_with_each_client_reason_when_every_download_client_failed()
        {
            var result = await Handle(new DownloadClientUnavailableException("All '{0}' download clients failed: {1}", DownloadProtocol.Usenet, "SABnzbd: SABnzbd rejected the NZB for an unknown reason"));

            result.Should().Be((HttpStatusCode.ServiceUnavailable, "All 'Usenet' download clients failed: SABnzbd: SABnzbd rejected the NZB for an unknown reason"));
            Logged().Should().Equal("Warn|[POST /api/v5/queue/grab/1] All 'Usenet' download clients failed: SABnzbd: SABnzbd rejected the NZB for an unknown reason");
            ExceptionVerification.ExpectedWarns(1);
        }

        [Test]
        public async Task should_answer_an_unreachable_chosen_download_client_as_unavailable()
        {
            var result = await Handle(new DownloadClientException("Failed to connect to qBittorrent, check your settings."), ReleaseGrabPath);

            result.Should().Be((HttpStatusCode.ServiceUnavailable, "Failed to connect to qBittorrent, check your settings."));
            Logged().Should().Equal("Warn|[POST /api/v5/release] Failed to connect to qBittorrent, check your settings.");
            ExceptionVerification.ExpectedWarns(1);
        }

        [Test]
        public void should_answer_a_release_the_chosen_client_rejected_with_its_message()
        {
            var translated = GrabFailure.Translate(new DownloadClientRejectedReleaseException(_release, "SABnzbd rejected the NZB for an unknown reason"), TestLogger);

            (translated.StatusCode, translated.Message).Should().Be((HttpStatusCode.Conflict, "SABnzbd rejected the NZB for an unknown reason"));
            Logged().Should().Equal("Warn|Couldn't grab release: SABnzbd rejected the NZB for an unknown reason");
            ExceptionVerification.ExpectedWarns(1);
        }

        [Test]
        public async Task should_not_log_a_grab_failure_the_release_endpoint_translated_again()
        {
            var translated = GrabFailure.Translate(new ReleaseBlockedException(_release, "Release previously added to blocklist"), TestLogger);

            var result = await Handle(translated, ReleaseGrabPath);

            result.Should().Be((HttpStatusCode.Conflict, "Release previously added to blocklist"));
            Logged().Should().Equal("Info|Couldn't grab release: Release previously added to blocklist");
        }

        [Test]
        public async Task should_still_report_any_other_exception_as_a_failed_request()
        {
            var result = await Handle(new Exception("Unexpected"));

            result.Should().Be((HttpStatusCode.InternalServerError, "Unexpected"));
            Logged().Should().Equal("Fatal|Request Failed. POST /api/v5/queue/grab/1");
            ExceptionVerification.ExpectedFatals(1);
        }
    }
}
