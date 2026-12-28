using System;
using System.Text;
using System.Text.RegularExpressions;
using NzbDrone.Common.Extensions;
using NzbDrone.Core.MediaFiles;

namespace NzbDrone.Core.Parser
{
    public static class ReleaseTitleExtensions
    {
        // Known file extensions that are release tags too
        private static readonly Regex TagExtensionRegex = new(@"\.(?:avc|divx|dv|ts|xvid)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
        private static readonly Regex SeparatorRegex = new(@"[^\p{L}\p{N}]+", RegexOptions.Compiled);

        public static bool IsSameReleaseTitle(this string title, string otherTitle)
        {
            var cleanTitle = CleanReleaseTitle(title);

            return cleanTitle.IsNotNullOrWhiteSpace() && cleanTitle == CleanReleaseTitle(otherTitle);
        }

        // Only case and separators may differ: "+" carries meaning (HDR10+, DD+), so it can't be dropped like a dot
        private static string CleanReleaseTitle(string title)
        {
            if (title.IsNullOrWhiteSpace())
            {
                return null;
            }

            var withoutExtension = TagExtensionRegex.IsMatch(title) ? title : FileExtensions.RemoveFileExtension(title);

            return SeparatorRegex.Replace(ComposeCharacters(withoutExtension.Replace("+", "plus")), string.Empty).ToLowerInvariant();
        }

        // Normalize throws on invalid UTF-16 (a lone surrogate from a malformed feed); skip composing, the separator pass drops it
        private static string ComposeCharacters(string title)
        {
            try
            {
                return title.Normalize(NormalizationForm.FormC);
            }
            catch (ArgumentException)
            {
                return title;
            }
        }
    }
}
