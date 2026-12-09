using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Net;
using System.Threading.Tasks;
using FluentValidation;
using FluentValidation.Results;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using NLog;
using NzbDrone.Common.Instrumentation;
using NzbDrone.Common.Serializer;
using NzbDrone.Core.Datastore;
using NzbDrone.Core.Download.Clients;
using NzbDrone.Core.Exceptions;
using NzbDrone.Core.Validation;
using Sonarr.Http.Exceptions;

namespace Sonarr.Http.ErrorManagement
{
    public class SonarrErrorPipeline
    {
        private readonly Logger _logger;

        public SonarrErrorPipeline(Logger logger)
        {
            _logger = logger;
        }

        public async Task HandleException(HttpContext context)
        {
            _logger.Trace("Handling Exception");

            var response = context.Response;
            var exceptionHandlerPathFeature = context.Features.Get<IExceptionHandlerPathFeature>();
            var exception = exceptionHandlerPathFeature?.Error;

            var statusCode = HttpStatusCode.InternalServerError;
            var errorModel = new ErrorModel
            {
                Message = exception?.Message,
                Description = exception?.ToString()
            };

            if (exception is ApiException apiException)
            {
                _logger.Warn(apiException, "API Error:\n{0}", apiException.Message);

                errorModel = new ErrorModel(apiException);
                statusCode = apiException.StatusCode;
            }
            else if (exception is ValidationException validationException)
            {
                _logger.Warn("Invalid request {0}", validationException.Message);

                response.StatusCode = (int)HttpStatusCode.BadRequest;
                response.ContentType = "application/json";
                Cleanse(validationException.Errors);
                await response.WriteAsync(STJson.ToJson(validationException.Errors));
                return;
            }
            else if (exception is NzbDroneClientException clientException)
            {
                statusCode = clientException.StatusCode;
            }
            else if (exception is ModelNotFoundException)
            {
                statusCode = HttpStatusCode.NotFound;
            }
            else if (exception is ModelConflictException)
            {
                statusCode = HttpStatusCode.Conflict;
            }
            else if (exception is SQLiteException sqLiteException)
            {
                if (context.Request.Method == "PUT" || context.Request.Method == "POST")
                {
                    if (sqLiteException.Message.Contains("constraint failed"))
                    {
                        statusCode = HttpStatusCode.Conflict;
                    }
                }

                _logger.Error(sqLiteException, "[{0} {1}]", context.Request.Method, context.Request.Path);
            }
            else if (exception is InvalidOperationException invalidOperationException)
            {
                _logger.Warn(invalidOperationException, "[{0} {1}]", context.Request.Method, context.Request.Path);

                statusCode = HttpStatusCode.BadRequest;
            }
            else if (GrabFailure.Translate(exception, _logger) is { } grabFailure)
            {
                statusCode = grabFailure.StatusCode;
                errorModel.Message = grabFailure.Message;
                errorModel.Description = exception.ToString();
            }
            else if (exception is DownloadClientException)
            {
                _logger.Warn(exception, "[{0} {1}] {2}", context.Request.Method, context.Request.Path, exception.Message);

                statusCode = HttpStatusCode.ServiceUnavailable;
                errorModel.Message = exception.Message;
                errorModel.Description = exception.ToString();
            }
            else
            {
                _logger.Fatal(exception, "Request Failed. {0} {1}", context.Request.Method, context.Request.Path);
            }

            await errorModel.WriteToResponse(response, statusCode);
        }

        // In place: the answer must serialize the thrower's own list, whose element type keeps NzbDroneValidationFailure's fields.
        private static void Cleanse(IEnumerable<ValidationFailure> failures)
        {
            foreach (var failure in failures)
            {
                failure.ErrorMessage = CleanseLogMessage.Cleanse(failure.ErrorMessage);

                if (failure.AttemptedValue is string attemptedValue)
                {
                    failure.AttemptedValue = CleanseLogMessage.Cleanse(attemptedValue);
                }

                if (failure is NzbDroneValidationFailure nzbDroneFailure)
                {
                    nzbDroneFailure.DetailedDescription = CleanseLogMessage.Cleanse(nzbDroneFailure.DetailedDescription);
                }
            }
        }
    }
}
