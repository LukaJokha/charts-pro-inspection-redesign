import { useState } from "react";
import { Link, useNavigate, useParams } from "react-router";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { countIn, decideWords, decisionText, findingNumbers, findingPlaces, findingsByGroup, formatVisit, groupHint, groupLabel, groupOf, groupOrder, type FindingGroup, type ReportFinding } from "@inspection/shared";
import { api, unwrap, type S } from "../api";
import { Badge, ConfirmDialog, ErrorBox, Loading } from "../components/ui";
import { FindingBody, GroupFindings, useShowFinding } from "../components/FindingGroups";
import { AiNotice, ComparisonPanel, PhotosWithFindings, ProgressPanel, ReportHeader } from "../components/ReportParts";
import { DrawingCheckPanel } from "../components/DrawingCheckPanel";
import { InstalledPanel } from "../components/InstalledPanel";
import { SchedulePanel } from "../components/SchedulePanel";
import { useProject } from "./ProjectLayout";

const busy = (p: S["ReportPhoto"]) => p.status === "Waiting" || p.status === "Analyzing";

/** UC-06 to UC-10 and UC-12: the employee reviews the AI's draft, sees progress and comparison, and submits. */
export function ReviewPage() {
  const { projectId } = useProject();
  const { visitId = "" } = useParams();
  const qc = useQueryClient();
  const navigate = useNavigate();
  const key = ["review", projectId, visitId];
  const path = { projectId, visitId };

  const review = useQuery({
    queryKey: key,
    queryFn: () => unwrap(api.GET("/api/v1/projects/{projectId}/visits/{visitId}/review", { params: { path } })),
    // Status updates use polling: every 3 s while photos are analyzed or the comparison runs.
    refetchInterval: (q) => {
      const d = q.state.data;
      if (!d) return false;
      return d.report.photos.some(busy) || d.review.comparisonState === "Pending" || d.report.drawingCheck?.placing ? 3_000 : false;
    },
  });
  const refresh = () => qc.invalidateQueries({ queryKey: key });

  const [selected, setSelected] = useState<string | null>(null);
  const showFinding = useShowFinding();
  const [rejecting, setRejecting] = useState<string | null>(null);
  const [comment, setComment] = useState("");
  const [group, setGroup] = useState<FindingGroup>("Issue");
  const [approveAllIn, setApproveAllIn] = useState<FindingGroup | null>(null);
  const [submitOpen, setSubmitOpen] = useState(false);

  const decide = useMutation({
    mutationFn: ({ id, decision, comment }: { id: string; decision: "approve" | "reject"; comment?: string }) =>
      decision === "approve"
        ? unwrap(api.POST("/api/v1/projects/{projectId}/findings/{findingId}/approve", { params: { path: { projectId, findingId: id } } }))
        : unwrap(api.POST("/api/v1/projects/{projectId}/findings/{findingId}/reject", { params: { path: { projectId, findingId: id } }, body: { comment: comment || null } })),
    onSuccess: (_, { id }) => {
      // The next finding's form may be open already while this one was being saved.
      setRejecting((r) => (r === id ? null : r));
      refresh();
    },
  });

  const preview = useQuery({
    queryKey: [...key, "approve-all", approveAllIn],
    queryFn: () => unwrap(api.GET("/api/v1/projects/{projectId}/visits/{visitId}/approve-all", { params: { path, query: { group: approveAllIn! } } })),
    enabled: !!approveAllIn,
    staleTime: 0,
  });
  const approveAll = useMutation({
    mutationFn: (body: { group: FindingGroup; expectedCount: number }) => unwrap(api.POST("/api/v1/projects/{projectId}/visits/{visitId}/approve-all", { params: { path }, body })),
    onSuccess: () => {
      setApproveAllIn(null);
      refresh();
    },
  });
  const submit = useMutation({
    mutationFn: () => unwrap(api.POST("/api/v1/projects/{projectId}/visits/{visitId}/submit", { params: { path } })),
    onSuccess: () => {
      qc.invalidateQueries({ queryKey: ["drafts", projectId] });
      qc.invalidateQueries({ queryKey: ["reports", projectId] });
      qc.invalidateQueries({ queryKey: ["project", projectId] });
      navigate(`/projects/${projectId}/reports/${visitId}`, { replace: true });
    },
  });
  const photoAction = useMutation({
    mutationFn: ({ photoId, action }: { photoId: string; action: "retry" | "dismiss" }) =>
      action === "retry"
        ? unwrap(api.POST("/api/v1/projects/{projectId}/photos/{photoId}/retry", { params: { path: { projectId, photoId } } }))
        : unwrap(api.POST("/api/v1/projects/{projectId}/photos/{photoId}/dismiss", { params: { path: { projectId, photoId } } })),
    onSuccess: refresh,
  });
  const retryComparison = useMutation({
    mutationFn: () => unwrap(api.POST("/api/v1/projects/{projectId}/visits/{visitId}/comparison/retry", { params: { path } })),
    onSuccess: refresh,
  });

  const defect = useMutation({
    mutationFn: ({ id, close }: { id: string; close: boolean }) =>
      close
        ? unwrap(api.POST("/api/v1/projects/{projectId}/defects/{defectId}/close", { params: { path: { projectId, defectId: id } }, body: { comment: null, visitId } }))
        : unwrap(api.POST("/api/v1/projects/{projectId}/defects/{defectId}/reopen", { params: { path: { projectId, defectId: id } } })),
    onSuccess: refresh,
  });

  if (review.isPending) return <Loading />;
  if (review.isError)
    return (
      <>
        <ErrorBox error={review.error} />
        <Link to="../drafts">Back to drafts</Link>
      </>
    );

  const { report: doc, review: info } = review.data;
  const numbers = findingNumbers(doc);
  const analyzing = doc.photos.some(busy);
  const findings = findingsByGroup(doc);
  const reallyMissing = approveAllIn ? findings[approveAllIn].filter((f) => f.kind === "Missing" && f.decision === "Pending").length : 0;

  const row = (f: ReportFinding) => {
    const words = decideWords(f.kind);
    return (
      <li
        key={f.id}
        id={`finding-${f.id}`}
        className={`finding ${selected === f.id ? "selected" : ""} ${f.uncertain ? "is-uncertain" : ""}`}
        data-testid="finding"
        data-decision={f.decision}
        onMouseEnter={() => setSelected(f.id)}
      >
        <FindingBody doc={doc} f={f} n={numbers.get(f.id)} />
        <div className="finding-actions">
          <Badge tone={f.decision === "Approved" ? "ok" : f.decision === "Rejected" ? "neutral" : "warn"} testId="decision">
            {decisionText(f)}
            {f.decidedInBulk ? " (Approve all)" : ""}
          </Badge>
          {f.decision !== "Approved" && (
            <button className="button small button-ok" onClick={() => decide.mutate({ id: f.id, decision: "approve" })} disabled={decide.isPending}>
              {words.approve}
            </button>
          )}
          {f.decision !== "Rejected" && rejecting !== f.id && (
            <button
              className="button small"
              onClick={() => {
                setRejecting(f.id);
                setComment("");
              }}
            >
              {words.reject}
            </button>
          )}
        </div>
        {f.comment && <p className="small muted">Comment: {f.comment}</p>}
        {rejecting === f.id && (
          <form
            className="reject-form"
            onSubmit={(e) => {
              e.preventDefault();
              decide.mutate({ id: f.id, decision: "reject", comment });
            }}
          >
            <input
              aria-label="Rejection comment (optional)"
              placeholder={f.kind === "Missing" ? "Where is it? (optional)" : "Why? (optional)"}
              maxLength={500}
              value={comment}
              onChange={(e) => setComment(e.target.value)}
              autoFocus
            />
            <button className="button small button-danger" disabled={decide.isPending}>{f.kind === "Missing" ? "Confirm: it is there" : "Confirm reject"}</button>
            <button type="button" className="link-button small" onClick={() => setRejecting(null)}>
              Cancel
            </button>
          </form>
        )}
      </li>
    );
  };

  return (
    <div className="review">
      <Link to=".." relative="path" className="small">
        ← Drafts
      </Link>
      <ReportHeader doc={doc} />
      <AiNotice doc={doc} />
      {analyzing && (
        <p className="alert alert-info" data-testid="analyzing">
          The AI is analyzing the photos. This page updates by itself.
        </p>
      )}
      <ErrorBox error={decide.error ?? photoAction.error ?? retryComparison.error ?? defect.error} />

      <div className="review-grid">
        <div>
          <PhotosWithFindings
            doc={doc}
            projectId={projectId}
            selectedId={selected}
            onSelect={(id) => {
              // A tap on a circle opens the group its finding is in.
              setSelected(id);
              const f = doc.findings.find((x) => x.id === id);
              if (f) setGroup(groupOf(f));
              showFinding(id);
            }}
            showStatus
            photoActions={(p) =>
              p.status === "Failed" && (
                <span className="photo-actions">
                  <button className="button small" onClick={() => photoAction.mutate({ photoId: p.id, action: "retry" })} disabled={photoAction.isPending}>
                    Retry analysis
                  </button>
                  <button
                    className="link-button small"
                    onClick={() => window.confirm("Dismiss this photo? It stays stored but is left out of the report.") && photoAction.mutate({ photoId: p.id, action: "dismiss" })}
                  >
                    Dismiss
                  </button>
                </span>
              )
            }
          />
        </div>

        <section className="card findings" data-testid="findings">
          <div className="tabs small-tabs" role="tablist" aria-label="Groups of findings">
            {groupOrder.map((g) => (
              <button key={g} role="tab" aria-selected={group === g} className={`tab${group === g ? " active" : ""}`} onClick={() => setGroup(g)} data-testid={`tab-${g}`}>
                {groupLabel[g]} ({countIn(info.groups, g)})
                {countIn(info.waiting, g) > 0 && <span className="tab-waiting">{countIn(info.waiting, g)} waiting</span>}
              </button>
            ))}
          </div>
          <div role="tabpanel" data-testid={`group-${group}`}>
            <div className="panel-head">
              <p className="muted small">{groupHint[group]}</p>
              {group !== "Uncertain" && (
                <button className="button nowrap" onClick={() => setApproveAllIn(group)} disabled={countIn(info.waiting, group) === 0} data-testid="approve-all">
                  Approve all
                </button>
              )}
            </div>
            {findings[group].length === 0 && !analyzing && (
              <p className="muted" data-testid="group-empty">
                {doc.findings.length === 0 ? "The AI found no visible issues." : "Nothing here."}
              </p>
            )}
            <GroupFindings doc={doc} group={group} row={row} />
          </div>
        </section>
      </div>

      {!analyzing && info.secondReviewState === "Pending" && <p className="alert alert-info">The AI is taking a second look at its findings. Some may disappear or be joined.</p>}
      {doc.drawingCheck && <DrawingCheckPanel check={doc.drawingCheck} scheduled={!!doc.schedule} places={findingPlaces(doc)} />}
      {doc.schedule && <SchedulePanel schedule={doc.schedule} places={findingPlaces(doc)} />}
      {doc.installed && <InstalledPanel list={doc.installed} photos={doc.photos} />}
      <div className="two-col">
        <ProgressPanel doc={doc} />
        <ComparisonPanel doc={doc} projectId={projectId} onRetry={() => retryComparison.mutate()} retrying={retryComparison.isPending} onDefect={(id, close) => defect.mutate({ id, close })} defectBusy={defect.isPending} />
      </div>

      <section className="card submit-bar">
        <div>
          <h3>Submit report</h3>
          {info.canSubmit ? (
            <p className="muted small">Submitting makes the report final. Nobody can change it afterwards; mistakes are corrected on the next visit.</p>
          ) : (
            <ul className="blockers" data-testid="blockers">
              {info.blockers.map((b) => (
                <li key={b}>{b}</li>
              ))}
            </ul>
          )}
        </div>
        <button className="button button-primary" disabled={!info.canSubmit} onClick={() => setSubmitOpen(true)} data-testid="submit">
          Submit report
        </button>
      </section>

      <ConfirmDialog
        open={!!approveAllIn}
        title={approveAllIn ? `Approve all ${groupLabel[approveAllIn]}?` : ""}
        confirmLabel={preview.data ? `Approve ${preview.data.toApprove}` : "Approve"}
        busy={approveAll.isPending || preview.isFetching}
        error={approveAll.error ?? preview.error}
        onCancel={() => {
          setApproveAllIn(null);
          approveAll.reset();
        }}
        onConfirm={() => preview.data && approveAll.mutate({ group: preview.data.group, expectedCount: preview.data.toApprove })}
      >
        {preview.data ? (
          <div data-testid="approve-all-summary">
            <p>
              <strong data-testid="approve-all-count">{preview.data.toApprove}</strong> finding(s) still waiting in {groupLabel[preview.data.group]} will be approved. The other groups do not change.
            </p>
            {reallyMissing > 0 && <p>{reallyMissing} of them say that something planned is missing. Approving means: it is really missing.</p>}
            {preview.data.alreadyRejected > 0 && <p>{preview.data.alreadyRejected} rejected finding(s) stay rejected.</p>}
          </div>
        ) : (
          <Loading what="Counting findings" />
        )}
      </ConfirmDialog>

      <ConfirmDialog
        open={submitOpen}
        title="Submit this report?"
        confirmLabel="Submit (final)"
        busy={submit.isPending}
        error={submit.error}
        onCancel={() => {
          setSubmitOpen(false);
          submit.reset();
        }}
        onConfirm={() => submit.mutate()}
      >
        <p>
          {doc.floor.name} / Flat {doc.flat.name}, visit of {formatVisit(doc.visitDate, doc.visitNumber)}. The report is saved exactly as it is now and cannot be changed afterwards.
        </p>
      </ConfirmDialog>
    </div>
  );
}
