/**
 * Open GoPro BLE protocol helpers (https://gopro.github.io/OpenGoPro/ble):
 * UUIDs, command packets, response reassembly and parsers. Pure functions, unit-tested.
 */
import type { MediaFile } from "./types";

const gp = (n: string) => `b5f9${n}-aa8d-11e3-9046-0002a5d5c51b`;

export const GOPRO = {
  /** Advertised by cameras; also the Control & Query service. */
  controlService: "0000fea6-0000-1000-8000-00805f9b34fb",
  command: gp("0072"),
  commandResponse: gp("0073"),
  setting: gp("0074"),
  settingResponse: gp("0075"),
  query: gp("0076"),
  queryResponse: gp("0077"),
  wifiService: gp("0001"),
  wifiSsid: gp("0002"),
  wifiPassword: gp("0003"),
  wifiPower: gp("0004"),
  wifiState: gp("0005"),
  /** The camera's own address on its Wi-Fi access point. */
  httpBase: "http://10.5.5.9:8080",
  /** HERO9 Black reports model number 55; newer cameras have higher numbers. */
  minModelNumber: 55,
} as const;

export const CMD = {
  shutter: 0x01,
  setDateTime: 0x0d,
  apControl: 0x17,
  getHardwareInfo: 0x3c,
  loadPresetGroup: 0x3e,
} as const;

export const PRESET_GROUP_PHOTO = 1001;
export const SETTING_KEEP_ALIVE = 0x5b;

/** A short command packet: [length, id, (paramLength, ...params)]. */
export function commandPacket(id: number, params?: number[]): Uint8Array {
  const body = params ? [id, params.length, ...params] : [id];
  if (body.length > 19) throw new Error("Command too long for one packet");
  return Uint8Array.from([body.length, ...body]);
}

export const shutterPacket = (on: boolean) => commandPacket(CMD.shutter, [on ? 1 : 0]);
export const apControlPacket = (on: boolean) => commandPacket(CMD.apControl, [on ? 1 : 0]);
export const hardwareInfoPacket = () => commandPacket(CMD.getHardwareInfo);
export const photoPresetPacket = () => commandPacket(CMD.loadPresetGroup, [PRESET_GROUP_PHOTO >> 8, PRESET_GROUP_PHOTO & 0xff]);
export const keepAlivePacket = () => Uint8Array.from([0x03, SETTING_KEEP_ALIVE, 0x01, 0x42]);

/** Sets the camera clock to the phone's local wall-clock time. */
export function setDateTimePacket(d: Date): Uint8Array {
  const y = d.getFullYear();
  return commandPacket(CMD.setDateTime, [y >> 8, y & 0xff, d.getMonth() + 1, d.getDate(), d.getHours(), d.getMinutes(), d.getSeconds()]);
}

/**
 * Reassembles notification packets into messages. A start packet has a 5-bit,
 * 13-bit or 16-bit length header; continuation packets have bit 7 set.
 */
export class PacketAccumulator {
  private buf: number[] = [];
  private expected = 0;

  /** Returns the complete message (without header) or null while more packets are needed. */
  push(packet: Uint8Array): Uint8Array | null {
    if (packet.length === 0) return null;
    const h = packet[0];
    if (h & 0x80) {
      if (this.expected === 0) return null; // stray continuation
      this.buf.push(...packet.slice(1));
    } else {
      const kind = (h >> 5) & 0x03;
      let offset: number;
      if (kind === 0) {
        this.expected = h & 0x1f;
        offset = 1;
      } else if (kind === 1) {
        this.expected = ((h & 0x1f) << 8) | packet[1];
        offset = 2;
      } else if (kind === 2) {
        this.expected = (packet[1] << 8) | packet[2];
        offset = 3;
      } else return null;
      this.buf = [...packet.slice(offset)];
    }
    if (this.buf.length >= this.expected) {
      const msg = Uint8Array.from(this.buf.slice(0, this.expected));
      this.buf = [];
      this.expected = 0;
      return msg;
    }
    return null;
  }
}

export interface CommandResponse {
  id: number;
  status: number;
  data: Uint8Array;
}

export function parseCommandResponse(msg: Uint8Array): CommandResponse {
  return { id: msg[0], status: msg[1], data: msg.slice(2) };
}

export interface HardwareInfo {
  modelNumber: number;
  modelName: string;
  firmware: string;
  serial: string;
  apSsid: string;
}

/** Parses the Get Hardware Info response data: length-prefixed fields after the status byte. */
export function parseHardwareInfo(data: Uint8Array): HardwareInfo {
  const fields: Uint8Array[] = [];
  let i = 0;
  while (i < data.length) {
    const len = data[i];
    fields.push(data.slice(i + 1, i + 1 + len));
    i += 1 + len;
  }
  const text = (b?: Uint8Array) => (b ? new TextDecoder().decode(b) : "");
  const num = (b?: Uint8Array) => (b ? b.reduce((n, x) => (n << 8) | x, 0) : 0);
  // Fields: model number, model name, (deprecated board type), firmware, serial, AP SSID, AP MAC.
  return { modelNumber: num(fields[0]), modelName: text(fields[1]), firmware: text(fields[3]), serial: text(fields[4]), apSsid: text(fields[5]) };
}

interface MediaListJson {
  media?: { d: string; fs: { n: string; s?: string; cre?: string }[] }[];
}

/** Parses GET /gopro/media/list into photo files. RAW (.GPR) files are left out: only JPEG is supported. */
export function parseMediaList(json: MediaListJson): { photos: MediaFile[]; rawSkipped: number } {
  const photos: MediaFile[] = [];
  let rawSkipped = 0;
  for (const dir of json.media ?? [])
    for (const f of dir.fs ?? []) {
      const name = f.n.toUpperCase();
      if (name.endsWith(".GPR")) rawSkipped++;
      if (!name.endsWith(".JPG")) continue;
      photos.push({ path: `${dir.d}/${f.n}`, size: f.s ? Number(f.s) : undefined, createdAt: f.cre ? Number(f.cre) : undefined });
    }
  return { photos, rawSkipped };
}

export const mediaUrl = (path: string) => `${GOPRO.httpBase}/videos/DCIM/${path}`;

export function toBase64(bytes: Uint8Array): string {
  let s = "";
  for (const b of bytes) s += String.fromCharCode(b);
  return btoa(s);
}

export function fromBase64(b64: string): Uint8Array {
  const s = atob(b64);
  const out = new Uint8Array(s.length);
  for (let i = 0; i < s.length; i++) out[i] = s.charCodeAt(i);
  return out;
}
