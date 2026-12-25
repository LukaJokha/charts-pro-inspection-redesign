import { checkChangeLabel, sinceState, sinceTone, type ChangeState, type CheckTone } from "./checks";
import type { Schemas } from "./client";
import { changeLabel, decisionLabel, type ComparisonChange } from "./labels";
import { scheduleChangeText } from "./schedule";

/**
 * The three groups of findings, as web and mobile show them. The server decides the group and the reason when it makes a
 * finding; here are only the words, the order, and a way to read reports from before the groups.
 */
export type FindingGroup = Schemas["FindingGroup"];
export type FindingKind = Schemas["FindingKind"];
export type GroupCounts = Schemas["GroupCounts"];
export type ReportFinding = Schemas["ReportFinding"];
type Doc = Schemas["ReportDocument"];

export const groupOrder: readonly FindingGroup[] = ["Issue", "Deadline", "Uncertain"];
export const groupLabel: Record<FindingGroup, string> = { Issue: "Issues", Deadline: "Deadlines", Uncertain: "Uncertain" };
export const groupHint: Record<FindingGroup, string> = {
  Issue: "Problems the AI is sure about: defects on the photos, and planned things that are missing.",
  Deadline: "Work that should be done by now, by the schedule, but is not. The latest first.",
  Uncertain: "The AI is not sure about these. A person decides about each one on its own.",
};
/** The tag of an Uncertain finding: what it would be if the AI were sure. */
export const kindLabel: Record<FindingKind, string> = { Ai: "Issue", Missing: "Missing", Overdue: "Overdue" };

export const countIn = (c: GroupCounts, g: FindingGroup): number => (g === "Issue" ? c.issues : g === "Deadline" ? c.deadlines : c.uncertain);
/** "Issues 3 · Deadlines 1 · Uncertain 2" */
export const groupCountsText = (c: GroupCounts): string => groupOrder.map((g) => `${groupLabel[g]} ${countIn(c, g)}`).join(" · ");
/** Only what there is, or only one group of it: "1 issue · 2 deadlines"; empty when there is nothing. */
export const openText = (c: GroupCounts, only?: FindingGroup): string =>
  groupOrder
    .filter((g) => countIn(c, g) > 0 && (!only || g === only))
    .map((g) => `${countIn(c, g)} ${g.toLowerCase()}${g === "Uncertain" || countIn(c, g) === 1 ? "" : "s"}`)
    .join(" · ");

/** The stored group. Reports from before the groups get it by the server's rule, from what they do say. */
export const groupOf = (f: Pick<ReportFinding, "group" | "uncertain" | "kind">): FindingGroup =>
  f.group ?? (f.uncertain ? "Uncertain" : f.kind === "Overdue" ? "Deadline" : "Issue");

/** Why a finding is Uncertain; null in the other groups. */
export const uncertainReason = (f: ReportFinding): string | null =>
  groupOf(f) !== "Uncertain" ? null : (f.uncertainReason ?? (f.question ? "the AI cannot tell from the photo alone" : "the AI is not sure"));

/** Finding number = position in the report's finding list, shown on the circle and in the list. */
export const findingNumbers = (doc: Doc): Map<string, number> => new Map(doc.findings.map((f, i) => [f.id, i + 1]));
/** Where the other panels point to: "Finding 3, in Deadlines". */
export const findingPlaces = (doc: Doc): Map<string, string> => new Map(doc.findings.map((f, i) => [f.id, `Finding ${i + 1}, in ${groupLabel[groupOf(f)]}`]));

/** The camera's file name, or "Photo 3" by its place in the report: photos uploaded from a computer have no name. */
export function photoName(doc: Doc, photoId: string): string {
  const i = doc.photos.findIndex((p) => p.id === photoId);
  return doc.photos[i]?.goProFileName ?? (i < 0 ? "Photo" : `Photo ${i + 1}`);
}

export interface FindingMark {
  finding: ReportFinding;
  n: number;
  ellipse: NonNullable<ReportFinding["ellipse"]>;
}
/** Every circle on one photo: findings of this photo, and those of other photos that are seen here too. */
export const marksOn = (doc: Doc, photoId: string): FindingMark[] =>
  doc.findings.flatMap((finding, i) => [
    ...(finding.photoId === photoId && finding.ellipse ? [{ finding, n: i + 1, ellipse: finding.ellipse }] : []),
    ...(finding.alsoOn ?? []).filter((s) => s.photoId === photoId).map((s) => ({ finding, n: i + 1, ellipse: s.ellipse })),
  ]);
/** The photos a finding is circled on, its clearest one first. Empty when nothing on a photo shows it (late or missing work). */
export const findingPhotos = (doc: Doc, f: ReportFinding): string[] =>
  [...new Set([...(f.ellipse ? [f.photoId] : []), ...(f.alsoOn ?? []).map((s) => s.photoId)])].map((id) => photoName(doc, id));
/** Late and missing work: about the room or the flat, not about one photo. */
export const findingsWithoutPhoto = (doc: Doc): { finding: ReportFinding; n: number }[] =>
  doc.findings.map((finding, i) => ({ finding, n: i + 1 })).filter((x) => findingPhotos(doc, x.finding).length === 0);

export interface LateFacts {
  package: string;
  due: string | null;
  daysLate: number | null;
}
const scheduleItem = (doc: Doc, f: ReportFinding) => (f.kind === "Overdue" ? doc.schedule?.items.find((i) => i.findingId === f.id) : undefined);

/** Overdue findings: the package, the due date and the days late. */
export function lateFacts(doc: Doc, f: ReportFinding): LateFacts {
  const i = scheduleItem(doc, f);
  return { package: f.package ?? i?.package ?? f.title, due: f.due ?? i?.dueLabel ?? null, daysLate: f.daysLate ?? i?.daysLate ?? null };
}
export const daysLateText = (days: number | null): string => (days === null ? "late" : `${days} day${days === 1 ? "" : "s"} late`);

/** The room a finding is in, or "Whole flat". */
export function findingRoom(doc: Doc, f: ReportFinding): string {
  // Older reports did not store it with the finding.
  const room = f.room ?? (f.group ? null : (scheduleItem(doc, f)?.room ?? doc.photos.find((p) => p.id === f.photoId)?.room));
  return room?.name ?? "Whole flat";
}

/** All findings in their groups. The server has sorted them; only older reports need the Deadlines sorted here. */
export function findingsByGroup(doc: Doc): Record<FindingGroup, ReportFinding[]> {
  const of = (g: FindingGroup) => doc.findings.filter((f) => groupOf(f) === g);
  return { Issue: of("Issue"), Deadline: of("Deadline").sort((a, b) => (lateFacts(doc, b).daysLate ?? 0) - (lateFacts(doc, a).daysLate ?? 0)), Uncertain: of("Uncertain") };
}

export function countFindings(doc: Doc, only: (f: ReportFinding) => boolean = () => true): GroupCounts {
  const g = findingsByGroup(doc);
  return { issues: g.Issue.filter(only).length, deadlines: g.Deadline.filter(only).length, uncertain: g.Uncertain.filter(only).length };
}

export interface RoomIssues {
  room: string;
  photos: { photo: Schemas["ReportPhoto"] | undefined; findings: ReportFinding[] }[];
  /** Planned, but not found: there is nothing on a photo to point at. */
  missing: ReportFinding[];
}

/** Issues room by room and photo by photo, in the order the server gave. */
export function issuesByRoom(doc: Doc): RoomIssues[] {
  const rooms = new Map<string, RoomIssues>();
  for (const f of findingsByGroup(doc).Issue) {
    const name = findingRoom(doc, f);
    const room = rooms.get(name) ?? { room: name, photos: [], missing: [] };
    rooms.set(name, room);
    if (f.kind === "Missing") {
      room.missing.push(f);
      continue;
    }
    const onPhoto = room.photos.find((p) => p.findings[0]!.photoId === f.photoId);
    if (onPhoto) onPhoto.findings.push(f);
    else room.photos.push({ photo: doc.photos.find((p) => p.id === f.photoId), findings: [f] });
  }
  return [...rooms.values()];
}

/** What the two buttons say. Rejecting a missing item means: it is there, the AI missed it. */
export const decideWords = (kind: FindingKind | undefined): { approve: string; reject: string } =>
  kind === "Missing" ? { approve: "Really missing", reject: "It is there" } : { approve: "Approve", reject: "Reject" };

/** "Approved", "Rejected", "Rejected: it is there" … */
export const decisionText = (f: ReportFinding): string =>
  decisionLabel[f.decision] + (f.kind !== "Missing" || f.decision === "Pending" ? "" : f.decision === "Approved" ? ": really missing" : ": it is there");

// ----- since the last visit -----

export const changeStates: readonly ChangeState[] = ["New", "Open", "Resolved"];
export const changeStateLabel: Record<ChangeState, string> = { New: "New", Open: "Still open", Resolved: "Resolved" };

export interface GroupChange {
  key: string;
  group: FindingGroup;
  state: ChangeState;
  kind: FindingKind;
  title: string;
  room: string | null;
  /** "Worse", "Done, 12 days late", "Installed since last visit"… */
  text: string;
  tone: CheckTone;
  /** The employee rejected it in this report. */
  rejected: boolean;
  /** Defects only: the photos of both visits, and whether somebody closed it. */
  defect?: Schemas["ReportComparisonItem"];
}

const defectTone: Record<ComparisonChange, CheckTone> = { New: "bad", Worse: "bad", Unchanged: "neutral", Better: "ok", Gone: "ok", NotPhotographed: "neutral", StillVisible: "bad" };

/** What is new, still open or resolved since the compared visit: defects, missing items and late work, each in its group. */
export function changesByGroup(doc: Doc): Record<FindingGroup, GroupChange[]> {
  const all: GroupChange[] = [];
  doc.comparison.findings.forEach((c, i) => {
    const side = c.current ?? c.previous;
    // A defect stays open until somebody closes it, also when the AI does not see it any more.
    const state = c.change === "New" ? "New" : c.closed || (c.change === "Gone" && !c.defectId) ? "Resolved" : "Open";
    all.push({
      key: `defect-${i}`, group: c.group ?? (side?.uncertain ? "Uncertain" : "Issue"), state, kind: "Ai", title: side?.title ?? "", room: null,
      text: changeLabel[c.change], tone: defectTone[c.change], rejected: c.current?.decision === "Rejected", defect: c,
    });
  });
  for (const c of doc.drawingCheck?.items ?? [])
    if (c.change)
      all.push({
        key: c.id, group: c.group ?? (c.fewPhotos ? "Uncertain" : "Issue"), state: sinceState[c.change] ?? "Open", kind: "Missing", title: c.label, room: c.room?.name ?? null,
        text: checkChangeLabel[c.change] ?? c.change, tone: sinceTone(c.change), rejected: false,
      });
  for (const c of doc.schedule?.items ?? [])
    if (c.change)
      all.push({
        key: c.id, group: c.group ?? "Deadline", state: sinceState[c.change] ?? "Open", kind: "Overdue", title: c.package, room: c.room?.name ?? null,
        text: scheduleChangeText(c) ?? c.change, tone: sinceTone(c.change), rejected: !!c.findingId && doc.findings.some((f) => f.id === c.findingId && f.decision === "Rejected"),
      });
  const of = (g: FindingGroup) => all.filter((c) => c.group === g);
  return { Issue: of("Issue"), Deadline: of("Deadline"), Uncertain: of("Uncertain") };
}

/** "New 1 · Still open 2 · Resolved 0" */
export const changeCountsText = (changes: readonly GroupChange[]): string =>
  changeStates.map((s) => `${changeStateLabel[s]} ${changes.filter((c) => c.state === s).length}`).join(" · ");
