using System.Collections.Generic;
using System.Linq;
using FluentValidation.Results;
using NzbDrone.Common.Instrumentation;
using NzbDrone.Core.Validation;

namespace Sonarr.Http.ErrorManagement
{
    public static class ValidationAnswer
    {
        // In place: an answer must serialize the caller's own list, whose element type keeps NzbDroneValidationFailure's fields.
        public static void Cleanse(IEnumerable<ValidationFailure> failures)
        {
            foreach (var failure in failures)
            {
                failure.ErrorMessage = CleanseLogMessage.Cleanse(failure.ErrorMessage);
                failure.AttemptedValue = CleanseText(failure.AttemptedValue);

                var placeholders = failure.FormattedMessagePlaceholderValues;

                foreach (var key in placeholders?.Keys.ToList() ?? new List<string>())
                {
                    placeholders[key] = CleanseText(placeholders[key]);
                }

                if (failure is NzbDroneValidationFailure nzbDroneFailure)
                {
                    nzbDroneFailure.DetailedDescription = CleanseLogMessage.Cleanse(nzbDroneFailure.DetailedDescription);
                }
            }
        }

        private static object CleanseText(object value)
        {
            return value is string text ? CleanseLogMessage.Cleanse(text) : value;
        }
    }
}
