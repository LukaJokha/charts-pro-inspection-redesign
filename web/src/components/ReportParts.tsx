import {
  changeCountsText, changesByGroup, changeStateLabel, changeStates, countFindings, decisionText, findingsWithoutPhoto, formatDate, formatDateTime, formatPercent, formatPoints, formatVisit, groupCountsText, groupLabel, groupOrder, marksOn, photoName,
  photoStatusLabel, stageStatusLabel, type GroupChange,
} from "@inspection/shared";
import type { S } from "../api";
import { Badge } from "./ui";
import { PhotoView, type Mark } from "./PhotoView";

type Doc = S["ReportDocument"];
type Finding = S["ReportFinding"];

export function ReportHeader({ doc }: { doc: Doc }) {
  return (
    <div className="report-head">
      <div>
        <h2 data-testid="report-location">
          {doc.floor.name} / Flat {doc.flat.name}
        </h2>
        <p className="muted">
          Visit of <strong data-testid="visit-date">{formatVisit(doc.visitDate, doc.visitNumber)}</strong>
          {doc.submittedBy && (
            <>
              {" "}
              · submitted by <strong data-testid="report-employee">{doc.submittedBy.name}</strong> on {formatDateTime(doc.submittedAt, doc.timeZone)}
            </>
          )}
        </p>
        {(doc.findings.length > 0 || doc.status === "Submitted") && (
          <p>
            <strong data-testid="group-counts">{groupCountsText(countFindings(doc))}</strong>
          </p>
        )}
      </div>
      <div className="report-head-badges">
        <Badge tone={doc.status === "Submitted" ? "ok" : "warn"} testId="report-status">
          {doc.status === "Submitted" ? "Submitted (final)" : "Draft"}
        </Badge>
        {doc.ai.demo && <Badge tone="info">Demo AI</Badge>}
      </div>
    </div>
  );
}

export function AiNotice({ doc }: { doc: Doc }) {
  return <p className="ai-notice small">{doc.ai.notice}</p>;
}

export function PhotosWithFindings(props: {
  doc: Doc;
  projectId: string;
  selectedId?: string | null;
  onSelect?: (id: string) => void;
  showStatus?: boolean;
  photoActions?: (photo: S["ReportPhoto"]) => React.ReactNode;
}) {
  const elsewhere = findingsWithoutPhoto(props.doc);
  const link = (f: Finding, n: number) => (
    <li key={f.id} className={f.decision === "Rejected" ? "rejected" : undefined}>
      <button type="button" className="link-button small" onClick={() => props.onSelect?.(f.id)}>
        {n}. {f.title}
      </button>
      {f.decision === "Rejected" && <span className="small muted">{decisionText(f)}</span>}
    </li>
  );
  const photos = props.doc.photos.filter((p) => p.status !== "Dismissed" || props.showStatus);
  return (
    <div className="photo-grid">
      {photos.map((photo) => {
        // Late work the model did not locate has no circle: it is in the box after the photos, and on the floor plan.
        const circled = marksOn(props.doc, photo.id);
        const marks: Mark[] = circled.map(({ finding: f, n, ellipse }) => ({ id: f.id, n, ellipse, uncertain: f.uncertain, rejected: f.decision === "Rejected" }));
        const listed = circled.filter((m, i) => circled.findIndex((x) => x.finding.id === m.finding.id) === i);
        const expected = (props.doc.drawingCheck?.placed ?? []).filter((m) => m.photoId === photo.id);
        marks.push(...expected.map((m, i) => ({ id: `expected-${m.checkId}-${i}`, n: "", ellipse: m.ellipse, uncertain: false, expected: m.label, likely: m.likely ?? false })));
        return (
          <PhotoView
            key={photo.id}
            projectId={props.projectId}
            photo={photo}
            marks={marks}
            selectedId={props.selectedId}
            onSelect={props.onSelect}
            showOriginalLink
            caption={
              <span className="photo-caption">
                <span>
                  {photo.room ? <strong data-testid="photo-room">{photo.room.name} · </strong> : null}
                  {photoName(props.doc, photo.id)}
                </span>
                <span className="muted small">
                  {formatDateTime(photo.capturedAt, props.doc.timeZone)}
                  {photo.captureTimeSource === "Upload" ? " (upload time, no EXIF)" : ""} · {photo.cameraModel ?? "Unknown camera"}
                </span>
                {props.showStatus && (
                  <span data-testid="photo-status" className={`photo-status status-${photo.status}`}>
                    {photoStatusLabel[photo.status]}
                    {photo.statusReason ? ` — ${photo.statusReason}` : ""}
                  </span>
                )}
                {listed.length > 0 && <ul className="photo-findings" data-testid="photo-findings">{listed.map((m) => link(m.finding, m.n))}</ul>}
                {expected.length > 0 && (
                  <span className="small placed-box" data-testid="photo-expected">
                    <span className="placed-note">
                      <span className="placed-swatch" /> <strong>Planned, not found. Blue marks where the drawing puts it:</strong>
                    </span>
                    <ul>
                      {expected.map((m, i) => (
                        <li key={i}>
                          <strong>{m.label}</strong>
                          {m.likely ? " (probably)" : ""}: {m.note}
                        </li>
                      ))}
                    </ul>
                    <span className="muted">Matched by AI from the drawing; check it on site.</span>
                  </span>
                )}
                {props.photoActions?.(photo)}
              </span>
            }
          />
        );
      })}
      {elsewhere.length > 0 && (
        <section className="card" data-testid="not-on-photos">
          <h3>Not tied to one photo</h3>
          <p className="muted small">Late or missing work: it is about the room or the whole flat, so there is nothing to circle.</p>
          <ul className="photo-findings">{elsewhere.map((x) => link(x.finding, x.n))}</ul>
        </section>
      )}
    </div>
  );
}

export function ProgressPanel({ doc }: { doc: Doc }) {
  const p = doc.progress;
  const unit = doc.schedule ? "work packages" : "stages";
  return (
    <section className="card" data-testid="progress-panel">
      <div className="panel-head">
        <h3>AI progress estimate</h3>
        <span className="big-number" data-testid="progress-percent">
          {p.ready ? formatPercent(p.percent) : "—"}
        </span>
      </div>
      <p className="muted small">
        Read-only: this is the AI's estimate. {p.doneCount} done and {p.inProgressCount} in progress of {p.stageCount} {unit}. 100 × (Done + 0.5 × In progress) ÷ {unit}.
        {doc.schedule ? " With a published schedule, the flat's work packages are counted; work in a draft schedule is not." : ""}
      </p>
      {!p.ready && <p className="muted">The estimate appears when the photos have been analyzed.</p>}
      <table className="table stages">
        <thead>
          <tr>
            <th>{doc.schedule ? "Work package" : "Stage"}</th>
            <th>Status</th>
            <th>Reason</th>
          </tr>
        </thead>
        <tbody>
          {p.stages.map((s) => (
            <tr key={s.stageId} data-testid={`stage-${s.name}`}>
              <td>{s.name}</td>
              <td>
                <span className={`stage-status st-${s.status}`} data-testid="stage-status">
                  {stageStatusLabel[s.status as keyof typeof stageStatusLabel] ?? s.status}
                </span>
                {s.label && (
                  <div className="muted small" data-testid="stage-label">
                    {s.label}
                  </div>
                )}
              </td>
              <td className="small">{s.reason ?? <span className="muted">—</span>}</td>
            </tr>
          ))}
        </tbody>
      </table>
    </section>
  );
}

export function ComparisonPanel(props: {
  doc: Doc;
  projectId: string;
  onRetry?: () => void;
  retrying?: boolean;
  /** In review: the employee says that a defect is fixed (or not after all). */
  onDefect?: (defectId: string, close: boolean) => void;
  defectBusy?: boolean;
}) {
  const c = props.doc.comparison;
  const changes = changesByGroup(props.doc);
  return (
    <section className="card" data-testid="comparison-panel">
      <h3>Comparison with the previous visit</h3>
      {c.notSubmittedNotices.map((n) => (
        <p key={n} className="alert alert-warn small" data-testid="not-submitted-notice">
          {n}
        </p>
      ))}
      {c.message && (
        <p data-testid="comparison-message" className={c.kind === "Failed" ? "error" : c.kind === "Pending" ? "muted" : ""}>
          {c.message}
        </p>
      )}
      {c.kind === "Failed" && props.onRetry && (
        <button className="button" onClick={props.onRetry} disabled={props.retrying}>
          Retry comparison
        </button>
      )}
      {c.kind === "Compared" && (
        <>
          <div className="progress-change">
            <span data-testid="previous-percent">{formatPercent(c.previousPercent)}</span>
            <span aria-hidden>→</span>
            <span data-testid="current-percent">{formatPercent(c.currentPercent)}</span>
            <span className={`points ${c.changePoints && c.changePoints > 0 ? "up" : ""}`} data-testid="change-points">
              {formatPoints(c.changePoints)}
            </span>
          </div>
          <div className="two-col">
            <div>
              <h4>Stages done since {formatVisit(c.baseVisitDate, c.baseVisitNumber)}</h4>
              <p data-testid="stages-done-since">{c.stagesDoneSince.length ? c.stagesDoneSince.join(", ") : "None"}</p>
            </div>
            <div>
              <h4>Stages still remaining</h4>
              <p data-testid="stages-remaining">{c.stagesRemaining.length ? c.stagesRemaining.join(", ") : "None"}</p>
            </div>
          </div>
          {groupOrder.every((g) => changes[g].length === 0) && <p className="muted">No findings on either visit.</p>}
          {groupOrder
            .filter((g) => changes[g].length > 0)
            .map((g) => (
              <div key={g} className="group-part" data-testid={`changes-${g}`}>
                <h4>
                  {groupLabel[g]}{" "}
                  <span className="muted small" data-testid="change-counts">
                    {changeCountsText(changes[g])}
                  </span>
                </h4>
                {changeStates.map((state) => {
                  const list = changes[g].filter((x) => x.state === state);
                  if (list.length === 0) return null;
                  return (
                    <div key={state} data-testid={`state-${state}`}>
                      <h5>{changeStateLabel[state]}</h5>
                      <ul className="comparison-list">
                        {list.map((x) => (
                          <ChangeRow key={x.key} change={x} {...props} />
                        ))}
                      </ul>
                    </div>
                  );
                })}
              </div>
            ))}
        </>
      )}
    </section>
  );
}

/** One thing that is new, still open or resolved. Defects show the photos of both visits. */
function ChangeRow({ change, doc, projectId, onDefect, defectBusy }: { change: GroupChange; doc: Doc; projectId: string; onDefect?: (defectId: string, close: boolean) => void; defectBusy?: boolean }) {
  const c = doc.comparison;
  const item = change.defect;
  return (
    <li className="comparison-item" data-testid="comparison-item">
      <div className="comparison-item-head">
        <Badge tone={change.tone} testId="change">
          {change.text}
        </Badge>
        <strong data-testid="comparison-title">{change.title}</strong>
        {change.room && <span className="muted small">{change.room}</span>}
        {change.rejected && <Badge testId="rejected">Rejected</Badge>}
        {item && <span className="muted small">{item.note}</span>}
      </div>
      {item?.openSince && (
        <div className="finding-actions" data-testid={`defect-${item.previous?.title}`}>
          <span className="small">{item.closed ? "Closed: fixed." : `Open since ${formatDate(item.openSince)}.`}</span>
          {!item.closed && item.change === "Gone" && <span className="small">The AI does not see it any more. It stays open until somebody closes it.</span>}
          {onDefect && item.defectId && (
            <button className={`button small ${item.closed ? "" : "button-ok"}`} disabled={defectBusy} onClick={() => onDefect(item.defectId!, !item.closed)}>
              {item.closed ? "Open again" : "Fixed, close it"}
            </button>
          )}
        </div>
      )}
      {item && (
        <div className="side-by-side">
          <Side label={item.previous?.seenOn && item.previous.seenOn !== c.baseVisitDate ? `Last seen (${formatDate(item.previous.seenOn)})` : `Previous (${formatVisit(c.baseVisitDate, c.baseVisitNumber)})`} side={item.previous} projectId={projectId} />
          <Side label={`This visit (${formatVisit(doc.visitDate, doc.visitNumber)})`} side={item.current} projectId={projectId} doc={doc} missing={item.change === "NotPhotographed" ? "Not photographed on this visit" : item.change === "StillVisible" ? "Still visible in this visit's photos (no new finding)" : undefined} />
        </div>
      )}
    </li>
  );
}

function Side({ label, side, projectId, doc, missing = "Not present" }: { label: string; side?: S["ComparedSide"] | null; projectId: string; doc?: Doc; missing?: string }) {
  if (!side)
    return (
      <div className="side empty">
        <div className="muted small">{label}</div>
        <p className="muted">{missing}</p>
      </div>
    );
  // Preview sizes for the current visit's photos are in the document; earlier photos keep the 4:3 GoPro shape.
  const photo = doc?.photos.find((p) => p.id === side.photoId);
  return (
    <div className="side">
      <div className="muted small">{label}</div>
      <PhotoView
        projectId={projectId}
        photo={{ id: side.photoId, previewWidth: photo?.previewWidth ?? 1600, previewHeight: photo?.previewHeight ?? 1200 }}
        marks={[{ id: side.findingId, n: "", ellipse: side.ellipse, uncertain: side.uncertain }]}
      />
      <p className="small">{side.description}</p>
    </div>
  );
}
