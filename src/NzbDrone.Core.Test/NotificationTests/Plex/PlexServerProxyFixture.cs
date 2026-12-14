using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using FluentAssertions;
using Moq;
using NUnit.Framework;
using NzbDrone.Common.Http;
using NzbDrone.Core.Configuration;
using NzbDrone.Core.Notifications.Plex;
using NzbDrone.Core.Notifications.Plex.Server;
using NzbDrone.Core.Test.Framework;

namespace NzbDrone.Core.Test.NotificationTests.Plex
{
    [TestFixture]
    public class PlexServerProxyFixture : CoreTest<PlexServerProxy>
    {
        private PlexServerSettings _settings;
        private List<HttpRequest> _requests;

        [SetUp]
        public void Setup()
        {
            _settings = new PlexServerSettings { Host = "192.168.1.20", Port = 32400, AuthToken = "0123456789abcdefghij" };
            _requests = new List<HttpRequest>();

            Mocker.GetMock<IConfigService>()
                .SetupGet(s => s.PlexClientIdentifier)
                .Returns("00000000-0000-0000-0000-000000000000");
        }

        private void GivenResponse(string body)
        {
            Mocker.GetMock<IHttpClient>()
                .Setup(s => s.Execute(It.IsAny<HttpRequest>()))
                .Callback<HttpRequest>(r => _requests.Add(r))
                .Returns<HttpRequest>(r => new HttpResponse(r, new HttpHeader(), Encoding.UTF8.GetBytes(body)));
        }

        private void ShouldHaveSent(HttpMethod method, string path, params string[] queryParams)
        {
            _requests.Should().ContainSingle();
            _requests[0].Method.Should().Be(method);
            _requests[0].Url.Path.Should().Be(path);

            queryParams.Should().BeSubsetOf(_requests[0].Url.Query.Split('&'));
        }

        [Test]
        public void should_get_series_with_external_ids()
        {
            GivenResponse("""
                {"MediaContainer": {"size": 2, "allowSync": false, "identifier": "com.plexapp.plugins.library", "librarySectionID": 2, "title1": "TV Shows", "viewGroup": "show", "viewMode": 131122,
                  "Metadata": [
                    {"ratingKey": "1001", "key": "/library/metadata/1001/children", "guid": "plex://show/0123456789abcdef01234567", "type": "show", "title": "Series Title", "year": 2010, "index": 1, "leafCount": 10, "childCount": 1,
                     "Guid": [{"id": "imdb://tt0000001"}, {"id": "tmdb://1001"}, {"id": "tvdb://12345"}]},
                    {"ratingKey": "1002", "key": "/library/metadata/1002/children", "guid": "local://1002", "type": "show", "title": "Unmatched Series", "index": 1, "leafCount": 1, "childCount": 1}
                  ]}}
                """);

            var series = Subject.GetSeries(2, _settings);

            ShouldHaveSent(HttpMethod.Get, "/library/sections/2/all", "type=2", "includeGuids=1");
            series.Should().HaveCount(2);
            series[0].Id.Should().Be(1001);
            series[0].Title.Should().Be("Series Title");
            series[0].Guid.Should().Be("plex://show/0123456789abcdef01234567");
            series[0].Guids.Select(g => g.Id).Should().Equal("imdb://tt0000001", "tmdb://1001", "tvdb://12345");
            series[1].Guid.Should().Be("local://1002");
            series[1].Guids.Should().BeEmpty();
        }

        [Test]
        public void should_get_no_series_from_an_empty_section()
        {
            GivenResponse("""
                {"MediaContainer": {"size": 0, "allowSync": false, "identifier": "com.plexapp.plugins.library", "librarySectionID": 3, "title1": "Empty", "viewGroup": "show", "viewMode": 131122}}
                """);

            Subject.GetSeries(3, _settings).Should().BeEmpty();
        }

        [TestCase("")]
        [TestCase("""{"_children": []}""")]
        public void should_throw_when_series_response_has_no_media_container(string body)
        {
            GivenResponse(body);

            Assert.Throws<PlexException>(() => Subject.GetSeries(2, _settings));
        }

        [Test]
        public void should_get_section_preferences()
        {
            GivenResponse("""
                {"MediaContainer": {"size": 2, "Setting": [
                  {"id": "episodeSort", "label": "Episode sorting", "summary": "How to sort the episodes for shows.", "type": "text", "default": "-1", "value": "-1", "hidden": false, "advanced": false, "group": "", "enumValues": "0:Oldest first|1:Newest first"},
                  {"id": "showOrdering", "label": "Episode ordering", "summary": "How the episodes are named on disk.", "type": "text", "default": "tmdbAiring", "value": "aired", "hidden": false, "advanced": false, "group": "", "enumValues": "tmdbAiring:The Movie Database|aired:Alternate"}
                ]}}
                """);

            var preferences = Subject.GetSectionPreferences(4, _settings);

            ShouldHaveSent(HttpMethod.Get, "/library/sections/4/prefs");
            preferences.Single(p => p.Id == "showOrdering").Value.Should().Be("aired");
        }

        [Test]
        public void should_get_item_preferences()
        {
            GivenResponse("""
                {"MediaContainer": {"size": 1, "allowSync": true, "identifier": "com.plexapp.plugins.library", "librarySectionID": 2, "librarySectionTitle": "TV Shows",
                  "Metadata": [{"ratingKey": "1001", "key": "/library/metadata/1001/children", "guid": "plex://show/0123456789abcdef01234567", "type": "show", "title": "Series Title", "librarySectionID": 2,
                    "Guid": [{"id": "tvdb://12345"}],
                    "Location": [{"path": "/data/tv/Series Title"}],
                    "Preferences": {"Setting": [
                      {"id": "episodeSort", "label": "Episode sorting", "summary": "How to sort the episodes for this show.", "type": "text", "default": "-1", "value": "-1", "hidden": false, "advanced": false, "group": "", "enumValues": "-1:Library default|0:Oldest first|1:Newest first"},
                      {"id": "showOrdering", "label": "Episode ordering", "summary": "How the episodes are named on disk.", "type": "text", "default": "", "value": "tvdbAiring", "hidden": false, "advanced": false, "group": "", "enumValues": ":Library default|tmdbAiring:The Movie Database (Aired)|tvdbAiring:Deprecated - TheTVDB (Aired)|tvdbDvd:Deprecated - TheTVDB (DVD)"}
                    ]}}]}}
                """);

            var preferences = Subject.GetItemPreferences(1001, _settings);

            ShouldHaveSent(HttpMethod.Get, "/library/metadata/1001", "includePreferences=1");

            var showOrdering = preferences.Single(p => p.Id == "showOrdering");

            showOrdering.Value.Should().Be("tvdbAiring");
            showOrdering.EnumValues.Should().Be(":Library default|tmdbAiring:The Movie Database (Aired)|tvdbAiring:Deprecated - TheTVDB (Aired)|tvdbDvd:Deprecated - TheTVDB (DVD)");
        }

        [Test]
        public void should_get_no_item_preferences_when_plex_sends_none()
        {
            GivenResponse("""
                {"MediaContainer": {"size": 1, "allowSync": true, "identifier": "com.plexapp.plugins.library", "librarySectionID": 2,
                  "Metadata": [{"ratingKey": "1001", "key": "/library/metadata/1001/children", "guid": "plex://show/0123456789abcdef01234567", "type": "show", "title": "Series Title"}]}}
                """);

            Subject.GetItemPreferences(1001, _settings).Should().BeEmpty();
        }

        [Test]
        public void should_throw_when_item_is_missing()
        {
            GivenResponse("""
                {"MediaContainer": {"size": 0, "allowSync": false, "identifier": "com.plexapp.plugins.library"}}
                """);

            Assert.Throws<PlexException>(() => Subject.GetItemPreferences(1001, _settings));
        }

        [TestCase("tvdbAiring", "showOrdering=tvdbAiring")]
        [TestCase("", "showOrdering=")]
        public void should_set_item_preference(string value, string expectedQuery)
        {
            GivenResponse("");

            Subject.SetItemPreference(1001, "showOrdering", value, _settings);

            ShouldHaveSent(HttpMethod.Put, "/library/metadata/1001/prefs", expectedQuery);
        }

        [Test]
        public void should_get_episodes_with_their_files()
        {
            GivenResponse("""
                {"MediaContainer": {"size": 2, "allowSync": true, "identifier": "com.plexapp.plugins.library", "key": "1001", "librarySectionID": 2, "mixedParents": true, "parentIndex": 1, "parentTitle": "Series Title", "title1": "Series Title", "title2": "All episodes", "viewGroup": "episode", "viewMode": 65592,
                  "Metadata": [
                    {"ratingKey": "1011", "key": "/library/metadata/1011", "parentRatingKey": "1010", "grandparentRatingKey": "1001", "guid": "plex://episode/0123456789abcdef01234568", "type": "episode", "title": "Episode Title", "index": 1, "parentIndex": 1, "originallyAvailableAt": "2010-01-05", "duration": 2640000,
                     "Media": [{"id": 2001, "duration": 2640000, "container": "mkv", "Part": [{"id": 3001, "key": "/library/parts/3001/1/file.mkv", "duration": 2640000, "file": "/data/tv/Series Title/Season 01/Series Title - S01E01.mkv", "size": 1000, "container": "mkv"}]}]},
                    {"ratingKey": "1012", "key": "/library/metadata/1012", "parentRatingKey": "1010", "grandparentRatingKey": "1001", "guid": "local://1012", "type": "episode", "title": "Series Title - S01E02", "index": 2, "parentIndex": 1,
                     "Media": [{"id": 2002, "Part": [{"id": 3002, "file": "/data/tv/Series Title/Season 01/Series Title - S01E02 - pt1.mkv"}, {"id": 3003, "file": "/data/tv/Series Title/Season 01/Series Title - S01E02 - pt2.mkv"}]},
                               {"id": 2003, "Part": [{"id": 3004, "file": "/data/tv/Series Title/Season 01/Series Title - S01E02.mp4"}]}]}
                  ]}}
                """);

            var episodes = Subject.GetEpisodes(1001, _settings);

            ShouldHaveSent(HttpMethod.Get, "/library/metadata/1001/allLeaves");
            episodes.Should().HaveCount(2);

            episodes[0].Id.Should().Be(1011);
            episodes[0].Guid.Should().Be("plex://episode/0123456789abcdef01234568");
            episodes[0].Title.Should().Be("Episode Title");
            episodes[0].SeasonNumber.Should().Be(1);
            episodes[0].EpisodeNumber.Should().Be(1);
            episodes[0].AirDate.Should().Be("2010-01-05");
            episodes[0].Media.SelectMany(m => m.Parts).Select(p => p.File).Should().Equal("/data/tv/Series Title/Season 01/Series Title - S01E01.mkv");

            episodes[1].Guid.Should().Be("local://1012");
            episodes[1].AirDate.Should().BeNull();
            episodes[1].Media.SelectMany(m => m.Parts).Select(p => p.File).Should().Equal(
                "/data/tv/Series Title/Season 01/Series Title - S01E02 - pt1.mkv",
                "/data/tv/Series Title/Season 01/Series Title - S01E02 - pt2.mkv",
                "/data/tv/Series Title/Season 01/Series Title - S01E02.mp4");
        }

        [Test]
        public void should_refresh_item()
        {
            GivenResponse("");

            Subject.RefreshItem(1001, _settings);

            ShouldHaveSent(HttpMethod.Put, "/library/metadata/1001/refresh", "force=1");
        }

        [Test]
        public void should_get_activities_with_their_section()
        {
            GivenResponse("""
                {"MediaContainer": {"size": 2, "Activity": [
                  {"uuid": "00000000-0000-0000-0000-000000000001", "type": "library.update.section", "cancellable": true, "userID": 1, "title": "Scanning", "subtitle": "Series Title", "progress": 50, "Context": {"librarySectionID": "2"}},
                  {"uuid": "00000000-0000-0000-0000-000000000002", "type": "provider.subscriptions.process", "cancellable": true, "userID": 1, "title": "Processing subscriptions", "subtitle": "", "progress": 0}
                ]}}
                """);

            var activities = Subject.GetActivities(_settings);

            ShouldHaveSent(HttpMethod.Get, "/activities");
            activities.Should().HaveCount(2);
            activities[0].Type.Should().Be("library.update.section");
            activities[0].Context.SectionId.Should().Be(2);
            activities[1].Context.Should().BeNull();
        }
    }
}
