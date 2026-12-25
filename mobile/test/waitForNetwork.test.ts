import { waitForNetwork } from "../src/gopro/waitForNetwork";

/** Fake clock: sleep advances time instantly. */
function clock() {
  let t = 0;
  return { now: () => t, sleep: async (ms: number) => void (t += ms) };
}

test("returns as soon as the camera's network appears", async () => {
  const c = clock();
  const scans = [["Home"], null, ["Home", "GP24765050"]];
  let calls = 0;
  const found = await waitForNetwork({ ssid: "GP24765050", scan: async () => scans[calls++] ?? [], timeoutMs: 25_000, intervalMs: 3_000, ...c });
  expect(found).toBe(true);
  expect(calls).toBe(3);
  expect(c.now()).toBe(6_000);
});

test("gives up after the timeout when the network never appears", async () => {
  const c = clock();
  let calls = 0;
  const found = await waitForNetwork({ ssid: "GP24765050", scan: async () => (calls++, ["Home"]), timeoutMs: 25_000, intervalMs: 3_000, ...c });
  expect(found).toBe(false);
  expect(c.now()).toBeLessThanOrEqual(25_000);
  expect(calls).toBe(9);
});

test("rethrows errors from scan (e.g. Location turned off)", async () => {
  const c = clock();
  await expect(
    waitForNetwork({ ssid: "GP1", scan: async () => { throw new Error("location-off"); }, timeoutMs: 10_000, intervalMs: 1_000, ...c }),
  ).rejects.toThrow("location-off");
});
