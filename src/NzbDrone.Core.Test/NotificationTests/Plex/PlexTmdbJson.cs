using System.Linq;

namespace NzbDrone.Core.Test.NotificationTests.Plex
{
    // TMDb answers in their real shape, for show 1001
    public static class PlexTmdbJson
    {
        public const string GroupId = "0123456789abcdef01234567";

        public static string Show(params int[] seasons)
        {
            var list = seasons.Select(n => $$"""{"air_date":"2010-01-01","episode_count":3,"id":{{2000 + n}},"name":"Season {{n}}","overview":"","poster_path":null,"season_number":{{n}},"vote_average":0.0}""");

            return $$"""{"adult":false,"first_air_date":"2010-01-01","id":1001,"name":"Series Title","number_of_seasons":{{seasons.Length}},"seasons":[{{string.Join(",", list)}}],"status":"Ended","type":"Scripted"}""";
        }

        public static string Season(int season, params (string Name, string AirDate)[] episodes)
        {
            var list = episodes.Select((e, i) => $$"""{"air_date":{{(e.AirDate == null ? "null" : $"\"{e.AirDate}\"")}},"episode_number":{{i + 1}},"episode_type":"standard","id":{{3000 + i}},"name":"{{e.Name}}","overview":"","production_code":"","runtime":22,"season_number":{{season}},"show_id":1001,"still_path":null,"vote_average":0.0,"vote_count":0,"crew":[],"guest_stars":[]}""");

            return $$"""{"_id":"0123456789abcdef0000000{{season}}","air_date":"2010-01-01","episodes":[{{string.Join(",", list)}}],"id":{{2000 + season}},"name":"Season {{season}}","networks":[],"overview":"","poster_path":null,"season_number":{{season}},"vote_average":0.0}""";
        }

        public static string Group(params (int Order, (int Order, int Season, int Number, string Name)[] Episodes)[] groups)
        {
            var list = groups.Select(g => $$"""{"id":"0123456789abcdef0000000{{g.Order}}","name":"Season {{g.Order}}","order":{{g.Order}},"episodes":[{{string.Join(",", g.Episodes.Select(e =>
                $$$"""{"air_date":null,"episode_number":{{{e.Number}}},"episode_type":"standard","id":{{{3100 + e.Order}}},"name":"{{{e.Name}}}","overview":"","production_code":"","runtime":22,"season_number":{{{e.Season}}},"show_id":1001,"still_path":null,"vote_average":0.0,"vote_count":0,"order":{{{e.Order}}}}"""))}}],"locked":false}""");

            return $$"""{"description":"","episode_count":4,"group_count":{{groups.Length}},"groups":[{{string.Join(",", list)}}],"id":"{{GroupId}}","name":"DVD Order","network":null,"type":3}""";
        }
    }
}
