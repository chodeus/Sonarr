using NzbDrone.Core.Messaging.Commands;

namespace NzbDrone.Core.Notifications.Plex.Server
{
    public class MatchPlexEpisodeOrderCommand : Command
    {
        public MatchPlexEpisodeOrderCommand()
        {
        }

        public MatchPlexEpisodeOrderCommand(int seriesId, int notificationId)
        {
            SeriesId = seriesId;
            NotificationId = notificationId;
        }

        public int SeriesId { get; set; }

        // The connection's id, not its settings: command bodies are saved to the Commands table, auth token included
        public int NotificationId { get; set; }
    }
}
