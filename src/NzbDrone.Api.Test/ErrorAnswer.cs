using System;
using System.IO;
using System.Net;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using NLog;
using Sonarr.Http.ErrorManagement;

namespace NzbDrone.Api.Test
{
    // The answer the real error pipeline gives a request that threw
    public static class ErrorAnswer
    {
        private static readonly Logger Logger = LogManager.GetLogger(nameof(ErrorAnswer));

        public static async Task<(HttpStatusCode Status, string Message)> For(Exception exception)
        {
            var context = new DefaultHttpContext();
            context.Response.Body = new MemoryStream();
            context.Features.Set<IExceptionHandlerPathFeature>(new ExceptionHandlerFeature { Error = exception, Path = "/api/v5/queue" });

            await new SonarrErrorPipeline(Logger).HandleException(context);

            context.Response.Body.Position = 0;
            using var body = await JsonDocument.ParseAsync(context.Response.Body);

            return ((HttpStatusCode)context.Response.StatusCode, body.RootElement.GetProperty("message").GetString());
        }
    }
}
