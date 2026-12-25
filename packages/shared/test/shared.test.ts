import { describe, expect, it } from "vitest";
import {
  badgePosition,
  containBox,
  ellipseInsidePhoto,
  ellipseToPixels,
  formatDate,
  formatPercent,
  formatPoints,
  pointInEllipse,
  roundHalfAwayFromZero,
} from "../src";

describe("number formatting", () => {
  it("rounds half away from zero to one decimal", () => {
    expect(roundHalfAwayFromZero(2.25)).toBe(2.3);
    expect(roundHalfAwayFromZero(-2.25)).toBe(-2.3);
    expect(roundHalfAwayFromZero(56.25)).toBe(56.3);
    expect(roundHalfAwayFromZero(0.05)).toBe(0.1);
    expect(roundHalfAwayFromZero(1.005, 2)).toBe(1.01);
  });

  it("formats percent with exactly one decimal", () => {
    expect(formatPercent(37.5)).toBe("37.5%");
    expect(formatPercent(50)).toBe("50.0%");
    expect(formatPercent(100)).toBe("100.0%");
    expect(formatPercent(null)).toBe("—");
  });

  it("formats percentage points with a sign", () => {
    expect(formatPoints(25)).toBe("+25.0 pp");
    expect(formatPoints(-3.25)).toBe("−3.3 pp");
    expect(formatPoints(0)).toBe("0.0 pp");
    expect(formatPoints(-0.01)).toBe("0.0 pp");
  });

  it("formats dates without time zone shifts", () => {
    expect(formatDate("2026-12-14")).toBe("14 Dec 2026");
    expect(formatDate("2026-01-05T23:59:00Z")).toBe("5 Jan 2026");
  });
});

describe("ellipse geometry", () => {
  const e = { cx: 0.3, cy: 0.42, rx: 0.08, ry: 0.14 };

  it("scales 0–1 ellipses to pixels", () => {
    const p = ellipseToPixels(e, { width: 1600, height: 1200 });
    expect(p.cx).toBeCloseTo(480);
    expect(p.cy).toBeCloseTo(504);
    expect(p.rx).toBeCloseTo(128);
    expect(p.ry).toBeCloseTo(168);
  });

  it("fits a photo into a box like object-fit: contain", () => {
    expect(containBox({ width: 4000, height: 3000 }, { width: 800, height: 800 })).toEqual({
      x: 0,
      y: 100,
      width: 800,
      height: 600,
    });
  });

  it("hit-tests points", () => {
    expect(pointInEllipse(e, 0.3, 0.42)).toBe(true);
    expect(pointInEllipse(e, 0.37, 0.42)).toBe(true);
    expect(pointInEllipse(e, 0.39, 0.42)).toBe(false);
  });

  it("checks the ellipse stays inside the photo", () => {
    expect(ellipseInsidePhoto(e)).toBe(true);
    expect(ellipseInsidePhoto({ cx: 0.95, cy: 0.5, rx: 0.1, ry: 0.1 })).toBe(false);
  });

  it("keeps the badge inside the photo", () => {
    const top = badgePosition({ cx: 0.5, cy: 0.05, rx: 0.1, ry: 0.05 }, { width: 1000, height: 1000 }, 12);
    expect(top.y).toBeGreaterThan(100);
    const corner = badgePosition({ cx: 0.0, cy: 0.5, rx: 0.1, ry: 0.1 }, { width: 1000, height: 1000 }, 12);
    expect(corner.x).toBe(12);
  });
});
