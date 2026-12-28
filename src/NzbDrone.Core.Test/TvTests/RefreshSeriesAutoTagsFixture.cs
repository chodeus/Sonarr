using System;
using System.Collections.Generic;
using System.Linq;
using FizzWare.NBuilder;
using FluentAssertions;
using Moq;
using NUnit.Framework;
using NzbDrone.Common.Cache;
using NzbDrone.Common.Extensions;
using NzbDrone.Core.AutoTagging;
using NzbDrone.Core.AutoTagging.Specifications;
using NzbDrone.Core.Datastore;
using NzbDrone.Core.Languages;
using NzbDrone.Core.Messaging.Events;
using NzbDrone.Core.MetadataSource;
using NzbDrone.Core.Test.Framework;
using NzbDrone.Core.Tv;
using NzbDrone.Core.Tv.Commands;
using NzbDrone.Test.Common;

namespace NzbDrone.Core.Test.TvTests
{
    // The real tagging behind a refresh; the concurrent changes fixture stubs it
    [TestFixture]
    public class RefreshSeriesAutoTagsFixture : DbTest<RefreshSeriesService, Series>
    {
        private Series _seriesInfo;

        [SetUp]
        public void Setup()
        {
            Mocker.SetConstant<ICacheManager>(new CacheManager());
            Mocker.SetConstant<IAutoTaggingRepository>(Mocker.Resolve<AutoTaggingRepository>());
            Mocker.SetConstant<IAutoTaggingService>(Mocker.Resolve<AutoTaggingService>());
            Mocker.SetConstant<ISeriesRepository>(new SeriesRepository(Mocker.Resolve<IMainDatabase>(), Mocker.Resolve<IEventAggregator>()));
            Mocker.SetConstant<ISeriesService>(Mocker.Resolve<SeriesService>());

            var series = Builder<Series>.CreateNew()
                                        .With(s => s.Language = Language.English)
                                        .With(s => s.Path = @"C:\Test\TV\Series".AsOsAgnostic())
                                        .With(s => s.Year = 2020)
                                        .With(s => s.Genres = new List<string> { "Comedy" })
                                        .With(s => s.Seasons = new List<Season>())
                                        .With(s => s.Tags = new HashSet<int>())
                                        .BuildNew();

            _seriesInfo = Db.Insert(series).JsonClone();

            Mocker.GetMock<IProvideSeriesInfo>()
                  .Setup(s => s.GetSeriesInfo(It.IsAny<int>(), It.IsAny<Language>(), It.IsAny<string>()))
                  .Returns(() => new Tuple<Series, List<Episode>>(_seriesInfo, new List<Episode>()));
        }

        private Series Stored => AllStoredModels.Single();

        private void Refresh()
        {
            Subject.Execute(new RefreshSeriesCommand(new List<int> { Stored.Id }));
        }

        private void GivenRule(string name, bool remove, int tag, IAutoTaggingSpecification specification)
        {
            Mocker.Resolve<IAutoTaggingService>().Insert(new AutoTag
            {
                Name = name,
                RemoveTagsAutomatically = remove,
                Tags = new HashSet<int> { tag },
                Specifications = new List<IAutoTaggingSpecification> { specification }
            });
        }

        private void GivenTwoRulesForOneTag()
        {
            GivenRule("Horror", true, 5, new GenreSpecification { Name = "Genre", Value = new[] { "Horror" } });
            GivenRule("Recent", true, 5, new YearSpecification { Name = "Year", Min = 2015, Max = 2030 });
        }

        [Test]
        public void should_keep_a_tag_that_only_one_of_two_rules_gives()
        {
            GivenTwoRulesForOneTag();

            Refresh();
            Stored.Tags.Should().Equal(5);

            Refresh();
            Stored.Tags.Should().Equal(5);
        }

        [Test]
        public void should_remove_a_tag_when_none_of_its_rules_match_any_more()
        {
            GivenTwoRulesForOneTag();
            Refresh();

            _seriesInfo.Year = 2010;
            Refresh();

            Stored.Tags.Should().BeEmpty();
        }

        [Test]
        public void should_apply_a_rule_on_a_tag_another_rule_adds_in_the_same_refresh()
        {
            GivenRule("Recent", false, 5, new YearSpecification { Name = "Year", Min = 2015, Max = 2030 });
            GivenRule("Chained", false, 6, new TagSpecification { Name = "Tag", Value = 5 });

            Refresh();

            Stored.Tags.Should().BeEquivalentTo(new[] { 5, 6 });
        }
    }
}
