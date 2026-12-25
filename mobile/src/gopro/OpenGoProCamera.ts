import { Platform } from "react-native";
import { BleManager, State, type Subscription } from "react-native-ble-plx";
import WifiManager from "react-native-wifi-reborn";
import { File } from "expo-file-system";
import {
  GOPRO,
  PacketAccumulator,
  apControlPacket,
  fromBase64,
  hardwareInfoPacket,
  keepAlivePacket,
  mediaUrl,
  parseCommandResponse,
  parseHardwareInfo,
  parseMediaList,
  photoPresetPacket,
  setDateTimePacket,
  shutterPacket,
  toBase64,
  type CommandResponse,
} from "./protocol";
import { waitForNetwork } from "./waitForNetwork";
import { GoProError, type ConnectStep, type GoProDevice, type IGoProCamera, type MediaFile, type PairedCamera } from "./types";

const COMMAND_TIMEOUT_MS = 8_000;
/** Open GoPro sends the preview as MPEG-TS over UDP to the connected client, on this port by default. */
const PREVIEW_PORT = 8554;
/** How long to wait for the camera's Wi-Fi to appear after "Wi-Fi on" (it usually takes a few seconds). */
const WIFI_APPEAR_TIMEOUT_MS = 25_000;
const WIFI_SCAN_INTERVAL_MS = 3_000;
const WIFI_SCAN_TIMEOUT_MS = 10_000;
const HTTP_TIMEOUT_MS = 8_000;

function errorCode(e: unknown): string {
  return String((e as { code?: string })?.code ?? (e as Error)?.message ?? "");
}

const sleep = (ms: number) => new Promise((r) => setTimeout(r, ms));

async function withTimeout<T>(p: Promise<T>, ms: number, error: () => Error): Promise<T> {
  let t: ReturnType<typeof setTimeout> | undefined;
  try {
    return await Promise.race([p, new Promise<T>((_, rej) => (t = setTimeout(() => rej(error()), ms)))]);
  } finally {
    if (t) clearTimeout(t);
  }
}

async function httpGet(path: string, ms = HTTP_TIMEOUT_MS): Promise<Response> {
  const ctrl = new AbortController();
  const t = setTimeout(() => ctrl.abort(), ms);
  try {
    return await fetch(`${GOPRO.httpBase}${path}`, { signal: ctrl.signal });
  } finally {
    clearTimeout(t);
  }
}

/**
 * GoPro HERO9 Black and newer through the official Open GoPro API:
 * Bluetooth LE (react-native-ble-plx) to find, pair and command the camera and
 * switch on its Wi-Fi; react-native-wifi-reborn to join that Wi-Fi; HTTP to
 * 10.5.5.9:8080 to list and download photos.
 *
 * NOT YET RUN AGAINST A REAL CAMERA: see GOPRO MANUAL CHECK in PROGRESS.md.
 */
export class OpenGoProCamera implements IGoProCamera {
  readonly isFake = false;
  private manager: BleManager | null = null;
  private deviceId: string | null = null;
  private subs: Subscription[] = [];
  private acc = new PacketAccumulator();
  private waiting = new Map<number, (r: CommandResponse) => void>();
  private keepAlive: ReturnType<typeof setInterval> | null = null;
  private wifi: { ssid: string; password: string } | null = null;
  private bleConnected = false;
  private wifiJoined = false;
  private previewOn = false;

  get connected() {
    return this.bleConnected && this.wifiJoined;
  }

  private ble(): BleManager {
    if (!this.manager) this.manager = new BleManager();
    return this.manager;
  }

  private async ensurePoweredOn() {
    const m = this.ble();
    let state = await m.state();
    if (state === State.Unknown || state === State.Resetting) {
      state = await new Promise<State>((resolve) => {
        const sub = m.onStateChange((s) => {
          if (s !== State.Unknown && s !== State.Resetting) {
            sub.remove();
            resolve(s);
          }
        }, true);
        setTimeout(() => {
          sub.remove();
          resolve(state);
        }, 3_000);
      });
    }
    if (state === State.Unauthorized) throw new GoProError("bluetooth-permission");
    if (state === State.PoweredOff) throw new GoProError("bluetooth-off");
    if (state === State.Unsupported) throw new GoProError("bluetooth-off", "This phone has no Bluetooth LE.");
  }

  async scan(timeoutMs: number, onFound?: (d: GoProDevice) => void): Promise<GoProDevice[]> {
    await this.ensurePoweredOn();
    await this.ensureLocationOn();
    const m = this.ble();
    const found = new Map<string, GoProDevice>();
    await new Promise<void>((resolve, reject) => {
      const stop = setTimeout(() => {
        m.stopDeviceScan();
        resolve();
      }, timeoutMs);
      m.startDeviceScan([GOPRO.controlService], { allowDuplicates: false }, (error, device) => {
        if (error) {
          clearTimeout(stop);
          m.stopDeviceScan();
          reject(error.errorCode === 102 ? new GoProError("bluetooth-permission") : new GoProError("not-found", error.message));
          return;
        }
        const name = device?.name ?? device?.localName;
        if (device && name?.startsWith("GoPro") && !found.has(device.id)) {
          const d = { id: device.id, name };
          found.set(device.id, d);
          onFound?.(d);
        }
      });
    });
    if (found.size === 0) throw new GoProError("not-found");
    return [...found.values()];
  }

  private async bleConnect(deviceId: string) {
    const m = this.ble();
    try {
      await m.connectToDevice(deviceId, { timeout: 10_000, requestMTU: 185 });
      await m.discoverAllServicesAndCharacteristicsForDevice(deviceId);
    } catch (e) {
      throw new GoProError("asleep", e instanceof Error ? e.message : undefined);
    }
    this.deviceId = deviceId;
    this.bleConnected = true;
    this.acc = new PacketAccumulator();
    this.subs.push(
      m.monitorCharacteristicForDevice(deviceId, GOPRO.controlService, GOPRO.commandResponse, (error, c) => {
        if (error || !c?.value) return;
        const msg = this.acc.push(fromBase64(c.value));
        if (msg) {
          const r = parseCommandResponse(msg);
          this.waiting.get(r.id)?.(r);
          this.waiting.delete(r.id);
        }
      }),
      m.onDeviceDisconnected(deviceId, () => {
        this.bleConnected = false;
        this.stopKeepAlive();
      }),
    );
  }

  private async command(packet: Uint8Array): Promise<CommandResponse> {
    if (!this.deviceId) throw new GoProError("not-connected");
    const id = packet[1];
    const response = new Promise<CommandResponse>((resolve) => this.waiting.set(id, resolve));
    await this.ble().writeCharacteristicWithResponseForDevice(this.deviceId, GOPRO.controlService, GOPRO.command, toBase64(packet));
    const r = await withTimeout(response, COMMAND_TIMEOUT_MS, () => new GoProError("asleep", "No answer to a Bluetooth command."));
    if (r.status !== 0) throw new GoProError("command-failed", `Command 0x${id.toString(16)} returned status ${r.status}.`);
    return r;
  }

  private async readText(service: string, characteristic: string): Promise<string> {
    const c = await this.ble().readCharacteristicForDevice(this.deviceId!, service, characteristic);
    return new TextDecoder().decode(fromBase64(c.value ?? ""));
  }

  async pair(device: GoProDevice): Promise<PairedCamera> {
    await this.ensurePoweredOn();
    try {
      await this.bleConnect(device.id);
      // Reading an encrypted characteristic makes the phone bond with the camera.
      await this.readText(GOPRO.wifiService, GOPRO.wifiSsid);
      const info = parseHardwareInfo((await this.command(hardwareInfoPacket())).data);
      if (info.modelNumber < GOPRO.minModelNumber) throw new GoProError("unsupported-model", `${info.modelName} (model ${info.modelNumber})`);
      return { deviceId: device.id, name: device.name, model: info.modelName, modelNumber: info.modelNumber, serial: info.serial, firmware: info.firmware };
    } catch (e) {
      throw e instanceof GoProError ? e : new GoProError("pairing-failed", e instanceof Error ? e.message : undefined);
    } finally {
      await this.closeBle();
    }
  }

  async connect(camera: PairedCamera, onStep?: (s: ConnectStep) => void): Promise<void> {
    await this.ensurePoweredOn();
    onStep?.("bluetooth");
    await this.bleConnect(camera.deviceId);
    this.startKeepAlive();
    onStep?.("set-clock");
    await this.command(setDateTimePacket(new Date()));
    onStep?.("photo-preset");
    await this.command(photoPresetPacket());
    onStep?.("wifi-on");
    await this.command(apControlPacket(true));
    onStep?.("wifi-credentials");
    this.wifi = { ssid: await this.readText(GOPRO.wifiService, GOPRO.wifiSsid), password: await this.readText(GOPRO.wifiService, GOPRO.wifiPassword) };
    onStep?.("join-wifi");
    await this.joinWifi();
    onStep?.("check-http");
    await this.checkHttp();
    onStep?.("ready");
  }

  /** Android ignores Bluetooth scans while Location is off, without any error; detect it so the user is told. */
  private async ensureLocationOn() {
    if (Platform.OS !== "android") return;
    try {
      await WifiManager.loadWifiList();
    } catch (e) {
      if (errorCode(e) === "locationServicesOff") throw new GoProError("location-off");
      // Other errors (e.g. missing location permission) surface later with their own message.
    }
  }

  /** Android: one Wi-Fi scan, as SSIDs; null when the OS refused a fresh scan (throttled) or the scan hung. */
  private async scanWifi(): Promise<string[] | null> {
    try {
      const result: unknown = await withTimeout(WifiManager.reScanAndLoadWifiList(), WIFI_SCAN_TIMEOUT_MS, () => new Error("scan timeout"));
      // When throttled the library resolves with a message string instead of a list; fall back to cached results.
      const list = Array.isArray(result) ? result : await WifiManager.loadWifiList();
      return list.map((n) => n.SSID);
    } catch (e) {
      if (errorCode(e) === "locationServicesOff") throw new GoProError("location-off");
      return null;
    }
  }

  private async joinWifi() {
    if (!this.wifi) throw new GoProError("not-connected");
    const { ssid, password } = this.wifi;
    if (Platform.OS === "android") {
      // Even if the network never shows up in our scans, still ask Android: its own picker searches again.
      await waitForNetwork({ ssid, scan: () => this.scanWifi(), timeoutMs: WIFI_APPEAR_TIMEOUT_MS, intervalMs: WIFI_SCAN_INTERVAL_MS });
    }
    try {
      if (Platform.OS === "android") {
        await WifiManager.connectToProtectedWifiSSID({ ssid, password, isHidden: false, timeout: 30 });
        // The camera's network has no internet: bind this app's requests to it.
        await WifiManager.forceWifiUsageWithOptions(true, { noInternet: true });
      } else {
        // iOS: NEHotspotConfiguration (Hotspot Configuration entitlement); joinOnce ends with the app.
        await WifiManager.connectToProtectedSSIDOnce(ssid, password, false, true);
      }
    } catch (e) {
      const code = String((e as { code?: string })?.code ?? (e as Error)?.message ?? "");
      if (/locationPermission|permission/i.test(code)) throw new GoProError("wifi-permission");
      throw new GoProError("wifi-join-failed", code || undefined);
    }
    this.wifiJoined = true;
  }

  private async checkHttp() {
    // The camera accepts one Wi-Fi client. If another phone holds it, the join may succeed but HTTP never answers.
    for (let i = 0; i < 5; i++) {
      try {
        const r = await httpGet("/gopro/camera/state", 3_000);
        if (r.ok) return;
      } catch {
        // retry
      }
      await sleep(1_000);
    }
    throw new GoProError("wifi-busy");
  }

  async shutter(): Promise<void> {
    await this.command(shutterPacket(true));
  }

  async listMedia(): Promise<MediaFile[]> {
    let res: Response;
    try {
      res = await httpGet("/gopro/media/list");
    } catch (e) {
      this.wifiJoined = false;
      throw new GoProError("connection-lost", e instanceof Error ? e.message : undefined);
    }
    if (!res.ok) throw new GoProError("connection-lost", `Media list returned HTTP ${res.status}.`);
    return parseMediaList(await res.json()).photos;
  }

  async download(file: MediaFile, destinationPath: string): Promise<void> {
    try {
      const dest = new File(destinationPath);
      if (dest.exists) dest.delete();
      await File.downloadFileAsync(mediaUrl(file.path), dest, { idempotent: true });
    } catch (e) {
      this.wifiJoined = false;
      throw new GoProError("connection-lost", e instanceof Error ? e.message : undefined);
    }
  }

  async reconnectWifi(): Promise<void> {
    if (!this.bleConnected && this.deviceId) {
      // The listeners of the dropped link are replaced, and the keep-alive it stopped starts again.
      for (const s of this.subs) s.remove();
      this.subs = [];
      await this.bleConnect(this.deviceId);
      this.startKeepAlive();
    }
    await this.command(apControlPacket(true));
    await this.joinWifi();
    await this.checkHttp();
  }

  private startKeepAlive() {
    this.stopKeepAlive();
    this.keepAlive = setInterval(() => {
      if (!this.deviceId) return;
      this.ble()
        .writeCharacteristicWithResponseForDevice(this.deviceId, GOPRO.controlService, GOPRO.setting, toBase64(keepAlivePacket()))
        .catch(() => undefined);
    }, 3_000);
  }

  private stopKeepAlive() {
    if (this.keepAlive) clearInterval(this.keepAlive);
    this.keepAlive = null;
  }

  private async closeBle() {
    this.stopKeepAlive();
    for (const s of this.subs) s.remove();
    this.subs = [];
    this.waiting.clear();
    if (this.deviceId) await this.ble().cancelDeviceConnection(this.deviceId).catch(() => undefined);
    this.deviceId = null;
    this.bleConnected = false;
  }

  async startPreview(): Promise<string | null> {
    // Android plays UDP MPEG-TS with ExoPlayer; iOS's AVPlayer cannot, so there is no preview on iPhone yet.
    if (Platform.OS !== "android") return null;
    if (!this.wifiJoined) throw new GoProError("not-connected");
    // Stop first: starting an already running stream is rejected by some firmware.
    await httpGet("/gopro/camera/stream/stop", 3_000).catch(() => undefined);
    let r: Response;
    try {
      // Ask for our port explicitly (HERO12 and newer): without it the camera may reuse the port another app
      // (e.g. GoPro Quik) asked for last time, and the packets arrive where nothing listens.
      r = await httpGet(`/gopro/camera/stream/start?port=${PREVIEW_PORT}`);
      // HERO9-HERO11 do not take the port parameter; they always use 8554.
      if (!r.ok) r = await httpGet("/gopro/camera/stream/start");
    } catch {
      throw new GoProError("connection-lost", "The camera did not answer the preview request.");
    }
    if (!r.ok) throw new GoProError("command-failed", `The camera refused to start the preview (HTTP ${r.status}).`);
    this.previewOn = true;
    // ExoPlayer's UdpDataSource binds to this address and receives the camera's packets.
    return `udp://0.0.0.0:${PREVIEW_PORT}`;
  }

  async stopPreview(): Promise<void> {
    if (!this.previewOn) return;
    this.previewOn = false;
    await httpGet("/gopro/camera/stream/stop", 3_000).catch(() => undefined);
  }

  async disconnect(): Promise<void> {
    await this.stopPreview();
    try {
      if (Platform.OS === "android") {
        await WifiManager.forceWifiUsageWithOptions(false, { noInternet: false }).catch(() => undefined);
        await WifiManager.disconnect().catch(() => undefined);
      } else if (this.wifi) {
        await WifiManager.disconnectFromSSID(this.wifi.ssid).catch(() => undefined);
      }
    } finally {
      this.wifiJoined = false;
      await this.closeBle();
    }
  }
}
