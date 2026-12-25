/**
 * Everything the app needs from a GoPro. The real camera (Open GoPro over BLE,
 * Wi-Fi and HTTP) and the fake used by Jest and Maestro both implement it.
 */

/** A camera seen in a Bluetooth scan (in pairing mode). */
export interface GoProDevice {
  id: string;
  name: string;
}

/** The camera this phone paired with; remembered across app restarts. */
export interface PairedCamera {
  deviceId: string;
  name: string;
  model: string;
  modelNumber: number;
  serial: string;
  firmware?: string;
}

/** A file on the camera's SD card, e.g. path "100GOPRO/GOPR0042.JPG". */
export interface MediaFile {
  path: string;
  size?: number;
  /** Seconds since epoch, camera clock. */
  createdAt?: number;
}

export type ConnectStep =
  | "bluetooth"
  | "set-clock"
  | "photo-preset"
  | "wifi-on"
  | "wifi-credentials"
  | "join-wifi"
  | "check-http"
  | "ready";

export type GoProErrorCode =
  | "bluetooth-permission"
  | "wifi-permission"
  | "bluetooth-off"
  | "location-off"
  | "not-found"
  | "asleep"
  | "pairing-failed"
  | "unsupported-model"
  | "wifi-join-failed"
  | "wifi-busy"
  | "connection-lost"
  | "download-failed"
  | "command-failed"
  | "not-connected";

export class GoProError extends Error {
  constructor(
    public readonly code: GoProErrorCode,
    message?: string,
  ) {
    super(message ?? code);
    this.name = "GoProError";
  }
}

export interface IGoProCamera {
  /** True for the fake camera; the UI shows a "Fake GoPro" label and a camera-button control. */
  readonly isFake: boolean;
  /** Scans over Bluetooth for GoPros in pairing mode. Rejects with not-found when none answer. */
  scan(timeoutMs: number, onFound?: (device: GoProDevice) => void): Promise<GoProDevice[]>;
  /** Connects over Bluetooth, pairs (bonds) and reads model and serial number. */
  pair(device: GoProDevice): Promise<PairedCamera>;
  /**
   * Connects to a paired camera: Bluetooth, set the camera clock from the phone,
   * photo preset, camera Wi-Fi on, read its SSID and password over Bluetooth,
   * join that Wi-Fi.
   */
  connect(camera: PairedCamera, onStep?: (step: ConnectStep) => void): Promise<void>;
  /** Presses the shutter over Bluetooth. */
  shutter(): Promise<void>;
  /** Lists the files on the card over the camera's Wi-Fi (HTTP). */
  listMedia(): Promise<MediaFile[]>;
  /** Downloads one file over the camera's Wi-Fi into the given private path. */
  download(file: MediaFile, destinationPath: string): Promise<void>;
  /** Re-joins the camera's Wi-Fi after it dropped (used before retrying a download). */
  reconnectWifi(): Promise<void>;
  /**
   * Starts the camera's live preview (a low-resolution picture streamed over its Wi-Fi) and returns the address
   * to play it from, or null when this camera or platform has no preview. Needs a connected camera.
   */
  startPreview(): Promise<string | null>;
  /** Stops the live preview; safe to call when it is not running. */
  stopPreview(): Promise<void>;
  /** Leaves the camera's Wi-Fi (which has no internet) and closes Bluetooth. Never deletes from the card. */
  disconnect(): Promise<void>;
  readonly connected: boolean;
}
