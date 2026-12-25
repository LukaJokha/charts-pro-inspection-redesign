import { describe, expect, it } from "vitest";
import { changeText, stateText, type SeenItem } from "../src/installed";

const item = (p: Partial<SeenItem>): SeenItem => ({ key: "water|Pipe", label: "Water supply pipe", type: "Pipe", run: true, state: { installed: 0, started: 0, loose: 0 }, photoId: "p", what: "", before: null, change: null, ...p });

describe("what's there", () => {
  it("says the state in words", () => {
    expect(stateText({ installed: 1, started: 0, loose: 0 }, true)).toBe("installed");
    expect(stateText({ installed: 1, started: 0, loose: 1 }, true)).toBe("installed, some loose");
    expect(stateText({ installed: 2, started: 0, loose: 1 }, false)).toBe("2 installed, 1 loose");
    expect(stateText({ installed: 0, started: 0, loose: 0 }, false)).toBe("not seen");
  });
  it("shows the change from last time", () => {
    expect(changeText(item({ state: { installed: 1, started: 0, loose: 0 }, before: { installed: 0, started: 0, loose: 1 }, change: "Progress" }))).toBe("loose → installed");
    expect(changeText(item({ state: { installed: 1, started: 0, loose: 0 }, before: { installed: 1, started: 0, loose: 0 }, change: "Same" }))).toBe("installed");
    expect(changeText(item({ before: { installed: 1, started: 0, loose: 0 }, change: "NotSeenNow" }))).toBe("last time installed");
    expect(changeText(item({ run: false, state: { installed: 3, started: 0, loose: 0 }, before: { installed: 1, started: 0, loose: 0 }, change: "Progress" }))).toBe("1 installed → 3 installed");
  });
});
