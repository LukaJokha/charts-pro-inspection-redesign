import { expect, test } from "@playwright/test";
import { fixturePath, signInUi, users } from "./helpers";

/** A supervisor uploads the building's drawing, checks it, publishes it, and an employee sees the building. */
test("DWG: upload, review, correct, publish, and open a flat from the plan", async ({ browser }) => {
  const nino = await (await browser.newContext()).newPage();
  await signInUi(nino, users.nino);
  const name = `Drawing ${Date.now().toString(36)}`;
  await nino.getByRole("textbox", { name: /project/i }).first().fill(name);
  await nino.getByRole("button", { name: /create project/i }).click();
  await expect(nino.getByTestId("project-name")).toHaveText(name);
  if (!(await nino.getByTestId("drawings").isVisible())) await nino.getByRole("link", { name: "Setup" }).click();

  // A wrong file is refused with a reason.
  await nino.getByLabel("Drawing file").setInputFiles(fixturePath("notes.pdf"));
  await expect(nino.getByTestId("drawings").getByRole("alert")).toContainText("not a DWG or DXF");

  await nino.getByLabel("Drawing file").setInputFiles(fixturePath("test-building.dwg"));
  await nino.getByTestId("drawing-1").getByRole("link", { name: "Review and publish" }).click();
  await expect(nino.getByTestId("drawing-status")).toHaveText("Ready for review");
  await expect(nino.getByTestId("flags")).toContainText("1 block name");
  await expect(nino.getByTestId("plan-label-1A")).toBeVisible();

  // Rename 1A to 1C by clicking it on the plan.
  await clickPlace(nino, "draft-plan", "1A");
  await nino.getByRole("textbox", { name: "Name of this flat" }).fill("1C");
  await nino.getByRole("button", { name: "Save name" }).click();
  await expect(nino.getByTestId("plan-label-1C")).toBeVisible();

  await nino.getByTestId("publish").click();
  await expect(nino.getByRole("dialog")).toContainText("2 floors and 4 flats");
  await nino.getByRole("dialog").getByRole("button", { name: "Publish" }).click();

  // The building: two floors, and the plan of the first one.
  await expect(nino.getByTestId("building-stack").getByRole("button")).toHaveCount(2);
  await nino.getByTestId("stack-Floor 2").click();
  await expect(nino.getByTestId("floor-title")).toHaveText("Floor 2");
  await expect(nino.getByTestId("plan-label-2B")).toBeVisible();
  await clickPlace(nino, "floor-plan", "2B");
  await expect(nino.getByTestId("flat-title")).toHaveText("Floor 2 / Flat 2B");
  await expect(nino.getByTestId("planned-work")).toContainText("Wall Mounted Air Conditioner");
  await expect(nino.getByTestId("planned-work")).toContainText("9.0 m"); // heating: 6 m in the Bedroom + 3 m in the Bathroom

  // Typing floors in by hand is gone once a drawing is published.
  await nino.getByRole("link", { name: "Setup" }).click();
  await expect(nino.getByText("come from drawing revision 1")).toBeVisible();
  await expect(nino.getByRole("button", { name: "Add floor" })).toHaveCount(0);
});

async function clickPlace(page: import("@playwright/test").Page, plan: string, name: string) {
  await page.getByTestId(plan).scrollIntoViewIfNeeded();
  const box = (await page.getByTestId(plan).getByTestId(`plan-label-${name}`).boundingBox())!;
  await page.mouse.click(box.x + box.width / 2, box.y + box.height / 2);
}
