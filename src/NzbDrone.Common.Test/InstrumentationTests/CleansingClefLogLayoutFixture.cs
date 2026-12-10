using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using FluentAssertions;
using NLog;
using NLog.Layouts.ClefJsonLayout;
using NUnit.Framework;
using NzbDrone.Common.Instrumentation;

namespace NzbDrone.Common.Test.InstrumentationTests
{
    [TestFixture]
    public class CleansingClefLogLayoutFixture
    {
        private static IEnumerable<string> CleanMessageCases => typeof(CleanseLogMessageFixture)
            .GetMethod(nameof(CleanseLogMessageFixture.should_clean_message))
            .GetCustomAttributes<TestCaseAttribute>()
            .Select(c => (string)c.Arguments[0]);

        [TestCaseSource(nameof(CleanMessageCases))]
        public void should_render_each_message_as_cleansed_valid_json(string message)
        {
            var line = Render(new LogEventInfo(LogLevel.Trace, "Test", message));

            line.Should().NotContain("mySecret").And.NotContain("123%@%_@!#^#@").And.NotContain("01233210");
            Field(line, "@m").Should().Be(CleanseLogMessage.Cleanse(message));
        }

        [Test]
        public void should_cleanse_the_raw_template_of_an_event_with_properties()
        {
            var logEvent = new LogEventInfo(LogLevel.Info, "Test", @"Response content: {""sid"":""mySecret""}");
            logEvent.Properties.Add("Status", "");

            Field(Render(logEvent), "@mt").Should().Be(@"Response content: {""sid"":""(removed)""}");
        }

        [Test]
        public void should_cleanse_a_property_value()
        {
            var logEvent = new LogEventInfo(LogLevel.Trace, "Test", null, "Response content ({Length} bytes): {Body}", new object[] { 52, @"{""loginResult"":""successful"",""sessionID"":""mySecret""}" });

            var line = Render(logEvent);

            Field(line, "Body").Should().Be(@"{""loginResult"":""successful"",""sessionID"":""(removed)""}");
            Field(line, "@mt").Should().Be("Response content ({Length} bytes): {Body}");
        }

        [Test]
        public void should_cleanse_each_value_of_a_property_list()
        {
            var logEvent = new LogEventInfo(LogLevel.Trace, "Test", null, "Trying {Urls}", new object[] { new[] { "http://xxx.yyy/api?apikey=mySecret", "auth.login(\"mySecret\")" } });

            var urls = JsonDocument.Parse(Render(logEvent)).RootElement.GetProperty("Urls").EnumerateArray().Select(u => u.GetString());

            urls.Should().Equal("http://xxx.yyy/api?apikey=(removed)", "auth.login(\"(removed)\")");
        }

        [Test]
        public void should_cleanse_the_exception()
        {
            var logEvent = new LogEventInfo(LogLevel.Warn, "Test", null, "Login failed", null, new InvalidOperationException(@"Response {""sid"":""mySecret""}"));

            Field(Render(logEvent), "@x").Should().Be(@"System.InvalidOperationException: Response {""sid"":""(removed)""}");
        }

        [TestCase(@"Café <Show> & 'Friends' + ""quotes"" \ backslash / slash")]
        [TestCase(@"Café <Show> & 'Friends' + ""quotes"" \ backslash / slash, from http://xxx.yyy/api?apikey=mySecret")]
        public void should_render_a_line_as_clef_renders_its_cleansed_message(string message)
        {
            var timeStamp = new DateTime(2026, 12, 8, 14, 0, 0, 120, DateTimeKind.Utc);
            var logEvent = new LogEventInfo(LogLevel.Info, "Test", message) { TimeStamp = timeStamp };
            var cleansedEvent = new LogEventInfo(LogLevel.Info, "Test", CleanseLogMessage.Cleanse(message)) { TimeStamp = timeStamp };

            Render(logEvent).Should().Be(new CompactJsonLayout().Render(cleansedEvent));
        }

        private static string Render(LogEventInfo logEvent)
        {
            return new CleansingClefLogLayout(true).Render(logEvent);
        }

        private static string Field(string line, string name)
        {
            return JsonDocument.Parse(line).RootElement.GetProperty(name).GetString();
        }
    }
}
