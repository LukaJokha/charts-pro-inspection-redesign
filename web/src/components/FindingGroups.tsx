import { useEffect, useState, type ReactNode } from "react";
import { daysLateText, findingPhotos, findingRoom, findingsByGroup, formatDateTime, groupOf, issuesByRoom, kindLabel, lateFacts, photoName, uncertainReason, urgencyLabel, type FindingGroup, type ReportFinding } from "@inspection/shared";
import type { S } from "../api";
import { Badge } from "./ui";

type Doc = S["ReportDocument"];

/** The findings of one group, laid out the way it is read: Issues by room and photo, Deadlines the latest first, Uncertain one by one. */
export function GroupFindings({ doc, group, row }: { doc: Doc; group: FindingGroup; row: (f: ReportFinding) => ReactNode }) {
  if (group !== "Issue") return <ol className="finding-list">{findingsByGroup(doc)[group].map(row)}</ol>;
  return issuesByRoom(doc).map((r) => (
    <section key={r.room} data-testid={`room-${r.room}`}>
      <h4>{r.room}</h4>
      {r.photos.map(({ photo, findings }) => (
        <div key={findings[0]!.photoId} className="photo-issues" data-testid="photo-issues">
          <p className="muted small">
            {photoName(doc, findings[0]!.photoId)}
            {photo && `, ${formatDateTime(photo.capturedAt, doc.timeZone)}`}
          </p>
          <ol className="finding-list">{findings.map(row)}</ol>
        </div>
      ))}
      {r.missing.length > 0 && (
        <div className="photo-issues" data-testid="missing-issues">
          <p className="muted small">Planned in the drawing, not found on the photos</p>
          <ol className="finding-list">{r.missing.map(row)}</ol>
        </div>
      )}
    </section>
  ));
}

/** Scrolls the list to a finding picked at the photos. State, not a direct call: on the review page its tab may have to open first. */
export function useShowFinding(): (id: string) => void {
  const [target, setTarget] = useState<{ id: string } | null>(null);
  useEffect(() => {
    if (target) document.getElementById(`finding-${target.id}`)?.scrollIntoView({ block: "nearest" });
  }, [target]);
  return (id) => setTarget({ id });
}

/** What a finding says. Uncertain ones start with the reason and carry a tag with their kind; late work shows the dates. */
export function FindingBody({ doc, f, n }: { doc: Doc; f: ReportFinding; n: number | undefined }) {
  const group = groupOf(f);
  const why = uncertainReason(f);
  const late = f.kind === "Overdue" ? lateFacts(doc, f) : null;
  const photos = findingPhotos(doc, f);
  return (
    <>
      {why && (
        <p className="why" data-testid="uncertain-reason">
          Why uncertain: {why}
        </p>
      )}
      <div className="finding-title">
        <span className={`finding-n ${f.uncertain ? "uncertain" : ""}`}>{n}</span>
        <strong data-testid="finding-title">{late?.package ?? f.title}</strong>
        {group === "Uncertain" && (
          <Badge testId="kind">
            {kindLabel[f.kind ?? "Ai"]}
          </Badge>
        )}
        {f.urgency && !late && <Badge tone={f.urgency === "Now" ? "bad" : f.urgency === "Soon" ? "warn" : "neutral"}>{urgencyLabel[f.urgency]}</Badge>}
        {group !== "Issue" && <span className="muted small">{findingRoom(doc, f)}</span>}
      </div>
      {late && (
        <p className="late-facts" data-testid="late-facts">
          <strong>{daysLateText(late.daysLate)}</strong>
          {late.due && ` · due ${late.due}`}
        </p>
      )}
      <p className="small">{f.description}</p>
      {photos.length > 1 && (
        <p className="small muted" data-testid="finding-photos">
          Circled on: {photos.join(", ")}
        </p>
      )}
      {f.question && <p className="small">To check: {f.question}</p>}
      {(late ? doc.schedule?.plan : f.kind === "Missing" && doc.drawingCheck) && (
        <a className="small" href={late ? "#schedule" : "#drawing-check"}>
          Show on the plan
        </a>
      )}
    </>
  );
}
