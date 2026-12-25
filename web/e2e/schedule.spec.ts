import { createHash } from "node:crypto";
import { readFileSync } from "node:fs";
import { expect, test, type Page } from "@playwright/test";
import { fixturePath, signInUi, siteWithDrawing, users } from "./helpers";

/**
 * The work schedule: the supervisor builds it on the building and the plans, publishes it, and a visit of 1 May 2027
 * shows Blocks 31 days late, on the plan and in the list of late work.
 */
test("schedule: built on the building, gate for photos, late work pointed out", async ({ browser, request }) => {
  const { projectId, base, aliceToken, flat2b, room } = await siteWithDrawing(request, "Schedule");

  // Before the schedule: the employee is told, and the API refuses photos.
  const upload = (fixture: string) => {
    const buffer = readFileSync(fixturePath(fixture));
    return request.post(`${base}/photos`, {
      headers: { Authorization: `Bearer ${aliceToken}` },
      multipart: {
        file: { name: "GOPR0001.JPG", mimeType: "image/jpeg", buffer },
        sha256: createHash("sha256").update(buffer).digest("hex"),
        flatId: flat2b,
        roomId: room("Bedroom"),
        goProFileName: "100GOPRO/GOPR0001.JPG",
      },
    });
  };
  const refused = await upload("sched-2027-bedroom.jpg");
  expect(refused.status()).toBe(409);
  expect(await refused.text()).toContain("Schedule not ready yet");
  const employee = await (await browser.newContext()).newPage();
  await signInUi(employee, users.alice);
  await employee.goto(`/projects/${projectId}/drafts`);
  await expect(employee.getByTestId("schedule-not-ready")).toContainText("Schedule not ready yet");

  // Nino builds the schedule: the whole building, a floor clicked on the building, flats clicked on the plan.
  const nino = await (await browser.newContext()).newPage();
  // A crash in the editor (an effect returning a Promise) blanked the page after the first save: no script errors allowed.
  const pageErrors: string[] = [];
  nino.on("pageerror", (e) => pageErrors.push(e.message));
  await signInUi(nino, users.nino);
  await nino.goto(`/projects/${projectId}/schedule`);
  const add = async (name: string, trade: string, start: string, finish: string, scope: (p: Page) => Promise<void>, extra?: (p: Page) => Promise<void>) => {
    await nino.getByTestId("add-package").click();
    const editor = nino.getByTestId("package-editor");
    await editor.getByTestId("package-name").fill(name);
    await editor.getByTestId("package-trade").selectOption(trade);
    await editor.getByTestId("package-start").fill(start);
    await editor.getByTestId("package-finish").fill(finish);
    await scope(nino);
    if (extra) await extra(nino);
    await editor.getByTestId("save-package").click();
    await expect(nino.getByTestId(`package-row-${name}`)).toBeVisible();
  };
  await add("Monolith", "structure", "2025", "2026-06-30", (p) => p.getByTestId("whole-building").check());
  await add("Blocks", "masonry", "2026-07", "2027-03-31", (p) => p.getByTestId("scope-floor-Floor 2").click());
  await add(
    "Wiring",
    "electrical",
    "2028",
    "2028-06-30",
    async (p) => {
      await p.getByTestId("show-plan-Floor 2").click();
      await clickPlace(p, "scope-plan", "2A");
      await clickPlace(p, "scope-plan", "2B");
    },
    (p) => p.getByTestId("type-Socket").check(),
  );
  await expect(nino.getByTestId("package-row-Blocks")).toContainText("Floor 2");
  await expect(nino.getByTestId("package-row-Blocks")).toContainText("31 Mar 2027");
  await expect(nino.getByTestId("package-row-Wiring")).toContainText("flat 2A, flat 2B");
  await expect(nino.getByTestId("package-row-Wiring")).toContainText("Socket");
  expect(pageErrors).toEqual([]);
  await expect(nino.getByTestId("package-editor")).toHaveCount(0);
  await nino.getByTestId("publish-schedule").click();
  await nino.getByRole("dialog").getByRole("button", { name: "Publish" }).click();
  await expect(nino.getByText("Published: revision 1")).toBeVisible();
  await expect(nino.getByTestId("timeline").locator(".timeline-row:not(.timeline-head)")).toHaveCount(3);

  // 1 May 2027 (the photo's date): Blocks should be done, the photo shows them in progress.
  expect((await upload("sched-2027-bedroom.jpg")).status()).toBe(201);
  await employee.goto(`/projects/${projectId}/drafts`);
  await expect(employee.getByTestId("schedule-not-ready")).toHaveCount(0);
  await employee.getByTestId("draft-row").getByRole("link", { name: "Review" }).click();
  const panel = employee.getByTestId("schedule");
  await expect(panel.getByTestId("package-Blocks-Bedroom")).toHaveAttribute("data-result", "Late", { timeout: 60_000 });
  await expect(panel.getByTestId("package-Blocks-Bedroom").getByTestId("result")).toHaveText("Late, 31 days");
  await expect(panel.getByTestId("package-Wiring-Bedroom").getByTestId("result")).toHaveText("Not due yet");
  await expect(panel.getByTestId("package-Blocks-Bathroom").getByTestId("result")).toHaveText("Not checked");
  await expect(panel.getByTestId("late-marker")).toHaveCount(1);
  // One photo of the room: the late work is Uncertain, so it is decided on its own.
  await employee.getByTestId("tab-Uncertain").click();
  await expect(employee.getByTestId("finding")).toHaveCount(1);
  await expect(employee.getByTestId("finding").getByTestId("late-facts")).toHaveText("31 days late · due 31 Mar 2027");
  await expect(employee.getByTestId("approve-all")).toHaveCount(0);
  await employee.getByTestId("finding").getByRole("button", { name: "Approve" }).click();
  await employee.getByTestId("submit").click();
  await employee.getByRole("button", { name: "Submit (final)" }).click();
  await expect(employee.getByTestId("report-status")).toHaveText("Submitted (final)");

  // The supervisor: the late list, the building in red, the timeline coloured.
  await nino.getByRole("link", { name: "Late work" }).first().click();
  await expect(nino.getByTestId("late-Uncertain").getByTestId("late-row")).toHaveCount(1);
  await expect(nino.getByTestId("late-row")).toContainText("only 1 photo of this room");
  await expect(nino.getByTestId("late-row")).toContainText("31");
  await expect(nino.getByTestId("late-row")).toContainText("Floor 2 / 2B / Bedroom");
  await nino.getByTestId("filter-package").selectOption({ label: "Wiring" });
  await expect(nino.getByTestId("no-late-work")).toBeVisible();
  await nino.getByRole("link", { name: "Building" }).click();
  await nino.reload(); // the building was loaded a second before the submit; the site reuses data for 5 s
  await nino.getByTestId("stack-Floor 2").click();
  await expect(nino.getByTestId("plan-label-2B")).toContainText("1 late");
  await expect(nino.getByTestId("open-2B")).toHaveText("1 uncertain");
  await nino.getByRole("link", { name: "Schedule" }).click();
  await expect(nino.getByTestId("chip-Blocks-Floor 2")).toHaveAttribute("data-result", "Late");
});

async function clickPlace(page: Page, plan: string, name: string) {
  await page.getByTestId(plan).scrollIntoViewIfNeeded();
  const box = (await page.getByTestId(plan).getByTestId(`plan-label-${name}`).boundingBox())!;
  await page.mouse.click(box.x + box.width / 2, box.y + box.height / 2);
}
