import { useState } from "react";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { formatDate, groupLabel, groupOrder, urgencyLabel } from "@inspection/shared";
import { api, unwrap, type S } from "../api";
import { PhotoView } from "./PhotoView";
import { Badge, ErrorBox } from "./ui";

/** The flat's defects over all visits, sure ones and uncertain ones apart. One stays open until a person closes it, also when nobody photographs it again. */
export function DefectList({ projectId, flatId }: { projectId: string; flatId: string }) {
  const qc = useQueryClient();
  const defects = useQuery({
    queryKey: ["defects", projectId, flatId],
    queryFn: () => unwrap(api.GET("/api/v1/projects/{projectId}/flats/{flatId}/defects", { params: { path: { projectId, flatId } } })),
  });
  const change = useMutation({
    mutationFn: async (v: { ids: string[]; close: boolean; comment?: string }) => {
      for (const defectId of v.ids) {
        const path = { projectId, defectId };
        if (v.close) await unwrap(api.POST("/api/v1/projects/{projectId}/defects/{defectId}/close", { params: { path }, body: { comment: v.comment || null, visitId: null } }));
        else await unwrap(api.POST("/api/v1/projects/{projectId}/defects/{defectId}/reopen", { params: { path } }));
      }
    },
    onSuccess: () => { setChosen(new Set()); setWhy(""); },
    onSettled: () => Promise.all([qc.invalidateQueries({ queryKey: ["defects", projectId, flatId] }), qc.invalidateQueries({ queryKey: ["building", projectId] })]),
  });
  const [chosen, setChosen] = useState<Set<string>>(new Set());
  const [why, setWhy] = useState("");
  if (!defects.data) return <ErrorBox error={defects.error} />;
  const open = defects.data.filter((d) => d.status === "Open");
  const closed = defects.data.filter((d) => d.status === "Closed");
  return (
    <section className="card" data-testid="defects">
      <h3>Open defects ({open.length})</h3>
      <p className="muted small">A defect stays here until somebody closes it, even when it is not in the photos of later visits.</p>
      <ErrorBox error={change.error} />
      {open.length === 0 && <p className="muted">None.</p>}
      {open.length > 1 && (
        <form
          className="form-row defect-bulk"
          onSubmit={(e) => {
            e.preventDefault();
            change.mutate({ ids: open.filter((d) => chosen.has(d.id)).map((d) => d.id), close: true, comment: why });
          }}
        >
          <label className="toggle">
            <input type="checkbox" checked={chosen.size === open.length} onChange={(e) => setChosen(new Set(e.target.checked ? open.map((d) => d.id) : []))} /> Choose all
          </label>
          {chosen.size > 0 && (
            <>
              <input aria-label="Reason for closing (optional)" placeholder="Reason, for example: not a defect" maxLength={500} value={why} onChange={(e) => setWhy(e.target.value)} />
              <button className="button small button-ok" disabled={change.isPending}>
                Close the {chosen.size} chosen
              </button>
            </>
          )}
        </form>
      )}
      {groupOrder.map((g) => {
        const mine = open.filter((d) => d.group === g);
        if (mine.length === 0) return null;
        return (
          <section key={g} data-testid={`defects-${g}`}>
            <h4>
              {groupLabel[g]} ({mine.length})
            </h4>
            <ul className="defect-list">
              {mine.map((d) => (
                <DefectRow
                  key={d.id}
                  d={d}
                  projectId={projectId}
                  busy={change.isPending}
                  chosen={chosen.has(d.id)}
                  onChoose={(on) =>
                    setChosen((c) => {
                      const next = new Set(c);
                      if (on) next.add(d.id);
                      else next.delete(d.id);
                      return next;
                    })
                  }
                  onClose={(comment) => change.mutate({ ids: [d.id], close: true, comment })}
                />
              ))}
            </ul>
          </section>
        );
      })}
      {closed.length > 0 && (
        <details>
          <summary>Closed ({closed.length})</summary>
          <ul className="finding-list">
            {closed.map((d) => (
              <li key={d.id} className="finding rejected" data-testid={`closed-${d.title}`}>
                <div className="row-between">
                  <strong>{d.title}</strong>
                  <button className="link-button small" disabled={change.isPending} onClick={() => change.mutate({ ids: [d.id], close: false })}>
                    Open again
                  </button>
                </div>
                <p className="muted small">
                  Found {formatDate(d.openedOn)}, closed {d.closedBy ? `by ${d.closedBy}` : "by an earlier report"}
                  {d.closedComment ? `: ${d.closedComment}` : ""}
                </p>
              </li>
            ))}
          </ul>
        </details>
      )}
    </section>
  );
}

function DefectRow({ d, projectId, busy, chosen, onChoose, onClose }: { d: S["DefectDto"]; projectId: string; busy: boolean; chosen: boolean; onChoose: (on: boolean) => void; onClose: (comment: string) => void }) {
  const [closing, setClosing] = useState(false);
  const [comment, setComment] = useState("");
  return (
    <li className="finding" data-testid={`defect-${d.title}`}>
      <div className="defect-photo">
        <PhotoView projectId={projectId} photo={{ id: d.photoId, previewWidth: d.previewWidth, previewHeight: d.previewHeight }} marks={[{ id: d.id, n: "", ellipse: d.ellipse, uncertain: d.group === "Uncertain" }]} />
      </div>
      <div>
        {d.uncertainReason && <p className="why">Why uncertain: {d.uncertainReason}</p>}
        <div className="finding-title">
          <input type="checkbox" aria-label={`Choose ${d.title}`} checked={chosen} onChange={(e) => onChoose(e.target.checked)} />
          <strong>{d.title}</strong>
          {d.urgency && <Badge tone={d.urgency === "Now" ? "bad" : d.urgency === "Soon" ? "warn" : "neutral"}>{urgencyLabel[d.urgency]}</Badge>}
        </div>
        <p className="small">{d.description}</p>
        {d.question && <p className="small">To check: {d.question}</p>}
        <p className="muted small">
          Open since {formatDate(d.openedOn)}
          {d.lastSeenOn !== d.openedOn ? `, last seen ${formatDate(d.lastSeenOn)}` : ""}
        </p>
        {closing ? (
          <form
            className="reject-form"
            onSubmit={(e) => {
              e.preventDefault();
              onClose(comment);
            }}
          >
            <input aria-label="What was done (optional)" placeholder="What was done? (optional)" maxLength={500} value={comment} onChange={(e) => setComment(e.target.value)} autoFocus />
            <button className="button small button-ok" disabled={busy}>
              Close it
            </button>
            <button type="button" className="link-button small" onClick={() => setClosing(false)}>
              Cancel
            </button>
          </form>
        ) : (
          <button className="button small button-ok" onClick={() => setClosing(true)}>
            Fixed
          </button>
        )}
      </div>
    </li>
  );
}
