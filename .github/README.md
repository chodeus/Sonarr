# Fixed: An XEM title under several scene seasons maps each release season to its own

Part of the [custom Sonarr image](https://github.com/chodeus/Sonarr/tree/custom) (`ghcr.io/chodeus/sonarr:custom`), which merges this branch into `develop`. Reviewed in [#18](https://github.com/chodeus/Sonarr/pull/18), stacked on [#17](https://github.com/chodeus/Sonarr/pull/17).

XEM can list one title under several scene seasons: Robot Wars 2016 under 8, 9 and 10, The Bullwinkle Show under 3, 4 and 5. Releases often number that title's seasons from `S01`. Parsing mapped only `S01`, and to whichever of the title's rows the mapping lookup returned first, so `S01E05` could land in season 10 and `S02E05` stayed in season 2. A title whose scene seasons start at 1 (MST3K The Return under 1 and 2) could have its `S01` sent to season 2. Search sent such a title only its scene season.

## Changes

- `SceneMappingService.MapReleaseSeasonNumber` maps release season n of a title to the nth of its XEM scene seasons, in order, unless n is itself one of them: 18 Kids And Counting, under 2 and 3, maps `S01` to 2 and keeps `S02` and `S03`. It counts the rows with that exact title, the rows parsing narrows to: K-ON! and K-ON!! clean to one search term but are separate seasons. `GetReleaseSeasonNumber`, which the search uses (#17), gives the release season that maps to a scene season, if one does.
- A title keeps its own numbering when any row of it is an all-seasons XEM row, a TVDB-origin row, or a services row with a season or scene season number. A services row with neither no longer decides: the XEM seasons apply whichever row parsing finds.
- `ParsingService.MapSeasonNumber` uses it in place of its own `S01`-only XEM rule, for a single release and for each season of a multi-season pack. A season beyond the title's count keeps its number.
- Search sends a title under several scene seasons its release season beside the scene season: `S02E58` and `S25E58` for scene season 25 of a title under 24 and 25, and `S03` alone for 18 Kids' scene season 3, since `S02` keeps season 2. In an episode search, `SingleEpisodeSearchMatchSpecification` takes a release whose season the title maps to the searched season.
- A title under one scene season behaves as in #17. A title under scene seasons 1 and 2 keeps both.

## Tests

- `XemSeasonTitleSearchFixture` runs the real search, scene mapping, parsing and decision services, each case with the title's rows in both orders. For a title under scene seasons 24 and 25, an episode search for scene 25 sends `S02E58` and `S25E58`, takes `S02E58`, and maps `S01E58` to scene season 24's episode as "Wrong season"; it rejects the `S02` pack as "Full season pack" and `S02E59` as "Wrong episode". A season search sends `S02` and `S25`, takes the `S02` pack and rejects the `S01` pack. A pack `S01-S02` maps to both seasons' episodes. `S01` of a title with a services row without season numbers maps to its XEM season; with an all-seasons row it stays season 1. A title under 2 and 3 maps `S01` to 2, keeps `S02` and `S03`, and an episode search for scene season 3 sends `S03` alone.
- `SceneMappingServiceFixture` covers both directions with the store's rows out of order, another series' row and a title sharing the search term, titles under 1 and 2 and under 2 and 3, a services row without season numbers, and each row that keeps the title's own numbering. `StandardEpisodeSearch` covers the season check.
- `MapFixture` and `GetEpisodesFixture` mock the scene mapping service; `UseRealXemSeasonRule` answers its XEM season calls with the real rule, so their XEM cases test the rule and not a stub.
- Reverting `MapSeasonNumber` to the `S01`-only rule, grouping by search term, and dropping each condition, bound or the ordering fails its cases.
