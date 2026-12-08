# Fixed: A category change the download client never made is no longer reported as made

Part of the [custom Sonarr image](https://github.com/chodeus/Sonarr/tree/custom) (`ghcr.io/chodeus/sonarr:custom`), which merges this branch into `develop`. Reviewed in [#19](https://github.com/chodeus/Sonarr/pull/19).

After an import, Sonarr moves a torrent to the client's post-import category. qBittorrent, rTorrent and Transmission caught every failure of that move and logged a warning: qBittorrent and rTorrent asked "Does the label exist?" even when the client couldn't be reached. So the queue's "Change category" action stopped tracking the download and reported success, though the client never changed it. qBittorrent's API v1 proxy went further: any failure other than a missing `setCategory` was dropped without a word.

## Changes

- qBittorrent catches only its answer for a category it doesn't have (409) and still logs "Does the label exist?" for it. Any other failure, such as a lost connection, reaches the caller.
- qBittorrent's API v1 proxy falls back to `setLabel` only when `setCategory` doesn't exist (404), as before, and lets every other failure through.
- rTorrent and Transmission no longer catch a failed label change. Their labels are free text, so any failure is a real one. rTorrent's post-import view keeps its own warning.
- The queue's "Change category" action now answers with the client's error and keeps the download in the queue. Removing several downloads at once still stops at the first one that fails, as it already did when a client couldn't remove one. After an automatic import, `DownloadEventHub` logs the failure as an error with the client's message.

## Tests

- `QBittorrentFixture` runs the real API v1 and v2 proxies, with only `IHttpClient` stubbed. A lost connection on the category request fails with qBittorrent's message. A 409 warns once and returns. On API v1, a 404 sends `setLabel`.
- `RTorrentFixture` and `TransmissionFixture` run their real proxies: a lost connection on the label change fails with the client's message.
- Restoring each client's catch, the API v1 catch-all, or another status in either filter fails its cases.
