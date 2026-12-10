using System.Net;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using NzbDrone.Common.Instrumentation;
using NzbDrone.Common.Serializer;
using Sonarr.Http.Exceptions;

namespace Sonarr.Http.ErrorManagement
{
    public class ErrorModel
    {
        private string _message;
        private string _description;
        private object _content;

        // Cleansed on set, so an answer masks keys and passkeys whichever pipeline branch built it.
        public string Message
        {
            get => _message;
            set => _message = CleanseLogMessage.Cleanse(value);
        }

        public string Description
        {
            get => _description;
            set => _description = CleanseLogMessage.Cleanse(value);
        }

        public object Content
        {
            get => _content;
            set => _content = value is string text ? CleanseLogMessage.Cleanse(text) : value;
        }

        public ErrorModel(ApiException exception)
        {
            Message = exception.Message;
            Content = exception.Content;
        }

        public ErrorModel()
        {
        }

        public Task WriteToResponse(HttpResponse response, HttpStatusCode statusCode = HttpStatusCode.InternalServerError)
        {
            response.StatusCode = (int)statusCode;
            response.ContentType = "application/json";
            return STJson.SerializeAsync(this, response.Body);
        }
    }
}
