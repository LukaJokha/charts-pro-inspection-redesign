import type { Schemas } from "./client";

/** The work schedule, as web and mobile show it. */
export type ScheduleSection = NonNullable<Schemas["ReportDocument"]["schedule"]>;
export type PackageCheck = Schemas["ReportPackageCheck"];
export type ScheduleResult = Schemas["ScheduleResult"];
export type SeenStateName = Schemas["SeenState"];
export type ExpectedStateName = Schemas["ExpectedState"];

export const resultColors: Record<ScheduleResult, string> = { OnTrack: "#16a34a", Late: "#dc2626", NotDue: "#9ca3af", NotChecked: "#d97706" };
export const resultTone: Record<ScheduleResult, "ok" | "bad" | "neutral" | "warn"> = { OnTrack: "ok", Late: "bad", NotDue: "neutral", NotChecked: "warn" };
export const resultLabel: Record<ScheduleResult, string> = { OnTrack: "On track", Late: "Late", NotDue: "Not due yet", NotChecked: "Not checked" };
export const expectedLabel: Record<ExpectedStateName, string> = { Done: "should be done", InProgress: "should be in progress", NotDue: "not due yet" };
export const seenLabel: Record<SeenStateName, string> = { Done: "done", InProgress: "in progress", NotStarted: "not started", NotChecked: "not checked" };

/** "Late, 31 days" / "On track" / "Not due yet" / "Not checked". */
export function resultText(c: { result: ScheduleResult; daysLate?: number | null }): string {
  return c.result === "Late" ? `Late, ${c.daysLate} day${c.daysLate === 1 ? "" : "s"}` : resultLabel[c.result];
}

/** "Blocks: due 31 Mar 2027, 31 days late". */
export function lateLine(c: PackageCheck): string {
  return `${c.package}: due ${c.dueLabel}, ${c.daysLate} day${c.daysLate === 1 ? "" : "s"} late`;
}

/** Since the last visit: "Done, 32 days late", "Still late", "Newly late"… */
export function scheduleChangeText(c: PackageCheck): string | null {
  const days = `${c.doneDaysLate} day${c.doneDaysLate === 1 ? "" : "s"} late`;
  if (c.change === "DoneLate") return `Done, ${days}`;
  if (c.change === "StartedLate") return `Started, ${days}`;
  if (c.change === "DateMoved") return "Not late any more: the date was moved";
  if (c.change === "StillLate") return "Still late";
  if (c.change === "NewlyLate") return "Newly late";
  if (c.change === "NotCheckedNow") return "Late last time, not checked this time";
  return null;
}

/** Late first, then not checked, on track, not due. */
export function sortChecks(items: readonly PackageCheck[]): PackageCheck[] {
  const order: Record<ScheduleResult, number> = { Late: 0, NotChecked: 1, OnTrack: 2, NotDue: 3 };
  return [...items].sort((a, b) => order[a.result] - order[b.result]);
}

/** The worst of several results (for a floor or a flat). */
export function worstResult(results: readonly ScheduleResult[]): ScheduleResult | null {
  for (const r of ["Late", "OnTrack", "NotChecked", "NotDue"] as const) if (results.includes(r)) return r;
  return null;
}

/** Position of a date between two others, 0–1, for a timeline. */
export function timelineX(date: string, from: string, to: string): number {
  const t = (d: string) => new Date(`${d}T00:00:00Z`).getTime();
  return Math.min(1, Math.max(0, (t(date) - t(from)) / Math.max(1, t(to) - t(from))));
}

/** Whole years around the packages: the timeline's range and its year ticks. */
export function timelineRange(dates: readonly string[]): { from: string; to: string; years: number[] } {
  const years = dates.map((d) => Number(d.slice(0, 4)));
  const first = Math.min(...years);
  const last = Math.max(...years) + 1;
  return { from: `${first}-01-01`, to: `${last}-01-01`, years: Array.from({ length: last - first + 1 }, (_, i) => first + i) };
}
