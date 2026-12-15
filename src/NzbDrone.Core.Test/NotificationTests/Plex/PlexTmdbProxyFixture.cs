using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using FluentAssertions;
using Moq;
using NUnit.Framework;
using NzbDrone.Common.Cache;
using NzbDrone.Common.Http;
using NzbDrone.Common.Http.Dispatchers;
using NzbDrone.Common.TPL;
using NzbDrone.Core.Notifications.Plex.Server;
using NzbDrone.Core.Test.Framework;

namespace NzbDrone.Core.Test.NotificationTests.Plex
{
    [TestFixture]
    public class PlexTmdbProxyFixture : CoreTest<PlexTmdbProxy>
    {
        private const string Token = "eyJhbGciOiJIUzI1NiJ9.0123456789abcdef";

        private List<HttpRequest> _requests;

        [SetUp]
        public void Setup()
        {
            _requests = new List<HttpRequest>();

            // The real client, so its handling of TMDb's error codes is what the proxy sees
            Mocker.SetConstant<IHttpClient>(new HttpClient(Array.Empty<IHttpRequestInterceptor>(), Mocker.Resolve<CacheManager>(), Mocker.Resolve<RateLimitService>(), Mocker.GetMock<IHttpDispatcher>().Object, TestLogger));
        }

        private void GivenResponse(HttpStatusCode status, string body)
        {
            var headers = new HttpHeader { ContentType = "application/json;charset=utf-8" };

            Mocker.GetMock<IHttpDispatcher>()
                .Setup(s => s.GetResponseAsync(It.IsAny<HttpRequest>(), It.IsAny<CookieContainer>(), It.IsAny<CancellationToken>()))
                .Callback<HttpRequest, CookieContainer, CancellationToken>((r, _, _) => _requests.Add(r))
                .ReturnsAsync((HttpRequest r, CookieContainer _, CancellationToken _) => new HttpResponse(r, headers, Encoding.UTF8.GetBytes(body), status));
        }

        private void ShouldHaveSent(string url)
        {
            _requests.Should().ContainSingle();
            _requests[0].Method.Should().Be(System.Net.Http.HttpMethod.Get);
            _requests[0].Url.FullUri.Should().Be(url);
            _requests[0].Headers["Authorization"].Should().Be($"Bearer {Token}");
        }

        [Test]
        public void should_get_a_show_with_its_seasons()
        {
            GivenResponse(HttpStatusCode.OK, """
                {"adult":false,"backdrop_path":"/backdrop.jpg","created_by":[],"episode_run_time":[22],"first_air_date":"2010-01-01","genres":[{"id":35,"name":"Comedy"}],"id":1001,"in_production":false,"languages":["en"],"last_air_date":"2012-01-01","name":"Series Title","number_of_episodes":12,"number_of_seasons":2,
                 "seasons":[{"air_date":"2011-06-01","episode_count":1,"id":2000,"name":"Specials","overview":"","poster_path":null,"season_number":0,"vote_average":0.0},
                            {"air_date":"2010-01-01","episode_count":6,"id":2001,"name":"Season 1","overview":"","poster_path":"/season1.jpg","season_number":1,"vote_average":7.5}],
                 "status":"Ended","type":"Scripted","vote_average":8.0,"vote_count":100}
                """);

            var show = Subject.GetShow(1001, Token);

            ShouldHaveSent("https://api.themoviedb.org/3/tv/1001");
            show.Seasons.Select(s => s.SeasonNumber).Should().Equal(0, 1);
        }

        [Test]
        public void should_send_a_pasted_token_without_surrounding_whitespace()
        {
            GivenResponse(HttpStatusCode.OK, """{"id":1001,"name":"Series Title","seasons":[]}""");

            Subject.GetShow(1001, $" {Token}\n");

            ShouldHaveSent("https://api.themoviedb.org/3/tv/1001");
        }

        [Test]
        public void should_get_a_season_with_its_episodes()
        {
            GivenResponse(HttpStatusCode.OK, """
                {"_id":"0123456789abcdef01234567","air_date":"2010-01-01","episodes":[
                  {"air_date":"2010-01-01","episode_number":1,"episode_type":"standard","id":3001,"name":"Episode Title","overview":"","production_code":"101","runtime":22,"season_number":1,"show_id":1001,"still_path":null,"vote_average":7.5,"vote_count":10,"crew":[],"guest_stars":[]},
                  {"air_date":null,"episode_number":2,"episode_type":"finale","id":3002,"name":"Episode 2","overview":"","production_code":"","runtime":null,"season_number":1,"show_id":1001,"still_path":null,"vote_average":0.0,"vote_count":0,"crew":[],"guest_stars":[]}],
                 "id":2001,"name":"Season 1","networks":[],"overview":"","poster_path":null,"season_number":1,"vote_average":7.5}
                """);

            var season = Subject.GetSeason(1001, 1, Token);

            ShouldHaveSent("https://api.themoviedb.org/3/tv/1001/season/1");
            season.SeasonNumber.Should().Be(1);
            season.Episodes.Select(e => (e.SeasonNumber, e.EpisodeNumber, e.Name, e.AirDate, e.Order)).Should().Equal(
                (1, 1, "Episode Title", "2010-01-01", (int?)null),
                (1, 2, "Episode 2", null, null));
        }

        [Test]
        public void should_get_an_episode_group_as_tmdb_lists_it()
        {
            GivenResponse(HttpStatusCode.OK, """
                {"description":"","episode_count":3,"group_count":2,"groups":[
                  {"id":"0123456789abcdef00000001","name":"Season 1","order":1,"episodes":[
                    {"air_date":"2010-01-08","episode_number":2,"episode_type":"standard","id":3002,"name":"Second Title","overview":"","production_code":"","runtime":22,"season_number":1,"show_id":1001,"still_path":null,"vote_average":7.0,"vote_count":5,"order":8},
                    {"air_date":"2010-01-01","episode_number":1,"episode_type":"standard","id":3001,"name":"Episode Title","overview":"","production_code":"","runtime":22,"season_number":1,"show_id":1001,"still_path":null,"vote_average":7.5,"vote_count":10,"order":9}],"locked":false},
                  {"id":"0123456789abcdef00000000","name":"Specials","order":0,"episodes":[
                    {"air_date":"2011-06-01","episode_number":1,"episode_type":"standard","id":3100,"name":"Special Title","overview":"","production_code":"","runtime":22,"season_number":0,"show_id":1001,"still_path":null,"vote_average":0.0,"vote_count":0,"order":0}],"locked":true}],
                 "id":"0123456789abcdef01234567","name":"DVD Order","network":null,"type":3}
                """);

            var group = Subject.GetEpisodeGroup("0123456789abcdef01234567", Token);

            ShouldHaveSent("https://api.themoviedb.org/3/tv/episode_group/0123456789abcdef01234567");
            group.Groups.Select(g => g.Order).Should().Equal(1, 0);
            group.Groups[0].Episodes.Select(e => (e.Order, e.SeasonNumber, e.EpisodeNumber, e.Name)).Should().Equal(
                ((int?)8, 1, 2, "Second Title"),
                ((int?)9, 1, 1, "Episode Title"));
        }

        [Test]
        public void should_return_null_when_tmdb_has_no_such_show()
        {
            GivenResponse(HttpStatusCode.NotFound, """{"success":false,"status_code":34,"status_message":"The resource you requested could not be found."}""");

            Subject.GetShow(1001, Token).Should().BeNull();
        }

        [Test]
        public void should_throw_with_tmdbs_message_when_it_rejects_the_token()
        {
            GivenResponse(HttpStatusCode.Unauthorized, """{"status_code":7,"status_message":"Invalid API key: You must be granted a valid key.","success":false}""");

            Assert.Throws<PlexTmdbException>(() => Subject.GetSeason(1001, 1, Token))
                .Message.Should().Be("TMDb answered 401 for 3/tv/1001/season/1: Invalid API key: You must be granted a valid key.");
        }

        [Test]
        public void should_throw_without_a_message_when_tmdb_sends_none()
        {
            GivenResponse(HttpStatusCode.BadGateway, "");

            Assert.Throws<PlexTmdbException>(() => Subject.GetShow(1001, Token))
                .Message.Should().Be("TMDb answered 502 for 3/tv/1001: no message");
        }

        [Test]
        public void should_keep_a_group_id_from_plex_inside_the_group_path()
        {
            GivenResponse(HttpStatusCode.NotFound, """{"success":false,"status_code":34,"status_message":"The resource you requested could not be found."}""");

            Subject.GetEpisodeGroup("../1001?x=1", Token).Should().BeNull();

            ShouldHaveSent("https://api.themoviedb.org/3/tv/episode_group/..%2F1001%3Fx%3D1");
        }

        [TestCase(false, "Name or service not known (api.themoviedb.org:443)")]
        [TestCase(true, "Http request timed out")]
        public void should_throw_when_tmdb_cannot_be_reached(bool timedOut, string message)
        {
            Exception failure = timedOut ? new WebException(message, WebExceptionStatus.Timeout) : new System.Net.Http.HttpRequestException(message);

            Mocker.GetMock<IHttpDispatcher>()
                .Setup(s => s.GetResponseAsync(It.IsAny<HttpRequest>(), It.IsAny<CookieContainer>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(failure);

            Assert.Throws<PlexTmdbException>(() => Subject.GetShow(1001, Token))
                .Message.Should().Be($"TMDb request for 3/tv/1001 failed: {message}");
        }

        [TestCase("")]
        [TestCase("<html><body>Bad Gateway</body></html>")]
        [TestCase("""{"id":1001,"name":"Series Title"}""")]
        public void should_throw_on_a_show_response_without_seasons(string body)
        {
            GivenResponse(HttpStatusCode.OK, body);

            Assert.Throws<PlexTmdbException>(() => Subject.GetShow(1001, Token))
                .Message.Should().Be("Unexpected response from TMDb for 3/tv/1001");
        }

        [Test]
        public void should_throw_on_a_season_response_without_episodes()
        {
            GivenResponse(HttpStatusCode.OK, """{"_id":"0123456789abcdef01234567","id":2001,"name":"Season 1","season_number":1}""");

            Assert.Throws<PlexTmdbException>(() => Subject.GetSeason(1001, 1, Token));
        }

        [Test]
        public void should_throw_on_a_group_with_a_group_without_episodes()
        {
            GivenResponse(HttpStatusCode.OK, """{"id":"0123456789abcdef01234567","name":"DVD Order","groups":[{"id":"0123456789abcdef00000001","name":"Season 1","order":1}]}""");

            Assert.Throws<PlexTmdbException>(() => Subject.GetEpisodeGroup("0123456789abcdef01234567", Token));
        }
    }
}
