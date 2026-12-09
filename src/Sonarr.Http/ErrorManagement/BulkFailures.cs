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
    // Bulk endpoints record each item's failure here, then answer once, naming every item that failed
    public class BulkFailures
    {
        private static readonly Logger Logger = NzbDroneLogger.GetLogger(typeof(BulkFailures));

        private readonly string _verb;
        private readonly List<string> _failures = new();
        private readonly HashSet<Type> _loggedErrors = new();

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

            var message = $"Couldn't {_verb}:\n{string.Join("\n", _failures)}";

            Logger.Warn(message);

            throw new NzbDroneClientException(HttpStatusCode.Conflict, message);
        }

        private string Reason(string item, Exception exception)
        {
            if (GrabFailure.Translate(exception, Logger) is { } grabFailure)
            {
                return grabFailure.Message;
            }

            // One cause can fail every item: ThrowIfAny warns once, and an unexpected type logs its stack once
            var expected = exception is ApiException or NzbDroneClientException or DownloadClientException or InvalidOperationException;

            if (expected || !_loggedErrors.Add(exception.GetType()))
            {
                Logger.Debug(exception, "Couldn't {0} {1}", _verb, item);
            }
            else
            {
                Logger.Error(exception, "Couldn't {0} {1}", _verb, item);
            }

            return exception is ApiException { Content: string content } ? content : exception.Message;
        }
    }
}
