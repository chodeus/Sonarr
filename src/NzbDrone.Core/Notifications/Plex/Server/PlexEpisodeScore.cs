using System;
using System.Collections.Generic;
using System.Linq;
using NzbDrone.Core.MediaFiles;

namespace NzbDrone.Core.Notifications.Plex.Server
{
    public class PlexEpisodeScore
    {
        public PlexEpisodeScore(List<EpisodeFile> files)
        {
            Files = files;
        }

        public List<EpisodeFile> Files { get; }
        public Dictionary<PlexEpisodeMatch, int> Verdicts { get; } = Enum.GetValues<PlexEpisodeMatch>().ToDictionary(v => v, _ => 0);
        public List<(int FileId, string Shown)> Shifted { get; } = new();
        public int Unmatched { get; set; }
        public int NotListed { get; set; }
        public int Right => Verdicts[PlexEpisodeMatch.Right];
    }
}
