using System.Collections.Generic;
using System.Linq;
using Moq;
using NLog;
using NzbDrone.Common.Cache;
using NzbDrone.Core.DataAugmentation.Scene;
using NzbDrone.Core.Messaging.Events;

namespace NzbDrone.Core.Test.ParserTests.ParsingServiceTests
{
    public static class SceneMappingServiceMockExtensions
    {
        // A mocked scene mapping service answers the XEM season calls with the real rule, the mapping being its title's only row
        public static void UseRealXemSeasonRule(this Mock<ISceneMappingService> sceneMappingService)
        {
            var repository = new Mock<ISceneMappingRepository>();
            repository.Setup(r => r.All()).Returns(new List<SceneMapping>());

            var rule = new SceneMappingService(repository.Object, new CacheManager(), Enumerable.Empty<ISceneMappingProvider>(), Mock.Of<IEventAggregator>(), LogManager.GetLogger(nameof(SceneMappingService)));

            sceneMappingService.Setup(s => s.MapReleaseSeasonNumber(It.IsAny<SceneMapping>(), It.IsAny<int>()))
                               .Returns((SceneMapping mapping, int releaseSeasonNumber) => rule.MapReleaseSeasonNumber(mapping, releaseSeasonNumber));

            sceneMappingService.Setup(s => s.GetReleaseSeasonNumber(It.IsAny<SceneMapping>()))
                               .Returns((SceneMapping mapping) => rule.GetReleaseSeasonNumber(mapping));

            sceneMappingService.Setup(s => s.IsUnmappableReleaseSeason(It.IsAny<SceneMapping>(), It.IsAny<int>()))
                               .Returns((SceneMapping mapping, int releaseSeasonNumber) => rule.IsUnmappableReleaseSeason(mapping, releaseSeasonNumber));
        }
    }
}
