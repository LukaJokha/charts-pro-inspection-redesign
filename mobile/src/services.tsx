import { createContext, useContext, useEffect, useState } from "react";
import { AuthSession } from "./api/session";
import { CaptureSession } from "./core/captureSession";
import { GoProController, type ControllerState } from "./core/goproController";
import { UploadQueue, type QueueItem } from "./core/uploadQueue";
import { FakeGoProCamera } from "./gopro/FakeGoProCamera";
import { OpenGoProCamera } from "./gopro/OpenGoProCamera";
import type { IGoProCamera } from "./gopro/types";
import { asyncKv } from "./platform/asyncKv";
import { ExpoFileStore } from "./platform/expoFiles";
import { bundledFixtures } from "./platform/fixtures";
import { netInfoMonitor } from "./platform/network";
import { permissions } from "./platform/permissions";
import { HttpUploader } from "./platform/uploader";

export const FAKE_GOPRO = process.env.EXPO_PUBLIC_FAKE_GOPRO === "1";

export interface Services {
  auth: AuthSession;
  files: ExpoFileStore;
  queue: UploadQueue;
  camera: IGoProCamera;
  controller: GoProController;
  /** The capture session in progress (one at a time). */
  session: { current: CaptureSession | null };
}

export function createServices(): Services {
  const auth = new AuthSession();
  const files = new ExpoFileStore();
  const camera: IGoProCamera = FAKE_GOPRO ? new FakeGoProCamera(bundledFixtures, files, { latencyMs: 250 }) : new OpenGoProCamera();
  const queue = new UploadQueue(asyncKv, files, new HttpUploader(auth), netInfoMonitor);
  const controller = new GoProController(camera, permissions, asyncKv);
  return { auth, files, queue, camera, controller, session: { current: null } };
}

export const ServicesContext = createContext<Services | null>(null);

export function useServices(): Services {
  const s = useContext(ServicesContext);
  if (!s) throw new Error("ServicesContext missing");
  return s;
}

export function useQueueItems(): QueueItem[] {
  const { queue } = useServices();
  const [items, setItems] = useState<QueueItem[]>(queue.list());
  useEffect(() => queue.subscribe(setItems), [queue]);
  return items;
}

export function useController(): ControllerState {
  const { controller } = useServices();
  const [state, setState] = useState(controller.state);
  useEffect(() => controller.subscribe(setState), [controller]);
  return state;
}

/** Auth header for <Image> requests to photo previews. */
export function useImageHeaders(): Record<string, string> {
  const { auth } = useServices();
  const token = auth.currentToken;
  return token ? { Authorization: `Bearer ${token}` } : {};
}
