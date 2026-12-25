import type { components } from "./api-types";

type S = components["schemas"];
export type StageStatus = Exclude<S["StageStatus"], "" | null>;
export type PhotoStatus = S["PhotoStatus"];
export type ComparisonChange = S["ComparisonChange"];
export type FindingDecision = S["FindingDecision"];

export const stageStatusLabel: Record<StageStatus, string> = {
  Done: "Done",
  InProgress: "In progress",
  NotStarted: "Not started",
  NotVisible: "Not visible",
};

export const photoStatusLabel: Record<PhotoStatus, string> = {
  Waiting: "Waiting for AI",
  Analyzing: "Analyzing",
  Done: "Analyzed",
  NoIssuesFound: "No issues found",
  Failed: "AI failed",
  Dismissed: "Dismissed",
};

export const changeLabel: Record<ComparisonChange, string> = {
  New: "New",
  Worse: "Worse",
  Unchanged: "Unchanged",
  Better: "Better",
  Gone: "Gone",
  NotPhotographed: "Not photographed",
  StillVisible: "Still there",
};

export const decisionLabel: Record<FindingDecision, string> = {
  Pending: "Waiting for review",
  Approved: "Approved",
  Rejected: "Rejected",
};

/** Colours that read on both light and dark photos. Text labels always accompany them. */
export const findingColor = {
  pending: "#f5a524",
  approved: "#17c964",
  rejected: "#a1a1aa",
  uncertain: "#f5a524",
} as const;

export function colorForDecision(decision: FindingDecision): string {
  return decision === "Approved" ? findingColor.approved : decision === "Rejected" ? findingColor.rejected : findingColor.pending;
}
