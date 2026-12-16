using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using Moq;
using NzbDrone.Common.Http;
using NzbDrone.Core.Configuration;
using NzbDrone.Core.Notifications.Plex.Server;
using NzbDrone.Test.Common.AutoMoq;

namespace NzbDrone.Core.Test.NotificationTests.Plex
{
    // Answers Plex requests by path through the real PlexServerProxy; a path's last body repeats
    public class PlexServerStub
    {
        public const string File1 = "/tv/Series Title/Season 01/Series Title - S01E01.mkv";
        public const string File2 = "/tv/Series Title/Season 01/Series Title - S01E02.mkv";
        public const string ShowOrders = ":Library default|tmdbAiring:The Movie Database (Aired)|tvdbAiring:Deprecated - TheTVDB (Aired)|tvdbDvd:Deprecated - TheTVDB (DVD)";
        public const string Refreshing = $$$"""{"MediaContainer": {"size": 2, "Activity": [{"uuid": "00000000-0000-0000-0000-000000000003", "type": "library.update.item.metadata", "cancellable": false, "userID": 1, "title": "Updating Metadata", "subtitle": "Series Title S01", "progress": 12}, {{{MusicAnalysis}}}]}}""";
        public const string NotRefreshing = $$$"""{"MediaContainer": {"size": 1, "Activity": [{{{MusicAnalysis}}}]}}""";

        private const string MusicAnalysis = """{"uuid": "00000000-0000-0000-0000-000000000002", "type": "media.generate.music.analysis", "cancellable": false, "userID": 1, "title": "Sonic Analysis", "subtitle": "Processing 2 albums", "progress": 100}""";

        private readonly Dictionary<string, Queue<string>> _responses = new();
        private readonly HashSet<string> _downHosts = new();

        public PlexServerStub(AutoMoqer mocker)
        {
            mocker.GetMock<IConfigService>().SetupGet(s => s.PlexClientIdentifier).Returns("00000000-0000-0000-0000-000000000000");
            mocker.GetMock<IHttpClient>().Setup(s => s.Execute(It.IsAny<HttpRequest>())).Returns<HttpRequest>(Respond);
            mocker.SetConstant<IPlexServerProxy>(mocker.Resolve<PlexServerProxy>());

            Given("/library/sections", """
                {"MediaContainer": {"size": 3, "allowSync": false, "title1": "Plex Library", "Directory": [
                  {"key": "2", "type": "show", "title": "TV Shows", "language": "en-US", "Location": [{"id": 1, "path": "/tv"}]},
                  {"key": "3", "type": "artist", "title": "Music", "language": "en-US", "Location": [{"id": 2, "path": "/music"}]},
                  {"key": "4", "type": "show", "title": "TV 4K", "language": "en-US", "Location": [{"id": 3, "path": "/tv4k"}]}
                ]}}
                """);
            GivenShowGuid("tvdb://12345");
            Given("/library/sections/4/all", """
                {"MediaContainer": {"size": 1, "librarySectionID": 4, "title1": "TV 4K", "viewGroup": "show", "Metadata": [
                  {"ratingKey": "2001", "guid": "plex://show/0123456789abcdef01234567", "type": "show", "title": "Series Title", "Guid": [{"id": "tvdb://12345"}]}
                ]}}
                """);
            GivenActivities();
            GivenLeaves(("plex://episode/1", "Pilot", File1), ("plex://episode/2", "Second Night", File2));
            GivenShowOrdering("", ShowOrders);
            GivenSectionOrdering("tmdbAiring");
            Given("/library/metadata/1001/prefs", "");
            Given("/library/metadata/1001/refresh", "");
        }

        public List<string> Requests { get; } = new();

        // Each PUT as "<path>?showOrdering=<value>" or "<path>"
        public List<string> Puts { get; } = new();

        public void Given(string path, params string[] bodies)
        {
            _responses[path] = new Queue<string>(bodies);
        }

        // As the real HttpClient fails when nothing listens on the host
        public void GivenDown(string host)
        {
            _downHosts.Add(host);
        }

        public void GivenShowGuid(params string[] guidPerPoll)
        {
            Given("/library/sections/2/all", guidPerPoll.Select(guid => $$$"""
                {"MediaContainer": {"size": 1, "librarySectionID": 2, "title1": "TV Shows", "viewGroup": "show", "Metadata": [
                  {"ratingKey": "1001", "guid": "plex://show/0123456789abcdef01234567", "type": "show", "title": "Series Title", "Guid": [{"id": "imdb://tt0000001"}, {"id": "{{{guid}}}"}]}
                ]}}
                """).ToArray());
        }

        public void GivenActivities(params string[] sectionIdsPerPoll)
        {
            var bodies = sectionIdsPerPoll.Select(id => $$$"""
                {"MediaContainer": {"size": 1, "Activity": [{"uuid": "00000000-0000-0000-0000-000000000001", "type": "library.update.section", "title": "Scanning", "progress": 50, "Context": {"librarySectionID": "{{{id}}}"}}]}}
                """);

            Given("/activities", bodies.Append("""{"MediaContainer": {"size": 0}}""").ToArray());
        }

        public void GivenLeaves(params (string Guid, string Title, string File)[] leaves)
        {
            Given("/library/metadata/1001/allLeaves", Leaves(leaves));
        }

        public static string Leaves(params (string Guid, string Title, string File)[] leaves)
        {
            var metadata = leaves.Select((l, i) => $$$"""
                {"ratingKey": "{{{1011 + i}}}", "guid": "{{{l.Guid}}}", "type": "episode", "title": "{{{l.Title}}}", "index": {{{i + 1}}}, "parentIndex": 1, "Media": [{"id": {{{2001 + i}}}, "Part": [{"id": {{{3001 + i}}}, "file": {{{(l.File == null ? "null" : $"\"{l.File}\"")}}} }]}]}
                """);

            return $$$"""{"MediaContainer": {"size": {{{leaves.Length}}}, "Metadata": [{{{string.Join(",", metadata)}}}]}}""";
        }

        public void GivenShowOrdering(string value, string enumValues, int sectionId = 2, int ratingKey = 1001)
        {
            Given($"/library/metadata/{ratingKey}", $$$"""
                {"MediaContainer": {"size": 1, "librarySectionID": {{{sectionId}}}, "Metadata": [{"ratingKey": "{{{ratingKey}}}", "guid": "plex://show/0123456789abcdef01234567", "type": "show", "title": "Series Title", "Guid": [{"id": "tvdb://12345"}],
                  "Preferences": {"Setting": [{"id": "showOrdering", "label": "Episode ordering", "type": "text", "default": "", "value": "{{{value}}}", "enumValues": "{{{enumValues}}}"}]}}]}}
                """);
        }

        public void GivenSectionOrdering(string value, int sectionId = 2)
        {
            Given($"/library/sections/{sectionId}/prefs", $$$"""
                {"MediaContainer": {"size": 1, "Setting": [{"id": "showOrdering", "label": "Episode ordering", "type": "text", "default": "tmdbAiring", "value": "{{{value}}}", "enumValues": "tmdbAiring:The Movie Database|aired:Alternate"}]}}
                """);
        }

        private HttpResponse Respond(HttpRequest request)
        {
            Requests.Add(request.Url.Path);

            if (_downHosts.Contains(request.Url.Host))
            {
                throw new HttpRequestException($"Connection refused ({request.Url.Host}:{request.Url.Port})");
            }

            if (request.Method == HttpMethod.Put)
            {
                var ordering = request.Url.Query.Split('&').FirstOrDefault(q => q.StartsWith("showOrdering=", StringComparison.Ordinal));
                Puts.Add(ordering == null ? request.Url.Path : $"{request.Url.Path}?{ordering}");
            }

            var bodies = _responses[request.Url.Path];

            return new HttpResponse(request, new HttpHeader(), Encoding.UTF8.GetBytes(bodies.Count > 1 ? bodies.Dequeue() : bodies.Peek()));
        }
    }
}
