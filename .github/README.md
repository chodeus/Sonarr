# Fixed: A category change the download client never made is no longer reported as made

Part of the [custom Sonarr image](https://github.com/chodeus/Sonarr/tree/custom) (`ghcr.io/chodeus/sonarr:custom`), which merges this branch into `develop`. Reviewed in [#19](https://github.com/chodeus/Sonarr/pull/19).

After an import, Sonarr moves a torrent to the client's post-import category. qBittorrent, rTorrent and Transmission caught every failure of that move and logged a warning: qBittorrent and rTorrent asked "Does the label exist?" even when the client couldn't be reached. So the queue's "Change category" action stopped tracking the download and reported success, though the client never changed it. qBittorrent's API v1 proxy went further: any failure other than a missing `setCategory` was dropped without a word.

## Changes

- qBittorrent's failures reach the caller. When it refuses the category (409, which it answers for a category it doesn't have), the error says so: "qBittorrent refused to set category "tv-imported". Check that the category exists in qBittorrent." Before, that case logged "Does the label exist?" and reported success too.
- Deluge's catch went in [#16](https://github.com/chodeus/Sonarr/pull/16); uTorrent and Flood never had one.
- qBittorrent's API v1 proxy falls back to `setLabel` only when `setCategory` doesn't exist (404), as before, and lets every other failure through.
- rTorrent and Transmission no longer catch a failed label change. Their labels are free text, so any failure is a real one. rTorrent pushes its post-import view before the label, so a failed label change no longer skips the view, which keeps its own warning. Transmission removes the category's label before adding the post-import one: labels match ignoring case, so with a category and a post-import category that differ only by case, it sent no label at all.
- The queue's "Change category" action now answers with the client's error and keeps the download in the queue. Removing several downloads at once still stops at the first one that fails, as it already did when a client couldn't remove one. After an automatic import, `DownloadEventHub` logs the failure as an error with the client's message.

## Tests

- `QBittorrentFixture` runs the real API v1 and v2 proxies, with only `IHttpClient` stubbed. A lost connection on the category request fails with qBittorrent's message, and a 409 fails naming the category. On API v1, a 404 sends `setLabel`.
- `RTorrentFixture` and `TransmissionFixture` run their real proxies: a lost connection on the label change fails with the client's message, and rTorrent sends the view request before the label and still sets the label when the view fails. Transmission keeps the post-import label when it differs from the category only by case.
- Restoring each client's catch, the API v1 catch-all, another status in either filter, rTorrent's label-first order, the view's catch, or Transmission's add-then-remove order fails its cases.
