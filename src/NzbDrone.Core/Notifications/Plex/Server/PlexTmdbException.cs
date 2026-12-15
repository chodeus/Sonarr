using System;
using NzbDrone.Common.Exceptions;

namespace NzbDrone.Core.Notifications.Plex.Server
{
    public class PlexTmdbException : NzbDroneException
    {
        public PlexTmdbException(string message, params object[] args)
            : base(message, args)
        {
        }

        public PlexTmdbException(string message, Exception innerException)
            : base(message, innerException)
        {
        }
    }
}
