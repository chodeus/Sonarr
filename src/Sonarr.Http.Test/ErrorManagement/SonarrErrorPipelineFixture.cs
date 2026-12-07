using System;
using System.IO;
using System.Net;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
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
        private readonly ReleaseInfo _release = new() { Title = "Show.Name.S01E05.1080p.WEB-DL-Group" };

        private static async Task<(HttpStatusCode Status, string Message)> Handle(Exception exception)
        {
            var context = new DefaultHttpContext();
            context.Request.Method = "POST";
            context.Request.Path = "/api/v5/queue/grab/1";
            context.Response.Body = new MemoryStream();
            context.Features.Set<IExceptionHandlerPathFeature>(new ExceptionHandlerFeature { Error = exception, Path = "/api/v5/queue/grab/1" });

            await new SonarrErrorPipeline(TestLogger).HandleException(context);

            context.Response.Body.Position = 0;
            using var body = await JsonDocument.ParseAsync(context.Response.Body);

            return ((HttpStatusCode)context.Response.StatusCode, body.RootElement.GetProperty("message").GetString());
        }

        [Test]
        public async Task should_answer_a_duplicate_the_client_refused_with_its_message_and_no_warning()
        {
            var result = await Handle(new DownloadClientDuplicateReleaseException(_release, "QBittorrent rejected the magnet link due to a conflict", new Exception("Conflict")));

            result.Should().Be((HttpStatusCode.Conflict, "QBittorrent rejected the magnet link due to a conflict"));
            ExceptionVerification.ExpectedWarns(0);
        }

        [Test]
        public async Task should_answer_a_blocklisted_release_with_its_message_and_no_warning()
        {
            var result = await Handle(new ReleaseBlockedException(_release, "Release previously added to blocklist"));

            result.Should().Be((HttpStatusCode.Conflict, "Release previously added to blocklist"));
            ExceptionVerification.ExpectedWarns(0);
        }

        [Test]
        public async Task should_name_the_indexer_when_the_release_is_no_longer_available()
        {
            var result = await Handle(new ReleaseUnavailableException(_release, "Downloading torrent failed", new Exception("Not Found")));

            result.Should().Be((HttpStatusCode.Conflict, "Getting release from indexer failed: Downloading torrent failed"));
            ExceptionVerification.ExpectedWarns(1);
        }

        [Test]
        public async Task should_answer_a_release_the_client_rejected_with_its_message()
        {
            var result = await Handle(new DownloadClientRejectedReleaseException(_release, "SABnzbd rejected the NZB for an unknown reason"));

            result.Should().Be((HttpStatusCode.Conflict, "SABnzbd rejected the NZB for an unknown reason"));
            ExceptionVerification.ExpectedWarns(1);
        }

        [Test]
        public async Task should_keep_braces_from_a_release_title_in_the_message()
        {
            var exception = new ReleaseDownloadException(_release, "Failed to parse magnetlink for episode '{0}': '{1}'", new UriFormatException("Invalid URI"), "Show {tvdb-123} S01E05", "magnet:?xt=urn:btih:abc");

            var result = await Handle(exception);

            result.Should().Be((HttpStatusCode.Conflict, "Failed to parse magnetlink for episode 'Show {tvdb-123} S01E05': 'magnet:?xt=urn:btih:abc'"));
            ExceptionVerification.ExpectedWarns(1);
        }

        [Test]
        public async Task should_answer_an_invalid_nzb_with_its_message()
        {
            var result = await Handle(new InvalidNzbException("Invalid NZB: Contains indexer error: {0} - {1}", 100, "Incorrect user credentials"));

            result.Should().Be((HttpStatusCode.Conflict, "Invalid NZB: Contains indexer error: 100 - Incorrect user credentials"));
            ExceptionVerification.ExpectedWarns(1);
        }

        [Test]
        public async Task should_answer_an_unreachable_download_client_as_unavailable()
        {
            var result = await Handle(new DownloadClientUnavailableException("All '{0}' download clients failed", DownloadProtocol.Torrent));

            result.Should().Be((HttpStatusCode.ServiceUnavailable, "All 'Torrent' download clients failed"));
            ExceptionVerification.ExpectedWarns(1);
        }

        [Test]
        public async Task should_log_a_release_endpoint_grab_failure_once()
        {
            var translated = GrabFailure.Translate(new ReleaseUnavailableException(_release, "Downloading torrent failed", new Exception("Not Found")), TestLogger);

            var result = await Handle(translated);

            result.Should().Be((HttpStatusCode.Conflict, "Getting release from indexer failed: Downloading torrent failed"));
            ExceptionVerification.ExpectedWarns(1);
        }

        [Test]
        public async Task should_still_report_any_other_exception_as_a_failed_request()
        {
            var result = await Handle(new Exception("Unexpected"));

            result.Should().Be((HttpStatusCode.InternalServerError, "Unexpected"));
            ExceptionVerification.ExpectedFatals(1);
        }
    }
}
