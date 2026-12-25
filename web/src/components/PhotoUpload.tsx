import { useRef, useState } from "react";
import { useQueryClient } from "@tanstack/react-query";
import type { S } from "../api";
import { useFloorPlan } from "../pages/BuildingPage";
import { sha256Hex } from "../sha256";

type FileState = { name: string; status: "waiting" | "uploading" | "done" | "failed"; message?: string };

/** The server answers with ProblemDetails: show its detail (or title) to the employee. */
async function problemText(res: Response): Promise<string> {
  try {
    const p = (await res.json()) as { detail?: string; title?: string };
    return p.detail || p.title || `Upload failed (${res.status}).`;
  } catch {
    return `Upload failed (${res.status}).`;
  }
}

/**
 * Upload photos from the computer: the same request the mobile app sends after downloading from the GoPro.
 * The photos go into the day's open visit of the chosen flat and are analysed like any other.
 */
export function PhotoUpload({ project }: { project: S["ProjectDetail"] }) {
  const qc = useQueryClient();
  const floors = project.floors.filter((f) => f.flats.length > 0);
  const [floorId, setFloorId] = useState(floors[0]?.id ?? "");
  const floor = floors.find((f) => f.id === floorId);
  const [flatId, setFlatId] = useState(floor?.flats[0]?.id ?? "");
  const [roomId, setRoomId] = useState("");
  const [files, setFiles] = useState<File[]>([]);
  const [states, setStates] = useState<FileState[]>([]);
  const [busy, setBusy] = useState(false);
  const input = useRef<HTMLInputElement>(null);
  const plan = useFloorPlan(project.id, floorId || null, project.drawingRevision);
  const rooms = plan.data?.rooms.filter((r) => r.flatId === flatId) ?? [];

  if (!project.photosAllowed) return null; // the project banner already explains why
  if (floors.length === 0) return <p className="muted small">This project has no flats yet, so there is nowhere to put photos.</p>;

  const set = (i: number, s: Partial<FileState>) => setStates((all) => all.map((x, k) => (k === i ? { ...x, ...s } : x)));

  const upload = async () => {
    setBusy(true);
    setStates(files.map((f) => ({ name: f.name, status: "waiting" })));
    for (const [i, file] of files.entries()) {
      set(i, { status: "uploading" });
      try {
        const buf = await file.arrayBuffer();
        const form = new FormData();
        form.append("file", new Blob([buf], { type: file.type || "image/jpeg" }), file.name);
        form.append("sha256", await sha256Hex(buf));
        form.append("flatId", flatId);
        if (roomId) form.append("roomId", roomId);
        const res = await fetch(`/api/v1/projects/${project.id}/photos`, { method: "POST", body: form, credentials: "same-origin" });
        if (res.ok && res.status === 200) {
          // The same photo was already there: re-queued when its analysis had failed, else left as it is.
          const p = (await res.json()) as { status?: string };
          const already: Record<string, string> = {
            Waiting: "same photo as one already uploaded; its analysis is queued",
            Analyzing: "already uploaded; being analysed",
            Done: "already uploaded and analysed",
            NoIssuesFound: "already uploaded and analysed",
            Failed: "already in a submitted report; it cannot be analysed again",
            Dismissed: "already uploaded and dismissed by a person; it is not analysed again",
          };
          set(i, { status: "done", message: already[p.status ?? ""] ?? "already uploaded" });
        } else if (res.ok) set(i, { status: "done" });
        else set(i, { status: "failed", message: await problemText(res) });
      } catch (e) {
        set(i, { status: "failed", message: e instanceof Error ? e.message : "Upload failed." });
      }
    }
    setBusy(false);
    setFiles([]);
    if (input.current) input.current.value = "";
    qc.invalidateQueries({ queryKey: ["drafts", project.id] });
  };

  return (
    <section className="card" data-testid="photo-upload">
      <h3>Upload photos from this computer</h3>
      <p className="muted small">
        For photos you already have as files (JPEG). Choose where they were taken; they go into that flat’s draft report for the day they were taken and are analysed like photos from the app.
      </p>
      <div className="form-row">
        <label>
          Floor
          <select
            value={floorId}
            onChange={(e) => {
              setStates([]);
              const f = floors.find((x) => x.id === e.target.value);
              setFloorId(e.target.value);
              setFlatId(f?.flats[0]?.id ?? "");
              setRoomId("");
            }}
            disabled={busy} data-testid="upload-floor"
          >
            {floors.map((f) => (
              <option key={f.id} value={f.id}>
                {f.name}
              </option>
            ))}
          </select>
        </label>
        <label>
          Flat
          <select value={flatId} onChange={(e) => (setStates([]), setFlatId(e.target.value), setRoomId(""))} disabled={busy} data-testid="upload-flat">
            {floor?.flats.map((f) => (
              <option key={f.id} value={f.id}>
                {f.name}
              </option>
            ))}
          </select>
        </label>
        {rooms.length > 0 && (
          <label>
            Room
            <select value={roomId} onChange={(e) => (setStates([]), setRoomId(e.target.value))} disabled={busy} data-testid="upload-room">
              <option value="">Not sure / whole flat</option>
              {rooms.map((r) => (
                <option key={r.id} value={r.id}>
                  {r.name}
                </option>
              ))}
            </select>
          </label>
        )}
        <label>
          Photos
          <input
            ref={input}
            type="file"
            accept="image/jpeg,.jpg,.jpeg"
            multiple
            onChange={(e) => (setFiles([...(e.target.files ?? [])]), setStates([]))}
            disabled={busy}
            data-testid="upload-files"
          />
        </label>
        <button className="button button-primary" onClick={upload} disabled={busy || !flatId || files.length === 0} data-testid="upload-button">
          {busy ? "Uploading…" : files.length > 1 ? `Upload ${files.length} photos` : "Upload"}
        </button>
      </div>
      {states.length > 0 && (
        <ul className="upload-list" data-testid="upload-results">
          {states.map((s, i) => (
            <li key={i}>
              <span className={s.status === "failed" ? "check-bad" : s.status === "done" ? "check-ok" : "muted"}>
                {s.status === "done" ? "✓" : s.status === "failed" ? "✕" : s.status === "uploading" ? "…" : "·"}
              </span>{" "}
              {s.name}
              {s.status === "uploading" && <span className="muted small"> uploading</span>}
              {s.message && <span className={`small ${s.status === "failed" ? "error" : "muted"}`}> · {s.message}</span>}
            </li>
          ))}
        </ul>
      )}
    </section>
  );
}
