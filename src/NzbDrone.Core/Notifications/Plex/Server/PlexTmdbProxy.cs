using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using NLog;
using NzbDrone.Common.Http;
using NzbDrone.Common.Serializer;

namespace NzbDrone.Core.Notifications.Plex.Server
{
    public interface IPlexTmdbProxy
    {
        PlexTmdbShowResource GetShow(int tmdbId, string token);
        PlexTmdbSeasonResource GetSeason(int tmdbId, int seasonNumber, string token);
        PlexTmdbEpisodeGroupResource GetEpisodeGroup(string groupId, string token);
    }

    // Read-only TMDb lookups of the episode orders Plex offers for a show: null when TMDb has no such item; PlexTmdbException when TMDb can't be reached or its answer isn't the item
    public class PlexTmdbProxy : IPlexTmdbProxy
    {
        private const string BaseUrl = "https://api.themoviedb.org";

        private readonly IHttpClient _httpClient;
        private readonly Logger _logger;

        public PlexTmdbProxy(IHttpClient httpClient, Logger logger)
        {
            _httpClient = httpClient;
            _logger = logger;
        }

        public PlexTmdbShowResource GetShow(int tmdbId, string token)
        {
            return Get<PlexTmdbShowResource>($"3/tv/{tmdbId}", token, s => s.Seasons != null);
        }

        public PlexTmdbSeasonResource GetSeason(int tmdbId, int seasonNumber, string token)
        {
            return Get<PlexTmdbSeasonResource>($"3/tv/{tmdbId}/season/{seasonNumber}", token, s => s.Episodes != null);
        }

        public PlexTmdbEpisodeGroupResource GetEpisodeGroup(string groupId, string token)
        {
            return Get<PlexTmdbEpisodeGroupResource>($"3/tv/episode_group/{Uri.EscapeDataString(groupId)}", token, g => g.Groups != null && g.Groups.All(s => s.Episodes != null));
        }

        private T Get<T>(string resource, string token, Func<T, bool> isComplete)
            where T : class, new()
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(token);

            var request = new HttpRequestBuilder(BaseUrl)
                .Resource(resource)
                .Accept(HttpAccept.Json)
                .SetHeader("Authorization", $"Bearer {token.Trim()}")
                .Build();

            // The caller reports a failure once
            request.LogHttpError = false;
            request.SuppressHttpErrorStatusCodes = new[] { HttpStatusCode.NotFound };

            _logger.Debug("TMDb: {0}", request.Url);

            HttpResponse response;

            try
            {
                response = _httpClient.Execute(request);
            }
            catch (HttpException ex)
            {
                throw new PlexTmdbException("TMDb answered {0} for {1}: {2}", (int)ex.Response.StatusCode, resource, StatusMessage(ex.Response.Content));
            }
            catch (Exception ex) when (ex is WebException or HttpRequestException)
            {
                // The dispatcher wraps a timeout in a WebException, not a failed connection
                throw new PlexTmdbException($"TMDb request for {resource} failed: {ex.Message}", ex);
            }

            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return null;
            }

            if (!STJson.TryDeserialize<T>(response.Content, out var result) || result == null || !isComplete(result))
            {
                throw new PlexTmdbException("Unexpected response from TMDb for {0}", resource);
            }

            return result;
        }

        private static string StatusMessage(string content)
        {
            return STJson.TryDeserialize<PlexTmdbErrorResource>(content, out var error) && error?.StatusMessage != null
                ? error.StatusMessage
                : "no message";
        }
    }
}
