# Sonarr custom build

`ghcr.io/chodeus/sonarr:custom` is Sonarr's `develop` branch (v5) with the changes below merged in, on the hotio base image.

## What it adds to Sonarr develop

- **Title matching for event series** — branch [`feat/title-match`](https://github.com/chodeus/Sonarr/tree/feat/title-match), not submitted
  - For series tagged `title-match`, a release named by event instead of episode number, such as `Formula1.2026.Singapore.Grand.Prix` or `Formula1.2026.Round17.Singapore.Race`, is matched to the episode whose title names the same place and session.
  - The year picks the season. Round numbers (`Round17`, `R17`, `2026x17`) confirm the weekend the named place gives and must agree with it; a round with no place matches nothing, since TheTVDB's weekends can drift from the real rounds. A name with no session word is the race only if it says "Grand Prix" or "GP".
  - Weekends follow each season's TheTVDB episodes: a venue hosting two events in a row is two rounds (Bahrain and Sakhir, 2020), and a misdated session stays in its weekend. Grid walks and tech talks never match.
  - A release that names no event maps to no episode instead of the parser's numbers. Explicit `S2026E94` numbering, Sonarr's own file names and specials found by their title keep their episode.
  - Shows, press conferences, testing and sibling series are never matched, and anything ambiguous is left unmatched.
  - A nationality that names the event, such as "Italian" in "Italian Grand Prix", no longer counts as the audio language of the release or its imported file. A language word on its own, such as ITALIAN on another event, is the audio language.
  - Applies to grabs, searches, imports, and pairing subtitles and extras. Series without the tag are unchanged.
- **v3 release profiles on any indexer** — branch [`fix/v3-release-profile-any-indexer`](https://github.com/chodeus/Sonarr/tree/fix/v3-release-profile-any-indexer), not submitted
  - A v3 API save with `indexerId: 0` means any indexer again. Stock v5 stores it as `[0]`, which matches no indexer, so the profile's "Must not contain" terms and air-date restriction silently stop applying.
  - A v3 save that keeps the profile's first indexer keeps its full indexer list, and a profile already stored as `[0]` is repaired on its next v3 save with `indexerId: 0`.
- **Blocked season packs import once their titles arrive** — branch [`fix/same-release-regrab`](https://github.com/chodeus/Sonarr/tree/fix/same-release-regrab), which also carries the next item, not submitted
  - A queued download whose torrent name doesn't match the series, such as `The.Diplomat.S04…` for "The Diplomat (US)", keeps the series it was grabbed for when the series is edited. It used to lose it, stay in Importing for good, and let the season be grabbed again from another release.
  - When a refresh removes one of a waiting pack's episodes (TheTVDB dropping a TBA placeholder), the pack keeps its series and the other episodes. It used to lose the series until a restart.
  - A remap that fails keeps the download's series and the reason its import is blocked. A download whose series was deleted is left with no series instead of pointing at it.
  - A download with no episodes mapped is no longer counted as already imported.
  - Episode Title Required "Only for Bulk Season Releases" checks the episode's own season, not the season numbered like the episode.
- **The same release isn't grabbed twice** — branch [`fix/same-release-regrab`](https://github.com/chodeus/Sonarr/tree/fix/same-release-regrab), not submitted
  - A queued download is scored from its torrent name. When that name lacks tokens the grabbed title had, such as Atmos or HDR10+, the same release from another feed used to pass as an upgrade and be grabbed again while the first was still downloading.
  - A release is now refused while a download with the same torrent hash, or the same title as its torrent name or grabbed title, is in the queue. Case, separators and a file extension are ignored. Scores are unchanged.
  - New qBittorrent setting "Rename to Release Title", off by default: until a torrent imports, it's renamed to its grabbed title when that title scores higher, so the queue scores what was grabbed. Files inside aren't renamed. With the setting off, no rename checks run at all.
- **Episode order changes after import** — branch [`feat/episode-order-change`](https://github.com/chodeus/Sonarr/tree/feat/episode-order-change), not submitted
  - Edit Series can change Episode Order (Aired, DVD, International, …) on a series that already has files. Stock v5 locks it once a file exists.
  - Choosing another order shows a preview first: how many files need a new name or folder, Show Changes with each file's existing and new path, and anything that blocks the change. Saving applies the order and, with Rename and Move Files (on by default), renames the files.
  - The change is refused while any file belongs to an episode missing from the new order, a combined file couldn't be named for it, or episodes still lack TVDB IDs (refresh the series once after updating). Leaving Aired order is also refused while XEM or a scene title numbers the series' releases, since the other orders turn both off.
  - If the refresh after the change doesn't put every file where the preview said, the previous order is put back and no file is renamed.
  - A refresh follows an episode TVDB renumbers by its TVDB ID, so its file stays with it.
- **A torrent qBittorrent already has isn't retried every sync** — branch [`fix/qbit-duplicate-reject`](https://github.com/chodeus/Sonarr/tree/fix/qbit-duplicate-reject), not submitted
  - When qBittorrent refuses a torrent it already holds, such as one in a post-import category or one a cross-seed tool added, the release used to be grabbed and refused again on every RSS sync. It is now rejected with "qBittorrent already has this release".
  - Older qBittorrent versions answer with "Fails." instead of a conflict. That reply gets the same check: it's treated as a duplicate only when qBittorrent has the torrent, and any other failed add is reported as before.
  - Only the same torrent hash, or the same listing on the same indexer, is rejected; another release with the same title isn't.
  - Nothing is blocklisted. The rejection lives in memory for 12 hours, and each sync first asks qBittorrent whether it still has the torrent, so deleting it there lets the next sync grab the release. A refusal for the same release that arrives while that check runs is kept.
- **A series refresh keeps changes saved while it runs** — branch [`fix/refresh-keeps-concurrent-changes`](https://github.com/chodeus/Sonarr/tree/fix/refresh-keeps-concurrent-changes), not submitted
  - A refresh used to save the whole series after its TheTVDB lookup, undoing anything saved meanwhile. A folder move got its old path and pending-move mark back (the series then looked mid-move until a restart), a season toggled during the lookup was switched back along with its episodes, and a profile change was lost.
  - It now reads the series again after the lookup and saves only the fields it refreshes. If the ID, language or episode order changed during the lookup, it looks the series up again.
  - Auto-tags are saved alone, keeping a tag edit made meanwhile. The rescan after a refresh reads the series again, so a move that finished is scanned at its new path: a scan of a folder that's gone drops every episode-file record.
  - The episode refresh that follows saves only the episode columns it refreshes, so a monitor change, an import linking a file or a search time saved meanwhile stays.
- **Delay profile saves, reorders and deletes don't undo each other** — branch [`fix/delay-profile-order`](https://github.com/chodeus/Sonarr/tree/fix/delay-profile-order), not submitted
  - A reorder used to put back any profile saved while it ran. A save wrote the order its edit form had loaded, so saving after a reorder made elsewhere moved the profile back, and two profiles could share an order.
  - Reorder and delete now save only the order, and a save keeps the stored order. A new profile goes after the highest order, and the default profile stays last.
  - The 30-second best-profile cache is cleared after every change, including a reorder and a delete whose renumber fails, so releases aren't held by an old ranking or a deleted profile. The settings page reloads the profiles after a delete.
  - The best-profile lookup, and the queue's estimated time for a held release, rank the default profile last even when an older save stored it out of place or a tagged profile shares its order.
- **A search no longer grabs another season's episode through a scene mapping** — branch [`fix/search-scene-season`](https://github.com/chodeus/Sonarr/tree/fix/search-scene-season), not submitted
  - A search matched a scene-numbered release against the episodes it searched for by the season written in the title, before the scene mapping. A Pokémon season 1 search matched `Pokemon Horizons The Series S01E58`, which XEM maps to 20x58, to Indigo League 1x58 and grabbed it; import then blocked the file, and the next search grabbed it again.
  - A search now maps such a release as RSS sync and import do, by its mapped scene season. The searched episodes still decide whether it was requested: in a season 1 search, Horizons `S01E58` is rejected as "Episode wasn't requested".
  - When two episodes share one scene number (a double-length episode split in two), a single-episode search grabs the release for both, so import no longer refuses the file. A release numbered `S01E03E04` lists each episode once.
- **A failed grab says what failed it** — branch [`fix/grab-failure-responses`](https://github.com/chodeus/Sonarr/tree/fix/grab-failure-responses), not submitted
  - A failed grab, from interactive search or the queue, is answered with its cause: a duplicate or blocklisted release, the indexer ("Getting release from indexer failed: …"), or the download client's own refusal. Before, a client's refusal read as an indexer failure, and a queue grab failed with a bare 500 logged at Fatal.
  - When every download client fails, the message names each client and its reason. A download client error (unreachable, failed login, none configured) answers 503 and logs at Warn.
  - A danger icon beside the grab button, in the queue and in interactive search, shows the message on hover, keyboard focus and tap.
  - A download client that fails to take an indexer's redirect to a magnet no longer counts against the indexer. Deluge's login fails as its other requests do, and a category change Deluge can't make no longer reports success.
  - Grab answers, syslog and CLEF console output are cleansed as the log is, and cleansing now also removes tracker keys, passwords and session IDs from encoded, JSON-escaped and user-name-and-password URLs.
- **A search finds an XEM season title's releases under the season they use** — branch [`fix/xem-season-title-search`](https://github.com/chodeus/Sonarr/tree/fix/xem-season-title-search), built on `fix/search-scene-season`, not submitted
  - XEM can give one scene season its own title, and releases number that title from `S01`: for a title XEM lists under scene season 25, an episode is `S01E58`. Parsing already mapped it, but a search of a standard series sent only `S25E58` and rejected a returned `S01E58` as "Wrong season".
  - For a standard series in official order, a search now sends the title with `S01` beside the scene season (`S01E58` and `S25E58`, `S01` and `S25`), and an episode search takes the `S01` release as its scene season. Anime searches are unchanged.
  - When one TVDB season holds two scene seasons whose titles both search `S01`, each title's release maps to its own episode.
- **An XEM title under several scene seasons maps each release season to its own** — branch [`fix/xem-multi-season-title`](https://github.com/chodeus/Sonarr/tree/fix/xem-multi-season-title), built on `fix/xem-season-title-search`, not submitted
  - XEM can list one title under several scene seasons (Robot Wars 2016 under 8–10, The Bullwinkle Show under 3–5), and releases number it from `S01`. Parsing used to map only `S01`, to whichever row came first, and left `S02` as season 2.
  - Release season n now maps to the title's nth scene season, in order, unless n is itself one of them. A title with an all-seasons, TVDB-origin or season-numbered services row keeps its own numbering.
  - A season past the title's count and before its first scene season fits neither numbering and maps to no season (for a title under 25 alone, `S02`–`S24`), so it's rejected rather than grabbed for the wrong season. A multi-season pack skips only that season.
  - Search sends the release season beside the scene season (`S02E58` and `S25E58`), and an episode search accepts it.
- **A category change the download client never made is no longer reported as made** — branch [`fix/post-import-category-failure`](https://github.com/chodeus/Sonarr/tree/fix/post-import-category-failure), not submitted
  - After an import, Sonarr moves a torrent to the client's post-import category. qBittorrent, rTorrent and Transmission caught every failure of that move and logged a warning, even when the client couldn't be reached, so the queue's "Change category" action stopped tracking the download and reported success though the client never changed it.
  - qBittorrent's failures now reach the caller. When it refuses the category (409, for a category it doesn't have), the error says "Check that the category exists in qBittorrent." Its API v1 proxy falls back to `setLabel` only when `setCategory` doesn't exist (404).
  - rTorrent and Transmission no longer catch a failed label change. rTorrent pushes its post-import view before the label, so a failed label no longer skips the view. Transmission keeps the post-import label when it differs from the category only by case.
  - "Change category" now answers with the client's error and keeps the download in the queue. After an automatic import, the failure is logged as an error with the client's message.
- **A category change that failed after import is tried again** — branch [`fix/post-import-category-retry`](https://github.com/chodeus/Sonarr/tree/fix/post-import-category-retry), built on `fix/post-import-category-failure`, not submitted
  - When the post-import category change fails after an automatic import, Sonarr now logs a warning with the client's message and tries again as the download client answers later queue refreshes, up to 5 times. After the 5th failed retry it logs an error naming the download and the client, saying to set its post-import category or tags by hand.
  - A refresh the client doesn't answer neither retries nor uses up a retry. A download is dropped from the retries, with an Info line saying why, when the client no longer lists it, it was grabbed again, or the client no longer has a post-import category or tags.
  - Retries are kept in memory, so a restart forgets them.
- **Every error answer leaves without the keys it can carry** — branch [`fix/error-answer-cleanse`](https://github.com/chodeus/Sonarr/tree/fix/error-answer-cleanse), built on `fix/grab-failure-responses`, not submitted
  - Only a failed grab's answer and a download client error's were cleansed. Every other error answer carried the exception's message and stack trace as they came: a failed indexer test's message holds the request URL with its API key, and a failed download client test's holds the client's URL with its API key or password. Test All and API errors such as Bad Request carried the same text.
  - Every answer the error pipeline sends is now cleansed as the log is, and so are the validation answer and Test All's answer (API v3 and v5), which keep their other fields.
  - A validation answer no longer sends back the value a check refused when that value is text: it can be a stored password the UI shows as `********`, which no cleanse rule matches. A refused number is still sent, and the UI shows the message either way.

## How the build works

- Each change is its own branch off `develop` in [chodeus/Sonarr](https://github.com/chodeus/Sonarr), or off the branch it builds on, listed after it.
- `meta.json` lists them in `pr_branches`, each at the commit in `pr_shas`. The `update` workflow, every 3 hours, follows upstream `develop` and the base image, and a change to either triggers a build. It never moves `pr_shas`, so a branch can be pushed for review without reaching the image.
- `build.sh source` merges the branches into `develop` in the listed order. If one no longer merges, the build fails and names it; rebase that branch onto `develop`.
- `build.sh compile` follows upstream's own CI build. NuGet advisories are logged rather than fatal, because upstream suppresses them one at a time and a new one would otherwise stop every image update.
- Once a branch's review is clean, `./build.sh pin <branch>` records its head in `pr_shas` (adding the branch if it's new) and the push builds the image. To drop a change, remove it from both `pr_branches` and `pr_shas`.
- Build-only migrations are numbered from 900 so upstream's own numbers can't collide.
