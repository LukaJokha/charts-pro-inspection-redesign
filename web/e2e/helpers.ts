import { createHash } from "node:crypto";
import { readFileSync } from "node:fs";
import { fileURLToPath } from "node:url";
import path from "node:path";
import { expect, type APIRequestContext, type Page } from "@playwright/test";

export const PASSWORD = process.env.SEED_PASSWORD ?? "Inspect-2026!";
export const users = {
  nino: "nino@demo.test",
  alice: "alice@demo.test",
  giorgi: "giorgi@demo.test",
};

const here = path.dirname(fileURLToPath(import.meta.url));
export const fixturePath = (name: string) => path.resolve(here, "../../fixtures", name);

export async function signInUi(page: Page, email: string) {
  await page.goto("/login");
  await page.getByLabel("Email").fill(email);
  await page.getByLabel("Password").fill(PASSWORD);
  await page.getByRole("button", { name: "Sign in" }).click();
  await expect(page.getByRole("heading", { name: "Projects", exact: true })).toBeVisible();
}

/** Bearer sign-in, as the mobile app does. */
export async function bearer(request: APIRequestContext, email: string): Promise<string> {
  const res = await request.post("/api/v1/auth/login", { data: { email, password: PASSWORD } });
  expect(res.status(), await res.text()).toBe(200);
  return (await res.json()).accessToken as string;
}

export async function getJson<T>(request: APIRequestContext, token: string, url: string): Promise<T> {
  const res = await request.get(url, { headers: { Authorization: `Bearer ${token}` } });
  expect(res.status(), `${url}: ${await res.text()}`).toBe(200);
  return (await res.json()) as T;
}

export async function findFlat(request: APIRequestContext, token: string, projectId: string, floor: string, flat: string) {
  const p = await getJson<{ floors: { name: string; flats: { id: string; name: string }[] }[] }>(request, token, `/api/v1/projects/${projectId}`);
  const f = p.floors.find((x) => x.name === floor)?.flats.find((x) => x.name === flat);
  if (!f) throw new Error(`${floor} / ${flat} not found`);
  return f.id;
}

/** A new project of Nino's with the test building published and Alice in it. Returns flat 2B and its rooms, for photos. */
export async function siteWithDrawing(request: APIRequestContext, name: string) {
  const token = await bearer(request, users.nino);
  const asNino = { headers: { Authorization: `Bearer ${token}` } };
  const project = (await (await request.post("/api/v1/projects", { ...asNino, data: { name: `${name} ${Date.now().toString(36)}` } })).json()) as { id: string };
  const base = `/api/v1/projects/${project.id}`;
  const alice = (await getJson<{ id: string; email: string }[]>(request, token, "/api/v1/users")).find((u) => u.email === users.alice)!;
  await request.post(`${base}/members`, { ...asNino, data: { userId: alice.id, role: "Employee" } });
  const file = { name: "b.dwg", mimeType: "application/octet-stream", buffer: readFileSync(fixturePath("test-building.dwg")) };
  let drawing: { id: string; status: string } = await (await request.post(`${base}/drawings`, { ...asNino, multipart: { file } })).json();
  await expect.poll(async () => (drawing = await getJson<{ id: string; status: string }>(request, token, `${base}/drawings/${drawing.id}`)).status, { timeout: 60_000 }).toBe("ReadyForReview");
  const { version } = await getJson<{ version: number }>(request, token, `${base}/drawings/${drawing.id}/review`);
  expect((await request.post(`${base}/drawings/${drawing.id}/publish`, { ...asNino, data: { version } })).status()).toBe(200);

  const aliceToken = await bearer(request, users.alice);
  const building = await getJson<{ floors: { id: string; name: string }[] }>(request, aliceToken, `${base}/building`);
  const plan = await getJson<{ flats: { id: string; name: string }[]; rooms: { id: string; name: string }[] }>(request, aliceToken, `${base}/floors/${building.floors.find((f) => f.name === "Floor 2")!.id}/plan`);
  return {
    projectId: project.id,
    base,
    asNino,
    aliceToken,
    flat2b: plan.flats.find((f) => f.name === "2B")!.id,
    room: (n: string) => plan.rooms.find((r) => r.name === n)!.id,
  };
}

/**
 * "Alice takes a photo with the GoPro": the same multipart request the mobile app
 * sends after downloading from the camera — bytes, the phone's SHA-256, the flat
 * (and room), camera model and serial, and the GoPro file name.
 */
export async function uploadAsPhone(request: APIRequestContext, token: string, projectId: string, flatId: string, fixture: string, goProFileName: string, roomId?: string) {
  const buffer = readFileSync(fixturePath(fixture));
  const sha256 = createHash("sha256").update(buffer).digest("hex");
  const res = await request.post(`/api/v1/projects/${projectId}/photos`, {
    headers: { Authorization: `Bearer ${token}` },
    multipart: {
      file: { name: path.basename(goProFileName), mimeType: "image/jpeg", buffer },
      sha256,
      flatId,
      ...(roomId ? { roomId } : {}),
      cameraModel: "HERO12 Black",
      cameraSerial: "C3501325471234",
      goProFileName,
    },
  });
  expect(res.status(), await res.text()).toBe(201);
  return { ...(await res.json()), sha256 } as { id: string; visitId: string; sha256: string };
}
