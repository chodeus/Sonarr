using NLog;
using NLog.Layouts;

namespace NzbDrone.Common.Instrumentation;

public class CleansingLayout(Layout inner) : Layout
{
    public Layout Inner { get; } = inner;

    protected override string GetFormattedMessage(LogEventInfo logEvent)
    {
        return CleanseLogMessage.Cleanse(logEvent, Inner.Render);
    }
}
