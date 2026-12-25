# Charts-PRO Inspection (prototype)

An inspection app for construction sites, with AI help. An employee takes photos of a flat with a GoPro. The AI drafts findings (one ellipse each) and estimates progress per stage. The employee approves or rejects each finding and submits the report, which is then final. A supervisor sees the reports, the comparison with the previous visit and each flat's progress over time.

Visits: photos of a flat taken on one day go into that day's open visit. After its report is submitted, photos taken later the same day start the next visit (shown as "visit 2", "visit 3"), which is compared with the visit submitted before it, so progress can be tracked within a day.

| Folder | What |
|---|---|
| `backend/` | ASP.NET Core (.NET 10) API at `/api/v1`, EF Core + PostgreSQL, AI job worker, xUnit tests (`Inspection.Tests`), fixture generator (`FixtureGen`) |
| `backend/Inspection.Drawings` | Reads DWG/DXF and finds floors, flats, rooms, pipes, cables and devices. No database, no web |
| `web/` | React + Vite web client; Playwright tests in `web/e2e` (INT-01-WEB and the drawing flow) |
| `mobile/` | React Native, Expo **development build** (not Expo Go); Jest tests in `mobile/test`, Maestro flows in `mobile/.maestro` |
| `packages/shared/` | Generated API types and client, ellipse geometry, number and date formatting (used by web and mobile) |
| `fixtures/` | Test photos and the demo AI results for them |

What has been run, and what has not, is tracked in [PROGRESS.md](PROGRESS.md).

## Run with Docker Compose

Requires Docker Desktop.

```powershell
docker compose up -d --build
```

- Web client and API: http://localhost:8080 (the API image also serves the built web client)
- API health: http://localhost:8080/api/v1/health, which shows `"demoAi": true` in demo mode
- OpenAPI document: http://localhost:8080/openapi/v1.json
- PostgreSQL is on host port **5433** (5432 is often already taken): database, user and password are all `inspection`

The database is migrated and seeded on start. To start from an empty database:

```powershell
docker compose down -v
```

### Seeded accounts

All accounts use the password `Inspect-2026!`, or `SEED_PASSWORD` if you set it before the first start. These are demo accounts for local use only.

| Account | Role |
|---|---|
| `nino@demo.test` (Nino) | Supervisor: can create projects, set up floors, flats and stages, and assign employees |
| `alice@demo.test` (Alice) | Employee (assigned by Nino) |
| `giorgi@demo.test` (Giorgi) | Employee |

There is no self-registration. Roles are per project; only Nino can create projects.

## Develop without Docker

Requirements: .NET SDK 10, Node 22, and PostgreSQL (or `docker compose up -d db`).

```powershell
npm install
```

```powershell
$env:MSBuildEnableWorkloadResolver = "false"; dotnet run --project backend/Inspection.Api --launch-profile http
```

The API listens on http://localhost:5080 and connects to Postgres on localhost:5433 by default. `MSBuildEnableWorkloadResolver=false` was only needed on the machine where this was built, because its .NET workload set is broken.

```powershell
npm run web:dev
```

Vite runs on http://localhost:5173 and proxies `/api` to :5080.

After changing an endpoint, rebuild the backend: the build writes `packages/shared/openapi/inspection-api.json`. Then regenerate the TypeScript types:

```powershell
npm run generate:api
```

## Tests

| Test | Command |
|---|---|
| Backend INT-01 … INT-07 and unit tests (Testcontainers starts its own Postgres; needs Docker) | `dotnet test backend/Inspection.Tests` |
| Shared package | `npm run test:shared` |
| INT-01-WEB (Playwright; starts the API and Vite itself) | `npm run web:e2e` |
| INT-01-WEB against the Compose stack | `$env:BASE_URL = "http://localhost:8080"; npm run web:e2e` |
| MOB-01, Jest part (GoPro logic against the fake camera) | `npm run mobile:test` |
| MOB-01 and INT-01-MOB, Maestro part | see "Maestro" below |

Playwright uses its bundled Chromium. To use an installed browser instead, set `PW_CHANNEL`, for example `$env:PW_CHANNEL = "msedge"`.

## Mobile app (Expo development build)

The app uses native Bluetooth (`react-native-ble-plx`) and Wi-Fi (`react-native-wifi-reborn`), so it cannot run in Expo Go. Build a development build once per device, then use Metro for JS changes.

Android needs Android Studio (JDK 17+ and the Android SDK) and an emulator or a phone with USB debugging. iOS needs a Mac with Xcode and an Apple developer team. The Hotspot Configuration and Wi-Fi Info entitlements must be enabled for the app ID.

```powershell
cd mobile
```

```powershell
npx expo run:android
```

```powershell
npx expo run:ios --device
```

```powershell
npx expo start --dev-client
```

- On the sign-in screen, enter the **server URL**. Use `http://10.0.2.2:5080` for the Android emulator against a local API, or `http://<your-PC-LAN-IP>:8080` for a phone against Compose. To set a default, set `EXPO_PUBLIC_API_URL` before building or starting Metro.
- **Fake GoPro build** (no camera needed; used by Maestro): set `$env:EXPO_PUBLIC_FAKE_GOPRO = "1"` before `expo run:android` / `expo start`. The fake serves the fixture photos, starts with two older photos on its card (`GOPR0001`, `GOPR0002`), and adds a "Fake: press the camera's own button" control.
- Photos are downloaded from the GoPro straight into the app's private storage (`Paths.document/gopro-photos`). They never go to the gallery, and the app asks for no gallery or camera permission. A photo is deleted from the phone only after the server confirms it, matching the SHA-256 computed on the phone.
- Photos wait in a persistent upload queue. It survives app restarts and uploads by itself when the network returns. The Uploads screen shows each photo's status, with Retry for failed ones.

### Maestro (MOB-01, INT-01-MOB)

The flows are in `mobile/.maestro`. They need:

1. An Android emulator.
2. The API on the host at port 5080, which the emulator reaches as `10.0.2.2`.
3. A **release-variant** fake-GoPro build. MOB-01 switches on airplane mode, which also cuts the Metro dev server, so the JS bundle must be inside the app.

```powershell
cd mobile; $env:EXPO_PUBLIC_FAKE_GOPRO = "1"; npx expo run:android --variant release
```

```powershell
maestro test .maestro/mob-01.yaml .maestro/mob-01-permission.yaml
```

```powershell
maestro test .maestro/int-01-mob.yaml
```

```powershell
maestro test .maestro/plan-01.yaml
```

`schedule-01.yaml` checks that the app says "Schedule not ready yet" until the supervisor publishes the schedule. `groups-01.yaml` reviews a visit group by group (Issues, Deadlines, Uncertain) and submits it. `defects-01.yaml` makes two visits and closes a defect of the first. `plan-01.yaml` uploads `fixtures/test-building.dwg` and chooses the floor, flat and room on the plan. Maestro's scripts run on the computer and the app runs on the device, so both must reach the same `API_URL`: run `adb reverse tcp:5080 tcp:5080` first; the flows use `http://localhost:5080`.

Each flow first creates a fresh project through the API as Nino (`scripts/setup-project.js`), so runs do not affect each other.

## GoPro: supported models and pairing

- The code targets **Open GoPro**, which means **HERO9 Black and newer**. The camera's model number must be at least 55; older cameras get "Camera not supported".
- **Tested with a real camera:** HERO13 Black with an Ulefone Armor Pad 3 Pro (Android 13), on 2026-12-18. Pair, connect, app shutter, download, upload and the live preview worked; see the GOPRO MANUAL CHECK record in PROGRESS.md. iPhone has not been tried.
- On Android, **Location must be on** (quick settings). Android ignores Bluetooth scans and Wi-Fi scans while it is off, without an error; the app now says "Location is off".

How to pair (once per phone and camera):

1. Put the GoPro in pairing mode. **HERO12/13:** swipe down on the rear screen, swipe left, tap **Pair Device**. **HERO9–11:** Preferences → Wireless Connections → Connect Device → **GoPro Quik app**.
2. In the app, open a project, tap the **floor, flat and room** on the plan (or choose the floor and flat from the list when the project has no drawing), then tap **Find GoPros nearby** and **Pair** next to your camera. Allow Bluetooth (and on Android, location and nearby Wi-Fi devices) when asked. If you refuse, the app explains why it needs the permission and offers **Open settings**.
3. Accept the Bluetooth pairing request on the phone if one appears.

How it connects:

- It connects over Bluetooth and switches on the camera's Wi-Fi.
- It reads the Wi-Fi name and password over Bluetooth and joins that network. Android asks once to allow this. On iOS, the system asks to join the network.
- It checks that `http://10.5.5.9:8080` answers.
- While connected, the app sends a keep-alive every 3 s.
- Before joining, it waits (up to 25 s) until the camera's Wi-Fi network shows up in a scan; the camera needs a few seconds after "Wi-Fi on".
- While on the GoPro's Wi-Fi the phone has no internet, so uploads wait until "Done" disconnects from the camera.

Live preview (Android only):

- Once connected, the GoPro screen shows a live viewfinder: the Open GoPro preview stream (`/gopro/camera/stream/start?port=8554`), MPEG-TS over UDP, played with `expo-video` (ExoPlayer). It is low resolution and about a second behind; photos are still full quality.
- The HERO13 sends H.265 and its program declares streams that carry no data, which leaves stock ExoPlayer buffering forever. `patches/expo-video+58.0.14.patch` (applied by `patch-package` on `npm install`) gives `udp://` sources a video-only TS extractor that also accepts non-IDR keyframes. Because of the patch, `mobile/package.json` sets `expo.autolinking.android.buildFromSource: ["expo-video"]`; without it Gradle uses the prebuilt module and ignores the patch.
- iPhone: no preview (AVPlayer cannot play UDP MPEG-TS); the screen says so.

## INT-01 by hand with a real GoPro

The following steps match the automated INT-01, done by hand. On the real camera the photos are whatever you shoot, so the AI results differ from the fixtures. **Demo AI only knows the fixture photos**: run the API with the Claude provider (see below) for real photos.

1. Start the stack (`docker compose up -d --build`, with `AI_PROVIDER=Anthropic` for real photos). Build the app **without** `EXPO_PUBLIC_FAKE_GOPRO` and install it on a phone on the same network as the PC.
2. In the browser, sign in as **Nino**. Create a project with Floor 1 (1A, 1B) and Floor 2 (2A, 2B), keep the default stages, and assign **Alice** as employee.
3. On the phone:
   - Sign in as **Alice** (server `http://<PC-LAN-IP>:8080`) and open the project.
   - Choose **Floor 2 → 2B**, pair and connect the GoPro (above), and check that the banner shows "Floor 2 / 2B / Whole flat".
   - Take two photos with **Take photo** and one with the GoPro's own shutter button. All three appear as thumbnails; photos taken before connecting do not.
   - Tap **Done — upload photos**. The Uploads screen shows them going from "Waiting to upload" to "Uploaded", and they disappear from the phone afterwards.
4. Open **Drafts to review → Floor 2 / 2B**, on the phone or in the web client as Alice:
   - Wait for "Analyzed".
   - Check that the circles sit on real issues. Go through **Issues**, **Deadlines** and **Uncertain**: approve or reject each finding, or use **Approve all** in the first two (it shows how many it will approve). Then **Submit (final)**.
   - The comparison says "First inspection of this flat".
5. As **Nino** in the browser, open **Submitted reports**:
   - The report, its progress and the flat's history are there.
   - Repeat steps 3–4 another day (or with another flat) to see the comparison with the previous submitted visit.
   - Under **History**, check the audit entries.

## Building drawings (DWG)

A supervisor uploads the building's drawing under **Setup → Building drawing**. The app reads the floors, flats, rooms, pipes, cables and devices from it. **Nothing changes in the project until the supervisor publishes.** Employees then tap the floor, the flat and the room on the plan instead of choosing from a list.

### What can be uploaded

- `.dwg` saved in AutoCAD format **R14, 2000, 2004, 2007, 2010, 2013 or 2018** (file codes AC1014 to AC1032; newer AutoCAD versions still write the 2018 format), or `.dxf` of the same versions. Up to 100 MB.
- The file is read with [ACadSharp](https://github.com/DomCR/ACadSharp) (MIT). The original is stored unchanged, with its SHA-256.
- Reading runs in a separate process. A drawing with 430,000 objects needs about 1.2 GB of memory for about 20 seconds (`Drawings:ReaderMegabytes`, default 3000, may use swap).
- Linked drawings (xrefs) must be bound into the file (BIND). AutoCAD MEP objects must be exported with EXPORTTOAUTOCAD. The review page says so when something is missing.

### Tips for the designer

| What | Works best |
|---|---|
| Floors | All floor plans side by side in model space, with more than 2 m of empty space between them, a title such as "Floor 2" or "2 სართული", and an elevation mark such as "+4.42" |
| Floor height | Worked out from the elevation marks. For the top floor write "H=3.00"; otherwise the supervisor fills it in |
| Flats | Closed polylines on their own layer (for example `FLATS` or `ბინები`), with the flat's name as text inside. Without outlines, a number with an area in m² next to it ("12", "63.4 m²") and hatched walls also work, but the borders must then be checked |
| Rooms | Closed polylines on their own layer (`ROOMS`, `ოთახები`) inside a flat, with the name inside. Without them, employees choose the whole flat |
| Pipes and cables | One layer per system, with the system in the name in English, Georgian or Russian ("Heating", "გათბობა", "Отопление"), and the size if it is the same for the layer ("DN32") |
| Devices | Blocks with a name that says what they are ("Radiator 500"), not "kk04k4" |

### Review and publish

1. **What the layers and symbols mean**: correct the suggestions. Symbols without a type are left out. The choices are remembered for the next upload. Do this first: saving reads the file again and undoes corrections to flats and rooms.
2. **Floors**: names, order, elevations and heights. "Leave out" is for sheets that are not a floor.
3. **Flats and rooms**: click one on the plan to rename it, cut it in two, remove it, or say which existing flat it is. Hold Shift to choose several and merge them.
4. **Publish.** The page lists what will change. Missing names and heights must be filled in first.

A new upload is a new revision. Flats and rooms keep their photos and reports when the name is the same, or when the outline is mostly the same (a renamed flat). Removed ones are archived, never deleted. Submitted reports do not change and keep the number of the revision they were made with.

Floors and flats can still be typed in by hand in a project **without** a published drawing.

### Comparing the photos with the drawing

1. Planned work must be there already when its work package should have started by the visit date (see [Work schedule](#work-schedule)); the supervisor can add more under **Setup → What to check now**. Nothing else can be reported as missing.
2. For every photo the AI lists the elements it sees. **It is never told what is planned**, so that it does not "see" what it expects.
3. The server compares, per room when rooms were chosen on the plan, otherwise for the whole flat:
   - **Seen**, **Not seen**, **Not checked** (no photos from inside this place; photos of the facade do not count), or **Unclear** (a pipe was seen, but several kinds are planned).
   - Devices such as radiators are counted. Pipes, ducts and cables are only seen or not seen: they cannot be counted reliably in photos.
   - When 1 of 3 radiators is not seen, all three are red on the plan: a photo does not tell which one is missing.
4. Everything "Not seen" becomes a finding of kind **Missing**, on the plan instead of on a photo. The employee answers it with the other findings: **Really missing** (approve) or **It is there** (reject; the AI missed it). The report cannot be submitted before that.
5. The next visit shows "Installed since last visit", "Still missing", "Newly missing", or "Missing last time, not checked this time" when nobody photographed the room. The building's plan shows how many things are missing per flat.

## Work schedule

Once the drawing is published, the supervisor makes the **work schedule**: which work must be finished where, and by when.
Employees cannot take photos until it is published: the app says "Schedule not ready yet" and the API refuses uploads with 409.
Every schedule action is supervisor-only (403 for employees). Projects without a drawing do not need a schedule.

### Build and publish a schedule

1. Open the project in the web client → **Schedule** → **Add work package**.
2. Fill in:
   - **Name** and **trade** (structure, masonry, plaster, electrical, plumbing, …).
   - **Planned start** and **finish**: a year (`2027`), a month (`2027-03`) or a day (`2027-03-31`). As a finish, a year means 31 December and a month its last day; as a start, the first day. Dates are shown the way they were typed.
   - **Where**: tick *Whole building*, click a floor on the building to choose all of it, or open a floor's plan and click flats to choose them one by one.
   - **What it delivers in the drawing** (optional): element types (for example *Socket*) and pipe or cable layers. Without any, only the AI's stage tells whether the work is done (blocks, plaster).
   - **Comes after** (optional): other packages. Circles are refused; a start before the previous package's finish is shown as a warning.
3. Check the **timeline** and the **by floor** table, then **Publish schedule**.

Changing a published schedule makes a new draft revision; it takes effect when published (or can be discarded). Open drafts are judged
against the new revision at once; submitted reports keep the revision they were judged against.

### What a report says about the schedule

For each package in the flat's scope, and each room when rooms were chosen on the plan:

- **Expected** on the visit date: *should be done* (finish on or before it), *should be in progress* (started, not finished) or *not due yet*.
- **Seen**: *done* when everything it delivers is seen (or the employee said "It is there") **and** its stage is done; *in progress* when some is; *not started* when none is; *not checked* when the place was not photographed or the photos do not show the work.
  The model's stage names are mapped to trades in `Ai:StageMapping` (for example `Ai__StageMapping__Electrical=electrical`).
- **Result**: *On track*, *Late* (with the days late, counted from the finish, or from the start for work that should have started), *Not due yet* (never a problem, and missing items of such a package are not reported), or *Not checked* (never late).
- **Several packages of one trade** (sewer and water are both plumbing): each is judged by its own planned items, because the AI rates the trade as a whole. A pipe whose kind the photo does not show is *not checked*.
  One visible pipe or cable does not prove that all of them are done: while the AI says the trade is still in progress, a package of only pipes or cables is *in progress*, and *not checked* once it is due (never a false "on track").
- **Nothing to do in a flat**: a package whose items the drawing plans in at least a quarter of the flats, but not in this one, is left out there when another package of the trade remains. It does not count in the flat's progress.
- **Start day**: work that has not started is late from the day after its planned start.
- **Whole flat**: done only when every room with this work was checked and is done. A room that this visit did not check is as it was last seen,
  so progress does not drop because one room was not photographed again. In the timeline, work last seen done stays *On track*; unfinished or never checked rooms are *Not checked*.
- The drawing settles a trade only when it plans something for it in at least a quarter of the flats; a few stray lines do not count.

Each Late item becomes a finding of kind **Overdue** (package, due date, days late), which the employee approves or rejects like any other. It is marked
on the floor plan where the drawing has the package's items (otherwise at the room's name). It gets a circle on the photo only where the AI
itself located unfinished work of that package, such as an empty socket box; a position is never guessed from the plan. Late work is
followed visit by visit ("Done, 12 days late", "Started, 12 days late", "Still late", "Newly late", "Not late any more: the date was moved",
"Late last time, not checked this time"), not as a defect. Late work the employee rejected was not late. Progress is counted over the flat's packages.

The supervisor sees the latest result per floor and flat on the timeline, late flats in red on the building, and **Late work**: every late
item of the latest submitted reports, most days late first, filtered by package, floor or flat.

## Issues, Deadlines and Uncertain

Every finding is in exactly one of three groups, in the review, in the report and in the supervisor's views:

| Group | What is in it |
|---|---|
| **Issues** | Problems the AI is sure about: defects on the photos, and planned things that are missing |
| **Deadlines** | Overdue work the AI is sure about: it should be done or started by the schedule, but is not |
| **Uncertain** | Anything the AI is not sure about, whatever its kind. It shows why, and a tag with its kind (Issue, Missing or Overdue) |

A finding is Uncertain when at least one of these is true:

- the AI says so: low confidence, or a person has to check on site;
- the AI used a kind of finding or a rule card this app does not know (after `Ai:Mapping`);
- the AI's own box went over the edge of the photo and was cut;
- it is Missing or Overdue and there is only one photo of the room (or of the flat, when no rooms were chosen).

The server sets the group and the reason when it makes the finding (`Reports/FindingGroups.cs`). It sorts a finding again only while nobody has decided about it: after the AI's second look, or when more photos of the room arrive. No request can set them.

- **Review**: three tabs with counts. Issues are listed by room and photo, Deadlines with the most days late first. **Approve all** works in Issues and in Deadlines, each on its own; Uncertain findings are decided one by one, and the API refuses to approve them in bulk. A report can be submitted when nothing waits in any group.
- **Report**: the same three groups and counts, stored with the report. Rejected findings stay in their group, marked "Rejected". Reports from before the groups are not rewritten; their findings are sorted by the same rule when shown.
- **Since the last visit**: new, still open and resolved, inside each group. A defect counts as resolved only when a person has closed it.
- **Supervisor**: the list of reports and the flat's page show the counts per report. On the building and its floor plans, **Issues / Deadlines / Uncertain** show only the flats that have one open now: defects nobody has closed, and what the flat's latest report confirmed as missing or late.

## Defects over several visits

An approved finding opens a **defect** of the flat when its report is submitted. It stays open until a person closes it ("Fixed"), in the review of a later visit or on the flat's page in the web client; several can be closed at once there. Every later visit is compared with all open defects, not only with those of the last visit, so a defect that was not photographed for a while is still followed up. "Gone" is only what the AI thinks: it never closes a defect. A closed defect can be opened again, and it opens by itself when the same report approves a finding that shows it. Who closed what, and why, is in the history.

## AI: demo mode and the Claude provider

- **Demo mode** (`Ai:Provider=Demo`, the default) returns stored results from `fixtures/demo-ai.json`, keyed by each fixture photo's SHA-256. The UI shows a "Demo AI" badge.
- **Claude provider** (`Ai:Provider=Anthropic`, model `claude-opus-5-5`):
  - It has been used on real site photos (PROGRESS.md, steps 6, 10 and 11).
  - For each photo it answers where the photo was taken, how every edge and opening is closed, findings, elements and stages. An open edge must be a finding, otherwise the answer is refused and asked again.
  - After the photos, one more call looks at close-ups of all findings: it drops false alarms, joins repeats, and says which devices on different photos are the same one. Dropped findings stay in the database with the reason. If this call fails, all findings are kept. Switch it off with `Ai__SecondReview=false`.
  - Planned items that are missing are also marked on the photos of their room, where they should be (an AI estimate the employee checks;
    shown in the web client, not on the tablet yet). One extra call per such photo, with the photo and a picture of the plan, at most 8
    photos per visit. A photo already answered for the same missing items is not asked again. An unusable answer is asked for once more;
    when the AI is down, the visit's next change asks again. The same question is never paid for more than twice without an answer.
    Jobs run one at a time, so other photos wait while the marks are made. Switch it off with `Ai__Placement=false`.
  - `Ai__RuleCardsPath`: folder with the company's rule cards (confidential, not in this repository). They live in the private repository `charts-pro-ai-skills`. Copy them with `deploy/sync-cards.sh`, then `docker compose up -d --force-recreate api`; Compose mounts `deploy/cards`. With cards, the AI reports only what a card covers.
  - The cost of each call is stored in `ai_jobs.cost_usd`: about 5 cents per photo plus about 9 cents per visit.
  - It reads credentials the standard way. On your own machine, sign in with `ant auth login`, or set `ANTHROPIC_API_KEY`. In Compose, set `AI_PROVIDER=Anthropic` and `ANTHROPIC_API_KEY` in your shell before `docker compose up`.
  - Never commit a key.
  - AI output is checked against a schema. Anything invalid, or any claim about hidden damage, compliance or safety, is rejected and the photo shows "Failed (retry)". Only an unknown kind of finding or rule card is kept: that finding goes to Uncertain.

## Fixtures

- `fixtures/*.jpg` are **synthetic stand-ins** drawn by `backend/FixtureGen`, with GoPro EXIF (HERO12 Black). They are not real GoPro photos. Replace them with real ones, plus matching `demo-ai.json` entries, when available.
- `day1-flat2b.jpg`, `day2-flat2b.jpg`, `day3-windows-only.jpg`: the INT-01 / INT-06 story for Flat 2B.
- `corridor.jpg`: a second photo of the same visit (hanging cables). `broken.jpg`: its demo AI output is invalid on the first attempt, to test the retry.
- `older-1.jpg`, `older-2.jpg`: on the fake GoPro's card before the session starts.
- `notes.pdf`, `sample.png`: rejected uploads (not JPEG).
- `groups-1-bedroom-a.jpg`, `groups-1-bedroom-b.jpg`, `groups-1-bathroom.jpg` (1 May 2027), `groups-2-bedroom.jpg` (the day after): a certain crack, something that may be debris, and half-built walls; then the walls are finished and a cable is new.
- `test-building.dwg`, `test-building-rev2.dwg`: an invented building (2 floors, 4 flats, 2 rooms in 2B) and its second revision (2A renamed to 2C, 1B removed, one AC unit more). Made by `dotnet run --project backend/FixtureGen -- fixtures drawings`.

## Data

The 14 tables of the data model are in the EF Core migration under `backend/Inspection.Api/Data/Migrations`: `users`, `projects`, `project_members`, `floors`, `flats`, `stages`, `visits`, `photos`, `photo_contents`, `ai_jobs`, `findings`, `stage_estimates`, `comparison_items` and `audit_events`. The submitted report snapshot and its SHA-256 are stored on the visit row. ASP.NET Core Identity adds three support tables of its own: `user_claims`, `user_logins` and `user_tokens`. The migration `Drawings` adds `drawings`, `drawing_files` (the original), `drawing_layers`, `drawing_blocks`, `rooms` and `expected_elements`. The migration `ElementChecks` adds `seen_elements` and `element_checks`; `Defects` adds `defects`. At the first start after that update, reports that already exist are added to the lists once: what they called "gone" is closed, the rest is open. The migration `FindingGroups` adds the group and the reason to `findings` and sorts the findings that already exist. Every action is written to `audit_events`.

## Out of scope for this prototype

The following are not built:

- photo upload from the web client
- the phone's own camera or gallery
- video
- supervisor approval of reports
- offline or resumable uploads beyond the upload queue
- PDF export
- push notifications
- self-registration
