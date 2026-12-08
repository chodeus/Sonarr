# Fixed: A category change that failed after import is tried again

Part of the [custom Sonarr image](https://github.com/chodeus/Sonarr/tree/custom) (`ghcr.io/chodeus/sonarr:custom`), which merges this branch into `develop`. Reviewed in [#20](https://github.com/chodeus/Sonarr/pull/20), stacked on [#19](https://github.com/chodeus/Sonarr/pull/19).

After an import, Sonarr moves a torrent to the client's post-import category (a label in some clients, tags in Flood). When that change failed, Sonarr logged it once and never tried again: the torrent stayed in the category Sonarr watches, hidden from the queue as imported. [#19](https://github.com/chodeus/Sonarr/pull/19) made qBittorrent, rTorrent and Transmission report the failure instead of hiding it.

## Changes

- A failed post-import change is tried again each time its download client answers a queue refresh, up to 5 times. The first failure and failed retries 1 to 4 log a warning; a 5th failed retry logs an error naming the download and the client: "Set its post-import category or tags in … by hand." A retry that works logs "Marked … as imported in … on retry n".
- A refresh the client doesn't answer neither retries nor uses up a retry, and another client's refresh leaves it alone. A download its client no longer lists (removed, or moved out of Sonarr's category by hand) or that was grabbed again is dropped from the retries. A later import that marks the download ends its retries.
- `MarkAsImportedService` owns marking a download as imported: `DownloadEventHub` hands it each completed import, and `DownloadMonitoringService` asks it to retry after each client answers.

## Limits

- The retries are kept in memory. A Sonarr restart before they work forgets them, and the torrent then stays in its category until changed by hand.

## Tests

- `MarkAsImportedRetryFixture` runs the real `DownloadEventHub`, `MarkAsImportedService`, `TrackedDownloadService` and `DownloadMonitoringService` refresh, with only the download clients stubbed, and checks each log line word for word. A failed mark is retried when the client next answers; 5 failed retries end with the error and no 6th try; a refresh the client doesn't answer doesn't retry, and the other client's refresh doesn't either; a download no longer listed, or grabbed again, is dropped; a later import ends the retries; a client that can't mark downloads (Usenet clients) is never retried.
- Removing each rule fails its case: recording the failure, matching the client, the answered check, the Imported check, dropping a download no longer tracked, ending the retries on a later mark, counting retries and their limit, forgetting after a retry works or after the last one, and the not-supported case.
