import { GoProError, type IGoProCamera, type MediaFile, type PairedCamera } from "../gopro/types";
import type { FileStore } from "./files";
import type { QueueItem, UploadQueue } from "./uploadQueue";

export interface CaptureLocation {
  projectId: string;
  floorId: string;
  floorName: string;
  flatId: string;
  flatName: string;
  /** The room tapped on the plan. Missing = whole flat. */
  roomId?: string;
  roomName?: string;
}

/** "Floor 2 / 2B / Bedroom". */
export const locationText = (l: CaptureLocation) => `${l.floorName} / ${l.flatName} / ${l.roomName ?? "Whole flat"}`;

export interface CaptureSessionOptions {
  downloadAttempts?: number;
  retryDelayMs?: number;
  /** How long to wait for a new file to appear on the card after the shutter. */
  shotTimeoutMs?: number;
  pollMs?: number;
  newId?: () => string;
}

let counter = 0;
const defaultId = () => `${Date.now().toString(36)}-${(counter++).toString(36)}-${Math.random().toString(36).slice(2, 8)}`;
const sleep = (ms: number) => new Promise((r) => setTimeout(r, ms));

/**
 * One visit's capture: remembers what was on the card when it started, and
 * downloads only photos that are new since then, straight into private storage.
 * A photo is added to the list only after its full file is saved and its
 * SHA-256 computed.
 */
export class CaptureSession {
  private known = new Set<string>();
  private finishing: Promise<void> | null = null;
  private lock: Promise<unknown> = Promise.resolve();
  readonly itemIds: string[] = [];
  lastError: GoProError | null = null;

  constructor(
    private readonly camera: IGoProCamera,
    private readonly files: FileStore,
    private readonly queue: UploadQueue,
    location: CaptureLocation,
    readonly cameraInfo: PairedCamera,
    private readonly options: CaptureSessionOptions = {},
  ) {
    this.where = location;
  }

  private where: CaptureLocation;
  get location(): CaptureLocation {
    return this.where;
  }

  /**
   * Photos taken from now on belong to another room of the same flat. Photos that are already on the card were taken in
   * the old room, so they are fetched first; if that fails the room does not change.
   */
  setRoom(room: { roomId?: string; roomName?: string }, connected = true): Promise<void> {
    const run = this.lock.then(async () => {
      if (connected) await this.syncNow();
      this.where = { ...this.where, roomId: room.roomId, roomName: room.roomName };
    });
    this.lock = run.catch(() => undefined);
    return run;
  }

  /** Records the files already on the card; they are never downloaded. */
  async start() {
    const existing = await this.camera.listMedia();
    for (const f of existing) this.known.add(f.path);
  }

  /** Paths on the card that were there before this session started or were already handled. */
  get knownPaths(): ReadonlySet<string> {
    return this.known;
  }

  /** Shutter from the app, then wait for the new photo and download it. */
  async shutter(): Promise<QueueItem[]> {
    await this.camera.shutter();
    const deadline = Date.now() + (this.options.shotTimeoutMs ?? 10_000);
    for (;;) {
      const added = await this.sync();
      if (added.length > 0 || Date.now() > deadline) return added;
      await sleep(this.options.pollMs ?? 1_000);
    }
  }

  /**
   * Asks the camera for its media list and downloads every photo that is new
   * since the session started. Also catches photos taken with the camera's own button.
   * Calls are serialized so a file is never downloaded twice.
   */
  sync(): Promise<QueueItem[]> {
    if (this.finishing) return this.finishing.then(() => []);
    const run = this.lock.then(() => this.syncNow());
    this.lock = run.catch(() => undefined);
    return run;
  }

  private async syncNow(): Promise<QueueItem[]> {
    const list = await this.camera.listMedia();
    const added: QueueItem[] = [];
    let failure: unknown;
    for (const file of list) {
      if (this.known.has(file.path)) continue;
      try {
        const item = await this.downloadOne(file);
        if (item) {
          this.known.add(file.path);
          added.push(item);
        }
      } catch (e) {
        failure ??= e;
        if (e instanceof GoProError && e.code === "connection-lost") break;
      }
    }
    // Keep good files, but never silently change rooms past an unreadable photo.
    if (failure) throw failure;
    return added;
  }

  private async downloadOne(file: MediaFile): Promise<QueueItem | null> {
    const attempts = this.options.downloadAttempts ?? 3;
    const id = (this.options.newId ?? defaultId)();
    const tmp = this.files.path(`${id}.part`);
    const final = this.files.path(`${id}.jpg`);
    for (let attempt = 1; attempt <= attempts; attempt++) {
      try {
        await this.camera.download(file, tmp);
        const size = await this.files.size(tmp);
        if (file.size !== undefined && size !== file.size)
          throw new GoProError("download-failed", `Only ${size ?? 0} of ${file.size} bytes arrived.`);
        const sha256 = await this.files.sha256(tmp);
        await this.files.move(tmp, final);
        const item = {
          id,
          projectId: this.location.projectId,
          floorId: this.location.floorId,
          floorName: this.location.floorName,
          flatId: this.location.flatId,
          flatName: this.location.flatName,
          roomId: this.location.roomId,
          roomName: this.location.roomName,
          localPath: final,
          sha256,
          sizeBytes: size ?? 0,
          goProFileName: file.path,
          cameraModel: this.cameraInfo.model,
          cameraSerial: this.cameraInfo.serial,
          downloadedAt: Date.now(),
        };
        await this.queue.add(item);
        this.itemIds.push(id);
        this.lastError = null;
        return this.queue.list().find((i) => i.id === id) ?? null;
      } catch (e) {
        await this.files.delete(tmp).catch(() => undefined);
        const err = e instanceof GoProError ? e : new GoProError("download-failed", e instanceof Error ? e.message : String(e));
        this.lastError = err;
        if (attempt === attempts) {
          throw err;
        }
        if (err.code === "connection-lost") await this.camera.reconnectWifi().catch(() => undefined);
        await sleep((this.options.retryDelayMs ?? 1_000) * attempt);
      }
    }
    return null;
  }

  /** Deletes a downloaded photo from the phone before upload. It stays on the GoPro's card and is not downloaded again. */
  async removePhoto(itemId: string) {
    const removed = await this.queue.remove(itemId);
    const index = this.itemIds.indexOf(itemId);
    if (removed && index >= 0) this.itemIds.splice(index, 1);
    return removed;
  }

  /** "Done": leave the camera's Wi-Fi and release the photos for upload over the phone's normal connection. */
  done(skipFinalCheck = false): Promise<void> {
    if (this.finishing) return this.finishing;
    const finish = this.lock.then(async () => {
      if (!skipFinalCheck) await this.syncNow();
      await this.queue.release([...this.itemIds], false);
      await this.camera.disconnect().catch(() => undefined);
      void this.queue.kick();
    });
    this.finishing = finish.catch((error) => {
      this.finishing = null;
      throw error;
    });
    return this.finishing;
  }
}
