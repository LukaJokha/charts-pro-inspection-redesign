import { useState } from "react";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { api, unwrap, type S } from "../api";
import { AddForm, ErrorBox, InlineRename } from "../components/ui";
import { ChecksCard } from "./ChecksCard";
import { DrawingsCard } from "./DrawingsCard";
import { useProject } from "./ProjectLayout";

/** UC-02/03/04: project name, floors and flats, stage list and members. Supervisor only (the server enforces it). */
export function SetupPage() {
  const { project, projectId, isSupervisor } = useProject();
  const qc = useQueryClient();
  const refresh = () => qc.invalidateQueries({ queryKey: ["project", projectId] });
  const path = { projectId };

  if (!isSupervisor) return <p className="muted">Only the project's supervisor can change its setup.</p>;

  return (
    <div className="setup">
      <section className="card">
        <h2>Project</h2>
        <InlineRename
          label="project"
          value={project.name}
          onSave={(name) =>
            unwrap(api.PATCH("/api/v1/projects/{projectId}", { params: { path }, body: { name } })).then(() => {
              refresh();
              qc.invalidateQueries({ queryKey: ["projects"] });
            })
          }
        />
        <p className="muted small">Time zone: {project.timeZone}. Visit dates are counted in this time zone.</p>
        {project.draftVisitsInProgress > 0 && <p className="muted small">{project.draftVisitsInProgress} visit(s) in progress (not submitted yet).</p>}
      </section>

      <DrawingsCard projectId={projectId} />
      {!!project.drawingRevision && <ChecksCard projectId={projectId} revision={project.drawingRevision} />}

      {project.drawingRevision ? (
        <section className="card">
          <h2>Floors and flats</h2>
          <p className="muted">
            {project.floors.length} floors and {project.floors.reduce((n, f) => n + f.flats.length, 0)} flats come from drawing revision {project.drawingRevision}. To change them, upload a new revision.
          </p>
        </section>
      ) : (
      <section className="card">
        <h2>Floors and flats</h2>
        <p className="muted small">Upload a drawing above, or type them in here if there is none. Names are unique within their floor. A floor or flat that already has photos can be renamed but not deleted.</p>
        <ul className="floor-list">
          {project.floors.map((floor) => (
            <li key={floor.id} className="floor" data-testid={`floor-${floor.name}`}>
              <div className="floor-head">
                <strong>
                  <InlineRename
                    label={floor.name}
                    value={floor.name}
                    onSave={(name) =>
                      unwrap(api.PATCH("/api/v1/projects/{projectId}/floors/{floorId}", { params: { path: { projectId, floorId: floor.id } }, body: { name } })).then(refresh)
                    }
                  />
                </strong>
                <DeleteButton
                  label={`Delete ${floor.name}`}
                  confirm={`Delete ${floor.name} and its flats?`}
                  run={() => unwrap(api.DELETE("/api/v1/projects/{projectId}/floors/{floorId}", { params: { path: { projectId, floorId: floor.id } } })).then(refresh)}
                />
              </div>
              <ul className="flat-chips">
                {floor.flats.map((flat) => (
                  <li key={flat.id} className="chip">
                    <InlineRename
                      label={`flat ${flat.name}`}
                      value={flat.name}
                      onSave={(name) =>
                        unwrap(api.PATCH("/api/v1/projects/{projectId}/flats/{flatId}", { params: { path: { projectId, flatId: flat.id } }, body: { name } })).then(refresh)
                      }
                    />
                    {!flat.hasPhotos && (
                      <DeleteButton
                        label={`Delete flat ${flat.name}`}
                        confirm={`Delete flat ${flat.name}?`}
                        run={() => unwrap(api.DELETE("/api/v1/projects/{projectId}/flats/{flatId}", { params: { path: { projectId, flatId: flat.id } } })).then(refresh)}
                      />
                    )}
                  </li>
                ))}
              </ul>
              <AddForm
                label={`Add flat to ${floor.name}`}
                placeholder="Flat name, e.g. 2A"
                onAdd={(name) =>
                  unwrap(api.POST("/api/v1/projects/{projectId}/floors/{floorId}/flats", { params: { path: { projectId, floorId: floor.id } }, body: { name } })).then(refresh)
                }
              />
            </li>
          ))}
        </ul>
        <AddForm
          label="Add floor"
          placeholder="Floor name, e.g. Floor 1"
          onAdd={(name) => unwrap(api.POST("/api/v1/projects/{projectId}/floors", { params: { path }, body: { name } })).then(refresh)}
        />
      </section>
      )}

      <StagesCard project={project} projectId={projectId} refresh={refresh} />
      <MembersCard project={project} projectId={projectId} refresh={refresh} />
    </div>
  );
}

function DeleteButton({ label, confirm, run }: { label: string; confirm: string; run: () => Promise<unknown> }) {
  const [error, setError] = useState<unknown>(null);
  return (
    <>
      <button
        className="link-button small danger"
        aria-label={label}
        onClick={async () => {
          if (!window.confirm(confirm)) return;
          setError(null);
          try {
            await run();
          } catch (e) {
            setError(e);
          }
        }}
      >
        Delete
      </button>
      <ErrorBox error={error} />
    </>
  );
}

function StagesCard({ project, projectId, refresh }: { project: S["ProjectDetail"]; projectId: string; refresh: () => void }) {
  const [error, setError] = useState<unknown>(null);
  const stages = project.stages;
  const locked = project.stagesLocked;
  const move = async (index: number, delta: number) => {
    const ids = stages.map((s) => s.id);
    const [id] = ids.splice(index, 1);
    ids.splice(index + delta, 0, id);
    setError(null);
    try {
      await unwrap(api.PUT("/api/v1/projects/{projectId}/stages/order", { params: { path: { projectId } }, body: { ids } }));
      refresh();
    } catch (e) {
      setError(e);
    }
  };
  return (
    <section className="card">
      <h2>Progress stages</h2>
      <p className="muted small">
        {locked
          ? "The stage list is locked because a report has been submitted."
          : "Rename, reorder or add stages before the first report is submitted. Progress = 100 × (Done + 0.5 × In progress) ÷ number of stages."}
      </p>
      <ol className="stage-list">
        {stages.map((s, i) => (
          <li key={s.id}>
            <InlineRename
              label={`stage ${s.name}`}
              value={s.name}
              disabled={locked}
              onSave={(name) =>
                unwrap(api.PATCH("/api/v1/projects/{projectId}/stages/{stageId}", { params: { path: { projectId, stageId: s.id } }, body: { name } })).then(refresh)
              }
            />
            {!locked && (
              <span className="stage-move">
                <button className="link-button small" aria-label={`Move ${s.name} up`} disabled={i === 0} onClick={() => move(i, -1)}>
                  ↑
                </button>
                <button className="link-button small" aria-label={`Move ${s.name} down`} disabled={i === stages.length - 1} onClick={() => move(i, 1)}>
                  ↓
                </button>
              </span>
            )}
          </li>
        ))}
      </ol>
      <ErrorBox error={error} />
      <AddForm
        label="Add stage"
        placeholder="Stage name"
        disabled={locked}
        onAdd={(name) => unwrap(api.POST("/api/v1/projects/{projectId}/stages", { params: { path: { projectId } }, body: { name } })).then(refresh)}
      />
    </section>
  );
}

function MembersCard({ project, projectId, refresh }: { project: S["ProjectDetail"]; projectId: string; refresh: () => void }) {
  const users = useQuery({ queryKey: ["users"], queryFn: () => unwrap(api.GET("/api/v1/users")) });
  const [userId, setUserId] = useState("");
  const [role, setRole] = useState<S["ProjectRole"]>("Employee");
  const memberIds = new Set(project.members.map((m) => m.userId));
  const candidates = (users.data ?? []).filter((u) => !memberIds.has(u.id));
  const add = useMutation({
    mutationFn: () => unwrap(api.POST("/api/v1/projects/{projectId}/members", { params: { path: { projectId } }, body: { userId, role } })),
    onSuccess: () => {
      setUserId("");
      refresh();
    },
  });
  return (
    <section className="card">
      <h2>Members</h2>
      <table className="table">
        <thead>
          <tr>
            <th>Name</th>
            <th>Email</th>
            <th>Role</th>
          </tr>
        </thead>
        <tbody>
          {project.members.map((m) => (
            <tr key={m.userId}>
              <td>{m.displayName}</td>
              <td>{m.email}</td>
              <td>{m.role}</td>
            </tr>
          ))}
        </tbody>
      </table>
      <form
        className="form-row"
        onSubmit={(e) => {
          e.preventDefault();
          if (userId) add.mutate();
        }}
      >
        <label>
          Assign user
          <select value={userId} onChange={(e) => setUserId(e.target.value)} aria-label="User to assign">
            <option value="">Choose a user…</option>
            {candidates.map((u) => (
              <option key={u.id} value={u.id}>
                {u.displayName} ({u.email})
              </option>
            ))}
          </select>
        </label>
        <label>
          Role
          <select value={role} onChange={(e) => setRole(e.target.value as S["ProjectRole"])} aria-label="Role">
            <option value="Employee">Employee</option>
            <option value="Supervisor">Supervisor</option>
          </select>
        </label>
        <button className="button button-primary" disabled={!userId || add.isPending}>
          Assign
        </button>
      </form>
      <ErrorBox error={add.error ?? users.error} />
    </section>
  );
}
