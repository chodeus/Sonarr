# Fixed: A failed grab says what failed it

Part of the [custom Sonarr image](https://github.com/chodeus/Sonarr/tree/custom) (`ghcr.io/chodeus/sonarr:custom`), which merges this branch into `develop`. Reviewed in [#16](https://github.com/chodeus/Sonarr/pull/16).

An interactive search grab that failed was logged at Error and answered "Getting release from indexer failed: <reason>", even when the indexer was fine and the download client refused, as in "Getting release from indexer failed: QBittorrent rejected the magnet link due to a conflict". A grab from the queue that failed was logged at Fatal ("Request Failed") and answered 500, and the queue only turned the grab button red. When every download client failed, the answer was "All 'Usenet' download clients failed", at Fatal and 500, without saying why; a chosen download client that couldn't be reached was answered the same way.

## Changes

- `GrabFailure` answers a failed grab in one place, for the release endpoints (API v3 and v5) and for the error pipeline, which answers queue grabs:
  - A duplicate the download client refused, or a blocklisted release: 409 with its own message, logged at Info. With [#6](https://github.com/chodeus/Sonarr/pull/6), a torrent qBittorrent already has is answered "qBittorrent already has this torrent".
  - The indexer failed (the release is gone, it answered with another HTTP error, or it couldn't be reached): 409, "Getting release from indexer failed: <reason>". `TorrentClientBase` and `UsenetClientBase` already log these at Error, so `GrabFailure` adds only a Debug line.
  - Any other grab failure (the chosen client rejected the release, rTorrent didn't add it, a bad magnet link, an invalid NZB): 409 with its own message, logged at Warn.
- `DownloadService` names each client and its reason when every client failed, as in "All 'Usenet' download clients failed: SABnzbd: SABnzbd rejected the NZB for an unknown reason". A grab without a chosen client, which includes every queue grab, tries each client in turn, so this is where a client's refusal reaches the user.
- The error pipeline answers every download client error (unreachable, failed login, every client failed, none configured) with 503 and logs it at Warn, from any endpoint, instead of Fatal and 500.
- These answers leave without the secrets a download client's error can carry (a URL with its API key or password, a tracker passkey), cleansed as the log is.
- A queue row's grab button shows the server's message as its tooltip, as interactive search does, and adds it to the button's accessible name.

## Tests

- `SonarrErrorPipelineFixture` runs the real pipeline and `GrabFailure`. Each case checks the status, the message and the exact log lines from Debug up, read from an NLog memory target, so a changed level fails in a Release build too. It covers each failure above, a client's API key or password and a tracker passkey removed from the message and the description, a message that carries a release title with braces, a release-endpoint failure the pipeline doesn't log again, and an unrelated exception that still answers 500 at Fatal.
- `DownloadServiceFixture` runs the real client loop with two clients that fail in different ways, one with braces in its name.
- Removing each rule, type, level or cleansing step in `GrabFailure` and the pipeline fails its tests; the loop test fails without the `DownloadService` change.
- 22 authentication tests in `Sonarr.Http.Test` fail the same way on unmodified develop, on Warns those tests don't expect.
