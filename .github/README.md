# Fixed: A bulk grab or remove tries every item and names each failure

Part of the [custom Sonarr image](https://github.com/chodeus/Sonarr/tree/custom) (`ghcr.io/chodeus/sonarr:custom`), which merges this branch into `develop`. Built on [`fix/error-answer-cleanse`](https://github.com/chodeus/Sonarr/tree/fix/error-answer-cleanse) ([#21](https://github.com/chodeus/Sonarr/pull/21)).

Grab Selected and Remove Selected handled the selected queue items one at a time and stopped at the first failure: a release the indexer refused, a torrent the download client couldn't remove, or an item that had left the queue. The items after it were left as they were, a remove kept tracking the downloads it had already removed, and the answer named only the first failure, or answered a bare 404.

## Changes

- `BulkFailures` runs each item's step and records a failure under the item's title, with the reason the single-item endpoint would give. It then answers once (409): "Couldn't grab:" or "Couldn't remove:", and one line per failure. Items that worked stay grabbed or removed.
- Bulk grab and bulk remove (API v3 and v5) use it, and look the ids up in one copy of the pending queue rather than building it again for each id. An id that isn't a pending release, or isn't in the queue, is named. A remove stops tracking only the downloads it removed.
- API v3's queue lists a pending release once per episode, but its grab endpoints looked it up by the per-release id API v5 uses, so grabbing an id from the v3 queue answered 404. They now take either id and grab a release once, however many of its rows are selected. Bulk remove removes it once too: the second row of a two-episode release used to fail the request.
- Removing a download from its client, or changing its category, answered "Sequence contains no matching element" when the client was disabled, deleted or had invalid settings. It now names the client: `IProvideDownloadClient.Find` returns no client where `Get` throws, and `Get` names the client's id.
- The queue page doesn't show the answer yet.

## Tests

- `QueueBulkActionFixture` (API v3 and v5) runs the real queue controllers, with the pending release, download, queue and tracking services and the download client stubbed, and reads the answer from the real error pipeline. A grab or remove that fails in the middle leaves the others grabbed or removed and is named with its reason; an id that isn't pending or isn't in the queue is named; a remove stops tracking only what it removed; a v3 grab finds a release by either id and grabs it once for all its rows.
- `GetDownloadClientsFixture`: `Find` returns no client for one that isn't available, and `Get` names it.
- Taking out each part (a per-item catch, the answer, a dedupe, either v3 id list, the stop-tracking check, the client's name, the indexer wording) fails its test.
