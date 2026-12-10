using System;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using NLog;
using NzbDrone.Common.Extensions;

namespace NzbDrone.Common.Instrumentation
{
    public class CleanseLogMessage
    {
        private const string TimedOutMessage = "(removed, cleansing the log message timed out)";
        private const int TruncatedMessageLength = 4096;
        private static readonly TimeSpan MatchTimeout = TimeSpan.FromSeconds(1);

        private static readonly Regex[] CleansingRules =
        {
            // Userinfo, before the query rules can take its @: user and password both go, plain (or JSON-escaped) or percent-encoded;
            // each runs to the last @ (raw, or %40 when encoded) before the host's path, query or fragment, or (inside a magnet) its next parameter, would start
            new(@"(?<=://|:\\/\\/)(?<secret>(?>[^/?#\s""&]|&(?!(?:xt|dn|xl|tr|ws|as|xs|kt|mt|so|x\.pe)=)|(?<!magnet:\?[^\s""]*)&)+)@", RegexOptions.Compiled, MatchTimeout),
            new(@"(?<=%3a%2f%2f)(?<secret>(?:[^&""\s%/?#]|%(?!2f|3f|23)[0-9a-f]{2})+)(?:%40|@)", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, MatchTimeout),

            // Url
            new(@"(?<=\?|&|\\u0026)(apikey|token|passkey|auth|authkey|user|uid|api|[a-z_]*apikey|account|passwd)=(?<secret>[^&=""]+?)(?=[ ""&=]|\\u0026|$)", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, MatchTimeout),
            new(@"(?<=\?|&|\\u0026)[^=&?]*?(username|password)=(?<secret>[^&=]+?)(?=[ ""&]|\\u0026|$)", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, MatchTimeout),
            new(@"rss(24h)?\.torrentleech\.org/(?!rss)(?<secret>[0-9a-z]+)", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, MatchTimeout),
            new(@"torrentleech\.org/rss/download/[0-9]+/(?<secret>[0-9a-z]+)", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, MatchTimeout),
            new(@"iptorrents\.com/[/a-z0-9?&;]*?(?:[?&;](u|tp)=(?<secret>[^&=;]+?))+(?= |;|&|$)", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, MatchTimeout),
            new(@"/fetch/[a-z0-9]{32}/(?<secret>[a-z0-9]{32})", RegexOptions.Compiled, MatchTimeout),
            new(@"(getnzb|rss)(?:(?!getnzb|rss).)*?(?<=\?|&)(r)=(?<secret>[^&=]+?)(?= |&|$)", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, MatchTimeout),
            new(@"\b(\w*)?(_?(?<!use|get_)token|username|passwo?rd)=(?<secret>[^&=]+?)(?=[ ""&;]|\\u0026|$)", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, MatchTimeout),
            new(@"-hd.me/torrent/[a-z0-9-]\.[0-9]+\.(?<secret>[0-9a-z]+)", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, MatchTimeout),

            // Download client session IDs, in a query (raw, encoded or JSON-escaped) or their login's JSON: Download Station's _sid (sid in JSON), NzbVortex's sessionid
            // the value keeps its encoded characters; after a raw =, a \ ends it, and after an encoded =, an encoded & ends it
            new(@"(?<=\?|&|\\u0026|%3f|%26)(_sid|sessionid)(?:=(?<secret>(?:[^&=""\s%\\]|%[0-9a-f]{2})+)|%3d(?<secret>(?:[^&=""\s%]|%(?!26)[0-9a-f]{2})+))", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, MatchTimeout),
            new(@"""(sid|sessionid)""\s*:\s*""(?<secret>[^""]+)""", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, MatchTimeout),

            // Percent-encoded query (a magnet's tr), its ? or & encoded or raw, its = encoded (or raw after an encoded ? or &): the generic query rules' keys, not the site-specific ones;
            // the value runs to an & (encoded or raw), keeping encoded characters
            new(@"(?<=(?<encoded>%3f|%26)|\?|&)(apikey|[a-z0-9_.-]*?(?<!use|get_)token|passkey|auth|authkey|user|uid|api|[a-z_]*apikey|account|passwd|torrent_pass|[a-z0-9_.-]*?(?:username|passwo?rd)|x-plex-client-identifier)(?(encoded)(?:%3d|=)|%3d)(?<secret>(?:[^&""\s%]|%(?!26)[0-9a-f]{2})+)", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, MatchTimeout),

            // Trackers Announce Keys; Designed for Qbit Json; should work for all in theory
            new(@"announce(\.php)?(/|%2f|%3fpasskey%3d)(?<secret>[a-z0-9]{16,})|(?:(?<![a-z0-9])|(?<=%2f))(?<secret>[a-z0-9]{16,})(/|%2f)announce", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, MatchTimeout),

            // Path
            new(@"C:\\Users\\(?<secret>[^\""]+?)(\\|$)", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, MatchTimeout),
            new(@"/(home|Users)/(?<secret>[^/""]+?)(/|$)", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, MatchTimeout),

            // Email
            new(@"(?<![a-z0-9._%+-])(?<secret>[a-z0-9._%+-]+)@[a-z0-9.-]+\.[a-z]{2,}\b", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, MatchTimeout),

            // NzbGet
            new(@"""Name""\s*:\s*""[^""]*(username|password)""\s*,\s*""Value""\s*:\s*""(?<secret>[^""]+?)""", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, MatchTimeout),

            // Sabnzbd
            new(@"""[^""]*(username|password|api_?key|nzb_key)""\s*:\s*""(?<secret>[^""]+?)""", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, MatchTimeout),
            new(@"""email_(account|to|from|pwd)""\s*:\s*""(?<secret>[^""]+?)""", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, MatchTimeout),

            // uTorrent
            new(@"\[""[a-z._]*(username|password)"",\d,""(?<secret>[^""]+?)""", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, MatchTimeout),
            new(@"\[""(boss_key|boss_key_salt|proxy\.proxy)"",\d,""(?<secret>[^""]+?)""", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, MatchTimeout),

            // Deluge
            new(@"auth.login\(""(?<secret>[^""]+?)""", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, MatchTimeout),

            // BroadcastheNet
            new(@"""?method""?\s*:\s*""(getTorrents)"",\s*""?params""?\s*:\s*\[\s*""(?<secret>[^""]+?)""", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, MatchTimeout),
            new(@"getTorrents\(""(?<secret>[^""]+?)""", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, MatchTimeout),
            new(@"(?<=\?|&|\\u0026)(authkey|torrent_pass)=(?<secret>[^&=]+?)(?=[ ""&]|\\u0026|$)", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, MatchTimeout),

            // Plex
            new(@"(?<=\?|&|\\u0026)(X-Plex-Client-Identifier|X-Plex-Token)=(?<secret>[^&=]+?)(?=[ ""&]|\\u0026|$)", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, MatchTimeout),

            // Webhooks
            // Notifiarr
            new(@"api/v[0-9]/notification/sonarr/(?<secret>[\w-]+)", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, MatchTimeout),

            // Discord
            new(@"discord.com/api/webhooks/((?<secret>[\w-]+)/)?(?<secret>[\w-]+)", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, MatchTimeout),

            // Telegram
            new(@"api.telegram.org/bot(?<id>[\d]+):(?<secret>[\w-]+)/", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, MatchTimeout),

            // Slack
            new(@"hooks.slack.com/services/(?<secret>[\w-]+)/(?<secret>[\w-]+)/(?<secret>[\w-]+)", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, MatchTimeout)
        };

        private static readonly Regex CleanseRemoteIPRegex = new(@"(?:Auth-\w+(?<!Failure|Unauthorized) ip|from) (\d{1,3}\.\d{1,3}\.\d{1,3}\.\d{1,3})", RegexOptions.Compiled, MatchTimeout);

        public static string Cleanse(string message)
        {
            return TryCleanse(message, out var cleansed) ? cleansed : TimedOutMessage;
        }

        public static string Cleanse(LogEventInfo logEvent, Func<LogEventInfo, string> render)
        {
            if (TryCleanse(render(logEvent), out var cleansed))
            {
                return cleansed;
            }

            var message = logEvent.FormattedMessage ?? string.Empty;

            if (message.Length > TruncatedMessageLength)
            {
                message = message[..TruncatedMessageLength];
            }

            var truncatedEvent = new LogEventInfo(logEvent.Level, logEvent.LoggerName, $"{message}... {TimedOutMessage}")
            {
                TimeStamp = logEvent.TimeStamp
            };

            return Cleanse(render(truncatedEvent));
        }

        private static bool TryCleanse(string message, out string cleansed)
        {
            cleansed = message;

            if (message.IsNullOrWhiteSpace())
            {
                return true;
            }

            try
            {
                foreach (var regex in CleansingRules)
                {
                    cleansed = regex.Replace(cleansed, m =>
                    {
                        var value = m.Value;

                        foreach (var capture in m.Groups["secret"].Captures.OfType<Capture>().Reverse())
                        {
                            value = value.Replace(capture.Index - m.Index, capture.Length, "(removed)");
                        }

                        return value;
                    });
                }

                cleansed = CleanseRemoteIPRegex.Replace(cleansed, CleanseRemoteIP);
            }
            catch (RegexMatchTimeoutException)
            {
                cleansed = null;

                return false;
            }

            return true;
        }

        private static string CleanseRemoteIP(Match match)
        {
            var group = match.Groups[1];
            var valueIP = group.Value;

            if (IPAddress.TryParse(valueIP, out var address) && !address.IsLocalAddress())
            {
                var prefix = match.Value.Substring(0, group.Index - match.Index);
                var postfix = match.Value.Substring(group.Index + group.Length - match.Index);
                var items = valueIP.Split('.');

                return $"{prefix}{items[0]}.*.*.{items[3]}{postfix}";
            }

            return match.Value;
        }
    }
}
