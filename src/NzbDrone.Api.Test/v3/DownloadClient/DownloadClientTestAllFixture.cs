using System.Collections.Generic;
using System.Linq;
using System.Net;
using FluentAssertions;
using FluentValidation.Results;
using Microsoft.AspNetCore.Mvc;
using Moq;
using NUnit.Framework;
using NzbDrone.Common.Http;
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
        private const string ApiKey = "0123456789abcdef0123456789abcdef";

        [Test]
        public void should_remove_a_key_from_the_answer_to_a_failed_test_all()
        {
            var settings = new Mock<IProviderConfig>();
            settings.Setup(s => s.Validate()).Returns(new NzbDroneValidationResult());
            var definition = new DownloadClientDefinition { Id = 1, Name = "SABnzbd", Enable = true, Settings = settings.Object };

            var request = new HttpRequest($"http://sabnzbd:8080/api?mode=version&apikey={ApiKey}&output=json");
            var refused = new HttpException(request, new HttpResponse(request, new HttpHeader(), "", HttpStatusCode.Forbidden));
            var factory = new Mock<IDownloadClientFactory>();
            factory.Setup(f => f.All()).Returns(new List<DownloadClientDefinition> { definition });
            factory.Setup(f => f.Test(definition)).Returns(new ValidationResult(new List<ValidationFailure> { new NzbDroneValidationFailure("Host", "Unable to connect to SABnzbd") { DetailedDescription = refused.Message } }));

            var answer = new DownloadClientController(Mock.Of<IBroadcastSignalRMessage>(), factory.Object).TestAll();

            var results = answer.Should().BeOfType<BadRequestObjectResult>().Subject.Value.Should().BeOfType<List<ProviderTestAllResult>>().Subject;
            var failure = results.Single().ValidationFailures.Single().Should().BeOfType<NzbDroneValidationFailure>().Subject;
            failure.ErrorMessage.Should().Be("Unable to connect to SABnzbd");
            failure.DetailedDescription.Should().Be("HTTP request failed: [403:Forbidden] [GET] at [http://sabnzbd:8080/api?mode=version&apikey=(removed)&output=json]");
        }
    }
}
