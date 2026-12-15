using System;
using System.Collections.Generic;
using System.Linq;
using NLog;
using NzbDrone.Common.Extensions;
using NzbDrone.Core.Messaging.Commands;
using NzbDrone.Core.Tv;

namespace NzbDrone.Core.Notifications.Plex.Server
{
    public class MatchPlexEpisodeOrdersService : IExecute<MatchPlexEpisodeOrdersCommand>
    {
        private readonly INotificationFactory _notificationFactory;
        private readonly ISeriesService _seriesService;
        private readonly IPlexEpisodeFileService _plexEpisodeFileService;
        private readonly IManageCommandQueue _commandQueueManager;
        private readonly Logger _logger;

        public MatchPlexEpisodeOrdersService(INotificationFactory notificationFactory, ISeriesService seriesService, IPlexEpisodeFileService plexEpisodeFileService, IManageCommandQueue commandQueueManager, Logger logger)
        {
            _notificationFactory = notificationFactory;
            _seriesService = seriesService;
            _plexEpisodeFileService = plexEpisodeFileService;
            _commandQueueManager = commandQueueManager;
            _logger = logger;
        }

        // Queues the same per-series check an import queues, so the queue drops one already queued or running
        public void Execute(MatchPlexEpisodeOrdersCommand message)
        {
            var allSeries = _seriesService.GetAllSeries();

            foreach (var definition in _notificationFactory.All())
            {
                var settings = PlexEpisodeOrderService.MatchingSettings(definition);

                if (settings == null)
                {
                    continue;
                }

                // Tags as in NotificationService.ShouldHandleSeries: a tagged connection handles only series sharing a tag
                var tagged = allSeries.Where(s => definition.Tags.Empty() || definition.Tags.Intersect(s.Tags).Any()).ToList();
                List<Series> inPlex;

                // One read of the sections first: with Plex down, every series' check would fail on its own
                try
                {
                    inPlex = _plexEpisodeFileService.SeriesInSections(tagged, settings);
                }
                catch (Exception e)
                {
                    _logger.Warn("Plex episode orders not checked on {0}: {1}", definition.Name, e.Message);
                    continue;
                }

                if (inPlex.Empty() && tagged.Any())
                {
                    _logger.Warn("None of the {0} series is in a TV library folder of Plex on {1}; check the connection's Map Paths From and Map Paths To", tagged.Count, definition.Name);
                    continue;
                }

                _logger.Debug("Queueing Plex episode order checks of {0} series on {1}", inPlex.Count, definition.Name);

                foreach (var series in inPlex)
                {
                    _commandQueueManager.Push(new MatchPlexEpisodeOrderCommand(series.Id, definition.Id), CommandPriority.Low);
                }
            }
        }
    }
}
