using System;
using System.Net;
using NLog;
using NzbDrone.Common.Http;
using NzbDrone.Common.Instrumentation;
using NzbDrone.Core.Download;
using NzbDrone.Core.Exceptions;

namespace Sonarr.Http.ErrorManagement
{
    // Shared by the release grab endpoints and SonarrErrorPipeline, which answers every other request
    public static class GrabFailure
    {
        public static NzbDroneClientException Translate(Exception exception, Logger logger)
        {
            switch (exception)
            {
                case ReleaseDownloadException releaseDownloadException:
                    return Translate(releaseDownloadException, logger);
                case InvalidNzbException:
                    logger.Warn(exception, "Couldn't grab release: {0}", exception.Message);
                    return Answer(exception.Message);
                default:
                    return null;
            }
        }

        public static NzbDroneClientException Translate(ReleaseDownloadException exception, Logger logger)
        {
            switch (exception)
            {
                case DownloadClientDuplicateReleaseException or ReleaseBlockedException:
                    logger.Info("Couldn't grab release: {0}", exception.Message);
                    return Answer(exception.Message);
                case ReleaseUnavailableException or { InnerException: HttpException or WebException }:
                    // TorrentClientBase and UsenetClientBase already logged this at Error
                    logger.Debug("Couldn't grab release: {0}", exception.Message);
                    return Answer($"Getting release from indexer failed: {exception.Message}");
                default:
                    logger.Warn(exception, "Couldn't grab release: {0}", exception.Message);
                    return Answer(exception.Message);
            }
        }

        // Logs are cleansed by their targets, answers are not: a client's error can carry its URL with an API key
        private static NzbDroneClientException Answer(string message)
        {
            return new NzbDroneClientException(HttpStatusCode.Conflict, CleanseLogMessage.Cleanse(message));
        }
    }
}
