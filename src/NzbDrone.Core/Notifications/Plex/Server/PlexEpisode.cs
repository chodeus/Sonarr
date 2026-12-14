using System.Collections.Generic;
using Newtonsoft.Json;

namespace NzbDrone.Core.Notifications.Plex.Server
{
    public class PlexEpisode
    {
        public PlexEpisode()
        {
            Media = new List<PlexMedia>();
        }

        [JsonProperty("ratingKey")]
        public int Id { get; set; }

        [JsonProperty("guid")]
        public string Guid { get; set; }

        public string Title { get; set; }

        [JsonProperty("parentIndex")]
        public int? SeasonNumber { get; set; }

        [JsonProperty("index")]
        public int? EpisodeNumber { get; set; }

        [JsonProperty("originallyAvailableAt")]
        public string AirDate { get; set; }

        public List<PlexMedia> Media { get; set; }
    }

    public class PlexMedia
    {
        public PlexMedia()
        {
            Parts = new List<PlexMediaPart>();
        }

        [JsonProperty("Part")]
        public List<PlexMediaPart> Parts { get; set; }
    }

    public class PlexMediaPart
    {
        public string File { get; set; }
    }

    public class PlexEpisodesContainer
    {
        public PlexEpisodesContainer()
        {
            Episodes = new List<PlexEpisode>();
        }

        [JsonProperty("Metadata")]
        public List<PlexEpisode> Episodes { get; set; }
    }
}
