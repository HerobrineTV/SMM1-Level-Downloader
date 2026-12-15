# Course thumbnail previews and temporary package cache

Thumbnails for the selected search result, loaded from the archive on demand and kept in memory so a
following Download needs no second archive request. The behavior follows the validated preview design of
NobleD4's MARIO-MAKER-D4TA-EDITOR (credited in the README). Its source tree has no license grant, so this
is an independent reimplementation from the documented format rules and behavior, not a copy of its code.

## 1. Audit of the existing download path

- `LevelDownloadService.DownloadAsync`: Wayback sparkline locator (falls back to `archive.org/wayback/available`),
  up to 3 attempts, then a redirect-following `if_` replay written to a temp file, split at plausible
  `ASH0` markers, each part decompressed with the lenient `AshExtractor`, damaged thumbnails skipped,
  `downloaded.json` updated, then `RegisterLevelDownloadAsync` (analytics).
- No destination picker or confirmation: the target is `DownloadCache/<id>` or a level-pack folder, and an
  existing folder aborts the download.
- `ThumbnailLoader` reads local TNLs from byte 8 with a lenient length check.
- Search rows are `LevelInfo` objects from `api.bobac-analytics.com/smm1`; `url` is the signed CloudFront
  datastore URL, `levelid` the retrieval ID.

The normal download path is unchanged except for one optional parameter (see 9).

## 2. Mapping from the reference

| D4TA reference | Here |
| --- | --- |
| `Ash0Decoder` (strict 9/11-bit profile) | `Services/Thumbnails/StrictAsh0Decoder.cs` |
| `Smm1CourseArchive`, `Smm1CoursePackageValidator`, `CourseDocument.InspectCdt` | `Smm1CoursePackage.Validate`, `CheckCdt` |
| `CheckTnl` / `CheckJpeg`, `Smm1LocalThumbnail` raster | `TnlThumbnail.Check` / `Decode` (Avalonia `Bitmap`) |
| `ApprovedRequest`, `ReadNintendoResponseAsync`, `ParseLocator`, `FetchPackageCoreAsync` | `WaybackPreviewFetcher`, `ArchiveTarget` |
| `TemporaryPreviewPolicy`, `PreviewTraffic` | `PreviewPolicy`, `PreviewTraffic` |
| Form-owned cache, claim, debounce, retirement, drain | `CoursePreviewCoordinator` |
| WinForms preview slots, Hide/compact, receipt priority | `MainWindow.ThumbnailPreview.cs` |
| Cached raw / managed publication | `LevelDownloadService.DownloadAsync(..., cachedPackage)` + `VerifyPublishedMembers` |

## 3. Architecture

Source priority on selection: verified local course files, then the settled in-memory package, then a
matching running acquisition, then a new acquisition (if allowed), then a placeholder.

- Identity: provider (API link), the `LevelInfo` row object itself, the search generation (bumped on every
  Search/Random) and the validated `ArchiveTarget` (exact URL bound to the zero-padded retrieval ID).
- One desired selection, one active or draining chain, one settled package. 750 ms debounce; every
  admission condition is rechecked after it.
- Chain: one sparkline locator, one replay pinned to `first_ts` (`Memento-Datetime` must match, binary MIME,
  status 200, no redirects, no `Content-Range`), 8 s header / 22 s response / 100 s chain deadlines,
  256 KiB / 4 MiB bounded reads charged byte by byte.
- Package: four strictly decoded members in archive order `thumbnail0.tnl` (strip, 81 px high, up to 720 wide),
  `course_data.cdt`, `course_data_sub.cdt`, `thumbnail1.tnl` (320x240), exact sizes, CDT marker/CRC/object
  bound, raw SHA-256 plus member SHA-256, defensively copied bytes.
- Thumbnails: CRC32 over [4, 51200), declared JPEG slice, baseline SOF0 walk with 1,024 px axis and
  1,048,576 px caps before any pixel allocation, decoded size must match the header.

## 4. Operational gating (approved by Jan, 2026-12-15)

- Off by default. Setting "Download Thumbnails on search" (Settings > Downloads) turns automatic previews on.
- At most 10 chains (20 requests) per rolling minute, one at a time.
- 429/503 set a cooldown from `Retry-After` (default 2 min, max 1 h). Missing, invalid, failed or rate-limited
  courses are not retried for 10 minutes (32 entries max). No timer retries anything.
- Settled packages expire after 10 minutes.
- Explicit downloads always win: while a download runs no preview starts, and unrelated preview work is
  cancelled. Downloads never use the preview budget.

## 4b. Row thumbnails and disk cache (Jan, 2026-12-15)

- Every search row gets its thumbnail. Source order per row: downloaded course files, the thumbnail disk cache
  (no request, also with the setting off), then an archive preview queued in the background.
- The background queue runs in list order, one chain at a time, only while the Download tab is shown, the
  setting is on, no download runs and no selection is waiting. It leaves 2 of the 10 chains per minute
  free for the selected course, so a cold page of 20 rows takes roughly 2-3 minutes; the selected course
  always goes first. Paused rows keep their place; a new search drops the old queue.
- Disk cache: `Data/ThumbnailCache/<retrieval id>/thumbnail{0,1}.tnl`, only TNLs that passed validation,
  revalidated on every read (a damaged entry is deleted), least recently used entries evicted first.
  Limit in Settings > Downloads (default 100 MB, 0 keeps nothing), plus "Clear thumbnail cache".
  Course data is never cached on disk; the in-memory package for the download handoff is unchanged.

## 5. Cached download handoff

`DownloadWithPreviewCacheAsync` claims the matching settled package (exclusive) or adopts the matching running
chain before the download starts. A claimed package is written as the packed file and goes through the
unchanged split/extract code, then every published member is re-hashed against the package. History and
analytics are updated only after that, exactly as before.

## 6. Deliberate departures

- **Failure falls back to the normal download** (reference: end with an error, no retry). Jan's requirement is
  that archive downloads must never be disturbed, so a failed adopted chain, an expired/mismatched package or
  a failed verification silently runs the ordinary download once.
- **Thumbnail problems never reject the package** (as the spec asks); the reference rejected the whole package
  on a bad TNL. CDT and ASH0 structure stay fatal.
- **Persistent opt-in setting** instead of a per-window, non-persistent consent (Jan's decision).
- **System proxy is used** like the normal downloader; the reference disabled proxies.
- No destination picker/confirmation exists in this app, so "cancelled picker keeps the cache" maps to a
  download that never claims.
- No creator/Mii enrichment and no raw-only publication variant: the app has neither.

## 7. Verification

`Tests/SMMDownloader.Avalonia.Tests` (xUnit, `dotnet test`), 60 tests, Debug and Release green.
Fixtures are synthetic (generated ASH0 frames, CDTs and Skia-encoded JPEGs); no Nintendo data is committed.
Local official packages in the app data folder are validated too when present (11 real packages pass).

Covered: exact four-member package, both representations decode, bad TNL CRC, bad declared JPEG slice,
concealed data after early EOI, oversized/unexpected dimensions rejected before decode, one malformed
thumbnail keeps the other, CDT checksum, truncation/trailing data/missing members, locator grammar, route
allowlist, redirect refusal, Memento mismatch, oversized body cut off and charged, 429 Retry-After,
cancellation, first preview = one chain, cache hit = zero requests, preview then download = zero requests,
adoption of a running chain, failed adoption without retry, rapid selection, stale completion, provider/target/
row mismatch, expiry, cooldown, 10-per-minute budget, disabled setting, download priority, hide/retire,
splitter/extractor agreement with the validator.

Stress: 26 and 100 mixed cycles (duplicate selections, rapid changes, hide/show, expiry, claims, retire), in
Debug and Release: never more than one concurrent chain, sends = 2 x chains, every claimed package intact,
managed heap after disposal within 1 MB of the start (finite measurement, not a leak-free claim).

Live (opt-in `SMM_LIVE_PREVIEW=1`, 2 chains): both captures passed every check and all four members were
byte-identical to the files the normal downloader had produced earlier. In the app the setting, placeholder
and both images were checked by hand.

## 8. Changed files

New: `AvaloniaApp/Services/Thumbnails/{Smm1CoursePackage,StrictAsh0Decoder,TnlThumbnail,WaybackPreviewFetcher,PreviewPolicy,CoursePreviewCoordinator}.cs`,
`AvaloniaApp/MainWindow.ThumbnailPreview.cs`, `Tests/SMMDownloader.Avalonia.Tests/*`, this file.
Changed: `LevelDownloadService.cs` (optional cached package + verification), `MainWindow.axaml` (preview block,
setting), `MainWindow.axaml.cs` (8 hook lines), `AppSettings.cs` (setting), `SMMDownloader.Avalonia.csproj`
(InternalsVisibleTo), solution files, README credit.

## 9. Limitations

- Previews cover the Download tab's search results; profile pages and Coursebot are unchanged.
- Raster decoding uses Skia through Avalonia; a running native decode cannot be interrupted, only discarded.
- Courses whose archive capture differs from the strict four-member profile (damaged thumbnail frames, extra
  data) show "damaged"/"no archive" in the preview but still download normally.
- The rolling 10/min budget is per app instance; several instances on one IP share IA's limits.
- An end-to-end cached download in the real UI was not run (it would have written into the live data folder);
  the handoff is covered by the coordinator tests, the splitter/validator agreement test and the hash check
  inside the download itself.
