import { createHash } from "node:crypto";
import { readFileSync } from "node:fs";
import path from "node:path";
import type { FileStore, KeyValueStore, NetworkMonitor } from "../src/core/files";
import type { QueueItem, UploadOutcome, Uploader } from "../src/core/uploadQueue";
import type { FixtureSource } from "../src/gopro/FakeGoProCamera";
import type { PermissionKind, PermissionResult, PermissionService } from "../src/core/goproController";

export const sha256 = (b: Uint8Array) => createHash("sha256").update(b).digest("hex");

/** Fixture JPEGs from /fixtures, as the fake camera serves them. */
export const diskFixtures: FixtureSource = {
  async load(name) {
    return new Uint8Array(readFileSync(path.resolve(__dirname, "../../fixtures", name)));
  },
};

/** App-private storage in memory. Shared between "app runs" to model the phone's disk across a restart. */
export class MemoryFiles implements FileStore {
  readonly root = "mem://photos";
  readonly data = new Map<string, Uint8Array>();
  path(name: string) {
    return `${this.root}/${name}`;
  }
  async exists(p: string) {
    return this.data.has(p);
  }
  async size(p: string) {
    return this.data.get(p)?.length ?? null;
  }
  async write(p: string, b: Uint8Array) {
    this.data.set(p, new Uint8Array(b));
  }
  async read(p: string) {
    const b = this.data.get(p);
    if (!b) throw new Error(`${p} not found`);
    return b;
  }
  async move(from: string, to: string) {
    this.data.set(to, await this.read(from));
    this.data.delete(from);
  }
  async delete(p: string) {
    this.data.delete(p);
  }
  async sha256(p: string) {
    return sha256(await this.read(p));
  }
  /** Saved photo files (not partial downloads). */
  get photoFiles() {
    return [...this.data.keys()].filter((k) => k.endsWith(".jpg"));
  }
}

export class MemoryKv implements KeyValueStore {
  readonly data = new Map<string, string>();
  async get(k: string) {
    return this.data.get(k) ?? null;
  }
  async set(k: string, v: string) {
    this.data.set(k, v);
  }
  async remove(k: string) {
    this.data.delete(k);
  }
}

export class FakeNetwork implements NetworkMonitor {
  private listeners = new Set<(o: boolean) => void>();
  constructor(public online: boolean) {}
  async isOnline() {
    return this.online;
  }
  subscribe(l: (o: boolean) => void) {
    this.listeners.add(l);
    return () => this.listeners.delete(l);
  }
  set(online: boolean) {
    this.online = online;
    for (const l of this.listeners) l(online);
  }
}

export interface ReceivedRequest {
  projectId: string;
  flatId: string;
  sha256: string;
  bytes: Uint8Array;
  goProFileName: string;
  cameraModel: string;
  cameraSerial: string;
}

/**
 * Stands in for POST /api/v1/projects/{id}/photos: checks the phone's SHA-256
 * against the bytes like the server does, and de-duplicates by SHA-256 per visit.
 */
export class FakeServer implements Uploader {
  readonly requests: ReceivedRequest[] = [];
  readonly photos = new Map<string, ReceivedRequest>();
  constructor(private readonly files: MemoryFiles) {}
  async upload(item: QueueItem): Promise<UploadOutcome> {
    const bytes = await this.files.read(item.localPath);
    const req = { projectId: item.projectId, flatId: item.flatId, sha256: item.sha256, bytes, goProFileName: item.goProFileName, cameraModel: item.cameraModel, cameraSerial: item.cameraSerial };
    this.requests.push(req);
    if (sha256(bytes) !== item.sha256) return { kind: "hash-mismatch", message: "SHA-256 does not match" };
    const key = `${item.flatId}/${item.sha256}`;
    const duplicate = this.photos.has(key);
    if (!duplicate) this.photos.set(key, req);
    return { kind: "ok", photoId: key, visitId: `visit-${item.flatId}`, duplicate };
  }
}

export class FakePermissions implements PermissionService {
  settingsOpened = 0;
  constructor(public results: Partial<Record<PermissionKind, PermissionResult>> = {}) {}
  async request(kind: PermissionKind) {
    return this.results[kind] ?? "granted";
  }
  openSettings() {
    this.settingsOpened++;
  }
}
