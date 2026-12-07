using System;
using System.Net;
using NLog;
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
                case DownloadClientDuplicateReleaseException or ReleaseBlockedException:
                    logger.Info("Couldn't grab release: {0}", exception.Message);
                    return new NzbDroneClientException(HttpStatusCode.Conflict, exception.Message);
                case ReleaseUnavailableException:
                    logger.Warn(exception, "Couldn't grab release: {0}", exception.Message);
                    return new NzbDroneClientException(HttpStatusCode.Conflict, $"Getting release from indexer failed: {exception.Message}");
                case ReleaseDownloadException or InvalidNzbException:
                    logger.Warn(exception, "Couldn't grab release: {0}", exception.Message);
                    return new NzbDroneClientException(HttpStatusCode.Conflict, exception.Message);
                default:
                    return null;
            }
        }
    }
}
