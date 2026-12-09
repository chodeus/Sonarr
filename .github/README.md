# Fixed: Every error answer leaves without the keys it can carry

Part of the [custom Sonarr image](https://github.com/chodeus/Sonarr/tree/custom) (`ghcr.io/chodeus/sonarr:custom`), which merges this branch into `develop`. Built on [`fix/grab-failure-responses`](https://github.com/chodeus/Sonarr/tree/fix/grab-failure-responses) ([#16](https://github.com/chodeus/Sonarr/pull/16)). Reviewed in [#21](https://github.com/chodeus/Sonarr/pull/21).

#16 cleansed the answers to a failed grab and to a download client error. Every other error answer still carried the exception's message and stack trace as they came, and so did the answer to a failed provider test: an indexer's "invalid credentials" message holds the request URL with its API key, and a download client's detail holds its URL with the API key or password. Test All, whose answer the provider endpoints build themselves, carried the same text. An API error (`BadRequest` and the like) carried its message and content as they came too.

## Changes

- `ErrorModel` cleanses its message, description and text content as they are set, so every answer the error pipeline builds from it leaves cleansed, whichever branch built it. The stack trace stays in the description, cleansed as the log is. The pipeline's own cleanse calls in its grab and download client branches, and the one in `GrabFailure`, go.
- `ValidationAnswer` cleanses each failure in the validation answer (a failed provider test, its warnings, and any request a validator refuses) and in Test All's answer (API v3 and v5): its message, detailed description, and the attempted value and message placeholder values when they are text. A validator puts the refused value in both. They are cleansed in place, so a validation answer that carried `isWarning`, `detailedDescription` and `infoLink` still does. A value that isn't text, such as a number, is sent unchanged.

## Tests

- `SonarrErrorPipelineFixture` runs the real pipeline, with the real `HttpException` message where a client's request failed. An unhandled exception, an API error's content, an indexer's failed test, a download client's failed test and a value a real validator refused (attempted value and placeholder) each leave with the API key removed; the download client's answer keeps its other fields, and a refused number stays a number. The grab and download client cases from #16 now pass through `ErrorModel`'s cleansing.
- `DownloadClientTestAllFixture` (API v3 and v5) runs the real Test All with the download client factory stubbed: uTorrent's failed torrent list, whose URL holds its token, leaves the serialized answer with the token removed.
- Removing each cleanse, or either Test All call, fails its cases, and so does cleansing every value as text. Serializing a copy of the failures instead of the thrower's own list fails the download client case: the copy drops the fields above.
- 22 authentication tests in `Sonarr.Http.Test` fail the same way on unmodified develop, on Warns those tests don't expect.
