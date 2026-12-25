import type { FileStore, KeyValueStore, NetworkMonitor } from "./files";

/**
 * captured  – downloaded from the GoPro, kept in app-private storage, not released yet ("Done" not pressed)
 * waiting   – "Waiting to upload": released, waits for a connection (also after an app restart)
 * uploading – "Uploading"
 * uploaded  – "Uploaded": the server confirmed it; the local file has been deleted
 * failed    – "Failed (retry)": the server refused it; the reason is shown and the user can retry
 */
export type UploadStatus = "captured" | "waiting" | "uploading" | "uploaded" | "failed";

export interface QueueItem {
  id: string;
  projectId: string;
  floorId: string;
  floorName: string;
  flatId: string;
  flatName: string;
  roomId?: string;
  roomName?: string;
  /** Private file path (never the gallery). Empty once uploaded and deleted. */
  localPath: string;
  sha256: string;
  sizeBytes: number;
  goProFileName: string;
  cameraModel: string;
  cameraSerial: string;
  downloadedAt: number;
  status: UploadStatus;
  attempts: number;
  error?: string;
  photoId?: string;
  visitId?: string;
  duplicate?: boolean;
  updatedAt: number;
}

export type UploadOutcome =
  | { kind: "ok"; photoId: string; visitId: string; duplicate: boolean }
  /** Network or server trouble: keep waiting and try again later. */
  | { kind: "retry"; message: string }
  /** The server checked the bytes against the SHA-256 and refused them. */
  | { kind: "hash-mismatch"; message: string }
  /** The server refused the photo for good (submitted visit, not JPEG, too large…). */
  | { kind: "rejected"; status: number; message: string };

export interface Uploader {
  upload(item: QueueItem): Promise<UploadOutcome>;
}

export const statusLabel: Record<UploadStatus, string> = {
  captured: "On phone, not uploaded yet",
  waiting: "Waiting to upload",
  uploading: "Uploading",
  uploaded: "Uploaded",
  failed: "Failed (retry)",
};

const KEY = "upload-queue.v1";
const KEEP_UPLOADED_MS = 24 * 60 * 60 * 1000;

/**
 * Persistent upload queue. Items survive app restarts (AsyncStorage), upload one
 * at a time when the network is online, and their files are deleted from the
 * phone as soon as the server confirms them.
 */
export class UploadQueue {
  private items: QueueItem[] = [];
  private listeners = new Set<(items: QueueItem[]) => void>();
  private online = false;
  private running: Promise<void> | null = null;
  private unsubscribe: (() => void) | null = null;
  private timer: ReturnType<typeof setTimeout> | null = null;
  private loaded = false;
  private cleanupTimer: ReturnType<typeof setTimeout> | null = null;
  private saveChain: Promise<void> = Promise.resolve();

  constructor(
    private readonly kv: KeyValueStore,
    private readonly files: FileStore,
    private readonly uploader: Uploader,
    private readonly network: NetworkMonitor,
    private readonly options: { retryDelayMs?: number; maxHashRetries?: number; now?: () => number } = {},
  ) {}

  private now() {
    return this.options.now?.() ?? Date.now();
  }

  async load() {
    if (this.loaded) return;
    const raw = await this.kv.get(KEY);
    const all: QueueItem[] = raw === null ? [] : JSON.parse(raw);
    if (!Array.isArray(all) || all.some(i => !i || typeof i.id !== "string" || !i.id ||
        !Object.prototype.hasOwnProperty.call(statusLabel, i.status) || typeof i.localPath !== "string")) {
      throw new Error("Invalid saved upload queue");
    }
    const cutoff = this.now() - KEEP_UPLOADED_MS;
    // An upload cut short by an app restart starts again; the server de-duplicates by SHA-256.
    this.items = all
      .filter((i) => i.status !== "uploaded" || !!i.localPath || i.updatedAt > cutoff)
      .map((i) => (i.status === "uploading" ? { ...i, status: "waiting" as const } : i));
    this.items = Array.from(new Map(this.items.map(i => [i.id, i])).values());
    this.loaded = true;
    this.emit();
  }

  /** Loads, listens to the network and starts uploading whatever is waiting. */
  async start() {
    if (!this.loaded) await this.load();
    this.unsubscribe?.();
    this.unsubscribe = this.network.subscribe((online) => {
      this.online = online;
      if (online) void this.kick();
    });
    this.online = await this.network.isOnline();
    void this.cleanup();
    await this.kick();
  }

  // A confirmed upload must never be uploaded again just because deletion failed.
  private async cleanup() {
    for (const item of this.items.filter(i => i.status === "uploaded" && i.localPath)) {
      try {
        await this.files.delete(item.localPath);
        this.update(item.id, { localPath: "", error: undefined });
        await this.save();
      } catch {
        this.scheduleCleanup();
      }
    }
  }

  private scheduleCleanup() {
    if (this.cleanupTimer) return;
    this.cleanupTimer = setTimeout(() => {
      this.cleanupTimer = null;
      void this.cleanup();
    }, 60_000);
  }

  stop() {
    this.unsubscribe?.();
    this.unsubscribe = null;
    if (this.cleanupTimer) clearTimeout(this.cleanupTimer);
    this.cleanupTimer = null;
    if (this.timer) clearTimeout(this.timer);
    this.timer = null;
  }

  list(): QueueItem[] {
    return this.items;
  }

  subscribe(listener: (items: QueueItem[]) => void): () => void {
    this.listeners.add(listener);
    listener(this.items);
    return () => {
      this.listeners.delete(listener);
    };
  }

  private emit() {
    const snapshot = [...this.items];
    for (const l of this.listeners) l(snapshot);
  }

  private async save() {
    // An unreadable queue is not an empty queue. Never replace it with new entries.
    if (!this.loaded) throw new Error("Upload queue has not been loaded");
    const write = this.saveChain.then(() => this.kv.set(KEY, JSON.stringify(this.items)));
    this.saveChain = write.catch(() => undefined);
    await write;
    this.emit();
  }

  private update(id: string, patch: Partial<QueueItem>) {
    this.items = this.items.map((i) => (i.id === id ? { ...i, ...patch, updatedAt: this.now() } : i));
  }

  /** Adds a photo just downloaded from the GoPro. It stays on the phone until released with "Done". */
  async add(item: Omit<QueueItem, "status" | "attempts" | "updatedAt">) {
    if (!this.loaded) throw new Error("Upload queue has not been loaded");
    if (this.items.some(i => i.id === item.id)) return;
    const entry: QueueItem = { ...item, status: "captured", attempts: 0, updatedAt: this.now() };
    this.items = [...this.items, entry];
    try {
      await this.save();
    } catch (error) {
      this.items = this.items.filter(i => i !== entry);
      throw error;
    }
  }

  /** Deletes a photo from the phone before upload. It stays on the GoPro's card. */
  async remove(id: string) {
    const item = this.items.find((i) => i.id === id);
    if (!item || item.status === "uploading") return false;
    if (item.localPath) {
      try { await this.files.delete(item.localPath); }
      catch {
        this.update(id, { error: "Could not delete the local photo. Try again." });
        await this.save();
        return false;
      }
    }
    this.items = this.items.filter((i) => i.id !== id);
    await this.save();
    return true;
  }

  /** "Done": releases captured photos for upload. */
  async release(ids: string[], startUpload = true) {
    for (const id of ids) {
      const item = this.items.find((i) => i.id === id);
      if (item?.status === "captured") this.update(id, { status: "waiting" });
    }
    await this.save();
    if (startUpload) await this.kick();
  }

  async retry(id: string) {
    const item = this.items.find((i) => i.id === id);
    if (item?.status === "failed") {
      this.update(id, { status: "waiting", error: undefined, attempts: 0 });
      await this.save();
    }
    await this.kick();
  }

  /** Resolves when the current upload run has finished. */
  async whenIdle() {
    while (this.running) await this.running;
  }

  /** Uploads waiting items one at a time while online. */
  kick(): Promise<void> {
    if (this.running) return this.running;
    if (!this.online) return Promise.resolve();
    this.running = this.run().finally(() => {
      this.running = null;
    });
    return this.running;
  }

  private async run() {
    const deferred = new Set<string>();
    for (;;) {
      if (!this.online) return;
      const next = this.items.find((i) => i.status === "waiting" && !deferred.has(i.id));
      if (!next) return;
      this.update(next.id, { status: "uploading", attempts: next.attempts + 1 });
      await this.save();

      let outcome: UploadOutcome;
      try {
        outcome = await this.uploader.upload({ ...next, attempts: next.attempts + 1 });
      } catch (e) {
        outcome = { kind: "retry", message: e instanceof Error ? e.message : "Upload failed" };
      }

      if (outcome.kind === "ok") {
        this.update(next.id, { status: "uploaded", photoId: outcome.photoId, visitId: outcome.visitId, duplicate: outcome.duplicate, error: undefined });
        await this.save();
        try {
          await this.files.delete(next.localPath);
          this.update(next.id, { localPath: "" });
          await this.save();
        } catch {
          this.scheduleCleanup();
        }
      } else if (outcome.kind === "hash-mismatch") {
        const attempts = next.attempts + 1;
        const actual = await this.files.sha256(next.localPath).catch(() => null);
        // The hash was taken when the photo arrived from the camera. If the file no longer matches it, the file on the
        // phone changed: sending it under a new hash would make the server accept a damaged photo.
        if (actual === next.sha256 && attempts < (this.options.maxHashRetries ?? 3)) {
          this.update(next.id, { status: "waiting", error: outcome.message });
        } else {
          this.update(next.id, { status: "failed", error: `${outcome.message} The file on the phone may be damaged.` });
        }
        await this.save();
      } else if (outcome.kind === "rejected") {
        this.update(next.id, { status: "failed", error: outcome.message });
        await this.save();
      } else {
        this.update(next.id, { status: "waiting", error: outcome.message });
        await this.save();
        deferred.add(next.id);
        this.scheduleRetry();
      }
    }
  }

  private scheduleRetry() {
    if (this.timer) clearTimeout(this.timer);
    this.timer = setTimeout(() => {
      this.timer = null;
      // A run that is still uploading other photos skips the ones it deferred: start again once it has ended.
      const running = this.running;
      if (running) void running.then(() => this.kick());
      else void this.kick();
    }, this.options.retryDelayMs ?? 15_000);
  }
}
