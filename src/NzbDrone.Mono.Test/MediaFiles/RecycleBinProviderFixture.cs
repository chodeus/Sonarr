using System;
using System.IO;
using FluentAssertions;
using NUnit.Framework;
using NzbDrone.Common.Disk;
using NzbDrone.Core.Configuration;
using NzbDrone.Core.MediaFiles;
using NzbDrone.Mono.Disk;
using NzbDrone.Test.Common;

namespace NzbDrone.Mono.Test.MediaFiles
{
    [TestFixture]
    [Platform(Exclude = "Win")]
    public class RecycleBinProviderFixture : TestBase<RecycleBinProvider>
    {
        [Test]
        public void should_delete_the_other_expired_files_when_the_disk_refuses_one()
        {
            if (Environment.UserName == "root")
            {
                Assert.Inconclusive("Need non-root user to test write permissions.");
            }

            var bin = Path.Combine(TempFolder, "RecycleBin");
            var locked = Path.Combine(bin, "Locked");
            var stuck = Path.Combine(locked, "File1.mkv");
            var other = Path.Combine(bin, "Other", "File2.mkv");

            Directory.CreateDirectory(locked);
            Directory.CreateDirectory(Path.GetDirectoryName(other));

            foreach (var path in new[] { stuck, other })
            {
                File.WriteAllText(path, "video");
                File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-10));
            }

            Mocker.GetMock<IConfigService>().SetupGet(s => s.RecycleBin).Returns(bin);
            Mocker.GetMock<IConfigService>().SetupGet(s => s.RecycleBinCleanupDays).Returns(7);
            Mocker.SetConstant<IDiskProvider>(Mocker.Resolve<DiskProvider>());
            File.SetUnixFileMode(locked, UnixFileMode.UserRead | UnixFileMode.UserExecute);

            try
            {
                Subject.Cleanup();
            }
            finally
            {
                File.SetUnixFileMode(locked, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }

            File.Exists(stuck).Should().BeTrue();
            Directory.Exists(Path.GetDirectoryName(other)).Should().BeFalse();

            // The warning is only recorded when another test ran first; CleanupFixture checks it
            ExceptionVerification.IgnoreWarns();
        }
    }
}
