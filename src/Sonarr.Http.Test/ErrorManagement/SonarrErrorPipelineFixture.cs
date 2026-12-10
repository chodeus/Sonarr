using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using FluentValidation;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using NLog;
using NLog.Targets;
using NUnit.Framework;
using NzbDrone.Core.Download;
using NzbDrone.Core.Download.Clients;
using NzbDrone.Core.Download.Clients.QBittorrent;
using NzbDrone.Core.Exceptions;
using NzbDrone.Core.Indexers;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Core.Validation;
using NzbDrone.Test.Common;
using Sonarr.Http.ErrorManagement;

namespace Sonarr.Http.Test.ErrorManagement
{
    [TestFixture]
    public class SonarrErrorPipelineFixture : TestBase
    {
        private const string QueueGrabPath = "/api/v5/queue/grab/1";
        private const string ReleaseGrabPath = "/api/v5/release";
        private const string ApiKey = "0123456789abcdef0123456789abcdef";

        private readonly ReleaseInfo _release = new() { Title = "Show.Name.S01E05.1080p.WEB-DL-Group" };
        private MemoryTarget _logs;

        private class IndexerUrl
        {
            public string BaseUrl { get; set; }
            public int Priority { get; set; }
        }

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
            var (status, message, _) = await HandleWithDescription(exception, path);

            return (status, message);
        }

        private static async Task<(HttpStatusCode Status, string Message, string Description)> HandleWithDescription(Exception exception, string path = QueueGrabPath)
        {
            var (status, body) = await Answer(exception, path);

            return (status, body.GetProperty("message").GetString(), body.GetProperty("description").GetString());
        }

        private static async Task<(HttpStatusCode Status, JsonElement Body)> Answer(Exception exception, string path = QueueGrabPath)
        {
            var context = new DefaultHttpContext();
            context.Request.Method = "POST";
            context.Request.Path = path;
            context.Response.Body = new MemoryStream();
            context.Features.Set<IExceptionHandlerPathFeature>(new ExceptionHandlerFeature { Error = exception, Path = path });

            await new SonarrErrorPipeline(TestLogger).HandleException(context);

            context.Response.Body.Position = 0;
            using var body = await JsonDocument.ParseAsync(context.Response.Body);

            return ((HttpStatusCode)context.Response.StatusCode, body.RootElement.Clone());
        }

        private static NzbDrone.Common.Http.HttpException Refused(string url, HttpStatusCode status)
        {
            var request = new NzbDrone.Common.Http.HttpRequest(url);

            return new NzbDrone.Common.Http.HttpException(request, new NzbDrone.Common.Http.HttpResponse(request, new NzbDrone.Common.Http.HttpHeader(), "", status));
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
        public async Task should_blame_the_indexer_when_the_release_is_no_longer_available()
        {
            var result = await Handle(new ReleaseUnavailableException(_release, "Downloading torrent failed", new Exception("Not Found")));

            result.Should().Be((HttpStatusCode.Conflict, "Getting release from indexer failed: Downloading torrent failed"));
            Logged().Should().Equal("Debug|Couldn't grab release: Downloading torrent failed");
        }

        [Test]
        public async Task should_blame_the_indexer_when_it_answered_the_download_with_an_http_error()
        {
            var indexerRequest = new NzbDrone.Common.Http.HttpRequest("http://indexer.example/download/1");
            var indexerError = new NzbDrone.Common.Http.HttpException(new NzbDrone.Common.Http.HttpResponse(indexerRequest, new NzbDrone.Common.Http.HttpHeader(), "", HttpStatusCode.InternalServerError));

            var result = await Handle(new ReleaseDownloadException(_release, "Downloading torrent failed", indexerError));

            result.Should().Be((HttpStatusCode.Conflict, "Getting release from indexer failed: Downloading torrent failed"));
            Logged().Should().Equal("Debug|Couldn't grab release: Downloading torrent failed");
        }

        [Test]
        public async Task should_blame_the_indexer_when_it_could_not_be_reached()
        {
            var result = await Handle(new ReleaseDownloadException(_release, "Downloading nzb failed", new WebException("The operation has timed out")));

            result.Should().Be((HttpStatusCode.Conflict, "Getting release from indexer failed: Downloading nzb failed"));
            Logged().Should().Equal("Debug|Couldn't grab release: Downloading nzb failed");
        }

        [Test]
        public async Task should_not_blame_the_indexer_when_the_download_client_did_not_add_the_torrent()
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

        [TestCase("apikey", "0123456789abcdef0123456789abcdef")]
        [TestCase("ma_password", "sab-secret-password")]
        public async Task should_remove_a_download_client_secret_from_the_answer(string parameter, string secret)
        {
            var request = new NzbDrone.Common.Http.HttpRequest($"http://sabnzbd:8080/api?mode=addfile&cat=tv&{parameter}={secret}") { Method = System.Net.Http.HttpMethod.Post };
            var clientError = new NzbDrone.Common.Http.HttpException(request, new NzbDrone.Common.Http.HttpResponse(request, new NzbDrone.Common.Http.HttpHeader(), "", HttpStatusCode.Forbidden));
            var exception = new DownloadClientUnavailableException("All '{0}' download clients failed: {1}", new DownloadClientException("Unable to connect to SABnzbd, {0}", clientError, clientError.Message), DownloadProtocol.Usenet, $"SABnzbd: Unable to connect to SABnzbd, {clientError.Message}");

            var result = await HandleWithDescription(exception);

            result.Status.Should().Be(HttpStatusCode.ServiceUnavailable);
            result.Message.Should().StartWith("All 'Usenet' download clients failed: SABnzbd: Unable to connect to SABnzbd, HTTP request failed: [403:Forbidden] [POST]").And.Contain($"{parameter}=(removed)").And.NotContain(secret);
            result.Description.Should().Contain($"{parameter}=(removed)").And.NotContain(secret);
            ExceptionVerification.ExpectedWarns(1);
        }

        [Test]
        public async Task should_remove_a_tracker_passkey_from_the_answer_to_a_grab_failure()
        {
            const string passkey = "fedcba9876543210fedcba9876543210";
            var magnet = $"magnet:?xt=urn:btih:abc&tr=http://tracker.example/announce.php?passkey={passkey}";

            var result = await HandleWithDescription(new ReleaseDownloadException(_release, "Failed to parse magnetlink for episode '{0}': '{1}'", new FormatException("Invalid magnet"), "Show S01E05", magnet));

            result.Status.Should().Be(HttpStatusCode.Conflict);
            result.Message.Should().StartWith("Failed to parse magnetlink for episode 'Show S01E05': 'magnet:?xt=urn:btih:abc").And.Contain("passkey=(removed)").And.NotContain(passkey);
            result.Description.Should().Contain("passkey=(removed)").And.NotContain(passkey);
            ExceptionVerification.ExpectedWarns(1);
        }

        [TestCase("https%3A%2F%2Ftracker.example%2Fannounce.php%3Ftorrent_pass%3Dfedcba9876543210%26size%3D1", "fedcba9876543210", "%3D(removed)%26size%3D1")]
        [TestCase("https%3A%2F%2Ftracker.example%2Fannounce%3Fuid%3D7%26passkey%3Dfedcba98%26size%3D1", "fedcba98", "%3D(removed)%26size%3D1")]
        [TestCase("https%3A%2F%2Ftrackeruser%3Afedcba98%40tracker.example%2Fannounce", "fedcba98", "https%3A%2F%2F(removed)%40tracker.example%2Fannounce")]
        [TestCase("https%3A%2F%2Ftracker.example%2Fannounce%3Fpasskey=fedcba98%26size%3D1", "fedcba98", "%3Fpasskey=(removed)%26size%3D1")]
        public async Task should_remove_encoded_tracker_credentials_from_the_answer_when_every_download_client_failed(string tracker, string secret, string kept)
        {
            var magnet = "magnet:?xt=urn:btih:abc&tr=" + tracker;
            var clientError = new DownloadClientException("Deluge failed to add magnet " + magnet);
            var exception = new DownloadClientUnavailableException("All '{0}' download clients failed: {1}", DownloadProtocol.Torrent, $"Deluge: {clientError.Message}");

            var result = await HandleWithDescription(exception);

            result.Status.Should().Be(HttpStatusCode.ServiceUnavailable);
            result.Message.Should().StartWith("All 'Torrent' download clients failed: Deluge: Deluge failed to add magnet magnet:?xt=urn:btih:abc").And.Contain(kept).And.NotContain(secret);
            result.Description.Should().Contain(kept).And.NotContain(secret);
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
        public void should_log_the_exception_only_with_a_grab_failure_it_warns_about()
        {
            var exceptions = new MemoryTarget { Layout = "${level}|${exception:format=Type}" };
            LogManager.Configuration.AddRuleForAllLevels(exceptions);
            LogManager.ReconfigExistingLoggers();

            try
            {
                GrabFailure.Translate(new ReleaseBlockedException(_release, "Release previously added to blocklist"), TestLogger);
                GrabFailure.Translate(new ReleaseUnavailableException(_release, "Downloading torrent failed"), TestLogger);
                GrabFailure.Translate(new InvalidNzbException("Invalid NZB: No files [{0}]", "Show.Name.S01E05.nzb"), TestLogger);
            }
            finally
            {
                LogManager.Configuration.LoggingRules.Remove(LogManager.Configuration.LoggingRules.Single(r => r.Targets.Contains(exceptions)));
                LogManager.ReconfigExistingLoggers();
            }

            exceptions.Logs.Where(l => !l.StartsWith("Trace|")).Should().Equal("Info|", "Debug|", "Warn|NzbDrone.Core.Download.InvalidNzbException");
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
        public async Task should_remove_a_key_from_the_answer_to_any_other_exception()
        {
            var result = await HandleWithDescription(new Exception($"Indexer answered nothing for https://indexer.example/api?t=caps&apikey={ApiKey}"));

            result.Status.Should().Be(HttpStatusCode.InternalServerError);
            result.Message.Should().Be("Indexer answered nothing for https://indexer.example/api?t=caps&apikey=(removed)");
            result.Description.Should().StartWith("System.Exception: Indexer answered nothing for https://indexer.example/api?t=caps&apikey=(removed)").And.NotContain(ApiKey);
            ExceptionVerification.ExpectedFatals(1);
        }

        [Test]
        public async Task should_remove_a_key_from_an_api_error_answer()
        {
            var (status, body) = await Answer(new Sonarr.Http.REST.BadRequestException($"Indexer refused https://indexer.example/api?t=search&apikey={ApiKey}"));

            status.Should().Be(HttpStatusCode.BadRequest);
            body.GetProperty("message").GetString().Should().Be("BadRequest: Indexer refused https://indexer.example/api?t=search&apikey=(removed)");
            body.GetProperty("content").GetString().Should().Be("Indexer refused https://indexer.example/api?t=search&apikey=(removed)");
            ExceptionVerification.ExpectedWarns(1);
        }

        [Test]
        public async Task should_remove_a_key_from_an_indexer_test_answer()
        {
            var refused = Refused($"https://indexer.example/api?t=caps&apikey={ApiKey}", HttpStatusCode.Unauthorized);
            var failure = new NzbDroneValidationFailure(string.Empty, $"Unable to connect to indexer, invalid credentials. {refused.Message}.");

            var (status, body) = await Answer(new ValidationException(new List<NzbDroneValidationFailure> { failure }));

            status.Should().Be(HttpStatusCode.BadRequest);
            body[0].GetProperty("errorMessage").GetString().Should().Be("Unable to connect to indexer, invalid credentials. HTTP request failed: [401:Unauthorized] [GET] at [https://indexer.example/api?t=caps&apikey=(removed)");
            ExceptionVerification.ExpectedWarns(1);
        }

        [Test]
        public async Task should_remove_a_key_from_a_download_client_test_answer_and_keep_its_other_fields()
        {
            var refused = Refused($"http://sabnzbd:8080/api?mode=version&apikey={ApiKey}&output=json", HttpStatusCode.Forbidden);
            var failure = new NzbDroneValidationFailure("Host", "Unable to connect to SABnzbd") { DetailedDescription = refused.Message, InfoLink = "https://wiki.servarr.com/sonarr/settings#download-clients", IsWarning = true };

            var (status, body) = await Answer(new ValidationException(new List<NzbDroneValidationFailure> { failure }));

            status.Should().Be(HttpStatusCode.BadRequest);
            body[0].GetProperty("propertyName").GetString().Should().Be("Host");
            body[0].GetProperty("errorMessage").GetString().Should().Be("Unable to connect to SABnzbd");
            body[0].GetProperty("detailedDescription").GetString().Should().Be("HTTP request failed: [403:Forbidden] [GET] at [http://sabnzbd:8080/api?mode=version&apikey=(removed)&output=json]");
            body[0].GetProperty("infoLink").GetString().Should().Be("https://wiki.servarr.com/sonarr/settings#download-clients");
            body[0].GetProperty("isWarning").GetBoolean().Should().BeTrue();
            ExceptionVerification.ExpectedWarns(1);
        }

        [Test]
        public async Task should_leave_out_a_refused_text_value_and_keep_one_that_is_not_text()
        {
            var validator = new InlineValidator<IndexerUrl>();
            validator.RuleFor(c => c.BaseUrl).ValidRootUrl();
            validator.RuleFor(c => c.Priority).InclusiveBetween(1, 50);
            var failures = (await validator.ValidateAsync(new IndexerUrl { BaseUrl = $"indexer.example/api?apikey={ApiKey}", Priority = 51 })).Errors;

            var (status, body) = await Answer(new ValidationException(failures));

            status.Should().Be(HttpStatusCode.BadRequest);
            body.GetRawText().Should().NotContain(ApiKey);
            body[0].TryGetProperty("attemptedValue", out _).Should().BeFalse();
            body[0].GetProperty("formattedMessagePlaceholderValues").GetProperty("propertyValue").ValueKind.Should().Be(JsonValueKind.Null);
            body[1].GetProperty("attemptedValue").GetInt32().Should().Be(51);
            body[1].GetProperty("formattedMessagePlaceholderValues").GetProperty("propertyValue").GetInt32().Should().Be(51);
            ExceptionVerification.ExpectedWarns(1);
        }

        [Test]
        public async Task should_leave_out_a_stored_password_the_settings_validator_refused()
        {
            const string password = "ordinary-secret";
            var settings = new QBittorrentSettings { ApiKey = "fakeApiKey0123456789", Password = password };

            var (status, body) = await Answer(new ValidationException(settings.Validate().Errors));

            status.Should().Be(HttpStatusCode.BadRequest);
            body.GetRawText().Should().NotContain(password);
            body[0].GetProperty("propertyName").GetString().Should().Be("Password");
            body[0].GetProperty("errorMessage").GetString().Should().Be("Password must be empty when using API Key.");
            body[0].TryGetProperty("attemptedValue", out _).Should().BeFalse();
            ExceptionVerification.ExpectedWarns(1);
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
