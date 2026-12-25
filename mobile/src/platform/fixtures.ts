import { Asset } from "expo-asset";
import { File } from "expo-file-system";
import { cacheDirectory, copyAsync } from "expo-file-system/legacy";
import type { FixtureSource } from "../gopro/FakeGoProCamera";

// Bundled only so the fake GoPro (EXPO_PUBLIC_FAKE_GOPRO=1) can serve real JPEG bytes in tests on an emulator.
const modules: Record<string, number> = {
  "older-1.jpg": require("../../../fixtures/older-1.jpg"),
  "older-2.jpg": require("../../../fixtures/older-2.jpg"),
  "day1-flat2b.jpg": require("../../../fixtures/day1-flat2b.jpg"),
  "day2-flat2b.jpg": require("../../../fixtures/day2-flat2b.jpg"),
  "corridor.jpg": require("../../../fixtures/corridor.jpg"),
  "broken.jpg": require("../../../fixtures/broken.jpg"),
  "day3-windows-only.jpg": require("../../../fixtures/day3-windows-only.jpg"),
};

export const bundledFixtures: FixtureSource = {
  async load(name) {
    const mod = modules[name];
    if (mod === undefined) throw new Error(`Unknown fixture ${name}`);
    const asset = Asset.fromModule(mod);
    await asset.downloadAsync();
    const uri = asset.localUri ?? asset.uri;
    if (uri.includes("://")) return new File(uri).bytes();
    // In an Android release build the photo is a resource with only a name; copy it out to read it.
    const copy = `${cacheDirectory}fixture-${name}`;
    await copyAsync({ from: uri, to: copy });
    return new File(copy).bytes();
  },
};
