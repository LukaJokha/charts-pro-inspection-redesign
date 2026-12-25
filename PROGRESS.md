# PROGRESS

Charts-PRO inspection prototype: backend (ASP.NET Core, .NET 10), web (React + Vite), mobile (Expo development build).
Rule for this file: a task is **verified** only when a test or a hand check listed here actually ran and passed.
Anything written but not run is **in progress** or **remaining**, never verified.

## Task map

| Task | What | Use cases / tests |
|------|------|-------------------|
| T-01 | Monorepo scaffold (`/backend`, `/web`, `/mobile`, `/packages/shared`), Docker Compose | — |
| T-02 | Data model: 14 domain tables + EF Core migration | DATA MODEL |
| T-03 | Identity sign-in (cookie for web, bearer + refresh for mobile), seed users | UC-01 |
| T-04 | Projects, floors, flats, stages, members API | UC-02, UC-03, UC-04 |
| T-05 | Photo upload rules, `IPhotoStorage` / `DatabasePhotoStorage`, 1600 px preview, EXIF | UC-05 (server side), INT-05 |
| T-06 | AI job table + `BackgroundService`, demo AI, Claude provider, schema validation, retry | UC-06, INT-07 |
| T-07 | Review: approve / reject one by one, Approve all with confirmation counts | UC-07, UC-08, INT-02 |
| T-08 | Progress service (formula, carry from last submitted visit, rounding) | UC-09, INT-03 |
| T-09 | Submit, final snapshot, locks (409) | UC-10, INT-03 |
| T-10 | Comparison with latest submitted visit, notices, rule fallback | UC-12, INT-06 |
| T-11 | Supervisor views: report list, report, flat history, audit | UC-11, UC-13 |
| T-12 | Roles and access rules | INT-04 |
| T-13 | Backend integration tests (xUnit + WebApplicationFactory + Testcontainers) | INT-01 … INT-07 |
| T-14 | `packages/shared`: generated API types + client, circle geometry, number formatting | — |
| T-15 | Web client, every use case except UC-05 and UC-14 | UC-01–04, 06–13 |
| T-16 | Playwright INT-01-WEB | INT-01-WEB |
| T-17 | Mobile shell: sign-in (secure storage), projects, floor/flat choice | UC-01 (mobile) |
| T-18 | `IGoProCamera` + `FakeGoProCamera` | UC-14, MOB-01 |
| T-19 | Real Open GoPro implementation (BLE + Wi-Fi + HTTP) | UC-14, UC-05 |
| T-20 | Capture session: new-media diff, download, SHA-256, private storage, delete before upload | UC-05, MOB-01 |
| T-21 | Persistent upload queue (waits for network, survives restart, removes after server confirms) | UC-05, MOB-01 |
| T-22 | Mobile review, progress, submit, history | UC-07–10, UC-13 |
| T-23 | MOB-01 Jest (GoPro connection logic against the fake) | MOB-01 |
| T-24 | MOB-01 Maestro + INT-01-MOB on an Android emulator | MOB-01, INT-01-MOB |
| T-25 | GOPRO MANUAL CHECK on a real Android phone | GOPRO MANUAL CHECK |
| T-26 | GOPRO MANUAL CHECK on a real iPhone | GOPRO MANUAL CHECK |
| T-27 | Run the main flow once with the real Claude provider | AI ANALYSIS |
| T-28 | README | DELIVERY |

## Checklist

### Verified
- [x] T-02, T-03, T-04, T-05, T-06 (demo AI only), T-07, T-08, T-09, T-10, T-11, T-12, T-13: INT-01 … INT-07 and 17 unit-test cases pass (2026-12-18, see log).
- [x] T-14: shared unit tests pass (9) and typecheck (2026-12-18).
- [x] T-15, T-16: INT-01-WEB passes in Edge against API + Vite, and again against the Docker Compose stack on :8080 (2026-12-18).
- [x] T-01: `docker compose up -d --build` starts Postgres and the API image, which serves the web client; INT-01-WEB passed against it (2026-12-18).
- [x] T-23: MOB-01 Jest part passes against `FakeGoProCamera` (10 tests) plus 5 Open GoPro protocol tests (2026-12-18).
- [x] T-28: README written (2026-12-18).
- [x] T-27: the main flow ran once with the real Claude provider: upload, review, submit, second visit, comparison, submit (2026-12-19, see log).

### In progress (written, typechecks and bundles, not run on a device)
- [ ] T-17, T-18, T-20, T-21, T-22: mobile screens and logic. `tsc` passes, Jest passes, and `expo export --platform android` bundles,
  but the app has **not been started on an emulator or phone**.
- [ ] T-19: real Open GoPro implementation (`OpenGoProCamera.ts`): written from the Open GoPro spec, **never run against a camera**.
- [x] T-24: Maestro flows `mob-01.yaml`, `mob-01-permission.yaml`, `int-01-mob.yaml` pass on an Android 13 emulator with the fake GoPro
  (2026-12-20, see step 9).

### Remaining
- [ ] T-25, T-26: GOPRO MANUAL CHECK needs a real GoPro, an Android phone and an iPhone (not available to the agent).
- [ ] Real AI on photos taken with the GoPro **through the phone app** (T-27 was run by uploading photos to the API).
- [ ] Replace the synthetic fixture photos with real GoPro photos (and matching `demo-ai.json` entries).

### GOPRO MANUAL CHECK record

| Date | Phone / OS | GoPro model / firmware | Pair | Connect | App shutter | Camera shutter | Only new photos | Upload + delete | Result |
|------|-----------|------------------------|------|---------|-------------|----------------|-----------------|-----------------|--------|
| 2026-12-18 | Ulefone Armor Pad 3 Pro, Android 13 | HERO13 Black (firmware not read) | yes | yes (after the Wi-Fi wait fix, no "Try again") | yes | not checked | not checked | upload yes; delete not checked | partial: AI analysis blocked by API credit; live preview works |
| — | iPhone | — | — | — | — | — | — | — | not done |

## Log

### 2026-12-18 — Step 1: backend

What changed
- New repository `charts-pro-inspection` (sibling of the earlier `charts-pro-ai` repo, which was left untouched).
- `backend/Inspection.Api`: Minimal API under `/api/v1`, OpenAPI document generated at build time into
  `packages/shared/openapi/inspection-api.json`. EF Core 10 + Npgsql with snake_case names; migration `Initial`.
- Identity: `IdentityUserContext<AppUser, Guid>`; roles are per project (`project_members.role`).
  Web signs in with a cookie (`/auth/login?useCookies=true`), mobile with bearer + refresh tokens.
- Photos: JPEG only, 25 MB limit, SHA-256 check against the phone's value, EXIF capture time interpreted in the
  project time zone, 1600 px preview, bytes in `photo_contents` behind `IPhotoStorage`.
- AI: `ai_jobs` table claimed with `FOR UPDATE SKIP LOCKED`, `AiJobWorker` (`BackgroundService`), demo provider keyed by
  fixture SHA-256, Claude provider (`claude-opus-5-5`, structured JSON output), validator that rejects invalid output and
  forbidden claims (hidden damage, compliance, safety). A retry is a new job row; a successful run replaces the photo's
  pending findings in one transaction, so retries never duplicate findings.
- Review, Approve all (with `expectedCount`), submit with a stored JSON snapshot + SHA-256, comparison jobs, report list,
  flat history, audit table. All server time comes from `TimeProvider`.
- `backend/FixtureGen` draws the fixture photos and writes GoPro EXIF (HERO12 Black). **The fixtures are synthetic
  stand-ins for real GoPro JPEGs**: real camera photos with matching demo results still need to be added.

Tests run
- `dotnet test backend/Inspection.Tests`: 25 passed, 0 failed (8 integration tests INT-01, INT-02, INT-03, INT-04,
  INT-05, INT-06 ×2, INT-07; 17 unit-test cases), run three times.

Blockers / notes
- The machine's .NET workload set is broken; builds use `MSBuildEnableWorkloadResolver=false`.
- Port 5432 is taken by another project here, so Compose maps Postgres to 5433.

### 2026-12-18 — Step 2: shared package and web client

What changed
- API JSON numbers are now strict (`JsonNumberHandling.Strict`) so the generated TypeScript types say `number`, not
  `number | string`; the health endpoint returns a named `HealthDto`. Backend tests re-run after the change: 25/25 pass.
- npm workspaces at the root (`packages/shared`, `web`; `.npmrc` sets `legacy-peer-deps` because npm 10 crashes resolving
  optional peer sets here).
- `packages/shared`: `openapi-typescript` types + `openapi-fetch` client (`createInspectionClient`, `unwrap`, `ApiError`),
  ellipse geometry (`ellipseToPixels`, `containBox`, `badgePosition`, …), formatting (`formatPercent`, `formatPoints`
  with sign and "pp", half-away-from-zero rounding, `formatDate`).
- `web`: React 19 + Vite 8 + TanStack Query + React Router. Pages: sign-in, projects (+ create), setup (floors, flats,
  stages with lock, members), drafts, review (photos with SVG ellipses, approve/reject with optional comment, Approve all
  dialog with counts, photo retry/dismiss, read-only progress panel, comparison side by side, submit dialog with
  blockers), submitted reports (filters by floor, flat, dates; drafts shown only as a count), report detail from the
  snapshot, flats and flat history (chart + changes), history (audit). Polling every 3 s while analysis runs.
- `web/e2e/int01-web.spec.ts` (INT-01-WEB): setup by Nino in the browser, photos sent through the API exactly as the phone
  sends them, review/approve/Approve all/submit by Alice, report list, report, comparison, flat page, unchanged day-1
  snapshot and audit order checked as Nino.
- `docker-compose.yml` (Postgres 16 on 5433 + API image that also serves the built web client on 8080),
  `backend/Dockerfile`, `.dockerignore`.

Tests run
- `npx vitest run` in `packages/shared`: 9 passed.
- `tsc --noEmit` and `vite build` for `web`: pass.
- `PW_CHANNEL=msedge npx playwright test` (API on :5080 + Vite on :5173 + Postgres from Compose): INT-01-WEB passed.
- Looked at the report and comparison pages in a browser: circles sit on the drawn issues.

Next step
- Mobile client (Expo development build) with the fake GoPro first.

### 2026-12-18 — Step 3: mobile client, Docker Compose run, README

What changed
- `mobile/`: Expo SDK 58 development build (RN 0.88), part of the npm workspace.
  - `src/gopro`: `IGoProCamera` with `FakeGoProCamera` (serves fixture JPEGs, two older photos already on the card, a
    "camera's own button", can drop Wi-Fi mid-download) and `OpenGoProCamera` (BLE control/query/Wi-Fi characteristics,
    packet framing, AP on, Wi-Fi join per platform, keep-alive, `/gopro/media/list`, download to a file).
  - `src/core`: capture session (photos new since connecting only, download through a `.part` file, size check, SHA-256
    on the phone, retries and Wi-Fi reconnect), persistent upload queue (waits for network, survives restart, deletes the
    file only after the server confirms the hash, "Failed (retry)"), GoPro controller with plain-language errors and
    "Open settings" for refused permissions.
  - Screens: sign-in (server URL, tokens in SecureStore), projects, floor/flat choice, GoPro (location banner always
    shown, pair, connect steps, shutter, thumbnails with Delete, Done), uploads, review (approve/reject, Approve all with
    counts, retry/dismiss photo, progress, comparison, submit), submitted reports, report, flat history.
  - `app.config.ts`: BLE plugin; Android Bluetooth/location/nearby-Wi-Fi/Wi-Fi-change permissions and cleartext HTTP (GoPro
    at 10.5.5.9); gallery, camera and microphone permissions blocked; iOS Bluetooth/local network/location texts, ATS
    exception for 10.5.5.9, Hotspot Configuration + Wi-Fi Info entitlements.
  - `.maestro/`: MOB-01 (capture, older files ignored, airplane mode before Done, app restart, network back, 3 uploads),
    MOB-01 permission refused, INT-01-MOB (steps 3–5 with the fake GoPro); each creates its own project through the API.
- Backend fix found by running Compose: the SPA fallback route lacked the `nonfile` constraint, so `/assets/*.js` returned
  `index.html` and the web client was blank when served by the API (Vite dev mode hid this). Compose connection string now
  disables GSS encryption (the runtime image has no `libgssapi`).
- README with Compose/dev/Expo commands, accounts, fixtures, GoPro pairing, INT-01 by hand, and AI mode notes.

Tests run
- `npx tsc --noEmit` (mobile): pass. `npx jest` (mobile): 2 suites, 15 tests pass.
- `EXPO_PUBLIC_FAKE_GOPRO=1 npx expo export --platform android`: bundles (1078 modules, fixtures included).
- `npx expo prebuild --platform android --no-install`: generated manifest checked (permissions, removed gallery/camera
  permissions, `usesCleartextTraffic="true"`); the generated `android/` folder was then removed (CNG regenerates it).
- `docker compose up -d --build`: API healthy on :8080, `/assets/*.js` served as JavaScript, deep links return the app,
  unknown `/api/...` paths stay 404.
- `BASE_URL=http://localhost:8080 PW_CHANNEL=msedge npx playwright test`: INT-01-WEB passed (first run failed on the blank
  page described above, passed after the fix).
- `dotnet test backend/Inspection.Tests` after the backend change: 25 passed.

Not run (and why)
- Android/iOS native builds, MOB-01 and INT-01-MOB in Maestro: no JDK, emulator image or Maestro on this machine; iOS needs
  a Mac.
- GOPRO MANUAL CHECK: no camera or phones available to the agent.
- Claude provider: not run; demo AI only.

Next step
- On a machine with Android Studio and Maestro: `npx expo run:android --variant release` with `EXPO_PUBLIC_FAKE_GOPRO=1`,
  run the three Maestro flows, fix what they find, then the GOPRO MANUAL CHECK with a real HERO9+ on Android and iPhone.

### 2026-12-18 — Step 4: real GoPro on an Android tablet

Device: Ulefone Armor Pad 3 Pro (Android 13, arm64) with a GoPro HERO13 Black, release APK built locally (JDK 17, CMake 3.31.6, Windows long paths on).

Bugs found on the device and fixed:
- `onResponse: must return new Response()` from openapi-fetch: the shared client middleware returned the request/response, which fails `instanceof` on React Native. It now returns nothing.
- The mobile fetch wrapper lost POST bodies (`new Request(url, request)` drops the body on React Native). It now copies method, headers and body.
- "No GoPro found" with Location off: the app now checks Location first and says "Location is off"; the hint gives the HERO12/13 "Pair Device" path.
- Wi-Fi join raced the camera's access point ("No devices found" / "Try again"). The app now waits until the camera's SSID appears in a scan (`waitForNetwork`, 3 Jest tests). Verified: next connect joined with no dialog.

Added: live preview on the GoPro screen (Android). Needed three fixes before a picture showed: ask the camera for port 8554 explicitly (packets went to another port), and a patched expo-video extractor for `udp://` (video-only, non-IDR keyframes allowed). Verified on the device: live picture from the HERO13 (H.265, hardware decoder).

Not done: AI analysis on a real photo (the Anthropic API account has no credit), camera-shutter and "only new photos" checks, iPhone.

### 2026-12-18 — Step 5: same-day progress

- A flat can now have several visits on one day. `visits.number` (migration `VisitNumber`, existing visits = 1); unique index is now (flat, date, number).
- Upload: photos go into the day's draft visit; if every visit that day is submitted, the photo starts the next one (no more 409 "already submitted"). Re-uploading a photo that is already in a visit that day returns that photo (200) instead of opening a new visit.
- Comparison base: the latest submitted visit before this one, an earlier visit the same day included.
- API: `visitNumber` on drafts, reports, flat history and the report snapshot; `baseVisitNumber` / `comparedWithNumber` for the base. Web and mobile show "14 Dec 2026 (visit 2)".
- Tests: new `Photos_after_a_submitted_report_start_the_next_visit_of_the_day_and_compare_with_it`; INT-03 and INT-05 changed from "upload after submit is 409" to "upload after submit opens a new visit, the submitted report is unchanged". Backend 26/26, shared 9/9, mobile Jest 18/18, web/mobile typecheck pass. INT-01-WEB (Playwright) not re-run. Not yet tried on the tablet with real photos.

### 2026-12-19 — Step 6: Mac setup and the first real AI run (T-27)

Setup on the Mac (Apple silicon): .NET SDK 10.0.401, Node 22.24.0, Docker Desktop, Xcode 27.0. `MSBuildEnableWorkloadResolver` is not needed.

Baseline before any code change: backend 26/26, shared 9/9, mobile Jest 18/18, web and mobile typecheck pass, INT-01-WEB passed
against API + Vite and against Compose. **Failed**: `docker compose up -d --build` (exit 127, `patch-package: not found`: the root
`postinstall` ran in an image that does not have it). Fixed with `--ignore-scripts` in `backend/Dockerfile`.

Real Claude run (`claude-opus-5-5`, credentials from `ant auth login`, API run on the host, not in Compose), signed in as Alice, Nino reading:
- Photos: two real building photos from Wikimedia Commons, a resized copy of one of them for visit 2, and one real HERO13 frame
  (saved from a live stream, not a photo taken by the app). All four analysed first time in 7-11 s; every output passed the validator.
- Visit 1: 13 findings approved with Approve all, submitted. Circles checked by eye in the web report: on the right places.
- Visit 2, comparison: **failed** with `comparison.v1`. One place was not photographed again; the only allowed answers were
  new/worse/unchanged/better/gone, so the model answered "unchanged" without a current finding and the validator rejected everything.
- Fix: new change `NotPhotographed` ("Not photographed"), prompt `comparison.v2`, validator, report order, web and mobile labels, one unit test.
  No migration needed (changes are stored as text). The retry succeeded in 12 s: 5 unchanged, 1 new, 8 not photographed. Submitted; Nino sees both reports.

Tests after the change: backend 27/27, shared 9/9, mobile Jest 18/18, mobile typecheck and web build pass, INT-01-WEB passes (demo AI, separate database).

Known gaps
- The app does not record tokens or cost per AI call and has no daily limit, so the cost of this run is not known from the app.
- ~~A finding that was not photographed on visit 2 is not in visit 2's own findings, so visit 3 (compared with visit 2) no longer mentions it.~~ Fixed in step 12.
- The new label has not been seen on a phone: the mobile app was not rebuilt.
- Not run: OpenAI provider (not written yet), iPhone build (T-26), Maestro flows.

### 2026-12-19 — Step 7: GoPro on the tablet with real AI, and the public server

- Tablet (Ulefone, the app version installed on 2026-12-18) + HERO13 Black against the API on the Mac with real Claude: connect, 4 photos taken,
  upload, 4/4 analysed (19 findings), all approved, report submitted. Seen in the database. **Not checked**: second visit from the tablet,
  camera's own shutter, only new photos, delete after upload.
- Public server: DigitalOcean droplet, Ubuntu 24.04, 2 GB (`deploy/`). Checked by hand: https certificate, http redirects to https, database and API
  ports closed, old demo password refused, new password accepted, sign-in cookie Secure + HttpOnly, `backup.sh` makes a readable dump,
  daily droplet backups on. One real photo analysed there with Claude in 15 s.
- **Not checked**: the tablet against the public server, mobile data, the nightly cron run, a full restore.

### 2026-12-20 — Step 8: drawings and comparison: STOPPED at the model check (nothing built yet)

The task says: check the recorded real responses first; if the model does not return detected elements by type, stop, write it here and ask.

**Result: it does not.** All 19 stored raw answers to photo analysis on the public server (`claude-opus-5-5`, `photo-analysis.v1`; 18 succeeded,
1 failed) have only `findings` (title, description, ellipse, uncertain) and `stages`. There is no list of detected elements and no type anywhere.
This is our own choice, not a limit found in the model: `Prompts.PhotoAnalysis` does not ask for elements and `Prompts.PhotoSchema` does not allow them.
Whether Claude detects elements well enough on real site photos is **not known**; it was not tried.

Named in the task but not in this repository (any branch): the `AI__Mapping` setting, a mapper, recorded real responses as test files, and the
tests MOD-01 to MOD-04.

Also found, to decide before building:
- One real project drawing was read with ACadSharp 3.8.67 (reads fine). No flat or room layer with closed outlines was found, and no used block
  whose name says socket, switch, light, sanitary, door or window. (Corrected on 2026-12-20: this first said "no radiators" too, which was wrong.
  The drawing has 140, under another spelling.) Many thousands of differently named blocks are used, so mapping
  blocks one by one by hand would not be practical; they need grouping.
- The photo alone gives a count ("3 sockets"), not **which** planned socket is missing, so one exact marker on the plan is not possible from it.
- The same socket in two photos can be counted twice. A counting rule is needed.
- Early in construction most planned elements do not exist yet, so every one would become a Missing finding to review.

Next step: waiting for the owner's decision on asking the model for elements. No code was changed.

### 2026-12-20 — Step 9: building drawings (sections 1-5, 9 and 10 of the drawing task)

The owner's decision: build the part the DWG supports now; leave sockets and switches. The comparison of photos with the drawing (sections 6-8:
`element_checks`, findings of kind Missing, "Compared with drawing") is **not built**; it still waits for a decision on asking the model for elements.

Built
- `backend/Inspection.Drawings` (reader, floor and flat finding, started from the code of the 3D app), migration `Drawings`, a drawing worker that reads
  in a separate process, endpoints for upload, review, corrections, publish, building and floor plans.
- Web: upload and revisions under Setup, the review page, the building page, planned work on the flat page.
- Mobile: building view → floor plan → flat → room → camera. The room can be changed while the camera stays connected; photos already on the card
  are fetched first, so they keep the old room. Photos and reports store the room, reports the drawing revision.

Different from the task
- Floors and flats can still be typed in by hand while a project has **no published drawing** (existing projects would stop working otherwise).
- A planned element is one row per kind of work in one place, with a quantity and all positions, not one row per piece (one drawing has over 8,000 fittings).
- Flats without outlines are worked out from number tags and walls, and flagged for checking.
- Floors drawn above each other at different Z values in one place are not separated; plans must lie side by side.
- Open Missing counts on the plan and flat page are not there, because there are no Missing items yet.

Tests run on the final code
- Backend 37/37 (10 new in `DrawingTests`), shared 14/14 (5 new), mobile Jest 23/23 (5 new), type checks and web build pass.
- Playwright: INT-01-WEB and the new `drawing.spec.ts` pass (Chrome, demo AI).
- Maestro on an Android 13 emulator, fake GoPro: `plan-01`, `mob-01`, `mob-01-permission`, `int-01-mob` pass. First time the last three ran.
- By hand on the emulator with the real drawing: plan with pipes, pinch zoom, dragging, and tapping the right flat while zoomed.

Found and fixed by running it
- Android's navigation bar covered the "This flat" button. The sign-in and plan flows were changed for small screens.
- The fake GoPro could not read its own photos in a release build. The Maestro flows used an address that only the emulator can reach.
- With a container memory limit the reader stopped at 75% of it. It may now use swap; with 1.25 GB of memory and swap the real drawing took 27 s.

Real project drawing (a client's file, not in the repository; 26 MB, 428,000 objects)
- Found automatically, in about 16 s: 7 levels with elevations, 44 of 44 flats, walls, and pipes, devices and fittings of 9 systems, divided between flats.
- To fix or check in review: the height of the top level (not in the drawing); the borders of 5 flats whose area differs from the drawing; 72 symbol
  names that say nothing (2,897 pieces), left out until someone gives them a type. The drawing has no rooms.
- For this check only the missing height was filled in (an invented 3 m) before publishing. Nobody has checked the result against the building.

Not done
- Not on the real tablet. A real GoPro was not used with the new app version.

### 2026-12-20 — Step 10: on the public server, and the element test with Claude

Public server (owner's approval): database backup made and its contents listed, the old image and code kept for going back, migration `Drawings` applied.
Photos, visits and findings have the same counts as before. The real drawing was uploaded to a new project: read in under a minute, the API kept answering
(slowest answer 0.4 s), about 240 MB of swap used. It is **not published**: the supervisor still has to fill in the height of the top level.

Can Claude list the elements it sees, by type, from the photo alone? Tried on the 15 site photos of 20 December with a test prompt (`claude-opus-5-5`,
$0.51). The app itself is unchanged. Three photos were checked by eye, not by an engineer.
- **Yes for the type.** Cables, a ventilation duct, pipes, a loose pipe ("loose", not installed) and empty pipe clamps were named correctly in those three.
  Facade and street photos gave almost nothing, as they should.
- **Not proven for what matters most in the drawing.** These photos show no radiators, AC units or sprinklers, so nothing is known about those.
- **Counts of cables and pipes are not usable.** The same kind of bundle was counted as 1, 4 or 8. Compare pipes and cables as seen / not seen, and count only devices.
- One box out of all was unusable, one description had unrelated text in it, one was a page long: validate the box and limit the text.
- There is no drawing of this site, so the comparison itself could not be tried.

### 2026-12-20 — Step 11: photos compared with the drawing, and the improved AI (sections 6-8 of the drawing task)

Owner's decisions: ask the model for the elements it sees (from the photo alone), compare on the server, put the improved AI in at the same time.

Built
- Prompt `photo-analysis.v2` (where, edges, findings by rule cards with urgency and question, elements by type, stages), pixel boxes, `second-review.v1`
  (close-ups; drops, joins, recognises the same device), automatic second question when an answer does not add up, cost per job. Rule cards are read from a folder.
- `ElementChecks` (rules without AI), what is due per project, the employee's decision per missing item, changes since the last submitted visit, "seen but not
  planned", the flat's plan frozen in the report. Web and tablet screens. Open missing items on the building's plan.

Different from the task
- A missing item is its own kind of line (`element_checks`), not a finding: it has no photo and circle, and "Approve all" must not include it.
- Extra results **Unclear** and **Not due**; photos from outside do not count as photos of a flat; pipes and cables are seen or not seen, never counted;
  with 1 of 3 devices not seen the whole group is marked, because a photo does not tell which one.

Tests run on the final code
- Backend 54/54 (17 new), shared 16/16, mobile Jest 23/23, type checks and web build. Playwright 3/3 (new: `checks.spec.ts`).
  Maestro on the emulator: `plan-01` (now with the comparison), `mob-01`, `mob-01-permission`, `int-01-mob` pass.

Real Claude on the 15 site photos of 20 December, on the Mac ($2.02 in two runs)
- First run: 12 findings (73 with `photo-analysis.v1`), no cable ends, nothing failed. But it **missed the railing gap** in one photo, which earlier tests
  had found. So the edges became a separate, checked question, and outside photos were excluded from the comparison.
- Second run with that change: the railing gap and the uncovered floor opening were found in 3 of 3 tries each; inside and outside were right for all 15 photos.
- **Not finished:** the Claude account ran out of credit during the second run, so the second look ran for only 1 of 5 visits with the final prompt.
  All findings were kept, as designed. The final number of findings with both steps is therefore not known.
- **Not known:** how well radiators, AC units and sprinklers are recognised. No photo shows any. The comparison ran with these photos filed under flats of
  another building, which shows that the parts work together, not that the result is right.

Not done: not on the public server, not on the real tablet, no real GoPro with the new version.

### 2026-12-21 — Step 12: defects stay open until a person closes them

- New table `defects`: one per problem in a flat, over all visits. Opened and continued by approved findings when a report is submitted, closed only by a person.
  Each visit is compared with every open defect of the flat (photos of at most 15; the rest stays open, marked as not compared). Web: list on the flat's
  page, close one or several, open again; in review on web and tablet: "Fixed, close it". The building shows the number of open defects per flat.
- Existing reports are added once at start-up. Rehearsed on a copy of the public server's database (deleted afterwards): 5 reports added, their checksums
  unchanged, all drafts, reports and building pages open. Flat 301 there gets 21 open defects, mostly false alarms that were approved with "Approve all".
- Tests: backend 57/57 (3 new), Playwright 3/3 (INT-01-WEB extended), Maestro `defects-01` (new), `plan-01`, `mob-01`, `mob-01-permission`, `int-01-mob` pass.
- With the real AI the comparison over several visits was **not** run with this version (no credit on the test account). Not on the public server or the real tablet yet.

### 2026-12-21 — Step 13: the real-AI test, with the key of the public server (owner's decision)

The key was read from the server into the test API's memory only (not shown, not stored). $1.57 in total. Local database, not the public server.

- 15 site photos of 20 December, filed as on site (301-304): **14 findings** (73 with the first prompt). The railing gap (301) and the open floor slot
  (302) are among them, urgency "now". No cable ends. The second look ran for all four flats; nothing failed.
- 301 and 302 submitted, then one new photo of each the next day: the old defects were matched as unchanged; 4 others of 302 were not in the picture
  and stayed open as "not photographed".
- The comparison of 302 **failed at first**: one new finding described two old defects together, and one old defect was "still there" without a new
  finding. Both are allowed now (`comparison.v3`, change `StillVisible`), and a comparison that does not add up is asked a second time. After that it worked.
- Backend 57/57 after the change. Radiators, AC units and the comparison with a drawing were still not tested with real photos of the right building.

### 2026-12-21 — Step 14: on the public server and the tablet; the same photos a second time

- `main` (110621e) on the public server, backup first (`/var/backups/chartspro/inspection-20261220-2055.dump`). The new tablet app installed over the old
  one (same signing key, data kept). On the tablet: the building and the plan of Floor 3 of the DWG test project open.
- The same 15 photos sent to the real AI a second time, on the Mac (fresh database, the server's key in memory only): $1.10. 12 findings kept (14 the
  first time). The same in both runs: railing gap, floor opening at the riser, open scaffold hatch (all "now"), foam at wall heads, riser gap, damp
  patches, question marks, facade samples, leads in the yard. Only the second run: an open edge at the basement stair (looks real) and a second railing
  gap. Only the first run: "pipe not in brackets" (the second run saw the pipe as loose but did not call it a problem) and missing rails on the far
  view of the building. Clear problems come back; borderline ones come and go. Side by side: `~/.chartspro-inspection/site-2026-12-20/rerun/compare-runs.html`
  (not in git).

### 2026-12-21 — Step 15: "What's there" in every report, and what changed since the last visit

- Every report now lists what the photos show by kind (pipes, cables and ducts per system; devices counted), drawing or not. No extra AI call: it
  is the element list the AI already gives. Fittings and "other" are left out; outside photos do not count.
- Compared with the last submitted visit: new, further along ("loose → installed", "1 → 2 installed"), the same, less, or not seen this time (which can
  also mean not photographed). A pipe of unknown kind is the one kind seen last time, when there was only one. A loose or started one next to finished
  ones is named separately, with its photo. Reports from before this list are compared from the same rows; submitted reports keep their list.
- Web: "What's there" on review and report pages. Tablet: the same card on review and report screens.
- Tests: backend 61/61 (4 new), shared 18/18, mobile Jest 23/23, web and mobile tsc, web build, Playwright 3/3 (INT-01-WEB checks the list and the change).
  Seen on the Mac with the real results of the second run (flat 302: the loose grey pipe is named).
- **Not done yet:** the tablet card was not run on the emulator or the tablet; not on the public server.

### 2026-12-21 — Step 16: work schedule from the drawing, and late work pointed out

- **Schedule** (supervisor only; employees get 403 on every schedule action): work packages with name, trade, planned start and finish typed as
  a year, a month or a day (a year as a finish is 31 December, a month its last day; as a start the first day; shown as typed), scope (whole
  building, floors or flats, picked on the building and the floor plans in the web client), deliverables (element types and pipe or cable
  layers of the published drawing) and dependencies (circles refused). Timeline, by-floor table, publish, discard. Editing a published
  schedule makes a new draft revision; open drafts follow on publishing, submitted reports keep theirs.
- **Gate**: a project with a published drawing and no published schedule refuses uploads with 409 "Schedule not ready yet"; web and tablet
  say so. Projects without a drawing (Biograpi, AI check) are not affected.
- **Per visit**, per package and room: expected (done / in progress / not due), seen (from the comparison with the drawing, "It is there",
  and the model's stage mapped to the package's trade through `Ai:StageMapping`), result (on track / late with days / not due / not
  checked). Late → an **Overdue** finding the employee approves or rejects; red marker on the floor plan at the planned items (or the room's
  name); circle on the photo only where the model located unfinished work of the package (a "started" element). Overdue findings stay out of
  the AI's second look, the comparison and the defect list. Next visit: "Done, N days late", "Still late", "Newly late". Progress is
  counted over the flat's packages. Planned items of packages started by the visit date are compared with the photos (together with what
  the supervisor ticks under "What to check now"); items of packages not due are "not due" and never missing.
- **Supervisor views**: latest result per floor on the timeline and in the by-floor table, late flats red on the building, "Late work" list
  sorted by days late with filters by package, floor and flat.
- Data: `schedule_revisions`, `work_packages`, `work_package_scopes`, `work_package_deliverables`, `work_package_dependencies`,
  `package_checks`; `visits.schedule_revision_id`, `visits.late_count`; `findings.kind`, `findings.work_package_id`, `findings.no_circle`.
  One new migration (`Schedule`), additions only.
- Test drawing: sockets added on Floor 2 (2 in 2B's Bedroom, 1 in its Bathroom, 1 in 2A). Four new demo photos (1 May 2027, 15 July 2028 ×2,
  1 August 2028). The other fixture photos were not changed (checked by checksum).
- **Locations of unfinished work, checked in the recorded real answers (20 and 21 Dec):** the model returns positions for unfinished
  *installations* as "started" elements (cable ends waiting for lamps, empty brackets), so late wiring or plumbing can be circled on the
  photo. It returns **no** positions for unfinished *surfaces* (bare wall where plaster is due, exposed rebar): it is not asked. Those are
  marked on the floor plan only. **Open question to the owner**: add that question to the prompt (new prompt version, paid test).
- Tests: backend 78/78 (rules, dates, roles, gate, the 2027/2028 visits, "Not checked" Bathroom, revision, "It is there", recorded answer
  with unfinished-work locations), shared 20/20, mobile Jest 23/23, web and mobile tsc, web build, Playwright 4/4 (new `schedule.spec`),
  Maestro on the emulator 6/6 (new `schedule-01`, and `plan-01`, `mob-01`, `mob-01-permission`, `int-01-mob`, `defects-01`).
- **Not done:** not on the public server, not on the real tablet, no real-AI run with a schedule. The deliverable check for a whole
  trade without drawing items (blocks, plaster) depends on the model's stage alone.

### 2026-12-24 — Step 17: pull request #1 (photo marks, drawing-based stages, web upload) reviewed, fixed and merged

- PR #1 by a second developer adds: marks on the photos where missing planned items should be (a new AI call per photo, with a plan
  picture), stages settled from the drawing, trades that share a stage rated one by one, photo upload from the web, a clearer schedule
  editor (pipes and cables picked by system instead of CAD layers), and the finish day itself counted as still in progress.
- Review found 10 problems; all fixed on branch `pr1-fixes`, on top of the PR's own commits:
  - A package was "done" from the items of another trade of its stage (radiators for plumbing): now judged by the package's own trade.
  - A stage was "done" because the drawing had no layers for it at all: the drawing now settles only trades it plans something for.
  - Photo marks re-ran on every photo of the visit at each new photo: answers are now kept per photo; only new or changed photos are asked.
  - A failed marking was never tried again: an unusable answer is asked for once more at once; when the AI was down, the next change of the
    visit asks again. The same question is never paid for more than twice without an answer.
  - The marking job was added without saving it, and two refreshes could add it twice: now saved at once, under the visit lock.
  - Uploading the same file again undid a person's "dismiss" and paid for a new analysis: only a failed photo is retried; checked after the lock.
  - Layer guesses: heating hot water and domestic drains no longer read as water. On the real drawing's 82 pipe and cable layers only two
    guesses change against `main`, both to water supply and both right (a cold-water and a domestic-water layer).
  - Schedule editor: picked layers that no system covers any more can be unticked again (checked in the browser).
  - The editor's "how it's checked" text used a copy of the default stage mapping: the server now sends each trade's stages.
- Also found while testing the marking job from the upload to the report, which no test did before, and fixed:
  - A report submitted while marks were being made said "Marking…" for ever, and the job went on paying for the remaining photos.
  - A crash or restart in the middle of the job lost the answers already paid for, and their cost.
  - The PR's layer tests copied real layer names from the client's drawing: replaced with invented ones. (The old names remain in the PR's
    earlier commits in this private repository.)
- Tests: backend 125/125 (12 new: 5 run the whole marking job with a stand-in AI, 6 rules, 1 upload-again), shared 20/20, mobile Jest 23/23,
  web and mobile tsc, web build, Playwright 4/4, Maestro on the emulator 6/6 (the tablet app itself is unchanged by the PR).
- **Known limits:** the marks are shown in the web client only. AI jobs run one at a time, so other photos wait while marks are made.
- **Not done:** no real-AI run of the marks by us (accuracy and cost per photo not measured); not on the public server, not on the tablet.

### 2026-12-24 — Step 18: public server updated with the code of pull request #1, photo marks switched off

- Backup first: database dump (138 MB, 33 tables), image `chartspro-inspection:before-marks`, files in `/opt/chartspro-before-marks`.
- Deployed: commit `9689263` of branch `placement-off`, which is `main` (`9292b15`) plus
  - `Ai__Placement` is `false` in `deploy/docker-compose.prod.yml` unless `AI_PLACEMENT=true` is set in `deploy/.env`;
  - three tests of that switch (none covered it before);
  - the right message when a dismissed photo is uploaded again (it said "already in a submitted report", also for a draft).
- No database changes. Build on the server 183 s, site away for 9 s.
- Tests before: backend 128/128, shared 20/20, Playwright 4/4 against the finished web build, web type check and build. The mobile app did
  not change, so its tests were not run again.
- Checked after, on the public server: all 244 files equal to the commit; health; `Ai__Placement=false` inside the container; 20 photos,
  8 visits, 90 findings, 31 defects, 1 drawing and all 5 submitted reports' checksums as before; no new AI jobs; no warnings in the log.
  In a browser that could not change anything: the schedule page and its form (9 systems instead of the layer list), report 302, draft 303,
  the upload box on Biograpi, and "Schedule not ready yet" without an upload box on the DWG project. No page errors.
- **Not done:** no real-AI call with `photo-analysis.v3` (it asks one more question per photo: each trade that shares a stage); the photo
  marks were never tried by us; whether the rule cards load shows only at the first real AI call; no photo was uploaded on the live site.
- Small, for the next update: "almost outside the flats" on the schedule page should say "almost all outside the flats".

### 2026-12-24 — Step 19: findings in three groups: Issues, Deadlines, Uncertain

- **Rule**, in one place on the server (`Reports/FindingGroups.cs`): any doubt puts a finding into Uncertain, whatever its kind; otherwise Overdue is a
  Deadline and everything else an Issue. The doubts, also shown as the reason: the AI is not sure or says that a person must check; it used a label the
  app does not know; its own box went over the edge of the photo; a Missing or Overdue item was judged from one photo of the room.
- **Missing items are findings now** (kind Missing, marker on the plan): "Really missing" approves, "It is there" rejects. Before, they had their own list.
- **Review**, web and tablet: three tabs with counts. Issues by room and photo; Deadlines with the most days late first (package, due date, days late);
  Uncertain with the reason first and a tag with the kind. "Approve all" works in Issues and in Deadlines, each on its own; the API refuses it for
  Uncertain and without a group. Submitting is refused while anything waits, and the message says in which group.
- **Report and supervisor**: the same three sections and counts in the report, the list of reports, the flat's page, the drafts and the late work.
  Building and floor plans (web): filter by group. Since the last visit: new, still open and resolved inside each group.
- **Data**: one new migration, `FindingGroups`, additions only: `findings.group`, `uncertain_reason`, `unknown_label`, `circle_cut`,
  `seen_elements.circle_cut`, `element_checks.finding_id`. The server sets the group; no request can. It sorts a finding again only while nobody has
  decided about it (after the second look, or when more photos of the room arrive). The report's snapshot stores group and reason.
- Also found and fixed on the way:
  - Something missing or late last time disappeared from the comparison when its room was not photographed this time: now "not checked this time".
  - Late work was called "Done" when it had only started, or when only the date had been moved in the schedule.
  - An open visit could be calculated with an old drawing or schedule when a new one was published at the same moment.
  - In review, saving one decision closed the "Reject" form that was already open on the next finding (found by the new browser test).
- Tests: backend 149/149 (21 new), shared 25/25 (5 new), mobile Jest 23/23, web, mobile and shared tsc, web build, Playwright 5/5 (new `groups.spec`),
  Maestro on the emulator 7/7 (new `groups-01`); `plan-01` and `groups-01` a second time after the last change of the server. The visit asked for in the
  task (crack, late blocks, unclear debris, late blocks in a room with one photo) gives Issues 1, Deadlines 1, Uncertain 2 from review to supervisor.
- Rehearsed on copies of three older local databases (deleted afterwards): the 25 submitted reports are unchanged, checksums included; all reports,
  15 drafts, building, flat and late-work pages answer; the counts of the list and of the report agree.
- **How three words of the task were read:** "circle clamped" is the AI's own box crossing the edge, not the 15% we add around every box. "A label the mapper
  did not know" is an unknown kind of finding or rule card; before, it failed the whole photo. Unknown element types are still left out and noted.
- **Known limits:**
  - Reports from before this step are not rewritten. Their findings are sorted by the same rule when shown, but Missing items were not findings then:
    they are shown under "Compared with the drawing" and are not in the counts or the building filter. The public server has no such report.
  - The tablet app from before this step can still approve and reject one by one; its "Approve all" is refused with a message until it is updated.
  - The building filter and the late work use each flat's latest report only: late work in a room that a later visit did not photograph drops out there.
  - The emulator ran the new app code in the test build of 21 December (its native part has not changed), not a complete new build.
- **Not done:** not pushed, not on the public server, not on the real tablet, no real-AI run.
- **Open question to the owner:** in the recorded real answers 34 of 44 findings (77%) say "a person must check", so Uncertain will be the largest group
  and has to be decided one by one (34 in 15 visits, about 2 per flat). Alternative: only low confidence is Uncertain (10 of 77 in the first look,
  13%), and what the AI sees clearly but wants checked on site is an Issue. Then "Approve all" would also approve things the AI could not settle.

### 2026-12-24 — Step 20: photo marks switched on (owner's decision)

- `Ai__Placement` is on by default in `deploy/docker-compose.prod.yml`; `AI_PLACEMENT=false` in `deploy/.env` switches it off. Checked with
  `docker compose config` for no value, `true` and `false`. No other code changed, so the tests of step 19 were not run again.
- Public server: `AI_PLACEMENT=true` added to `deploy/.env` and the app restarted (4 s without an answer). Its code is still `9689263`, without the groups.
  Checked after: `Ai__Placement=true` inside the container, health, the same 20 photos, 8 visits, 90 findings, 31 defects and 23 AI jobs, the 5 submitted
  reports' checksums as before, no warnings in the log.
- No cost today: no project there has both a published drawing and a published schedule, and no visit has planned things to compare. Later it is one more
  AI call for each photo of a room where something planned is missing, at most 8 photos per visit.
- **Not verified:** the marks were never made by the real AI, so neither their cost (5 to 10 cents per photo is a guess) nor their accuracy is measured.
  They are shown in the web client only, not on the tablet.

### 2026-12-24 — Step 21: merged into main, and the three groups on the public server

- `main` on GitHub has steps 18 to 20 (`b528851`). The old branches there were deleted (owner's decision) after checking that each held nothing that `main` lacks.
- Before the update: backup `inspection-20261224-1925.dump`, image `chartspro-inspection:before-groups`, files in `/opt/chartspro-before-groups`.
- Rehearsed on the server first, on a copy restored from a backup of the same evening, with the demo AI: the migration ran, the 5 submitted reports stayed
  unchanged, every page answered, photos and circles loaded. The copy was deleted afterwards.
- Deployed `b528851`, built beside the running version (183 s); the site was away for about 5 s.
- Checked after, on the public server: all 260 files equal to `main`; circles on, provider Anthropic; 20 photos, 8 visits, 90 findings, 31 defects, 23 AI jobs and
  the 5 reports' checksums as before; no warnings in the log. In a browser that could not change anything: the 5 reports and their flats, the 3 drafts with
  their three tabs, the list and the building; the counts on the pages equal the data, no page errors.
- There now: submitted reports Issues 37, Uncertain 26; drafts Issues 18, Uncertain 9. No Deadlines, because no project there has a published schedule.
- Tablet app with the real GoPro: this code in the native build of 21 December, same signature. With it `groups-01` passes on the emulator. `defects-01` stops at
  the camera screen, because it needs the fake GoPro; with the fake one it passed in step 19. **Not yet on the tablet**, which still has the older app.
- **Known limit:** the building filter needs a published drawing. In a project without one (Biograpi) the flats are a plain list without the filter.
- **Not done:** no real-AI run of this version.

### 2026-12-25 — Step 22: review of pull request 2 (schedule, circles, rule cards), and fixes on its branch

- The pull request (Davit): packages that share a trade are judged by their own items; a finding is circled on every photo that shows it
  (column `findings.merged_into_id`, older joined findings are linked by the migration); `deploy/sync-cards.sh` for the rule cards in local Compose.
- Found by running the same cases on `main` and on the branch, and fixed here:
  - **Progress dropped** (100% → 50%) when a later visit photographed only one of two finished rooms. A room not checked now is as it was last seen
    (`LastSeen`), in the report's progress and in the timeline. The visit's own Schedule list still says "Not checked" for it.
  - **A flat could never be finished** when the drawing plans none of a package's items there ("Sockets" in a flat without sockets, 50% for good).
    Such a package is left out of that flat (`WorkInFlats`).
  - **Late work could be hidden**: one visible cable made the package "done" while the AI said the trade was in progress. Now it is in progress, and
    "Not checked" once it is due (owner's decision).
  - An unfixed pipe of unknown kind counted as done where only one kind of pipe is planned. It is that pipe, so it is unfinished.
  - A rejected finding looked like a real one under the photos: now crossed out, with "Rejected". A title there brings the finding into view.
  - `.dockerignore`: `.env` covered only the top folder; `**/.env` also covers `deploy/.env` (checked with a small build).
- Tests: backend 166/166 (8 new since the pull request, 17 since `main`), shared 26/26, mobile Jest 23/23, mobile tsc, web build, Playwright 5/5 (`groups.spec` extended),
  Maestro on two emulators 7/7. The first run, before the fixes and on an overloaded computer, had 6/7: `defects-01` waited longer than 10 s for "Reopen".
  The emulator ran this app code in the native test build of 21 December.
- On copies of two databases with real photos the migration linked all 22 older joined findings; submitted reports unchanged. On a copy of the demo project
  only flat 2B changes, to "Not checked": its Bathroom was never photographed.
- **Known limits:** a room that was never photographed keeps its flat below 100%. The names of the findings under the photos and "Circled on" are on the website only.
- **Not done:** no real-AI run, not on the real tablet, not on the public server.
