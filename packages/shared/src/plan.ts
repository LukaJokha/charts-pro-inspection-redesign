import type { Schemas } from "./client";

/**
 * Floor plans come in 0–1 coordinates of one floor (x from the left, y from the top) with the floor's real size in
 * metres. These helpers turn them into SVG paths in metres, so web (<svg>) and mobile (react-native-svg) draw the same
 * picture, and find the flat or room under a tap.
 */

export type FloorPlan = Schemas["FloorPlan"];
export type PlanPlace = Schemas["PlanPlace"];
export type PlanElement = Schemas["PlanElement"];

const r = (v: number) => Math.round(v * 1000) / 1000;

/** One ring or line [x, y, x, y, …] in 0–1 coordinates → "M… L…" in metres. */
export function linePath(points: readonly number[], widthM: number, depthM: number, close = false): string {
  let d = "";
  for (let i = 0; i + 1 < points.length; i += 2) d += `${i === 0 ? "M" : "L"}${r(points[i]! * widthM)} ${r(points[i + 1]! * depthM)}`;
  return close && d ? `${d}Z` : d;
}

export function ringsPath(rings: readonly (readonly number[])[], widthM: number, depthM: number): string {
  return rings.map((ring) => linePath(ring, widthM, depthM, true)).join("");
}

/** The walls as two paths: filled sections (with their openings; draw with the even-odd rule) and plain lines. */
export function wallPaths(plan: FloorPlan): { solid: string; lines: string } {
  let solid = "";
  let lines = "";
  for (const w of plan.walls) {
    if (w.solid) solid += ringsPath([w.p, ...(w.holes ?? [])], plan.widthM, plan.depthM);
    else lines += linePath(w.p, plan.widthM, plan.depthM);
  }
  return { solid, lines };
}

/** All pipes and cables of one system as a single path (a floor has thousands of pieces). */
export function systemPath(elements: readonly PlanElement[], plan: Pick<FloorPlan, "widthM" | "depthM">): string {
  return elements.flatMap((e) => e.lines.map((l) => linePath(l, plan.widthM, plan.depthM))).join("");
}

/** Devices (radiators, sprinklers…) as small squares in one path. */
export function pointsPath(elements: readonly PlanElement[], plan: Pick<FloorPlan, "widthM" | "depthM">, size = 0.16): string {
  let d = "";
  for (const e of elements) {
    if (e.unit === "m") continue; // risers: the pipe itself is enough
    for (let i = 0; i + 1 < e.points.length; i += 2)
      d += `M${r(e.points[i]! * plan.widthM - size)} ${r(e.points[i + 1]! * plan.depthM - size)}h${2 * size}v${2 * size}h${-2 * size}Z`;
  }
  return d;
}

export function pointInRing(ring: readonly number[], x: number, y: number): boolean {
  let inside = false;
  const n = ring.length / 2;
  for (let i = 0, j = n - 1; i < n; j = i++) {
    const ax = ring[2 * i]!, ay = ring[2 * i + 1]!, bx = ring[2 * j]!, by = ring[2 * j + 1]!;
    if (ay > y !== by > y && x < ((bx - ax) * (y - ay)) / (by - ay) + ax) inside = !inside;
  }
  return inside;
}

export function ringArea(ring: readonly number[]): number {
  let sum = 0;
  const n = ring.length / 2;
  for (let i = 0, j = n - 1; i < n; j = i++) sum += (ring[2 * j]! + ring[2 * i]!) * (ring[2 * j + 1]! - ring[2 * i + 1]!);
  return Math.abs(sum / 2);
}

/** The place under a 0–1 point. Where outlines overlap, the smallest wins (as on the server). */
export function placeAt<T extends { outline: readonly (readonly number[])[] }>(places: readonly T[], x: number, y: number): T | null {
  let best: T | null = null;
  let bestArea = Infinity;
  for (const p of places) {
    if (!p.outline.some((ring) => pointInRing(ring, x, y))) continue;
    const area = p.outline.reduce((s, ring) => s + ringArea(ring), 0);
    if (area < bestArea) [best, bestArea] = [p, area];
  }
  return best;
}

export interface ViewBox {
  x: number;
  y: number;
  width: number;
  height: number;
}

/** The part of the plan around a place, in metres, with some air. */
export function placeView(place: Pick<PlanPlace, "outline">, plan: Pick<FloorPlan, "widthM" | "depthM">, margin = 1): ViewBox {
  const xs = place.outline.flatMap((ring) => ring.filter((_, i) => i % 2 === 0)).map((v) => v * plan.widthM);
  const ys = place.outline.flatMap((ring) => ring.filter((_, i) => i % 2 === 1)).map((v) => v * plan.depthM);
  if (xs.length === 0) return { x: 0, y: 0, width: plan.widthM, height: plan.depthM };
  const x = Math.min(...xs) - margin, y = Math.min(...ys) - margin;
  return { x, y, width: Math.max(...xs) + margin - x, height: Math.max(...ys) + margin - y };
}

export interface PlannedLine {
  system: string;
  name: string;
  unit: string;
  quantity: number;
}

/** Planned work of one flat (rooms added together), or of the common area when flatId is null. */
export function plannedWork(plan: Pick<FloorPlan, "elements">, flatId: string | null): PlannedLine[] {
  const sums = new Map<string, PlannedLine>();
  for (const e of plan.elements) {
    if ((e.flatId ?? null) !== flatId) continue;
    const key = `${e.system}|${e.name}|${e.unit}`;
    const line = sums.get(key) ?? { system: e.system, name: e.name, unit: e.unit, quantity: 0 };
    sums.set(key, { ...line, quantity: line.quantity + e.quantity });
  }
  return [...sums.values()].sort((a, b) => a.system.localeCompare(b.system) || a.name.localeCompare(b.name));
}

export function formatQuantity(quantity: number, unit: string): string {
  return unit === "m" ? `${quantity.toFixed(1)} m` : `${Math.round(quantity)} pcs`;
}

/** Fill for a flat by its latest submitted progress: grey without a report, then from amber to green. */
export function progressColor(progress: number | null | undefined): string {
  if (progress === null || progress === undefined) return "#e5e7eb";
  if (progress < 25) return "#fde68a";
  if (progress < 50) return "#fcd34d";
  if (progress < 75) return "#bef264";
  if (progress < 100) return "#86efac";
  return "#4ade80";
}
export const progressLegend: { color: string; label: string }[] = [
  { color: progressColor(null), label: "No report" },
  { color: progressColor(0), label: "0–25%" },
  { color: progressColor(25), label: "25–50%" },
  { color: progressColor(50), label: "50–75%" },
  { color: progressColor(75), label: "75–99%" },
  { color: progressColor(100), label: "100%" },
];

/** Height of each floor in a stacked building view, in proportion, within limits that keep it readable and tappable. */
export function floorBarHeights(heights: readonly (number | null | undefined)[], perMetre: number, min: number): number[] {
  return heights.map((h) => Math.max(min, Math.round((h ?? 3) * perMetre)));
}
