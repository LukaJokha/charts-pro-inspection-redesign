import {
  PacketAccumulator,
  apControlPacket,
  hardwareInfoPacket,
  parseCommandResponse,
  parseHardwareInfo,
  parseMediaList,
  photoPresetPacket,
  setDateTimePacket,
  shutterPacket,
  fromBase64,
  toBase64,
} from "../src/gopro/protocol";

describe("Open GoPro BLE protocol", () => {
  it("builds command packets", () => {
    expect([...shutterPacket(true)]).toEqual([0x03, 0x01, 0x01, 0x01]);
    expect([...shutterPacket(false)]).toEqual([0x03, 0x01, 0x01, 0x00]);
    expect([...apControlPacket(true)]).toEqual([0x03, 0x17, 0x01, 0x01]);
    expect([...hardwareInfoPacket()]).toEqual([0x01, 0x3c]);
    expect([...photoPresetPacket()]).toEqual([0x04, 0x3e, 0x02, 0x03, 0xe9]);
    expect([...setDateTimePacket(new Date(2026, 11, 14, 10, 0, 5))]).toEqual([0x09, 0x0d, 0x07, 0x07, 0xea, 12, 14, 10, 0, 5]);
  });

  it("reassembles multi-packet responses", () => {
    const acc = new PacketAccumulator();
    // 13-bit extended header: length 25
    const payload = Array.from({ length: 25 }, (_, i) => i);
    const first = Uint8Array.from([0x20, 25, ...payload.slice(0, 18)]);
    const cont = Uint8Array.from([0x80, ...payload.slice(18)]);
    expect(acc.push(first)).toBeNull();
    expect([...acc.push(cont)!]).toEqual(payload);
    expect([...acc.push(Uint8Array.from([0x02, 0x01, 0x00]))!]).toEqual([0x01, 0x00]);
  });

  it("parses command responses and hardware info", () => {
    const r = parseCommandResponse(Uint8Array.from([0x01, 0x00]));
    expect(r).toMatchObject({ id: 1, status: 0 });
    const enc = (s: string) => [s.length, ...new TextEncoder().encode(s)];
    const data = Uint8Array.from([4, 0, 0, 0, 62, ...enc("HERO12 Black"), ...enc("0x05"), ...enc("H23.01.02.32.00"), ...enc("C3501325471234"), ...enc("GP25471234"), ...enc("2674f7f65f78")]);
    expect(parseHardwareInfo(data)).toEqual({ modelNumber: 62, modelName: "HERO12 Black", firmware: "H23.01.02.32.00", serial: "C3501325471234", apSsid: "GP25471234" });
  });

  it("parses the media list and leaves out RAW files", () => {
    const { photos, rawSkipped } = parseMediaList({
      media: [
        { d: "100GOPRO", fs: [{ n: "GOPR0001.JPG", s: "2806303", cre: "1765706400" }, { n: "GOPR0002.GPR", s: "100" }, { n: "GX010003.MP4", s: "5" }] },
        { d: "101GOPRO", fs: [{ n: "GOPR0004.JPG" }] },
      ],
    });
    expect(photos).toEqual([
      { path: "100GOPRO/GOPR0001.JPG", size: 2806303, createdAt: 1765706400 },
      { path: "101GOPRO/GOPR0004.JPG", size: undefined, createdAt: undefined },
    ]);
    expect(rawSkipped).toBe(1);
  });

  it("round-trips base64 for BLE values", () => {
    const b = Uint8Array.from([0, 1, 2, 250, 255]);
    expect([...fromBase64(toBase64(b))]).toEqual([...b]);
  });
});
