using System;
using System.Collections.Generic;
using System.Net;
using System.Threading.Tasks;
using NLog;
using NzbDrone.Common.Instrumentation;
using NzbDrone.Core.Download.Clients;
using NzbDrone.Core.Exceptions;
using Sonarr.Http.Exceptions;

namespace Sonarr.Http.ErrorManagement
{
    // Bulk endpoints try every item through this, then answer once, naming each item that failed
    public class BulkFailures
    {
        private static readonly Logger Logger = NzbDroneLogger.GetLogger(typeof(BulkFailures));

        private readonly string _verb;
        private readonly List<string> _failures = new();

        public BulkFailures(string verb)
        {
            _verb = verb;
        }

        public void Add(string item, string reason)
        {
            _failures.Add($"{item}: {reason}");
        }

        public bool Try(string item, Action action)
        {
            try
            {
                action();

                return true;
            }
            catch (Exception exception)
            {
                _failures.Add($"{item}: {Reason(item, exception)}");

                return false;
            }
        }

        public async Task<bool> TryAsync(string item, Func<Task> action)
        {
            try
            {
                await action();

                return true;
            }
            catch (Exception exception)
            {
                _failures.Add($"{item}: {Reason(item, exception)}");

                return false;
            }
        }

        public void ThrowIfAny()
        {
            if (_failures.Count == 0)
            {
                return;
            }

            throw new NzbDroneClientException(HttpStatusCode.Conflict, $"Couldn't {_verb}:\n{string.Join("\n", _failures)}");
        }

        private string Reason(string item, Exception exception)
        {
            if (GrabFailure.Translate(exception, Logger) is { } grabFailure)
            {
                return grabFailure.Message;
            }

            if (exception is ApiException or NzbDroneClientException or DownloadClientException)
            {
                Logger.Warn(exception, "Couldn't {0} {1}: {2}", _verb, item, exception.Message);
            }
            else
            {
                Logger.Error(exception, "Couldn't {0} {1}", _verb, item);
            }

            return exception is ApiException { Content: string content } ? content : exception.Message;
        }
    }
}
