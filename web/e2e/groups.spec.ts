import { expect, test, type Page } from "@playwright/test";
import { signInUi, siteWithDrawing, uploadAsPhone, users } from "./helpers";

const counts = "Issues 1 · Deadlines 1 · Uncertain 2";

/**
 * Every finding is in one of three groups. One visit with a certain crack, late blocks in a room with two photos, something that
 * may be debris, and late blocks in a room with one photo: from Alice's review to Nino's report, lists and building, and the next day.
 */
test("groups: Issues, Deadlines and Uncertain, from the review to the supervisor's building", async ({ browser, request }) => {
  const { projectId, base, asNino, aliceToken, flat2b, room } = await siteWithDrawing(request, "Groups");
  for (const data of [
    { name: "Monolith", trade: "structure", start: "2025", finish: "2026-06-30", wholeBuilding: true },
    { name: "Blocks", trade: "masonry", start: "2026-07", finish: "2027-03-31", wholeBuilding: true },
  ])
    expect((await request.post(`${base}/schedule/packages`, { ...asNino, data })).status()).toBe(201);
  expect((await request.post(`${base}/schedule/publish`, asNino)).status()).toBe(200);
  const send = (fixture: string, file: string, where: string) => uploadAsPhone(request, aliceToken, projectId, flat2b, fixture, `100GOPRO/${file}`, room(where));
  const { visitId } = await send("groups-1-bedroom-a.jpg", "GOPR0001.JPG", "Bedroom");
  await send("groups-1-bedroom-b.jpg", "GOPR0002.JPG", "Bedroom");
  await send("groups-1-bathroom.jpg", "GOPR0003.JPG", "Bathroom");

  // Three tabs with their counts.
  const alice = await (await browser.newContext()).newPage();
  await signInUi(alice, users.alice);
  await alice.goto(`/projects/${projectId}/drafts/${visitId}`);
  await expect(alice.getByTestId("group-counts")).toHaveText(counts, { timeout: 60_000 });
  await expect(alice.getByTestId("analyzing")).toHaveCount(0);
  const tab = (g: string) => alice.getByTestId(`tab-${g}`);
  await expect(tab("Issue")).toHaveText("Issues (1)1 waiting");
  await expect(tab("Deadline")).toHaveText("Deadlines (1)1 waiting");
  await expect(tab("Uncertain")).toHaveText("Uncertain (2)2 waiting");

  // Issues by room and photo; Deadlines with the package, the due date and the days late.
  const list = alice.getByTestId("findings");
  await expect(list.getByTestId("room-Bedroom").getByTestId("photo-issues")).toHaveCount(1);
  await expect(list.getByTestId("photo-issues")).toContainText("GOPR0001.JPG");
  await expect(list.getByTestId("photo-issues").getByTestId("finding-title")).toHaveText("Wall crack");
  await tab("Deadline").click();
  await expect(list.getByTestId("finding-title")).toHaveText("Blocks");
  await expect(list.getByTestId("late-facts")).toHaveText("31 days late · due 31 Mar 2027");
  // Uncertain: the reason first, a tag with the kind, and no "Approve all".
  await tab("Uncertain").click();
  await expectUncertain(list);
  await expect(alice.getByTestId("approve-all")).toHaveCount(0);

  // "Approve all" in Issues leaves the other groups alone, and submitting waits for every group.
  await tab("Issue").click();
  await alice.getByTestId("approve-all").click();
  await expect(alice.getByTestId("approve-all-count")).toHaveText("1");
  await alice.getByRole("button", { name: "Approve 1" }).click();
  await expect(tab("Issue")).toHaveText("Issues (1)");
  await expect(alice.getByTestId("blockers")).toContainText("3 finding(s) still waiting for approval or rejection: Deadlines 1, Uncertain 2.");
  await tab("Deadline").click();
  await alice.getByTestId("approve-all").click();
  await alice.getByRole("button", { name: "Approve 1" }).click();
  await expect(alice.getByTestId("blockers")).toContainText("2 finding(s) still waiting for approval or rejection: Uncertain 2.");
  await expect(alice.getByTestId("submit")).toBeDisabled();
  await tab("Uncertain").click();
  await list.getByTestId("finding").filter({ hasText: "Blocks" }).getByRole("button", { name: "Approve" }).click();
  await list.getByTestId("finding").filter({ hasText: "Debris pile" }).getByRole("button", { name: "Reject" }).click();
  await list.getByLabel("Rejection comment (optional)").fill("Only shadows.");
  await list.getByRole("button", { name: "Confirm reject" }).click();
  await alice.getByTestId("submit").click();
  await alice.getByRole("button", { name: "Submit (final)" }).click();
  await expect(alice.getByTestId("report-status")).toHaveText("Submitted (final)");

  // Nino's list and report: the same counts, the same order, the rejected finding in its group.
  const nino = await (await browser.newContext()).newPage();
  await signInUi(nino, users.nino);
  await nino.goto(`/projects/${projectId}/reports`);
  await expect(nino.getByTestId("row-groups")).toHaveText(counts);
  await nino.getByTestId("report-row").getByRole("link", { name: "Open" }).click();
  await expect(nino.getByTestId("group-counts")).toHaveText(counts);
  await expect(nino.locator('section[data-testid^="group-"] > h3')).toHaveText(["Issues (1)", "Deadlines (1)", "Uncertain (2)"]);
  await expect(nino.getByTestId("group-Deadline").getByTestId("late-facts")).toHaveText("31 days late · due 31 Mar 2027");
  await expectUncertain(nino.getByTestId("group-Uncertain"));
  await expect(nino.getByTestId("group-Uncertain").getByTestId("finding").filter({ hasText: "Debris pile" }).getByTestId("decision")).toHaveText("Rejected");
  // Under the photos a rejected finding says so, and a title brings the finding into view.
  const underPhotos = nino.getByTestId("photo-findings").getByRole("listitem");
  await expect(underPhotos.filter({ hasText: "Debris pile" })).toContainText("Rejected");
  await expect(underPhotos.filter({ hasText: "Wall crack" })).not.toContainText("Rejected");
  await nino.setViewportSize({ width: 1280, height: 420 });
  const debris = nino.getByTestId("group-Uncertain").getByTestId("finding").filter({ hasText: "Debris pile" });
  await underPhotos.filter({ hasText: "Wall crack" }).getByRole("button").scrollIntoViewIfNeeded();
  await expect(debris).not.toBeInViewport();
  await underPhotos.filter({ hasText: "Debris pile" }).getByRole("button").click();
  await expect(debris).toBeInViewport();
  await expect(debris).toHaveClass(/selected/);
  await nino.setViewportSize({ width: 1280, height: 720 });
  await nino.getByTestId("flat-link").click();
  await expect(nino.getByTestId("history-groups")).toContainText(counts);

  // Late work: the certain one and the uncertain one apart.
  await nino.getByRole("link", { name: "Late work" }).first().click();
  await expect(nino.getByTestId("late-Deadline").getByTestId("late-row")).toContainText("Floor 2 / 2B / Bedroom");
  await expect(nino.getByTestId("late-Uncertain").getByTestId("late-row")).toContainText("only 1 photo of this room");

  // The building: only flats with Deadlines are highlighted.
  await nino.getByRole("link", { name: "Building" }).click();
  await expect(nino.getByTestId("floor-title")).toHaveText("Floor 1");
  await expect(nino.getByTestId("place-1A")).not.toHaveAttribute("data-highlighted");
  await nino.getByTestId("show-Deadline").click();
  await expect(nino.getByTestId("show-Deadline")).toHaveText("Deadlines: 1 flat");
  await expect(nino.getByTestId("floor-title")).toHaveText("Floor 2"); // the floor that has one
  await expect(nino.getByTestId("place-2B")).toHaveAttribute("data-highlighted", "true");
  await expect(nino.getByTestId("place-2A")).toHaveAttribute("data-highlighted", "false");
  await expect(nino.getByTestId("plan-label-2B")).toHaveText("2B · 1 deadline");
  await expect(nino.getByTestId("stack-Floor 1")).toContainText("0 of 2 flats");
  await expect(nino.getByTestId("stack-Floor 2")).toContainText("1 of 2 flats");
  await expect(nino.getByTestId("open-2B")).toHaveText("1 issue · 1 deadline · 1 uncertain"); // the debris was rejected
  await expect(nino.getByTestId("flat-2A")).toHaveCount(0);
  await nino.getByTestId("show-all").click();
  await expect(nino.getByTestId("flat-2A")).toBeVisible();

  // The next day the blocks are finished and there is a new cable; the Bathroom was not photographed.
  const next = await send("groups-2-bedroom.jpg", "GOPR0004.JPG", "Bedroom");
  await alice.goto(`/projects/${projectId}/drafts/${next.visitId}`);
  const since = (g: string) => alice.getByTestId("comparison-panel").getByTestId(`changes-${g}`);
  await expect(since("Issue").getByTestId("change-counts")).toHaveText("New 1 · Still open 1 · Resolved 0", { timeout: 60_000 });
  await expect(since("Issue").getByTestId("state-New")).toContainText("Exposed cable");
  await expect(since("Issue").getByTestId("state-Open")).toContainText("Wall crack");
  await expect(since("Deadline").getByTestId("state-Resolved")).toContainText("Done, 32 days late");
  await expect(since("Uncertain").getByTestId("state-Open")).toContainText("Blocks");
  await expect(since("Uncertain").getByTestId("change-counts")).toHaveText("New 0 · Still open 1 · Resolved 0");
});

async function expectUncertain(list: ReturnType<Page["getByTestId"]>) {
  await expect(list.getByTestId("finding")).toHaveCount(2);
  const late = list.getByTestId("finding").filter({ hasText: "Blocks" });
  await expect(late.getByTestId("uncertain-reason")).toHaveText("Why uncertain: only 1 photo of this room");
  await expect(late.getByTestId("kind")).toHaveText("Overdue");
  const debris = list.getByTestId("finding").filter({ hasText: "Debris pile" });
  await expect(debris.getByTestId("uncertain-reason")).toHaveText("Why uncertain: the AI is not sure");
  await expect(debris.getByTestId("kind")).toHaveText("Issue");
  expect(await debris.innerText()).toMatch(/^Why uncertain/);
}
