import { useRef } from "react";
import { Link } from "react-router";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { formatDateTime } from "@inspection/shared";
import { api, unwrap, ApiError, type S } from "../api";
import { Badge, ErrorBox } from "../components/ui";

export const drawingStatus: Record<S["DrawingStatus"], { text: string; tone: string }> = {
  Waiting: { text: "Waiting", tone: "warn" },
  Reading: { text: "Reading", tone: "warn" },
  ReadyForReview: { text: "Ready for review", tone: "info" },
  Published: { text: "Published", tone: "ok" },
  Superseded: { text: "Replaced by a newer one", tone: "neutral" },
  Failed: { text: "Failed", tone: "bad" },
};
export const isBusy = (d: S["DrawingDto"] | undefined) => d?.status === "Waiting" || d?.status === "Reading";

async function upload(projectId: string, file: File): Promise<S["DrawingDto"]> {
  const body = new FormData();
  body.append("file", file);
  const res = await fetch(`/api/v1/projects/${projectId}/drawings`, { method: "POST", body, credentials: "include" });
  const json = await res.json().catch(() => undefined);
  if (!res.ok) throw new ApiError(res.status, json);
  return json;
}

/** Upload a DWG or DXF and see the revisions. Supervisor only, like the whole Setup page. */
export function DrawingsCard({ projectId }: { projectId: string }) {
  const qc = useQueryClient();
  const input = useRef<HTMLInputElement>(null);
  const drawings = useQuery({
    queryKey: ["drawings", projectId],
    queryFn: () => unwrap(api.GET("/api/v1/projects/{projectId}/drawings", { params: { path: { projectId } } })),
    refetchInterval: (q) => (q.state.data?.some(isBusy) ? 1_500 : false),
  });
  const send = useMutation({
    mutationFn: (file: File) => upload(projectId, file),
    onSettled: () => {
      if (input.current) input.current.value = "";
      void qc.invalidateQueries({ queryKey: ["drawings", projectId] });
    },
  });
  return (
    <section className="card" data-testid="drawings">
      <h2>Building drawing</h2>
      <p className="muted small">
        Upload the building's DWG (AutoCAD R14 to 2018 format) or DXF, up to 100 MB. The app finds the floors, flats, rooms, pipes and cables. You check them, and nothing changes in the project
        until you publish.
      </p>
      <label className="form-row">
        <span>{send.isPending ? "Uploading…" : "Choose a drawing"}</span>
        <input ref={input} type="file" accept=".dwg,.dxf" disabled={send.isPending} aria-label="Drawing file" onChange={(e) => e.target.files?.[0] && send.mutate(e.target.files[0])} />
      </label>
      <ErrorBox error={send.error ?? drawings.error} />
      {!!drawings.data?.length && (
        <table className="table">
          <thead>
            <tr>
              <th>Revision</th>
              <th>File</th>
              <th>Uploaded</th>
              <th>Status</th>
              <th />
            </tr>
          </thead>
          <tbody>
            {drawings.data.map((d) => (
              <tr key={d.id} data-testid={`drawing-${d.revision}`}>
                <td>{d.revision}</td>
                <td>
                  <a href={`/api/v1/projects/${projectId}/drawings/${d.id}/file`}>{d.fileName}</a> <span className="muted small">{(d.sizeBytes / 1024 / 1024).toFixed(1)} MB</span>
                </td>
                <td>
                  {d.uploadedBy}, {formatDateTime(d.uploadedAt)}
                </td>
                <td>
                  <Badge tone={drawingStatus[d.status].tone}>{drawingStatus[d.status].text}</Badge>
                  {d.statusReason && <p className="error small">{d.statusReason}</p>}
                </td>
                <td>
                  {d.status === "ReadyForReview" && (
                    <Link className="button small button-primary" to={`../drawings/${d.id}`} relative="path">
                      Review and publish
                    </Link>
                  )}
                  {(d.status === "Published" || d.status === "Superseded") && (
                    <Link className="button small" to={`../drawings/${d.id}`} relative="path">
                      Look
                    </Link>
                  )}
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      )}
    </section>
  );
}
