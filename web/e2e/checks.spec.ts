import { expect, test } from "@playwright/test";
import { signInUi, siteWithDrawing, uploadAsPhone, users } from "./helpers";

/** The photos compared with the drawing: the supervisor chooses what is due, the employee decides about what was not seen. */
test("checks: planned, seen, missing, and installed since the last visit", async ({ browser, request }) => {
  const { projectId, base, asNino, aliceToken, flat2b, room } = await siteWithDrawing(request, "Checks");
  // A schedule must be published before photos; this one is not due for years, so it changes nothing here.
  expect((await request.post(`${base}/schedule/packages`, { ...asNino, data: { name: "Painting", trade: "painting", start: "2030", finish: "2030", wholeBuilding: true } })).status()).toBe(201);
  expect((await request.post(`${base}/schedule/publish`, asNino)).status()).toBe(200);

  // Nino says that AC units and heating pipes must be there by now.
  const nino = await (await browser.newContext()).newPage();
  await signInUi(nino, users.nino);
  await nino.goto(`/projects/${projectId}/setup`);
  await nino.getByTestId("checks-card").getByLabel(/AC unit/).check();
  await nino.getByTestId("checks-card").getByLabel(/Heating pipe/).check();
  await nino.getByTestId("checks-card").getByRole("button", { name: "Save" }).click();
  await expect(nino.getByTestId("checks-card").getByRole("button", { name: "Save" })).toBeDisabled();

  // Alice photographs the Bedroom (as the tablet sends it). One of the two planned AC units is in the photo.
  const photo = await uploadAsPhone(request, aliceToken, projectId, flat2b, "day1-flat2b.jpg", "100GOPRO/GOPR0001.JPG", room("Bedroom"));

  const page = await (await browser.newContext()).newPage();
  await signInUi(page, users.alice);
  await page.goto(`/projects/${projectId}/drafts/${photo.visitId}`);
  const panel = page.getByTestId("drawing-check");
  await expect(panel.getByTestId("check-AC unit")).toContainText("1 of 2 seen");
  await expect(panel.getByTestId("check-Heating pipe").first()).toBeVisible();
  await expect(panel.locator('[data-status="NotChecked"]')).toContainText("no photos from inside"); // the Bathroom
  await expect(panel.getByTestId("not-in-drawing")).toContainText("Radiator");
  await expect(page.getByTestId("blockers")).toContainText("3 finding(s) still waiting for approval or rejection: Issues 2, Uncertain 1.");
  await expect(panel.getByTestId("check-AC unit")).toContainText("Finding 3, in Uncertain."); // one photo of the Bedroom
  await page.getByTestId("tab-Uncertain").click();
  await expect(page.getByTestId("finding").getByTestId("uncertain-reason")).toHaveText("Why uncertain: only 1 photo of this room");
  await expect(page.getByTestId("finding").getByTestId("kind")).toHaveText("Missing");
  await page.getByTestId("finding").getByRole("button", { name: "Really missing" }).click();
  await expect(panel.getByTestId("check-AC unit")).toContainText("1 of 2 seen, missing");
  await page.getByTestId("tab-Issue").click();
  await page.getByTestId("approve-all").click();
  await page.getByRole("button", { name: /^Approve \d+$/ }).click();
  await page.getByTestId("submit").click();
  await page.getByRole("button", { name: "Submit (final)" }).click();
  await expect(page.getByTestId("report-status")).toHaveText("Submitted (final)");
  await expect(page.getByTestId("drawing-check").getByTestId("check-AC unit")).toContainText("missing");
  await expect(page.getByTestId("group-Uncertain").getByTestId("finding").getByTestId("decision")).toHaveText("Approved: really missing");

  // Nino sees the open item on the building's plan.
  await nino.goto(`/projects/${projectId}/flats`);
  await nino.getByTestId("stack-Floor 2").click();
  await expect(nino.getByTestId("plan-label-2B")).toContainText("1 missing");
});
