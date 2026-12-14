using System.Collections.Generic;
using Newtonsoft.Json;

namespace NzbDrone.Core.Notifications.Plex.Server
{
    public class PlexActivity
    {
        public string Type { get; set; }
        public string Title { get; set; }
        public PlexActivityContext Context { get; set; }
    }

    public class PlexActivityContext
    {
        [JsonProperty("librarySectionID")]
        public int? SectionId { get; set; }
    }

    public class PlexActivitiesContainer
    {
        public PlexActivitiesContainer()
        {
            Activities = new List<PlexActivity>();
        }

        [JsonProperty("Activity")]
        public List<PlexActivity> Activities { get; set; }
    }
}
