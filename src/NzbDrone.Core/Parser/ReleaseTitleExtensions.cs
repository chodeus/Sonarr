using System;
using System.Text;
using System.Text.RegularExpressions;
using NzbDrone.Common.Extensions;

namespace NzbDrone.Core.Parser
{
    public static class ReleaseTitleExtensions
    {
        // Not FileExtensions: its .dv, .avc, .ts and .xvid are release tags too
        private static readonly Regex FileExtensionRegex = new(@"\.(?:mkv|mk3d|mp4|m4v|avi|wmv|mpe?g|m2ts|iso|nzb)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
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

            var withoutExtension = FileExtensionRegex.Replace(title, string.Empty).Replace("+", "plus");

            return SeparatorRegex.Replace(ComposeCharacters(withoutExtension), string.Empty).ToLowerInvariant();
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
