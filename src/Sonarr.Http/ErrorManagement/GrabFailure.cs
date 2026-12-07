using System;
using System.Net;
using NLog;
using NzbDrone.Common.Http;
using NzbDrone.Core.Download;
using NzbDrone.Core.Exceptions;

namespace Sonarr.Http.ErrorManagement
{
    // Shared by the release grab endpoints and SonarrErrorPipeline, which answers queue grabs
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
                    return new NzbDroneClientException(HttpStatusCode.Conflict, exception.Message);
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
                    return new NzbDroneClientException(HttpStatusCode.Conflict, exception.Message);
                case ReleaseUnavailableException or { InnerException: HttpException or WebException }:
                    // TorrentClientBase and UsenetClientBase already logged this at Error
                    logger.Debug("Couldn't grab release: {0}", exception.Message);
                    return new NzbDroneClientException(HttpStatusCode.Conflict, $"Getting release from indexer failed: {exception.Message}");
                default:
                    logger.Warn(exception, "Couldn't grab release: {0}", exception.Message);
                    return new NzbDroneClientException(HttpStatusCode.Conflict, exception.Message);
            }
        }
    }
}
