using System;
using System.Net;
using System.Net.Sockets;
using System.Text;
using FluentAssertions;
using NLog;
using NLog.Config;
using NUnit.Framework;
using NzbDrone.Core.Instrumentation;

namespace NzbDrone.Core.Test.InstrumentationTests
{
    [TestFixture]
    public class SyslogTargetFixture
    {
        [Test]
        public void should_cleanse_what_the_syslog_target_sends()
        {
            using var listener = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
            listener.Client.ReceiveTimeout = 10000;
            var port = ((IPEndPoint)listener.Client.LocalEndPoint).Port;

            var config = new LoggingConfiguration();
            config.AddRuleForAllLevels(ReconfigureLogging.CreateSyslogTarget("127.0.0.1", port, "Sonarr"));

            using var factory = new LogFactory();
            factory.Configuration = config;
            factory.GetLogger("Grab").Warn("Deluge failed to add magnet magnet:?xt=urn:btih:abc&tr=http://tracker.yyy/announce.php?passkey=fedcba98&size=1");
            factory.Flush(TimeSpan.FromSeconds(10));

            var remote = new IPEndPoint(IPAddress.Any, 0);
            var datagram = Encoding.UTF8.GetString(listener.Receive(ref remote));

            datagram.Should().Contain("Deluge failed to add magnet").And.Contain("passkey=(removed)").And.NotContain("fedcba98");
        }
    }
}
