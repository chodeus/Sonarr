using System.Collections.Generic;
using System.Linq;
using System.Net;
using FluentAssertions;
using FluentValidation.Results;
using Microsoft.AspNetCore.Mvc;
using Moq;
using NUnit.Framework;
using NzbDrone.Common.Http;
using NzbDrone.Common.Serializer;
using NzbDrone.Core.Download;
using NzbDrone.Core.ThingiProvider;
using NzbDrone.Core.Validation;
using NzbDrone.SignalR;
using Sonarr.Api.V3;
using Sonarr.Api.V3.DownloadClient;

namespace NzbDrone.Api.Test.v3.DownloadClient
{
    [TestFixture]
    public class DownloadClientTestAllFixture
    {
        private const string Token = "fakeTokenAbCdEf0123456789xYz";

        [Test]
        public void should_remove_a_key_from_the_answer_to_a_failed_test_all()
        {
            var settings = new Mock<IProviderConfig>();
            settings.Setup(s => s.Validate()).Returns(new NzbDroneValidationResult());
            var definition = new DownloadClientDefinition { Id = 1, Name = "uTorrent", Enable = true, Settings = settings.Object };

            var request = new HttpRequest($"http://utorrent:8080/gui/?token={Token}&list=1");
            var refused = new HttpException(request, new HttpResponse(request, new HttpHeader(), "", HttpStatusCode.BadRequest));
            var factory = new Mock<IDownloadClientFactory>();
            factory.Setup(f => f.All()).Returns(new List<DownloadClientDefinition> { definition });
            factory.Setup(f => f.Test(definition)).Returns(new ValidationResult(new List<ValidationFailure> { new NzbDroneValidationFailure(string.Empty, $"Failed to get the list of torrents: {refused.Message}") }));

            var answer = new DownloadClientController(Mock.Of<IBroadcastSignalRMessage>(), factory.Object).TestAll();

            var results = answer.Should().BeOfType<BadRequestObjectResult>().Subject.Value.Should().BeOfType<List<ProviderTestAllResult>>().Subject;
            STJson.ToJson(results).Should().NotContain(Token);
            results.Single().ValidationFailures.Single().ErrorMessage.Should().Be("Failed to get the list of torrents: HTTP request failed: [400:BadRequest] [GET] at [http://utorrent:8080/gui/?token=(removed)&list=1]");
        }
    }
}
