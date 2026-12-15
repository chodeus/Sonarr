using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using FluentAssertions;
using Moq;
using NLog;
using NLog.Targets;
using NUnit.Framework;
using NzbDrone.Common.Cache;
using NzbDrone.Common.Http;
using NzbDrone.Common.Http.Dispatchers;
using NzbDrone.Common.TPL;
using NzbDrone.Core.MediaFiles;
using NzbDrone.Core.Notifications.Plex.Server;
using NzbDrone.Core.Test.Framework;
using NzbDrone.Core.Tv;
using NzbDrone.Test.Common;

namespace NzbDrone.Core.Test.NotificationTests.Plex
{
    [TestFixture]
    public class PlexOrderScorerFixture : CoreTest<PlexOrderScorer>
    {
        private const string Token = "eyJhbGciOiJIUzI1NiJ9.0123456789abcdef";
        private const string NotFound = """{"success":false,"status_code":34,"status_message":"The resource you requested could not be found."}""";

        private static readonly string[] Orders = { "", "tmdbAiring", "tvdbAiring", "tvdbDvd", $"tmdbGroup-{PlexTmdbJson.GroupId}" };

        private Series _series;
        private List<EpisodeFile> _files;
        private Dictionary<string, (HttpStatusCode Status, string Body)> _tmdb;
        private List<string> _requested;
        private MemoryTarget _logs;

        [SetUp]
        public void Setup()
        {
            _series = new Series { Id = 1, Title = "Series Title" };
            _files = new[] { 21, 22, 23, 25, 26 }.Select(id => new EpisodeFile { Id = id, SeriesId = 1 }).ToList();

            Mocker.GetMock<IEpisodeService>().Setup(s => s.GetEpisodeBySeries(1)).Returns(new List<Episode>
            {
                Episode(11, 1, 1, "Pilot", "2010-01-01", 21),
                Episode(12, 1, 2, "Second Night", "2010-01-08", 22),
                Episode(13, 1, 3, "Third Wheel (1)", "2010-01-15", 23),
                Episode(14, 1, 4, "Third Wheel (2)", "2010-01-15", 23),
                Episode(15, 1, 5, "TBA", null, 25),
                Episode(16, 2, 1, "Return", "2011-01-07", 26),
                Episode(17, 2, 2, "Unaired", null, 0)
            });

            _requested = new List<string>();
            _tmdb = new Dictionary<string, (HttpStatusCode, string)>
            {
                ["/3/tv/1001"] = (HttpStatusCode.OK, PlexTmdbJson.Show(0, 1)),
                ["/3/tv/1001/season/1"] = (HttpStatusCode.OK, PlexTmdbJson.Season(1, ("Pilot", "2010-01-01"), ("Third Wheel", "2010-01-15"), ("Fifth Element", "2010-01-22"))),
                [$"/3/tv/episode_group/{PlexTmdbJson.GroupId}"] = (HttpStatusCode.OK, PlexTmdbJson.Group(
                    (2, new[] { (0, 2, 1, "Return") }),
                    (1, new[] { (0, 1, 1, "Pilot"), (2, 1, 2, "Second Night"), (3, 1, 3, "Third Wheel (1)"), (4, 1, 4, "Third Wheel (2)") })))
            };

            Mocker.GetMock<IHttpDispatcher>()
                .Setup(s => s.GetResponseAsync(It.IsAny<HttpRequest>(), It.IsAny<CookieContainer>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((HttpRequest r, CookieContainer _, CancellationToken _) =>
                {
                    _requested.Add(r.Url.Path);
                    var (status, body) = _tmdb.GetValueOrDefault(r.Url.Path, (HttpStatusCode.NotFound, NotFound));

                    return new HttpResponse(r, new HttpHeader { ContentType = "application/json;charset=utf-8" }, Encoding.UTF8.GetBytes(body), status);
                });

            Mocker.SetConstant<IHttpClient>(new HttpClient(Array.Empty<IHttpRequestInterceptor>(), Mocker.Resolve<CacheManager>(), Mocker.Resolve<RateLimitService>(), Mocker.GetMock<IHttpDispatcher>().Object, TestLogger));
            Mocker.SetConstant<IPlexTmdbProxy>(Mocker.Resolve<PlexTmdbProxy>());

            _logs = new MemoryTarget { Name = "PlexOrderScorerLogs", Layout = "${level}|${message}" };
            LogManager.Configuration.AddRuleForAllLevels(_logs);
            LogManager.ReconfigExistingLoggers();
        }

        [TearDown]
        public void RemoveLogTarget()
        {
            LogManager.Configuration.RemoveTarget(_logs.Name);
            LogManager.ReconfigExistingLoggers();
        }

        private static Episode Episode(int id, int season, int number, string title, string airDate, int fileId)
        {
            return new Episode { Id = id, SeriesId = 1, SeasonNumber = season, EpisodeNumber = number, Title = title, AirDate = airDate, EpisodeFileId = fileId };
        }

        private Dictionary<string, int> Score(string token = Token, int tmdbId = 1001)
        {
            return Subject.Score(_series, new PlexShow(2, 1001, tmdbId), _files, Orders, "tvdbAiring", token);
        }

        [Test]
        public void should_count_the_files_each_order_would_show_as_their_episodes()
        {
            // TMDB aired: only Pilot (Second Night shows as Third Wheel, season 2 isn't on TMDb); the placeholder decides nothing in any order
            Score().Should().BeEquivalentTo(new Dictionary<string, int> { ["tvdbAiring"] = 4, ["tmdbAiring"] = 1, [$"tmdbGroup-{PlexTmdbJson.GroupId}"] = 4 });
            _requested.Should().Equal("/3/tv/1001", "/3/tv/1001/season/1", $"/3/tv/episode_group/{PlexTmdbJson.GroupId}");
        }

        [Test]
        public void should_number_a_groups_seasons_by_their_order_and_their_episodes_by_their_place()
        {
            _tmdb[$"/3/tv/episode_group/{PlexTmdbJson.GroupId}"] = (HttpStatusCode.OK, PlexTmdbJson.Group(
                (2, new[] { (5, 2, 1, "Return") }),
                (1, new[] { (0, 1, 1, "Pilot"), (2, 1, 2, "Second Night") })));

            // Return at S02E01, Pilot at S01E01, Second Night at S01E02
            Score()[$"tmdbGroup-{PlexTmdbJson.GroupId}"].Should().Be(3);
        }

        [Test]
        public void should_keep_the_first_episode_tmdb_puts_at_a_place_twice()
        {
            _tmdb[$"/3/tv/episode_group/{PlexTmdbJson.GroupId}"] = (HttpStatusCode.OK, PlexTmdbJson.Group(
                (1, new[] { (0, 1, 1, "Pilot") }),
                (1, new[] { (0, 1, 2, "Second Night") }),
                (2, new[] { (0, 2, 1, "Return") })));

            Score()[$"tmdbGroup-{PlexTmdbJson.GroupId}"].Should().Be(2);
        }

        [Test]
        public void should_score_only_sonarrs_order_without_a_tmdb_token()
        {
            Score(token: " ").Should().BeEquivalentTo(new Dictionary<string, int> { ["tvdbAiring"] = 4 });
            _requested.Should().BeEmpty();
        }

        [Test]
        public void should_not_ask_tmdb_when_plex_has_no_single_tmdb_match()
        {
            Score(tmdbId: 0).Should().BeEquivalentTo(new Dictionary<string, int> { ["tvdbAiring"] = 4 });
            _requested.Should().BeEmpty();
        }

        [TestCase("/3/tv/1001", $"tmdbGroup-{PlexTmdbJson.GroupId}")]
        [TestCase($"/3/tv/episode_group/{PlexTmdbJson.GroupId}", "tmdbAiring")]
        public void should_leave_out_an_order_tmdb_no_longer_has(string path, string scored)
        {
            _tmdb.Remove(path);

            Score().Keys.Should().BeEquivalentTo("tvdbAiring", scored);
        }

        [Test]
        public void should_score_sonarrs_order_only_when_asked()
        {
            Subject.Score(_series, new PlexShow(2, 1001, 1001), _files, new[] { "tmdbAiring" }, "tvdbAiring", Token).Keys.Should().Equal("tmdbAiring");
        }

        [Test]
        public void should_leave_out_every_tmdb_order_and_warn_once_when_tmdb_fails()
        {
            _tmdb[$"/3/tv/episode_group/{PlexTmdbJson.GroupId}"] = (HttpStatusCode.Unauthorized, """{"status_code":7,"status_message":"Invalid API key: You must be granted a valid key.","success":false}""");

            Score().Should().BeEquivalentTo(new Dictionary<string, int> { ["tvdbAiring"] = 4 });
            _logs.Logs.Where(l => l.StartsWith("Warn|")).Should().Equal(
                "Warn|TMDb lookup for Series Title failed, so its TMDB episode orders are not compared: TMDb answered 401 for 3/tv/episode_group/0123456789abcdef01234567: Invalid API key: You must be granted a valid key.");
            ExceptionVerification.ExpectedWarns(1);
        }

        [Test]
        public void should_score_every_season_tmdb_lists()
        {
            _tmdb["/3/tv/1001"] = (HttpStatusCode.OK, PlexTmdbJson.Show(1, 2));
            _tmdb["/3/tv/1001/season/2"] = (HttpStatusCode.OK, PlexTmdbJson.Season(2, ("Return", "2011-01-07")));

            Score()["tmdbAiring"].Should().Be(2);
        }

        [Test]
        public void should_leave_the_files_of_a_listed_season_tmdb_cannot_find_unmatched()
        {
            _tmdb["/3/tv/1001"] = (HttpStatusCode.OK, PlexTmdbJson.Show(1, 2));

            Score()["tmdbAiring"].Should().Be(1);
            _requested.Should().Contain("/3/tv/1001/season/2");
        }
    }
}
