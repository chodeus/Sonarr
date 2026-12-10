using System;
using NzbDrone.Core.Parser.Model;

namespace NzbDrone.Core.Exceptions
{
    public class ReleaseAlreadyInDownloadClientException : DownloadClientDuplicateReleaseException
    {
        public ReleaseAlreadyInDownloadClientException(ReleaseInfo release, string infoHash, string message, Exception innerException)
            : base(release, message, innerException)
        {
            InfoHash = infoHash;
        }

        public string InfoHash { get; }
    }
}
