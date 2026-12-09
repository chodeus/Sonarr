using System;
using System.Net;
using NLog;
using NzbDrone.Common.Http;
using NzbDrone.Core.Download;
using NzbDrone.Core.Exceptions;

namespace Sonarr.Http.ErrorManagement
{
    // Shared by the release grab endpoints, BulkFailures and SonarrErrorPipeline, which answers every other request
    public static class GrabFailure
    {
        public static NzbDroneClientException Translate(Exception exception, Logger logger)
        {
            var (reason, level) = Classify(exception);

            if (reason == null)
            {
                return null;
            }

            // Only a warning carries the stack: the Info and Debug cases are routine or already logged
            logger.Log(level, level == LogLevel.Warn ? exception : null, "Couldn't grab release: {0}", exception.Message);

            // ErrorModel cleanses this message when the error pipeline answers with it
            return new NzbDroneClientException(HttpStatusCode.Conflict, reason);
        }

        // For BulkFailures, which logs each item at Debug and warns once for all of them
        public static string Reason(Exception exception)
        {
            return Classify(exception).Reason;
        }

        private static (string Reason, LogLevel Level) Classify(Exception exception)
        {
            return exception switch
            {
                DownloadClientDuplicateReleaseException or ReleaseBlockedException => (exception.Message, LogLevel.Info),

                // TorrentClientBase and UsenetClientBase already logged this at Error
                ReleaseUnavailableException or ReleaseDownloadException { InnerException: HttpException or WebException } => ($"Getting release from indexer failed: {exception.Message}", LogLevel.Debug),
                ReleaseDownloadException or InvalidNzbException => (exception.Message, LogLevel.Warn),
                _ => (null, null)
            };
        }
    }
}
