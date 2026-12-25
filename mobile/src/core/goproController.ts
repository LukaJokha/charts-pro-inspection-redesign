import { GoProError, type ConnectStep, type GoProDevice, type GoProErrorCode, type IGoProCamera, type PairedCamera } from "../gopro/types";
import type { KeyValueStore } from "./files";

export type PermissionKind = "bluetooth" | "wifi";
export type PermissionResult = "granted" | "denied" | "blocked";

export interface PermissionService {
  request(kind: PermissionKind): Promise<PermissionResult>;
  openSettings(): void;
}

export interface FriendlyError {
  code: GoProErrorCode;
  title: string;
  message: string;
  canOpenSettings: boolean;
  canRetry: boolean;
}

export type Phase = "idle" | "scanning" | "pairing" | "connecting" | "connected" | "disconnecting";

export interface ControllerState {
  phase: Phase;
  step: ConnectStep | null;
  devices: GoProDevice[];
  paired: PairedCamera | null;
  error: FriendlyError | null;
}

const MESSAGES: Record<GoProErrorCode, Omit<FriendlyError, "code">> = {
  "bluetooth-permission": {
    title: "Bluetooth permission needed",
    message: "The app uses Bluetooth to find the GoPro, pair with it, press its shutter and switch on its Wi-Fi. Allow Bluetooth (Nearby devices) for this app in Settings.",
    canOpenSettings: true,
    canRetry: true,
  },
  "wifi-permission": {
    title: "Wi-Fi permission needed",
    message: "The app joins the GoPro's own Wi-Fi to download photos straight from the camera. Allow Nearby Wi-Fi devices (and Location on older Android versions) in Settings.",
    canOpenSettings: true,
    canRetry: true,
  },
  "bluetooth-off": { title: "Bluetooth is off", message: "Turn on Bluetooth and try again.", canOpenSettings: true, canRetry: true },
  "location-off": {
    title: "Location is off",
    message: "Android finds no Bluetooth devices or Wi-Fi networks while Location is off. Turn on Location in quick settings and try again.",
    canOpenSettings: true,
    canRetry: true,
  },
  "not-found": {
    title: "No GoPro found",
    message:
      "Check that Location is on in the tablet's quick settings (Android finds no Bluetooth devices without it), and that the GoPro is on and in pairing mode: on HERO12/HERO13 swipe down, swipe left, tap Pair Device; on older models Preferences → Wireless Connections → Connect Device → GoPro Quik App. Then try again.",
    canOpenSettings: false,
    canRetry: true,
  },
  asleep: {
    title: "The GoPro does not answer",
    message: "It may be asleep, switched off or out of battery. Wake it up (press the Mode button) and try again.",
    canOpenSettings: false,
    canRetry: true,
  },
  "pairing-failed": { title: "Pairing failed", message: "Put the GoPro back in pairing mode and try again.", canOpenSettings: false, canRetry: true },
  "unsupported-model": {
    title: "Camera not supported",
    message: "This app supports GoPro HERO9 Black and newer with current firmware.",
    canOpenSettings: false,
    canRetry: false,
  },
  "wifi-join-failed": {
    title: "Could not join the GoPro's Wi-Fi",
    message: "The phone could not join the camera's Wi-Fi. Keep the phone close to the camera and try again.",
    canOpenSettings: false,
    canRetry: true,
  },
  "wifi-busy": {
    title: "Camera Wi-Fi in use",
    message: "Another phone is already on the GoPro's Wi-Fi. The camera allows one at a time: disconnect the other phone (or close the GoPro Quik app on it) and try again.",
    canOpenSettings: false,
    canRetry: true,
  },
  "connection-lost": {
    title: "Connection to the GoPro lost",
    message: "The phone left the camera's Wi-Fi or the camera switched off. Photos already downloaded are safe. Switch the camera on and connect again.",
    canOpenSettings: false,
    canRetry: true,
  },
  "download-failed": { title: "Download failed", message: "A photo could not be copied from the camera. It will be tried again.", canOpenSettings: false, canRetry: true },
  "command-failed": { title: "The GoPro refused a command", message: "Make sure the camera is not busy (recording or in a menu) and try again.", canOpenSettings: false, canRetry: true },
  "not-connected": { title: "Not connected", message: "Connect the GoPro first.", canOpenSettings: false, canRetry: true },
};

export function explain(e: unknown): FriendlyError {
  // Anything that is not a camera error is shown as a lost connection; the log keeps what it really was.
  if (!(e instanceof GoProError)) console.warn("Unexpected camera error", e instanceof Error ? (e.stack ?? e.message) : e);
  const code: GoProErrorCode = e instanceof GoProError ? e.code : "connection-lost";
  const base = MESSAGES[code];
  const detail = e instanceof GoProError && e.message && e.message !== code ? e.message : null;
  return { code, ...base, message: detail && code !== "bluetooth-permission" && code !== "wifi-permission" ? `${base.message} (${detail})` : base.message };
}

const PAIRED_KEY = "gopro.paired.v1";

/** Pairing, connection and errors for the camera screen (UC-14). */
export class GoProController {
  state: ControllerState = { phase: "idle", step: null, devices: [], paired: null, error: null };
  private listeners = new Set<(s: ControllerState) => void>();

  constructor(
    readonly camera: IGoProCamera,
    private readonly permissions: PermissionService,
    private readonly kv: KeyValueStore,
  ) {}

  subscribe(l: (s: ControllerState) => void) {
    this.listeners.add(l);
    l(this.state);
    return () => {
      this.listeners.delete(l);
    };
  }

  private set(patch: Partial<ControllerState>) {
    this.state = { ...this.state, ...patch };
    for (const l of this.listeners) l(this.state);
  }

  async init() {
    const raw = await this.kv.get(PAIRED_KEY);
    this.set({ paired: raw ? (JSON.parse(raw) as PairedCamera) : null, phase: this.camera.connected ? "connected" : "idle" });
  }

  private async need(kind: PermissionKind) {
    const r = await this.permissions.request(kind);
    if (r !== "granted") throw new GoProError(kind === "bluetooth" ? "bluetooth-permission" : "wifi-permission");
  }

  private fail(e: unknown, phase: Phase = "idle") {
    this.set({ phase, step: null, error: explain(e) });
  }

  openSettings() {
    this.permissions.openSettings();
  }

  dismissError() {
    this.set({ error: null });
  }

  async scan() {
    this.set({ error: null, devices: [] });
    try {
      await this.need("bluetooth");
      this.set({ phase: "scanning" });
      const devices = await this.camera.scan(8_000, (d) => {
        if (!this.state.devices.some((x) => x.id === d.id)) this.set({ devices: [...this.state.devices, d] });
      });
      this.set({ phase: "idle", devices });
    } catch (e) {
      this.fail(e);
    }
  }

  async pair(device: GoProDevice) {
    this.set({ error: null });
    try {
      await this.need("bluetooth");
      this.set({ phase: "pairing" });
      const paired = await this.camera.pair(device);
      await this.kv.set(PAIRED_KEY, JSON.stringify(paired));
      this.set({ phase: "idle", paired, devices: [] });
    } catch (e) {
      this.fail(e);
    }
  }

  async forget() {
    await this.kv.remove(PAIRED_KEY);
    this.set({ paired: null });
  }

  async connect(): Promise<boolean> {
    const paired = this.state.paired;
    if (!paired) return false;
    this.set({ error: null });
    try {
      await this.need("bluetooth");
      await this.need("wifi");
      this.set({ phase: "connecting", step: null });
      await this.camera.connect(paired, (step) => this.set({ step }));
      this.set({ phase: "connected", step: "ready" });
      return true;
    } catch (e) {
      await this.camera.disconnect().catch(() => undefined);
      this.fail(e);
      return false;
    }
  }

  /** Reports a camera problem seen during capture (e.g. the GoPro switched off during a download). */
  report(e: unknown) {
    this.fail(e, this.camera.connected ? "connected" : "idle");
  }

  async disconnect() {
    this.set({ phase: "disconnecting" });
    await this.camera.disconnect().catch(() => undefined);
    this.set({ phase: "idle", step: null });
  }
}

export const stepLabel: Record<ConnectStep, string> = {
  bluetooth: "Connecting over Bluetooth…",
  "set-clock": "Setting the camera clock from the phone…",
  "photo-preset": "Switching to a photo preset…",
  "wifi-on": "Switching on the camera's Wi-Fi…",
  "wifi-credentials": "Reading the Wi-Fi name and password…",
  "join-wifi": "Joining the camera's Wi-Fi…",
  "check-http": "Checking the connection…",
  ready: "Connected",
};
