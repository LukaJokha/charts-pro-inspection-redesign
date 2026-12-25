/**
 * MOB-01 GoPro capture with the fake GoPro (Jest part).
 * The fake implements IGoProCamera: it answers pairing and connection, adds a
 * fixture JPEG to its card on the shutter command, and serves the file like the real camera.
 */
import { CaptureSession, type CaptureLocation } from "../src/core/captureSession";
import { GoProController } from "../src/core/goproController";
import { UploadQueue } from "../src/core/uploadQueue";
import { FakeGoProCamera } from "../src/gopro/FakeGoProCamera";
import { diskFixtures, FakeNetwork, FakePermissions, FakeServer, MemoryFiles, MemoryKv, sha256 } from "./helpers";

const flat2b: CaptureLocation = { projectId: "p1", floorId: "f2", floorName: "Floor 2", flatId: "flat-2b", flatName: "2B" };

function phone(online = true) {
  const files = new MemoryFiles();
  const kv = new MemoryKv();
  const network = new FakeNetwork(online);
  const server = new FakeServer(files);
  const queue = new UploadQueue(kv, files, server, network, { retryDelayMs: 10 });
  const camera = new FakeGoProCamera(diskFixtures, files);
  const permissions = new FakePermissions();
  const controller = new GoProController(camera, permissions, kv);
  return { files, kv, network, server, queue, camera, permissions, controller };
}

async function pairAndConnect(p: ReturnType<typeof phone>) {
  await p.controller.init();
  await p.controller.scan();
  expect(p.controller.state.devices).toHaveLength(1);
  await p.controller.pair(p.controller.state.devices[0]);
  expect(p.controller.state.paired?.serial).toBe("C3501325471234");
  expect(await p.controller.connect()).toBe(true);
  expect(p.controller.state.phase).toBe("connected");
  const session = new CaptureSession(p.camera, p.files, p.queue, flat2b, p.controller.state.paired!, { retryDelayMs: 1, pollMs: 1 });
  await session.start();
  return session;
}

/** Two shots with the app's button and one with the camera's own button. */
async function takeThree(session: CaptureSession, camera: FakeGoProCamera) {
  expect(await session.shutter()).toHaveLength(1);
  expect(await session.shutter()).toHaveLength(1);
  camera.pressCameraButton();
  expect(await session.sync()).toHaveLength(1);
}

describe("MOB-01 GoPro capture with the fake GoPro", () => {
  it("downloads exactly the three photos taken in this session, not the older files on the card", async () => {
    const p = phone();
    await p.queue.start();
    const session = await pairAndConnect(p);
    const older = [...p.camera.cardPaths];
    expect(older).toHaveLength(2);

    await takeThree(session, p.camera);
    // Syncing again finds nothing new.
    expect(await session.sync()).toHaveLength(0);

    const items = p.queue.list();
    expect(items).toHaveLength(3);
    expect(items.map((i) => i.goProFileName)).toEqual(["100GOPRO/GOPR0003.JPG", "100GOPRO/GOPR0004.JPG", "100GOPRO/GOPR0005.JPG"]);
    for (const path of older) expect(items.some((i) => i.goProFileName === path)).toBe(false);
    expect(items.every((i) => i.status === "captured")).toBe(true);
    expect(items.every((i) => i.floorName === "Floor 2" && i.flatName === "2B")).toBe(true);
    expect(p.camera.log.filter((l) => l.startsWith("download"))).toHaveLength(3);
    // Nothing uploads before "Done".
    expect(p.server.requests).toHaveLength(0);
  });

  it("keeps each file byte-identical to what the camera served and sends its SHA-256 in the upload request", async () => {
    const p = phone();
    await p.queue.start();
    const session = await pairAndConnect(p);
    await takeThree(session, p.camera);
    for (const item of p.queue.list()) {
      const served = p.camera.served.get(item.goProFileName)!;
      const saved = await p.files.read(item.localPath);
      expect(Buffer.from(saved).equals(Buffer.from(served))).toBe(true);
      expect(item.sha256).toBe(sha256(served));
      expect(item.cameraModel).toBe("HERO12 Black");
      expect(item.cameraSerial).toBe("C3501325471234");
    }
    await session.done();
    await p.queue.whenIdle();
    expect(p.server.requests).toHaveLength(3);
    for (const r of p.server.requests) expect(r.sha256).toBe(sha256(r.bytes));
  });

  it("waits without network, survives an app restart, then uploads each photo once and removes it from the phone", async () => {
    const p = phone(false); // network cut before "Done"
    await p.queue.start();
    const session = await pairAndConnect(p);
    await takeThree(session, p.camera);
    await session.done();
    expect(p.camera.connected).toBe(false); // left the camera's Wi-Fi
    await p.queue.whenIdle();
    expect(p.queue.list().map((i) => i.status)).toEqual(["waiting", "waiting", "waiting"]);
    expect(p.server.requests).toHaveLength(0);
    expect(p.files.photoFiles).toHaveLength(3);
    p.queue.stop();

    // The app is closed and opened again: a new queue reads the same storage. Then the network returns.
    const network = new FakeNetwork(false);
    const restarted = new UploadQueue(p.kv, p.files, p.server, network, { retryDelayMs: 10 });
    await restarted.start();
    expect(restarted.list().map((i) => i.status)).toEqual(["waiting", "waiting", "waiting"]);
    network.set(true);
    await restarted.whenIdle();

    expect(restarted.list().map((i) => i.status)).toEqual(["uploaded", "uploaded", "uploaded"]);
    expect(p.server.requests).toHaveLength(3); // once each
    expect(p.server.photos.size).toBe(3); // three photos in the Flat 2B visit
    expect([...p.server.photos.values()].every((r) => r.flatId === "flat-2b")).toBe(true);
    expect(p.files.photoFiles).toHaveLength(0); // removed from the phone
    // The photos stay on the GoPro's card.
    expect(p.camera.cardPaths).toHaveLength(5);
    restarted.stop();
  });

  it("retries when the Wi-Fi drops during a download and saves the photo once, complete", async () => {
    const p = phone();
    await p.queue.start();
    const session = await pairAndConnect(p);
    p.camera.dropWifiDuringNextDownload();
    const added = await session.shutter();
    expect(added).toHaveLength(1);
    expect(p.camera.log).toContain("rejoin-wifi");
    expect(p.camera.log.filter((l) => l.startsWith("download"))).toHaveLength(2);
    expect(p.queue.list()).toHaveLength(1);
    const item = p.queue.list()[0];
    const served = p.camera.served.get(item.goProFileName)!;
    expect(Buffer.from(await p.files.read(item.localPath)).equals(Buffer.from(served))).toBe(true);
    expect([...p.files.data.keys()].filter((k) => k.endsWith(".part"))).toHaveLength(0);
    expect(p.files.photoFiles).toHaveLength(1);
  });

  it("reports the camera switching off during a download and recovers once it is back", async () => {
    const p = phone();
    await p.queue.start();
    const session = await pairAndConnect(p);
    p.camera.dropWifiDuringNextDownload(3); // every attempt fails: the camera is off
    await expect(session.shutter()).rejects.toMatchObject({ code: "connection-lost" });
    expect(p.queue.list()).toHaveLength(0); // nothing half-saved is listed
    p.controller.report(session.lastError);
    expect(p.controller.state.error?.title).toBe("Connection to the GoPro lost");
    // The camera is back on: the next sync picks the photo up.
    await p.camera.reconnectWifi();
    expect(await session.sync()).toHaveLength(1);
  });

  it("lets the employee delete a downloaded photo before upload; it stays on the card and is not downloaded again", async () => {
    const p = phone();
    await p.queue.start();
    const session = await pairAndConnect(p);
    const [first] = await session.shutter();
    await session.shutter();
    expect(await session.removePhoto(first.id)).toBe(true);
    expect(await session.sync()).toHaveLength(0);
    expect(p.camera.cardPaths).toContain(first.goProFileName);
    await session.done();
    await p.queue.whenIdle();
    expect(p.server.requests).toHaveLength(1);
  });

  it("explains a refused Bluetooth permission and offers the phone's settings", async () => {
    const p = phone();
    p.permissions.results.bluetooth = "blocked";
    await p.controller.init();
    await p.controller.scan();
    const err = p.controller.state.error!;
    expect(err.code).toBe("bluetooth-permission");
    expect(err.message).toMatch(/Bluetooth/);
    expect(err.canOpenSettings).toBe(true);
    p.controller.openSettings();
    expect(p.permissions.settingsOpened).toBe(1);
    expect(p.camera.log).not.toContain("pair");
  });

  it("says so when no GoPro is found and lets the employee retry", async () => {
    const p = phone();
    p.camera.awake = false;
    await p.controller.init();
    await p.controller.scan();
    expect(p.controller.state.error?.code).toBe("not-found");
    expect(p.controller.state.error?.canRetry).toBe(true);
    p.camera.awake = true;
    await p.controller.scan();
    expect(p.controller.state.error).toBeNull();
    expect(p.controller.state.devices).toHaveLength(1);
  });

  it("remembers the paired camera after the app restarts", async () => {
    const p = phone();
    await p.controller.init();
    await p.controller.scan();
    await p.controller.pair(p.controller.state.devices[0]);
    const again = new GoProController(p.camera, p.permissions, p.kv);
    await again.init();
    expect(again.state.paired).toMatchObject({ model: "HERO12 Black", serial: "C3501325471234" });
  });

  it("marks a photo refused by the server as Failed (retry) with the server's reason", async () => {
    const p = phone();
    const queue = new UploadQueue(p.kv, p.files, { upload: async () => ({ kind: "rejected", status: 409, message: "This visit is already submitted." }) }, p.network);
    await queue.start();
    const session = new CaptureSession(p.camera, p.files, queue, flat2b, { deviceId: "x", name: "x", model: "HERO12 Black", modelNumber: 62, serial: "s" }, { pollMs: 1 });
    await p.camera.connect({ deviceId: "x", name: "x", model: "m", modelNumber: 62, serial: "s" });
    await session.start();
    await session.shutter();
    await session.done();
    await queue.whenIdle();
    expect(queue.list()[0]).toMatchObject({ status: "failed", error: "This visit is already submitted." });
    expect(p.files.photoFiles).toHaveLength(1); // kept on the phone until the employee decides
  });
});

describe("capture and queue recovery", () => {
  it("checks the card before Done and survives a transient queue storage error", async () => {
    const p = phone(false);
    await p.queue.start();
    const session = await pairAndConnect(p);
    jest.spyOn(p.kv, "set").mockRejectedValueOnce(new Error("storage unavailable"));
    p.camera.pressCameraButton();
    await session.done();
    expect(p.queue.list().map(i => i.status)).toEqual(["waiting"]);
    expect(p.files.photoFiles).toHaveLength(1);
  });

  it("keeps a good file after a bad one and leaves the session open to recover", async () => {
    const p = phone(false);
    await p.queue.start();
    const session = await pairAndConnect(p);
    const bad = p.camera.pressCameraButton();
    const good = p.camera.pressCameraButton();
    const original = p.camera.download.bind(p.camera);
    const spy = jest.spyOn(p.camera, "download").mockImplementation((file,path) =>
      file.path === bad.path ? Promise.reject(new Error("bad file")) : original(file,path));
    await expect(session.done()).rejects.toThrow();
    expect(p.queue.list().map(i => i.goProFileName)).toEqual([good.path]);
    spy.mockRestore();
    await session.done();
    expect(p.queue.list()).toHaveLength(2);
  });

  it("defers a failing item, and retries disk cleanup after restart without resending", async () => {
    const p = phone(true);
    await p.queue.start();
    const session = await pairAndConnect(p);
    await takeThree(session,p.camera);
    jest.spyOn(p.server, "upload").mockResolvedValueOnce({kind:"retry",message:"busy"});
    jest.spyOn(p.files, "delete").mockRejectedValueOnce(new Error("busy"));
    await session.done();
    await p.queue.whenIdle();
    p.queue.stop();
    expect(p.queue.list().map(i => i.status)).toEqual(["waiting","uploaded","uploaded"]);
    expect(p.files.photoFiles).toHaveLength(2);
    const q = new UploadQueue(p.kv,p.files,p.server,p.network);
    await q.start();
    expect(p.files.photoFiles).toHaveLength(0);
    expect(p.server.requests).toHaveLength(3);
    q.stop();
  });

  const queued = (id: string, bytes: Uint8Array) => ({
    id, projectId: "p1", floorId: "f2", floorName: "Floor 2", flatId: "flat-2b", flatName: "2B", localPath: `mem://photos/${id}.jpg`,
    sha256: sha256(bytes), sizeBytes: bytes.length, goProFileName: `100GOPRO/${id}.JPG`, cameraModel: "HERO13 Black", cameraSerial: "C1", downloadedAt: 0,
  });

  it("protects saved photos after a read failure and resumes on retry, including network changes", async () => {
    const p = phone(false);
    await p.queue.start();
    const bytes = new Uint8Array([1, 2, 3]);
    const old = queued("old", bytes);
    await p.files.write(old.localPath, bytes);
    await p.queue.add(old);
    await p.queue.release([old.id]);
    p.queue.stop();
    const saved = new Map(p.kv.data);
    const q = new UploadQueue(p.kv, p.files, p.server, p.network);
    jest.spyOn(p.kv, "get").mockRejectedValueOnce(new Error("storage unavailable"));
    await expect(q.start()).rejects.toThrow("storage unavailable");
    await expect(q.add(queued("new", bytes))).rejects.toThrow("not been loaded");
    await expect(q.release([])).rejects.toThrow("not been loaded");
    expect(p.kv.data).toEqual(saved);
    await q.load();
    await q.start();
    expect(q.list().map(i => i.id)).toEqual(["old"]);
    p.network.set(true);
    await q.whenIdle();
    q.stop();
    expect(q.list()[0].status).toBe("uploaded");
    expect(p.server.photos.size).toBe(1);
  });

  it.each(["", "{", "null", "[{}]"])("never overwrites damaged saved data %j", async raw => {
    const p = phone(true);
    jest.spyOn(p.kv, "get").mockResolvedValue(raw);
    await expect(p.queue.load()).rejects.toThrow();
    await expect(p.queue.add(queued("new", new Uint8Array([1])))).rejects.toThrow();
    expect(p.kv.data.size).toBe(0);
  });

  it("uploads a deferred photo by itself when the retry timer fires while other photos are still uploading", async () => {
    const p = phone(true);
    let calls = 0;
    const slow = { upload: async (item: Parameters<FakeServer["upload"]>[0]) => {
      if (++calls === 1) return { kind: "retry" as const, message: "busy" };
      await new Promise(r => setTimeout(r, 40)); // longer than the retry delay of 10 ms
      return p.server.upload(item);
    } };
    const q = new UploadQueue(p.kv, p.files, slow, p.network, { retryDelayMs: 10 });
    await q.start();
    for (const id of ["a", "b"]) {
      const bytes = new Uint8Array([id.charCodeAt(0), 2, 3]);
      await p.files.write(`mem://photos/${id}.jpg`, bytes);
      await q.add(queued(id, bytes));
    }
    await q.release(["a", "b"]);
    await new Promise(r => setTimeout(r, 150));
    await q.whenIdle();
    q.stop();
    expect(q.list().map(i => i.status)).toEqual(["uploaded", "uploaded"]);
  });

  it("never uploads a photo whose file changed on the phone after it was hashed", async () => {
    const p = phone(true);
    const q = new UploadQueue(p.kv, p.files, p.server, p.network, { retryDelayMs: 10 });
    await q.start();
    const bytes = new Uint8Array([1, 2, 3]);
    const item = queued("a", bytes);
    await p.files.write(item.localPath, new Uint8Array([9, 9, 9])); // damaged on disk
    await q.add(item);
    await q.release(["a"]);
    await q.whenIdle();
    q.stop();
    expect(q.list()[0]).toMatchObject({ status: "failed", sha256: item.sha256 });
    expect(p.server.photos.size).toBe(0);
    expect(p.files.photoFiles).toHaveLength(1); // still on the phone
  });
});
