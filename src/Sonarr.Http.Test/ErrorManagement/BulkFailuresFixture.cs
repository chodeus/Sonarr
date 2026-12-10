using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using FluentAssertions;
using NLog;
using NLog.Targets;
using NUnit.Framework;
using NzbDrone.Core.Download;
using NzbDrone.Core.Download.Clients;
using NzbDrone.Core.Exceptions;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Test.Common;
using Sonarr.Http.ErrorManagement;

namespace Sonarr.Http.Test.ErrorManagement
{
    [TestFixture]
    public class BulkFailuresFixture : TestBase
    {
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

        [Test]
        public void should_warn_once_with_every_line_when_one_cause_fails_every_item()
        {
            var failures = new BulkFailures("remove");

            failures.Try("Series.S01E01.1080p", () => throw new DownloadClientException("Failed to remove torrent from qBittorrent"));
            failures.Try("Series.S01E02.1080p", () => throw new DownloadClientException("Failed to remove torrent from qBittorrent"));
            failures.Try("Series.S01E03.1080p", () => throw new InvalidOperationException("Download client 1 is disabled, deleted or has invalid settings"));

            var answer = Assert.Throws<NzbDroneClientException>(failures.ThrowIfAny);

            const string message = "Couldn't remove:\n" +
                                   "Series.S01E01.1080p: Failed to remove torrent from qBittorrent\n" +
                                   "Series.S01E02.1080p: Failed to remove torrent from qBittorrent\n" +
                                   "Series.S01E03.1080p: Download client 1 is disabled, deleted or has invalid settings";

            answer.StatusCode.Should().Be(HttpStatusCode.Conflict);
            answer.Message.Should().Be(message);
            Logged().Should().Equal(
                "Debug|Couldn't remove Series.S01E01.1080p",
                "Debug|Couldn't remove Series.S01E02.1080p",
                "Debug|Couldn't remove Series.S01E03.1080p",
                "Warn|" + message);
            ExceptionVerification.ExpectedWarns(1);
        }

        [Test]
        public void should_log_an_unexpected_failure_as_an_error_once_however_many_items_it_fails()
        {
            var failures = new BulkFailures("grab");

            failures.Try("Series.S01E01.1080p", () => throw new NullReferenceException("Object reference not set to an instance of an object."));
            failures.Try("Series.S01E02.1080p", () => throw new NullReferenceException("Object reference not set to an instance of an object."));

            Assert.Throws<NzbDroneClientException>(failures.ThrowIfAny);

            Logged().Should().Equal(
                "Error|Couldn't grab Series.S01E01.1080p",
                "Debug|Couldn't grab Series.S01E02.1080p",
                "Warn|Couldn't grab:\n" +
                "Series.S01E01.1080p: Object reference not set to an instance of an object.\n" +
                "Series.S01E02.1080p: Object reference not set to an instance of an object.");
            ExceptionVerification.ExpectedErrors(1);
            ExceptionVerification.ExpectedWarns(1);
        }

        [Test]
        public void should_log_each_failed_grab_at_debug_and_warn_once_naming_every_one()
        {
            var failures = new BulkFailures("grab");

            failures.Try("Series.S01E01.1080p", () => throw new InvalidNzbException("Invalid NZB: No files [{0}]", "Series.S01E01.1080p.nzb"));
            failures.Try("Series.S01E02.1080p", () => throw new InvalidNzbException("Invalid NZB: No files [{0}]", "Series.S01E02.1080p.nzb"));
            failures.Try("Series.S01E03.1080p", () => throw new ReleaseDownloadException(new ReleaseInfo { Title = "Series.S01E03.1080p" }, "Downloading torrent failed"));
            failures.Try("Series.S01E04.1080p", () => throw new ReleaseUnavailableException(new ReleaseInfo { Title = "Series.S01E04.1080p" }, "Downloading torrent failed"));

            Assert.Throws<NzbDroneClientException>(failures.ThrowIfAny);

            Logged().Should().Equal(
                "Debug|Couldn't grab Series.S01E01.1080p",
                "Debug|Couldn't grab Series.S01E02.1080p",
                "Debug|Couldn't grab Series.S01E03.1080p",
                "Debug|Couldn't grab Series.S01E04.1080p",
                "Warn|Couldn't grab:\n" +
                "Series.S01E01.1080p: Invalid NZB: No files [Series.S01E01.1080p.nzb]\n" +
                "Series.S01E02.1080p: Invalid NZB: No files [Series.S01E02.1080p.nzb]\n" +
                "Series.S01E03.1080p: Downloading torrent failed\n" +
                "Series.S01E04.1080p: Getting release from indexer failed: Downloading torrent failed");
            ExceptionVerification.ExpectedWarns(1);
        }

        private IEnumerable<string> Logged() => _logs.Logs.Where(l => !l.StartsWith("Trace|") && !l.Contains("--- "));
    }
}
