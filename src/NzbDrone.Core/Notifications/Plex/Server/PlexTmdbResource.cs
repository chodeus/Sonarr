using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace NzbDrone.Core.Notifications.Plex.Server
{
    public class PlexTmdbShowResource
    {
        public List<PlexTmdbSeasonResource> Seasons { get; init; }
    }

    // A season in a show's list has no episodes; a season read on its own has them
    public class PlexTmdbSeasonResource
    {
        [JsonPropertyName("season_number")]
        public int SeasonNumber { get; init; }

        public List<PlexTmdbEpisodeResource> Episodes { get; init; }
    }

    public class PlexTmdbEpisodeResource
    {
        [JsonPropertyName("season_number")]
        public int SeasonNumber { get; init; }

        [JsonPropertyName("episode_number")]
        public int EpisodeNumber { get; init; }

        public string Name { get; init; }

        // yyyy-MM-dd when TMDb has a date
        [JsonPropertyName("air_date")]
        public string AirDate { get; init; }

        // Only in an episode group
        public int? Order { get; init; }
    }

    public class PlexTmdbEpisodeGroupResource
    {
        public List<PlexTmdbGroupResource> Groups { get; init; }
    }

    public class PlexTmdbGroupResource
    {
        public int Order { get; init; }

        public List<PlexTmdbEpisodeResource> Episodes { get; init; }
    }

    public class PlexTmdbErrorResource
    {
        [JsonPropertyName("status_message")]
        public string StatusMessage { get; init; }
    }
}
