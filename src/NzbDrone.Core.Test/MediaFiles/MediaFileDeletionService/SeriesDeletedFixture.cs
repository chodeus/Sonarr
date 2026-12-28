using System.Collections.Generic;
using System.IO;
using System.Linq;
using Moq;
using NUnit.Framework;
using NzbDrone.Common.Disk;
using NzbDrone.Core.MediaFiles;
using NzbDrone.Core.MediaFiles.Events;
using NzbDrone.Core.Messaging.Events;
using NzbDrone.Core.Test.Framework;
using NzbDrone.Core.Tv;
using NzbDrone.Core.Tv.Events;
using NzbDrone.Test.Common;

namespace NzbDrone.Core.Test.MediaFiles.MediaFileDeletionService
{
    [TestFixture]
    public class SeriesDeletedFixture : CoreTest<Core.MediaFiles.MediaFileDeletionService>
    {
        private readonly string _first = @"C:\Test\TV\First Series".AsOsAgnostic();
        private readonly string _second = @"C:\Test\TV\Second Series".AsOsAgnostic();
        private readonly string _third = @"C:\Test\TV\Third Series".AsOsAgnostic();

        [SetUp]
        public void Setup()
        {
            Mocker.GetMock<IDiskProvider>()
                  .Setup(s => s.FolderExists(It.IsAny<string>()))
                  .Returns(true);

            GivenRemainingSeries(@"C:\Test\TV\Kept Series".AsOsAgnostic());
        }

        private void GivenRemainingSeries(params string[] paths)
        {
            Mocker.GetMock<ISeriesService>()
                  .Setup(s => s.GetAllSeriesPaths())
                  .Returns(paths.Select((path, index) => new { Id = index + 100, Path = path }).ToDictionary(p => p.Id, p => p.Path));
        }

        private void WhenDeleted(params string[] paths)
        {
            var series = paths.Select((path, index) => new Series { Id = index + 1, Path = path }).ToList();

            Subject.HandleAsync(new SeriesDeletedEvent(series, true, false));
        }

        private void VerifyDeleted(string path, bool deleted = true)
        {
            Mocker.GetMock<IRecycleBinProvider>()
                  .Verify(v => v.DeleteFolder(path), deleted ? Times.Once() : Times.Never());
        }

        [Test]
        public void should_only_keep_the_folder_another_series_uses()
        {
            GivenRemainingSeries(_first);

            WhenDeleted(_first, _second, _third);

            VerifyDeleted(_first, false);
            VerifyDeleted(_second);
            VerifyDeleted(_third);

            ExceptionVerification.ExpectedErrors(1);
        }

        [Test]
        public void should_only_keep_the_folder_that_holds_another_series()
        {
            GivenRemainingSeries(Path.Combine(_first, "Another Series"));

            WhenDeleted(_first, _second);

            VerifyDeleted(_first, false);
            VerifyDeleted(_second);

            ExceptionVerification.ExpectedErrors(1);
        }

        [Test]
        public void should_delete_the_other_folders_when_one_fails()
        {
            Mocker.GetMock<IRecycleBinProvider>()
                  .Setup(s => s.DeleteFolder(_first))
                  .Throws(new IOException("Access denied"));

            WhenDeleted(_first, _second);

            VerifyDeleted(_second);

            Mocker.GetMock<IEventAggregator>()
                  .Verify(v => v.PublishEvent(It.IsAny<DeleteCompletedEvent>()), Times.AtLeastOnce());

            ExceptionVerification.ExpectedErrors(1);
        }

        [Test]
        public void should_delete_the_other_folders_when_a_path_is_invalid()
        {
            WhenDeleted("Not a path", _second);

            VerifyDeleted("Not a path", false);
            VerifyDeleted(_second);

            ExceptionVerification.ExpectedErrors(1);
            ExceptionVerification.IgnoreWarns();
        }

        [Test]
        public void should_not_delete_folders_when_files_are_kept()
        {
            Subject.HandleAsync(new SeriesDeletedEvent(new List<Series> { new Series { Id = 1, Path = _first } }, false, false));

            VerifyDeleted(_first, false);
        }
    }
}
