# Fixed: Statistics chart tooltips, percentages and screen-reader labels

Part of the [custom Sonarr image](https://github.com/chodeus/Sonarr/tree/custom) (`ghcr.io/chodeus/sonarr:custom`), which merges this branch into `develop`.

The Statistics page's doughnut charts showed a tooltip for a slice hidden with the legend, counted hidden slices in each share, and rounded a partial count to 0% or 100%. The summary tiles rounded the same way: "100% Completed" with episodes still missing. Every chart is a canvas with `role="img"` and no name, so a screen reader announced it only as "image".

## Changes

- A slice hidden with the legend shows no tooltip: not when you hover over its entry, and not when you click the entry while hovering over it.
- A doughnut tooltip's share counts only the slices on show, as the ring does.
- A part between none and all never shows as 0% or 100%: the tooltips show `<1%` or `>99%`, and the Downloaded and Completed tiles `<0.1%` or `>99.9%`.
- Each chart has a screen-reader label with its title and every item's value, e.g. "Episodes: Downloaded 9,385, Missing 38, Unaired 313, Unmonitored 5,684". It lists every item, including a slice hidden with the legend.

## Checks

- Sonarr's frontend has no unit tests. `yarn lint`, `yarn typecheck` and `yarn build` pass.
