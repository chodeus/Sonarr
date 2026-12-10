using System.IO;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NLog;
using NLog.Layouts.ClefJsonLayout;
using NzbDrone.Common.EnvironmentInfo;

namespace NzbDrone.Common.Instrumentation;

public class CleansingClefLogLayout : CompactJsonLayout
{
    private readonly bool _cleanse;

    public CleansingClefLogLayout()
        : this(RuntimeInfo.IsProduction)
    {
    }

    public CleansingClefLogLayout(bool cleanse)
    {
        _cleanse = cleanse;
    }

    protected override void RenderFormattedMessage(LogEventInfo logEvent, StringBuilder target)
    {
        if (!_cleanse)
        {
            base.RenderFormattedMessage(logEvent, target);

            return;
        }

        var rendered = RenderUncleansed(logEvent);

        target.Append(TryCleanseValues(rendered, out var cleansed) ? cleansed : CleanseLogMessage.Cleanse(logEvent, _ => rendered));
    }

    // The rules match raw text, and CLEF escapes each value's quotes and backslashes: cleanse the values, not the line
    private static bool TryCleanseValues(string rendered, out string cleansed)
    {
        try
        {
            using var reader = new JsonTextReader(new StringReader(rendered)) { DateParseHandling = DateParseHandling.None };
            var line = JToken.ReadFrom(reader);

            new CleansingJsonVisitor().Visit(line);

            cleansed = line.ToString(Formatting.None);

            return true;
        }
        catch (JsonException)
        {
            cleansed = null;

            return false;
        }
    }

    private string RenderUncleansed(LogEventInfo logEvent)
    {
        var builder = new StringBuilder();
        base.RenderFormattedMessage(logEvent, builder);

        return builder.ToString();
    }
}
