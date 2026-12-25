import { describe, expect, it } from "vitest";
import { linePath, placeAt, placeView, plannedWork, pointInRing, progressColor, ringArea, wallPaths, floorBarHeights, type FloorPlan } from "../src/plan";

const square = (x0: number, y0: number, x1: number, y1: number) => [x0, y0, x1, y0, x1, y1, x0, y1];
const plan = {
  floorId: "f", floorName: "Floor 1", widthM: 20, depthM: 10,
  walls: [{ p: square(0, 0, 1, 0.1), solid: true, holes: [square(0.4, 0, 0.5, 0.1)] }, { p: [0, 0, 1, 1], solid: false, holes: null }],
  flats: [], rooms: [],
  elements: [
    { flatId: "a", roomId: null, system: "heating", type: "Pipe", name: "Heating pipe", unit: "m", quantity: 2, lines: [], points: [] },
    { flatId: "a", roomId: "r", system: "heating", type: "Pipe", name: "Heating pipe", unit: "m", quantity: 3.5, lines: [], points: [] },
    { flatId: null, roomId: null, system: "fire", type: "Pipe", name: "Fire pipe", unit: "m", quantity: 7, lines: [], points: [] },
  ],
} as unknown as FloorPlan;

describe("plan", () => {
  it("draws in metres", () => {
    expect(linePath([0, 0, 0.5, 1], 20, 10)).toBe("M0 0L10 10");
    expect(linePath([0, 0, 0.5, 0, 0.5, 1], 20, 10, true)).toBe("M0 0L10 0L10 10Z");
    const walls = wallPaths(plan);
    expect(walls.solid.match(/Z/g)).toHaveLength(2); // the wall and its opening
    expect(walls.lines).toBe("M0 0L20 10");
  });
  it("finds the smallest place under a tap", () => {
    const places = [{ id: "flat", outline: [square(0, 0, 1, 1)] }, { id: "room", outline: [square(0.2, 0.2, 0.4, 0.4)] }];
    expect(placeAt(places, 0.3, 0.3)?.id).toBe("room");
    expect(placeAt(places, 0.8, 0.8)?.id).toBe("flat");
    expect(placeAt(places, 1.2, 0.5)).toBeNull();
    expect(pointInRing([0, 0, 1, 0, 1, 1, 0.5, 0.2, 0, 1], 0.5, 0.8)).toBe(false); // a notch is outside
    expect(ringArea(square(0, 0, 0.5, 0.5))).toBeCloseTo(0.25);
  });
  it("zooms to a flat with a margin", () => {
    expect(placeView({ outline: [square(0.5, 0, 1, 0.5)] }, plan, 1)).toEqual({ x: 9, y: -1, width: 12, height: 7 });
  });
  it("adds up a flat's planned work over its rooms", () => {
    expect(plannedWork(plan, "a")).toEqual([{ system: "heating", name: "Heating pipe", unit: "m", quantity: 5.5 }]);
    expect(plannedWork(plan, null).map((l) => l.system)).toEqual(["fire"]);
  });
  it("tells flats without a report from flats at 0%", () => {
    expect(progressColor(null)).not.toBe(progressColor(0));
    expect(floorBarHeights([3, 6, null], 10, 44)).toEqual([44, 60, 44]);
  });
});
