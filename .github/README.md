# Fixed: The queue page says why a grab or remove failed

Part of the [custom Sonarr image](https://github.com/chodeus/Sonarr/tree/custom) (`ghcr.io/chodeus/sonarr:custom`), which merges this branch into `develop`. Built on [`fix/bulk-queue-grab`](https://github.com/chodeus/Sonarr/tree/fix/bulk-queue-grab) ([#22](https://github.com/chodeus/Sonarr/pull/22)).

`fix/bulk-queue-grab` makes Grab Selected and Remove Selected try every item and answer with each failure, but the queue page ignored a failed answer: nothing was shown, and the page didn't reload the queue as it does after a success, though the items that worked had been grabbed or removed. A failed remove of a single row showed nothing either. Grab Selected also sent every selected item, so a download already in its client failed the grab as "Queue item <id>: not a pending release".

## Changes

- Grab Selected and Remove Selected show the server's answer above the queue when it fails ("Couldn't grab:", then one line per item and its reason), each in its own alert with a close button, until that action runs again, the alert is closed or the page is left.
- A failed remove of a single row shows an error icon beside its remove button, with the message in its tooltip, and the button turns red with the message in its label, as a failed grab of a row already does. It clears when the row's remove runs again, and goes with the row if a reload moves the row off the page.
- The queue reloads after every queue action, failed or not: a row's grab and remove, and both bulk actions. A failed grab of a row used to leave the queue as it was, though the release could have left pending meanwhile.
- Grab Selected sends only the selected pending releases, delayed or waiting for their download client, and is enabled when one of them is selected. It used to need a delayed one, though a row offers a grab for both kinds.
- One hook owns a queue action's error and the reload after it (`useQueueAction` in `useQueue.ts`), and one check owns "pending" for the queue page (`isPendingQueueStatus`): the row's grab button and remove dialog, Grab Selected and the bulk remove dialog use it. The error icon a failed grab showed is now `ActionErrorIcon`, which takes its label, so the row's grab and remove and the interactive search's grab share it.

## Checks

- Sonarr's frontend has no unit tests. `yarn lint`, `yarn stylelint`, `yarn typecheck` and `yarn build` pass.
