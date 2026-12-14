using System.Collections.Generic;
using Newtonsoft.Json;
using Newtonsoft.Json.Serialization;
using NzbDrone.Core.Notifications.Plex.PlexTv;

namespace NzbDrone.Core.Notifications.Plex.Server
{
    public class PlexSeries
    {
        public PlexSeries()
        {
            Guids = new List<PlexSectionItemGuid>();
        }

        [JsonProperty("ratingKey")]
        public int Id { get; set; }

        public string Title { get; set; }

        [JsonProperty("guid")]
        public string Guid { get; set; }

        // Plex sends "guid" and "Guid"; default naming keeps this one apart under Sonarr's camel-casing
        [JsonProperty("Guid", NamingStrategyType = typeof(DefaultNamingStrategy))]
        public List<PlexSectionItemGuid> Guids { get; set; }

        public PlexPreferences Preferences { get; set; }
    }

    public class PlexSeriesContainer
    {
        public PlexSeriesContainer()
        {
            Series = new List<PlexSeries>();
        }

        [JsonProperty("Metadata")]
        public List<PlexSeries> Series { get; set; }
    }
}
