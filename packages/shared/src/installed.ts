import type { Schemas } from "./client";

/** "What's there": everything the photos show, by kind, and what changed since the last visit. */
export type InstalledList = NonNullable<Schemas["ReportDocument"]["installed"]>;
export type SeenItem = Schemas["ReportSeenItem"];
export type SeenState = Schemas["ReportSeenState"];
export type SeenChange = NonNullable<Schemas["SeenChange"]>;

/** Pipes and cables: "installed", "installed, some loose". Devices: "2 installed, 1 loose". */
export function stateText(s: SeenState, run: boolean): string {
  if (run) {
    const parts = [s.installed && "installed", s.started && "started", s.loose && "loose"].filter(Boolean) as string[];
    if (parts.length === 0) return "not seen";
    return parts.length === 1 ? parts[0]! : `${parts[0]}, some ${parts.slice(1).join(" or ")}`;
  }
  const parts = [s.installed && `${s.installed} installed`, s.started && `${s.started} started`, s.loose && `${s.loose} loose`].filter(Boolean) as string[];
  return parts.length ? parts.join(", ") : "not seen";
}

export type SeenTone = "ok" | "bad" | "neutral";
export const seenChangeView: Record<SeenChange, { label: string; tone: SeenTone }> = {
  New: { label: "New since last visit", tone: "ok" },
  Progress: { label: "Further along", tone: "ok" },
  Same: { label: "No change", tone: "neutral" },
  Less: { label: "Less than last time", tone: "bad" },
  NotSeenNow: { label: "Not seen this time", tone: "neutral" },
};

/** "loose → installed", or the state alone when there is nothing to compare with. */
export function changeText(i: SeenItem): string {
  if (i.change === "NotSeenNow") return `last time ${stateText(i.before!, i.run)}`;
  if (i.before && i.change !== "Same") return `${stateText(i.before, i.run)} → ${stateText(i.state, i.run)}`;
  return stateText(i.state, i.run);
}

/** Today's things first, the ones not seen this time last. */
export const seenNow = (l: InstalledList) => l.items.filter((i) => i.change !== "NotSeenNow");
export const notSeenNow = (l: InstalledList) => l.items.filter((i) => i.change === "NotSeenNow");
