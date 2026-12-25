import { expect, test, type Page } from "@playwright/test";
import { bearer, findFlat, getJson, signInUi, uploadAsPhone, users } from "./helpers";

/**
 * INT-01-WEB: the two-day inspection in the browser. Setup, review, submit and the
 * supervisor's views run in the UI; the GoPro photos are sent through the API
 * exactly as the mobile app sends them (as in the backend INT-01 test).
 */
test("INT-01-WEB two-day inspection", async ({ browser, request }) => {
  const site = `Demo Site ${Date.now().toString(36)}`;
  const nino = await (await browser.newContext()).newPage();
  const alice = await (await browser.newContext()).newPage();

  // Step 2: Nino creates the project, floors, flats, and assigns Alice.
  await signInUi(nino, users.nino);
  await nino.getByLabel("New project name").fill(site);
  await nino.getByRole("button", { name: "Create project" }).click();
  await expect(nino.getByRole("heading", { name: "Floors and flats" })).toBeVisible();
  const projectId = /projects\/([0-9a-f-]{36})/.exec(nino.url())![1];

  for (const [floor, flats] of [
    ["Floor 1", ["1A", "1B"]],
    ["Floor 2", ["2A", "2B"]],
  ] as const) {
    await nino.getByRole("textbox", { name: "Add floor" }).fill(floor);
    await nino.getByRole("button", { name: "Add floor" }).click();
    for (const flat of flats) {
      await nino.getByRole("textbox", { name: `Add flat to ${floor}` }).fill(flat);
      await nino.getByRole("button", { name: `Add flat to ${floor}` }).click();
      await expect(nino.getByTestId(`floor-${floor}`).getByText(flat, { exact: true })).toBeVisible();
    }
  }
  await nino.getByLabel("User to assign").selectOption({ label: "Alice (alice@demo.test)" });
  await nino.getByLabel("Role").selectOption("Employee");
  await nino.getByRole("button", { name: "Assign" }).click();
  await expect(nino.getByRole("cell", { name: "alice@demo.test" })).toBeVisible();

  // Alice sees the project with 2 floors, 4 flats and 8 stages.
  await signInUi(alice, users.alice);
  const card = alice.locator(".card", { hasText: site });
  await expect(card).toContainText("2 floors · 4 flats · 8 stages");

  // Step 3: day 1, Alice takes day1-flat2b.jpg on Floor 2 / 2B (through the API, as the phone does).
  const aliceToken = await bearer(request, users.alice);
  const flat2b = await findFlat(request, aliceToken, projectId, "Floor 2", "2B");
  const day1 = await uploadAsPhone(request, aliceToken, projectId, flat2b, "day1-flat2b.jpg", "100GOPRO/GOPR0001.JPG");

  // Step 4: the AI draft in review.
  await card.getByRole("link", { name: site }).click();
  await expect(alice.getByTestId("draft-row")).toHaveCount(1);
  await alice.getByTestId("draft-row").getByRole("link", { name: "Review" }).click();
  await expect(alice.getByTestId("photo-status")).toHaveText("Analyzed", { timeout: 60_000 });
  await expect(alice.getByTestId("finding-circle")).toHaveCount(2);
  await expect(alice.getByTestId("progress-percent")).toHaveText("37.5%");
  await expectStages(alice, { Structure: "Done", "Walls and plaster": "Done", Electrical: "In progress", Plumbing: "In progress", Windows: "Not started", Flooring: "Not started", Painting: "Not started", Fixtures: "Not started" });
  await expect(alice.getByTestId("comparison-message")).toHaveText("First inspection of this flat");
  // What's there: listed without a drawing; nothing to compare with yet.
  await expect(alice.getByTestId("installed").getByTestId("seen-AC unit")).toContainText("1 installed");
  await expect(alice.getByTestId("installed").getByTestId("seen-Heating pipe")).toContainText("installed");

  // Nino does not see the draft, only the count of visits in progress.
  await nino.goto(`/projects/${projectId}/reports`);
  await expect(nino.getByTestId("no-reports")).toBeVisible();
  await expect(nino.getByTestId("drafts-in-progress")).toContainText("1 visit(s) in progress");

  // Step 5: approve the crack, then Approve all for the rest, then submit.
  await alice.getByTestId("finding").filter({ hasText: "Wall crack" }).getByRole("button", { name: "Approve" }).click();
  await expect(alice.getByTestId("finding").filter({ hasText: "Wall crack" }).getByTestId("decision")).toHaveText("Approved");
  await alice.getByTestId("approve-all").click();
  await expect(alice.getByTestId("approve-all-count")).toHaveText("1");
  await alice.getByRole("button", { name: "Approve 1" }).click();
  await expect(alice.getByTestId("finding").filter({ hasText: "Debris pile" }).getByTestId("decision")).toHaveText("Approved (Approve all)");
  await alice.getByTestId("submit").click();
  await alice.getByRole("button", { name: "Submit (final)" }).click();
  await expect(alice.getByTestId("report-status")).toHaveText("Submitted (final)");
  await expect(alice.getByRole("button", { name: "Approve" })).toHaveCount(0);

  // Step 6: Nino sees the day 1 report.
  await nino.reload();
  const row1 = nino.getByTestId("report-row");
  await expect(row1).toHaveCount(1);
  await expect(row1).toContainText("Floor 2 / 2B");
  await expect(row1.getByTestId("row-progress")).toHaveText("37.5%");
  await expect(row1.getByTestId("row-employee")).toHaveText("Alice");
  await row1.getByRole("link", { name: "Open" }).click();
  await expect(nino.getByTestId("group-Issue").getByTestId("finding")).toHaveCount(2);
  await expect(nino.getByTestId("finding-circle")).toHaveCount(2);
  const ninoToken = await bearer(request, users.nino);
  const day1SnapshotBefore = await (await request.get(`/api/v1/projects/${projectId}/reports/${day1.visitId}`, { headers: { Authorization: `Bearer ${ninoToken}` } })).text();

  // Step 7: day 2, Alice takes day2-flat2b.jpg on the same flat.
  const day2 = await uploadAsPhone(request, aliceToken, projectId, flat2b, "day2-flat2b.jpg", "100GOPRO/GOPR0002.JPG");
  expect(day2.visitId).not.toBe(day1.visitId);

  // Step 8: the comparison in Alice's review.
  await alice.goto(`/projects/${projectId}/drafts/${day2.visitId}`);
  await expect(alice.getByTestId("photo-status")).toHaveText("Analyzed", { timeout: 60_000 });
  await expectComparison(alice);
  // What's there, compared with day 1: one more AC unit, the radiator not on today's photo.
  await expect(alice.getByTestId("seen-AC unit")).toContainText("1 installed → 2 installed");
  await expect(alice.getByTestId("seen-AC unit")).toHaveAttribute("data-change", "Progress");
  await expect(alice.getByTestId("not-seen-now")).toContainText("Radiator (last time 1 installed)");

  // Step 9: Approve all and submit.
  await alice.getByTestId("approve-all").click();
  await expect(alice.getByTestId("approve-all-count")).toHaveText("2");
  await alice.getByRole("button", { name: "Approve 2" }).click();
  await expect(alice.getByTestId("submit")).toBeEnabled();
  await alice.getByTestId("submit").click();
  await alice.getByRole("button", { name: "Submit (final)" }).click();
  await expect(alice.getByTestId("report-status")).toHaveText("Submitted (final)");

  // Step 10: Nino sees the day 2 report with the same comparison, the flat page and the audit history.
  await nino.goto(`/projects/${projectId}/reports/${day2.visitId}`);
  await expectComparison(nino);
  await nino.getByTestId("flat-link").click();
  await expect(nino.getByTestId("flat-title")).toHaveText("Floor 2 / Flat 2B");
  const rows = nino.getByTestId("history-row");
  await expect(rows).toHaveCount(2);
  await expect(rows.nth(0).getByTestId("history-progress")).toHaveText("37.5%");
  await expect(rows.nth(1).getByTestId("history-progress")).toHaveText("62.5%");
  await expect(rows.nth(1)).toContainText("+25.0 pp");
  await expect(rows.nth(1).getByTestId("history-changes")).toHaveText("1 new, 1 worse, 1 gone");

  // The AI called the debris "gone", but nobody closed it: it is still on the flat's list until Nino closes it.
  const defects = nino.getByTestId("defects");
  const openDefects = defects.getByRole("heading", { level: 3 });
  await expect(openDefects).toHaveText("Open defects (3)");
  await defects.getByTestId("defect-Debris pile").getByRole("button", { name: "Fixed" }).click();
  await defects.getByLabel("What was done (optional)").fill("swept");
  await defects.getByRole("button", { name: "Close it" }).click();
  await expect(openDefects).toHaveText("Open defects (2)");
  await defects.getByText("Closed (1)").click();
  await expect(defects.getByTestId("closed-Debris pile")).toContainText("closed by Nino: swept");
  // Several at once, for example old false alarms.
  await defects.getByLabel("Choose all").check();
  await defects.getByLabel("Reason for closing (optional)").fill("not a defect");
  await defects.getByRole("button", { name: "Close the 2 chosen" }).click();
  await expect(openDefects).toHaveText("Open defects (0)");

  const day1SnapshotAfter = await (await request.get(`/api/v1/projects/${projectId}/reports/${day1.visitId}`, { headers: { Authorization: `Bearer ${ninoToken}` } })).text();
  expect(day1SnapshotAfter).toBe(day1SnapshotBefore);

  await nino.goto(`/projects/${projectId}/audit`);
  await expect(nino.getByTestId("audit-row").first()).toBeVisible();
  const actions = await nino.getByTestId("audit-action").allTextContents();
  const order = [
    "project.created",
    "floor.created",
    "flat.created",
    "member.assigned",
    "photo.uploaded",
    "ai.photo_analyzed",
    "finding.approved",
    "report.submitted",
    "photo.uploaded",
    "ai.comparison_made",
    "report.submitted",
  ];
  let at = -1;
  for (const a of order) {
    const next = actions.indexOf(a, at + 1);
    expect(next, `audit action ${a} after position ${at} in ${actions.join(", ")}`).toBeGreaterThan(at);
    at = next;
  }
  const audit = await getJson<{ userName: string; role: string; at: string }[]>(request, ninoToken, `/api/v1/projects/${projectId}/audit?take=500`);
  for (const e of audit) {
    expect(e.userName).toBeTruthy();
    expect(e.role).toBeTruthy();
    expect(e.at).toBeTruthy();
  }
});

async function expectStages(page: Page, expected: Record<string, string>) {
  for (const [stage, status] of Object.entries(expected))
    await expect(page.getByTestId(`stage-${stage}`).getByTestId("stage-status"), stage).toHaveText(status);
}

async function expectComparison(page: Page) {
  const panel = page.getByTestId("comparison-panel");
  await expect(panel.getByTestId("previous-percent")).toHaveText("37.5%", { timeout: 60_000 });
  await expect(panel.getByTestId("current-percent")).toHaveText("62.5%");
  await expect(panel.getByTestId("change-points")).toHaveText("+25.0 pp");
  await expect(panel.getByTestId("stages-done-since")).toHaveText("Electrical, Plumbing, Windows");
  await expect(panel.getByTestId("stages-remaining")).toHaveText("Flooring, Painting, Fixtures");
  const change = (title: string) => panel.getByTestId("comparison-item").filter({ hasText: title }).getByTestId("change");
  await expect(change("Wall crack")).toHaveText("Worse");
  await expect(change("Debris pile")).toHaveText("Gone");
  await expect(change("Exposed cable")).toHaveText("New");
}
