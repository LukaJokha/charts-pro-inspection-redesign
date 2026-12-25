import type { Schemas } from "./client";
import { formatQuantity, type PlanElement } from "./plan";

/** The comparison of the photos with the drawing, as web and mobile show it. */
export type DrawingCheck = NonNullable<Schemas["ReportDocument"]["drawingCheck"]>;
export type ReportCheck = Schemas["ReportCheck"];

export type CheckTone = "ok" | "bad" | "warn" | "neutral";
export interface CheckView {
  tone: CheckTone;
  /** "2 of 3 seen", "seen", "not seen"… */
  text: string;
  color: string;
}

export const checkColors: Record<CheckTone, string> = { ok: "#16a34a", bad: "#dc2626", warn: "#d97706", neutral: "#9ca3af" };
const view = (tone: CheckTone, text: string): CheckView => ({ tone, text, color: checkColors[tone] });

export function describeCheck(c: ReportCheck): CheckView {
  const device = c.unit !== "m";
  const planned = Math.round(c.planned);
  if (c.status === "NotDue") return view("neutral", "not checked yet");
  if (c.status === "NotChecked") return view("neutral", "no photos from inside");
  if (c.status === "Unclear") return view("warn", `a ${c.type.toLowerCase()} was seen, kind unclear`);
  if (c.status === "Present") return view("ok", device ? `${Math.min(c.seen, planned)} of ${planned} seen` : "seen");
  if (c.present) return view("ok", "there, says the employee");
  const gap = device ? `${c.seen} of ${planned} seen` : "not seen";
  return view("bad", c.decision === "Approved" ? `${gap}, missing` : gap);
}

/** "3 planned" or "86.4 m planned". */
export const plannedText = (c: ReportCheck) => (c.unit === "m" ? `${formatQuantity(c.planned, "m")} planned` : `${Math.round(c.planned)} planned`);

export const checkChangeLabel: Record<string, string> = {
  InstalledSince: "Installed since last visit",
  StillMissing: "Still missing",
  NewlyMissing: "Newly missing",
  NotCheckedNow: "Missing last time, not checked this time",
};

/** Since the last visit, for missing items and late work alike: something new, still open, or resolved. */
export type ChangeState = "New" | "Open" | "Resolved";
export const sinceState: Record<string, ChangeState> = {
  NewlyMissing: "New",
  NewlyLate: "New",
  StillMissing: "Open",
  StillLate: "Open",
  NotCheckedNow: "Open",
  InstalledSince: "Resolved",
  DoneLate: "Resolved",
  StartedLate: "Resolved",
  DateMoved: "Resolved",
};
export const sinceTone = (change: string): CheckTone => (sinceState[change] === "Resolved" ? "ok" : change === "NotCheckedNow" ? "neutral" : "bad");

/** The check a planned element belongs to. With devices the whole group gets one colour: a photo does not tell which one is missing. */
export function checkOf(e: PlanElement, items: readonly ReportCheck[]): ReportCheck | undefined {
  const key = e.unit === "m" ? `${e.system}|${e.type}` : `|${e.type}`;
  const byRoom = items.some((i) => i.room);
  return items.find((i) => i.key === key && (!byRoom || (i.room?.id ?? null) === (e.roomId ?? null)));
}

/** The plan's elements in the four colours, ready to draw. Grey first, so that red ends up on top. */
export function elementsByTone(elements: readonly PlanElement[], items: readonly ReportCheck[]): { tone: CheckTone; color: string; elements: PlanElement[] }[] {
  return (["neutral", "ok", "warn", "bad"] as const).map((tone) => ({
    tone,
    color: checkColors[tone],
    elements: elements.filter((e) => {
      const c = checkOf(e, items);
      return !!c && describeCheck(c).tone === tone;
    }),
  }));
}

export const urgencyLabel: Record<NonNullable<Schemas["Urgency"]>, string> = { Now: "Now", Soon: "Soon", Later: "Later" };
