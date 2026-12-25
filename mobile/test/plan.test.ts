import { applyGesture, fitView, gesture, toMetres, toScreen } from "../src/core/planGesture";
import { CaptureSession, locationText, type CaptureLocation } from "../src/core/captureSession";
import { UploadQueue } from "../src/core/uploadQueue";
import { FakeGoProCamera } from "../src/gopro/FakeGoProCamera";
import { FakeNetwork, FakeServer, MemoryFiles, MemoryKv, diskFixtures } from "./helpers";

const screen = { width: 400, height: 800 };
const limits = { min: 0.1, max: 30 };

describe("floor plan gestures", () => {
  it("fits the plan in the middle of the screen", () => {
    const v = fitView({ x: 0, y: 0, width: 40, height: 20 }, screen);
    expect(v).toEqual({ x: 0, y: -30, width: 40, height: 80 });
    expect(toScreen(v, screen, { x: 20, y: 10 })).toEqual({ x: 200, y: 400 });
  });
  it("keeps what is under the fingers under the fingers, for a drag and a pinch", () => {
    const v = fitView({ x: 0, y: 0, width: 40, height: 20 }, screen);
    const drag = gesture([{ x: 100, y: 100 }], [{ x: 160, y: 90 }], screen, limits);
    const under = toMetres(v, screen, { x: 100, y: 100 });
    const after = toMetres(applyGesture(v, drag, screen), screen, { x: 160, y: 90 });
    expect(after.x).toBeCloseTo(under.x);
    expect(after.y).toBeCloseTo(under.y);

    const from = [{ x: 100, y: 300 }, { x: 200, y: 300 }];
    const to = [{ x: 50, y: 400 }, { x: 250, y: 400 }];
    const pinch = gesture(from, to, screen, limits);
    expect(pinch.scale).toBe(2);
    const zoomed = applyGesture(v, pinch, screen);
    expect(zoomed.width).toBe(20);
    for (const i of [0, 1]) {
      expect(toMetres(zoomed, screen, to[i]!).x).toBeCloseTo(toMetres(v, screen, from[i]!).x);
      expect(toMetres(zoomed, screen, to[i]!).y).toBeCloseTo(toMetres(v, screen, from[i]!).y);
    }
  });
  it("does not zoom past the limits", () => {
    expect(gesture([{ x: 0, y: 0 }, { x: 1, y: 0 }], [{ x: 0, y: 0 }, { x: 400, y: 0 }], screen, limits).scale).toBe(30);
  });
});

describe("photos per room", () => {
  const where: CaptureLocation = { projectId: "p", floorId: "f2", floorName: "Floor 2", flatId: "2b", flatName: "2B", roomId: "bed", roomName: "Bedroom" };

  it("files each photo under the room it was taken in, also photos not downloaded yet when the room changes", async () => {
    const files = new MemoryFiles();
    const queue = new UploadQueue(new MemoryKv(), files, new FakeServer(files), new FakeNetwork(false));
    await queue.start();
    const camera = new FakeGoProCamera(diskFixtures, files, { latencyMs: 0 });
    const [device] = await camera.scan(10);
    const paired = await camera.pair(device!);
    await camera.connect(paired);
    const session = new CaptureSession(camera, files, queue, where, paired, { pollMs: 1, retryDelayMs: 1 });
    await session.start();
    expect(locationText(session.location)).toBe("Floor 2 / 2B / Bedroom");

    await session.shutter();
    camera.pressCameraButton(); // taken in the Bedroom, still only on the card
    await session.setRoom({ roomId: "bath", roomName: "Bathroom" });
    await session.shutter();
    await session.setRoom({});
    expect(locationText(session.location)).toBe("Floor 2 / 2B / Whole flat");
    expect(queue.list().map((i) => i.roomName)).toEqual(["Bedroom", "Bedroom", "Bathroom"]);
  });

  it("keeps the old room when the camera does not answer", async () => {
    const files = new MemoryFiles();
    const queue = new UploadQueue(new MemoryKv(), files, new FakeServer(files), new FakeNetwork(false));
    const camera = { listMedia: async () => { throw new Error("gone"); } } as never;
    const session = new CaptureSession(camera, files, queue, where, { deviceId: "x", name: "x", model: "m", modelNumber: 62, serial: "s" });
    await expect(session.setRoom({ roomId: "bath", roomName: "Bathroom" })).rejects.toThrow("gone");
    expect(session.location.roomName).toBe("Bedroom");
    await session.setRoom({ roomId: "bath", roomName: "Bathroom" }, false); // not connected: nothing to fetch
    expect(session.location.roomName).toBe("Bathroom");
  });
});
