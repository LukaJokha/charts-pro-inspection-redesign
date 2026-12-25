import type { FileStore } from "../core/files";
import { GoProError, type ConnectStep, type GoProDevice, type IGoProCamera, type MediaFile, type PairedCamera } from "./types";

/** Supplies fixture JPEG bytes: from disk in Jest, from bundled assets in the app. */
export interface FixtureSource {
  load(name: string): Promise<Uint8Array>;
}

export interface FakeGoProOptions {
  /** Files already on the card before the session starts; they must never be downloaded. */
  olderFiles?: string[];
  /** Fixtures returned by successive shots (app button or camera button). */
  shots?: string[];
  /** Simulated delay per step, ms. */
  latencyMs?: number;
}

export const FAKE_SERIAL = "C3501325471234";
export const FAKE_MODEL = "HERO12 Black";

interface CardFile {
  file: MediaFile;
  fixture: string;
}

/**
 * Fake GoPro for Jest and Maestro. It answers pairing and connection, adds a
 * fixture JPEG to its card when the shutter command arrives (or when the
 * "camera button" is pressed), and serves files like the real camera.
 */
export class FakeGoProCamera implements IGoProCamera {
  readonly isFake = true;
  private card: CardFile[] = [];
  private nextNumber = 1;
  private shotIndex = 0;
  private bluetooth = false;
  private wifi = false;
  private dropNext = 0;
  /** Every byte array served, by card path: lets tests check downloads are byte-identical. */
  readonly served = new Map<string, Uint8Array>();
  readonly log: string[] = [];
  /** When false, scans find nothing (camera off or not in pairing mode). */
  awake = true;

  constructor(
    private readonly fixtures: FixtureSource,
    private readonly files: FileStore,
    private readonly options: FakeGoProOptions = {},
  ) {
    for (const fixture of options.olderFiles ?? ["older-1.jpg", "older-2.jpg"]) this.addToCard(fixture);
  }

  get connected() {
    return this.bluetooth && this.wifi;
  }

  private async delay() {
    const ms = this.options.latencyMs ?? 0;
    if (ms > 0) await new Promise((r) => setTimeout(r, ms));
  }

  private addToCard(fixture: string): CardFile {
    const name = `GOPR${String(this.nextNumber++).padStart(4, "0")}.JPG`;
    const entry = { file: { path: `100GOPRO/${name}`, createdAt: Math.floor(Date.now() / 1000) }, fixture };
    this.card.push(entry);
    return entry;
  }

  /** Card contents, including files that existed before the session. */
  get cardPaths() {
    return this.card.map((c) => c.file.path);
  }

  async scan(_timeoutMs: number, onFound?: (d: GoProDevice) => void): Promise<GoProDevice[]> {
    await this.delay();
    if (!this.awake) throw new GoProError("not-found");
    const d = { id: "fake-gopro-1", name: "GoPro 1234 (fake)" };
    onFound?.(d);
    return [d];
  }

  async pair(device: GoProDevice): Promise<PairedCamera> {
    await this.delay();
    this.log.push("pair");
    return { deviceId: device.id, name: device.name, model: FAKE_MODEL, modelNumber: 62, serial: FAKE_SERIAL, firmware: "H23.01.02.32.00" };
  }

  async connect(_camera: PairedCamera, onStep?: (s: ConnectStep) => void): Promise<void> {
    if (!this.awake) throw new GoProError("asleep");
    for (const step of ["bluetooth", "set-clock", "photo-preset", "wifi-on", "wifi-credentials", "join-wifi", "check-http"] as ConnectStep[]) {
      onStep?.(step);
      this.log.push(step);
      await this.delay();
    }
    this.bluetooth = true;
    this.wifi = true;
    onStep?.("ready");
  }

  async shutter(): Promise<void> {
    if (!this.bluetooth) throw new GoProError("not-connected");
    this.log.push("shutter");
    await this.delay();
    this.takeShot();
  }

  /** The GoPro's own shutter button: the camera adds a photo without any command from the app. */
  pressCameraButton(): MediaFile {
    this.log.push("camera-button");
    return this.takeShot().file;
  }

  private takeShot(): CardFile {
    const shots = this.options.shots ?? FAKE_SHOTS;
    const fixture = shots[this.shotIndex++ % shots.length];
    return this.addToCard(fixture);
  }

  /** The next download stops half way and the camera's Wi-Fi drops (phone left the network). */
  dropWifiDuringNextDownload(times = 1) {
    this.dropNext = times;
  }

  async listMedia(): Promise<MediaFile[]> {
    if (!this.wifi) throw new GoProError("connection-lost", "Not on the camera's Wi-Fi.");
    await this.delay();
    const out: MediaFile[] = [];
    for (const c of this.card) {
      const bytes = await this.bytesOf(c);
      out.push({ ...c.file, size: bytes.length });
    }
    return out;
  }

  private async bytesOf(c: CardFile) {
    let b = this.served.get(c.file.path);
    if (!b) {
      b = await this.fixtures.load(c.fixture);
      this.served.set(c.file.path, b);
    }
    return b;
  }

  async download(file: MediaFile, destinationPath: string): Promise<void> {
    if (!this.wifi) throw new GoProError("connection-lost", "Not on the camera's Wi-Fi.");
    const c = this.card.find((x) => x.file.path === file.path);
    if (!c) throw new GoProError("download-failed", `${file.path} is not on the card.`);
    const bytes = await this.bytesOf(c);
    this.log.push(`download ${file.path}`);
    await this.delay();
    if (this.dropNext > 0) {
      this.dropNext--;
      await this.files.write(destinationPath, bytes.slice(0, Math.floor(bytes.length / 2)));
      this.wifi = false;
      throw new GoProError("connection-lost", "The phone left the camera's Wi-Fi during the download.");
    }
    await this.files.write(destinationPath, bytes);
  }

  async reconnectWifi(): Promise<void> {
    if (!this.bluetooth) throw new GoProError("not-connected");
    this.log.push("rejoin-wifi");
    await this.delay();
    this.wifi = true;
  }

  /** The fake camera has no video to stream; the screen shows a placeholder instead. */
  async startPreview(): Promise<string | null> {
    return null;
  }

  async stopPreview(): Promise<void> {}

  async disconnect(): Promise<void> {
    this.log.push("disconnect");
    this.wifi = false;
    this.bluetooth = false;
  }
}

/** Shots taken on the same day for Flat 2B (INT-01 day 1 first). */
export const FAKE_SHOTS = ["day1-flat2b.jpg", "corridor.jpg", "broken.jpg"];
