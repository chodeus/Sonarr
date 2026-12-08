# Fixed: A search no longer grabs an episode from the wrong season through a scene mapping

Part of the [custom Sonarr image](https://github.com/chodeus/Sonarr/tree/custom) (`ghcr.io/chodeus/sonarr:custom`), which merges this branch into `develop`. Reviewed in [#15](https://github.com/chodeus/Sonarr/pull/15).

For a series that uses scene numbering, a scene mapping can give a release title its own season. XEM maps "Pokemon Horizons The Series" to scene season 25, so its `S01E58` is episode 20x58, and RSS sync and import map it there. A search first tried to match the release against the episodes it searched for, but that shortcut used the season written in the title, before the mapping. A search that covered Pokémon season 1 matched `Horizons S01E58` to Indigo League 1x58 and grabbed it. Import then mapped the file to 20x58, found that episode wasn't in the grabbed release, and blocked it. The next search grabbed the same release again.

The shortcut also matched only the episodes the search held. A single-episode search holds one episode, so when two episodes share one scene number (a double-length episode the episode list splits in two), the release was grabbed for only the searched one, and import then refused the file because the other episode wasn't in the grabbed release.

## Changes

- `ParsingService.GetStandardEpisodes` no longer matches a scene-numbered release against the search's own episodes. It finds them in the database by the mapped scene season and episode, the lookup RSS sync and import make, so all three map a release the same way. The search's episodes still decide whether the release was requested: in a season 1 search, `Horizons S01E58` maps to 20x58 and is rejected as "Episode wasn't requested". A release with no scene mapping, or a mapping that keeps its season, now differs only when another episode shares its scene number.
- The episodes a release maps to are listed once each. In a release numbered `S01E03E04`, the lookup for scene 1x3 can already find the episode that 4 then finds by its own number.

## Tests

- `GetEpisodesFixture`: a real Horizons release (`Pokemon.Horizons.The.Series.S01E24…-VARYG`) with its XEM mapping maps to 20x24 and isn't requested in a season 1 search, and is requested in a search for its own season. Two episodes sharing one scene number both map when a single-episode search holds one of them, with no mapping and with a services mapping that moves scene season 1 to 5. A release numbered `S01E03E04`, where scene 1x3 covers 1x3 and 1x4, maps each once. The upstream test that expected the shortcut now expects the database lookup.
- With develop's shortcut, three of these fail; with the mapped-season shortcut this branch first used, three fail; looking up the title's own season instead of the mapped one fails three; without the de-duplication the `S01E03E04` test fails.
