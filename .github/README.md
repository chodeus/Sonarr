# Fixed: A search no longer grabs an episode from the wrong season through a scene mapping

Part of the [custom Sonarr image](https://github.com/chodeus/Sonarr/tree/custom) (`ghcr.io/chodeus/sonarr:custom`), which merges this branch into `develop`. Reviewed in [#15](https://github.com/chodeus/Sonarr/pull/15).

For a series that uses scene numbering, a scene mapping can give a release title its own season. XEM maps "Pokemon Horizons The Series" to scene season 25, so its `S01E58` is episode 20x58, and RSS sync and import map it there. A search first tries to match the release against the episodes it searched for, but that shortcut used the season written in the title, before the mapping. A search that covered Pokémon season 1 matched `Horizons S01E58` to Indigo League 1x58 and grabbed it. Import then mapped the file to 20x58, found that episode wasn't in the grabbed release, and blocked it. The next search grabbed the same release again.

## Changes

- `ParsingService.GetStandardEpisodes` matches the searched episodes by the mapped season, the season its database lookup already uses when the shortcut finds nothing. In a season 1 search, `Horizons S01E58` now maps to 20x58 and is rejected as "Episode wasn't requested". A release with no scene mapping, or a mapping that keeps its season, matches as before.

## Tests

- `GetEpisodesFixture`: an XEM title mapped to scene season 25 in a season 1 search maps to its own episode and isn't marked as requested; when a search for its own season holds that episode, `Map` matches it without the database lookup. A services mapping that moves scene season 1 to 5 is matched the same way, and its episode is marked as requested. All three fail on unmodified develop.
