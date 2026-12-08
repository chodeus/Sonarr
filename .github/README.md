# Fixed: A search finds an XEM season title's releases under the season they use

Part of the [custom Sonarr image](https://github.com/chodeus/Sonarr/tree/custom) (`ghcr.io/chodeus/sonarr:custom`), which merges this branch into `develop`. Reviewed in [#17](https://github.com/chodeus/Sonarr/pull/17).

XEM can give one scene season of a series its own title. Releases name that season like a show of its own, numbered from `S01`: for a title XEM lists under scene season 25, an episode is `S01E58`. Parsing already maps that `S01` to scene season 25, for RSS sync and import alike. A search of a standard series sent only the scene season with the title: an episode search queried the title with `S25E58`, and when an indexer returned `S01E58` anyway, the search's season check rejected it as "Wrong season". Anime searches are unchanged: an anime season search queries the title with no season number, and the anime episode check doesn't compare seasons.

## Changes

- `SceneMappingService.GetReleaseSeasonNumber` returns 1 for an XEM title under one scene season above 1: every row with the same series and title must be an XEM row under that season, not of TVDB origin. A title under several scene seasons, one with an all-seasons row, a services mapping and a TVDB-origin row keep their scene season.
- For a standard series in official order, `ReleaseSearchService` sends that season with the title beside the scene season, in episode and season searches: `S01E58` and `S25E58`, `S01` and `S25`. The scene season stays because a pack named only by the title maps to it and passes the season check only there. The series' own title still searches the scene season alone.
- In an episode search, `SingleEpisodeSearchMatchSpecification` takes a release numbered `S01` as the scene season its title maps it to. When an indexer returns the same release for both queries, a season pack or another episode now shows "Full season pack" or "Wrong episode" instead of "Wrong season".

## Tests

- `XemSeasonTitleSearchFixture` runs the real search, scene mapping, parsing and decision services; the indexer, the mapping store and the episode store are stubbed, and the indexer returns releases by the title searched, whatever the season. An episode search sends `S01E58` and `S25E58` with the title and `S25E58` with the series title, and takes both episodes; it rejects the `S01` pack and the pack named only by the title as full season packs, and `S01E59` as the wrong episode. A season search sends `S01` and `S25` and takes both packs. An anime season search, a series not in official order, the series' own title, a title under two scene seasons, one with an all-seasons row and a services season title keep the scene season alone.
- `SceneMappingServiceFixture` covers each condition of `GetReleaseSeasonNumber`, including a row the store doesn't hold, the series' own title under all seasons beside the season title, and no mapping. `StandardEpisodeSearch` covers each condition of the new season check.
- Without the search change, the tests that send `S01` fail; replacing the scene season with `S01` fails them too, and an episode search then shows "Wrong season" for the pack named only by the title; without the season check change, the `S01` pack shows "Wrong season". Dropping each condition of the search change, of `GetReleaseSeasonNumber` and of the season check fails its cases.
