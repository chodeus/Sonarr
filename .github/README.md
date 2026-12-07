# Fixed: A refused grab says what refused it, and no longer logs as an error

Part of the [custom Sonarr image](https://github.com/chodeus/Sonarr/tree/custom) (`ghcr.io/chodeus/sonarr:custom`), which merges this branch into `develop`. Reviewed in [#16](https://github.com/chodeus/Sonarr/pull/16).

An interactive search grab that the indexer or download client refused was logged at Error, with the reply "Getting release from indexer failed: <reason>", even when the indexer was fine and the download client refused, as in "Getting release from indexer failed: QBittorrent rejected the magnet link due to a conflict". The interactive search shows that reply as its grab error. A grab of a pending release from the queue had no handler at all: a refusal logged at Fatal ("Request Failed") and replied 500. When no download client could take a release ("All 'Torrent' download clients failed"), both logged at Fatal and replied 500.

## Changes

- `GrabFailure` answers a failed grab in one place, for the release endpoints (API v3 and v5) and for the error pipeline, which answers queue grabs:
  - A duplicate the download client refused, or a blocklisted release: 409 with its own message, logged at Info. With [#6](https://github.com/chodeus/Sonarr/pull/6), a torrent qBittorrent already has replies "qBittorrent already has this torrent".
  - A release the indexer no longer serves: 409, "Getting release from indexer failed: <reason>", logged at Warn.
  - Any other grab failure, and an invalid NZB: 409 with its own message, logged at Warn.
- The error pipeline answers an unreachable download client with 503 and logs it at Warn, from any endpoint, instead of Fatal and 500.

## Tests

- `SonarrErrorPipelineFixture` runs the real pipeline. It checks each failure's status, message and log level, a message that carries a release title with braces, a release-endpoint failure that is logged once, and an unrelated exception that still replies 500 at Fatal. The seven pipeline cases fail without the pipeline change, and changing a log level fails its tests.
- 22 authentication tests in `Sonarr.Http.Test` fail the same way on unmodified develop, on Warns those tests don't expect.
