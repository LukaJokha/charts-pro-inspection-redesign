import { useEffect, useMemo, useState } from "react";
import { Link, useNavigate, useParams } from "react-router";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { formatQuantity, type PlanPlace } from "@inspection/shared";
import { api, unwrap, type S } from "../api";
import { FloorPlanView, SystemToggles, type PlanPoint } from "../components/FloorPlanView";
import { Badge, ConfirmDialog, ErrorBox, Loading } from "../components/ui";
import { drawingStatus, isBusy } from "./DrawingsCard";
import { useProject } from "./ProjectLayout";

type Review = S["DrawingReviewDto"];
type Edit = S["PlaceEditRequest"];

/** The supervisor checks what was read from a drawing, corrects it, and publishes it. */
export function DrawingReviewPage() {
  const { projectId, isSupervisor } = useProject();
  const { drawingId = "" } = useParams();
  const qc = useQueryClient();
  const navigate = useNavigate();
  const path = { projectId, drawingId };
  const drawing = useQuery({
    queryKey: ["drawing", projectId, drawingId],
    queryFn: () => unwrap(api.GET("/api/v1/projects/{projectId}/drawings/{drawingId}", { params: { path } })),
    enabled: isSupervisor,
    refetchInterval: (q) => (isBusy(q.state.data) ? 1_500 : false),
  });
  const status = drawing.data?.status;
  const readable = !!status && status !== "Failed" && !isBusy(drawing.data);
  const review = useQuery({
    queryKey: ["drawing-review", projectId, drawingId, status],
    queryFn: () => unwrap(api.GET("/api/v1/projects/{projectId}/drawings/{drawingId}/review", { params: { path } })),
    enabled: readable,
  });
  const refresh = async () => {
    await Promise.all([
      qc.invalidateQueries({ queryKey: ["drawing", projectId, drawingId] }),
      qc.invalidateQueries({ queryKey: ["drawing-review", projectId, drawingId] }),
      qc.invalidateQueries({ queryKey: ["draft-plan", drawingId] }),
    ]);
  };
  const [confirm, setConfirm] = useState(false);
  const publish = useMutation({
    mutationFn: (version: number) => unwrap(api.POST("/api/v1/projects/{projectId}/drawings/{drawingId}/publish", { params: { path }, body: { version } })),
    onSuccess: async () => {
      setConfirm(false);
      await Promise.all(["project", "building", "drawings", "projects"].map((k) => qc.invalidateQueries({ queryKey: k === "projects" ? [k] : [k, projectId] })));
      navigate("../../flats", { relative: "path" });
    },
  });

  if (!isSupervisor) return <p className="muted">Only the project's supervisor can review drawings.</p>;
  if (drawing.isPending) return <Loading />;
  if (drawing.isError) return <ErrorBox error={drawing.error} />;
  const d = drawing.data;
  const r = review.data;
  const editable = d.status === "ReadyForReview";

  return (
    <div className="drawing-review">
      <Link to="../../setup" relative="path" className="small">
        ← Setup
      </Link>
      <div className="row-between">
        <h2>
          {d.fileName} <span className="muted">revision {d.revision}</span>
        </h2>
        <Badge tone={drawingStatus[d.status].tone} testId="drawing-status">
          {drawingStatus[d.status].text}
        </Badge>
      </div>
      {isBusy(d) && <p className="alert alert-info">Reading the drawing. A large one takes about a minute…</p>}
      {d.status === "Failed" && <p className="alert alert-error">{d.statusReason}</p>}
      <ErrorBox error={review.error} />
      {r && (
        <>
          {editable && (
            <section className="card submit-bar">
              <div>
                {r.blockers.length > 0 ? (
                  <ul className="blockers" data-testid="blockers">
                    {r.blockers.map((b) => (
                      <li key={b}>{b}</li>
                    ))}
                  </ul>
                ) : (
                  <p className="muted">Nothing is missing. Check the plans, then publish.</p>
                )}
              </div>
              <button className="button button-primary" disabled={r.blockers.length > 0} onClick={() => setConfirm(true)} data-testid="publish">
                Publish
              </button>
            </section>
          )}
          <PlansCard review={r} path={path} editable={editable} onChanged={refresh} />
          <FloorsCard key={`f${r.version}`} review={r} path={path} editable={editable} onChanged={refresh} />
          <MappingCard key={`m${r.version}`} review={r} path={path} editable={editable} onChanged={refresh} />
          {r.flags.length > 0 && (
            <details className="card" open={r.flags.length < 15}>
              <summary>Worth a look ({r.flags.length})</summary>
              <ul className="small" data-testid="flags">
                {r.flags.map((f) => (
                  <li key={f}>{f}</li>
                ))}
              </ul>
            </details>
          )}
          {editable && <ChangesCard changes={r.changes} />}
          <CountsCard review={r} />
          <ConfirmDialog
            open={confirm}
            title={`Publish revision ${d.revision}?`}
            confirmLabel="Publish"
            busy={publish.isPending}
            error={publish.error}
            onCancel={() => {
              setConfirm(false);
              publish.reset();
            }}
            onConfirm={() => publish.mutate(r.version)}
          >
            <p>
              The project will have {r.floors.filter((f) => !f.skip).length} floors and {r.floors.reduce((n, f) => n + f.flatCount, 0)} flats. {summary(r.changes)}
            </p>
            <p className="muted small">Removed flats are archived with their photos and reports, never deleted. Submitted reports do not change.</p>
          </ConfirmDialog>
        </>
      )}
    </div>
  );
}

function summary(changes: S["DrawingChange"][]) {
  const n = (kind: string) => changes.filter((c) => c.what === "Flat" && c.kind === kind).length;
  return `Flats: ${n("Added")} new, ${n("Renamed")} renamed, ${n("Removed")} removed.`;
}

interface CardProps {
  review: Review;
  path: { projectId: string; drawingId: string };
  editable: boolean;
  onChanged: () => Promise<void>;
}

/** Each floor's plan, with tools to correct the flats and rooms. */
function PlansCard({ review, path, editable, onChanged }: CardProps) {
  const floors = review.floors.filter((f) => !f.skip);
  const [key, setKey] = useState((floors.find((f) => f.flatCount > 0) ?? floors[0])?.key ?? "");
  const [kind, setKind] = useState<"flats" | "rooms">("flats");
  const [chosen, setChosen] = useState<string[]>([]);
  const [visible, setVisible] = useState<Set<string>>(new Set());
  const [cut, setCut] = useState<PlanPoint[] | null>(null);
  const [name, setName] = useState("");
  const floor = floors.find((f) => f.key === key) ?? floors[0];
  const plan = useQuery({
    queryKey: ["draft-plan", path.drawingId, floor?.key, review.version],
    queryFn: () => unwrap(api.GET("/api/v1/projects/{projectId}/drawings/{drawingId}/floors/{key}/plan", { params: { path: { ...path, key: floor!.key } } })),
    enabled: !!floor,
    placeholderData: (old) => (old?.floorId === floor?.key ? old : undefined),
  });
  const reset = () => {
    setChosen([]);
    setCut(null);
  };
  const edit = useMutation({
    mutationFn: (change: Pick<Edit, "kind" | "places"> & Partial<Pick<Edit, "name" | "line" | "existing">>) => {
      const body: Edit = { name: null, line: null, existing: null, ...change, version: review.version, floor: floor!.key };
      return kind === "flats"
        ? unwrap(api.POST("/api/v1/projects/{projectId}/drawings/{drawingId}/flats", { params: { path }, body }))
        : unwrap(api.POST("/api/v1/projects/{projectId}/drawings/{drawingId}/rooms", { params: { path }, body }));
    },
    onSuccess: async () => {
      reset();
      await onChanged();
    },
  });
  if (!floor) return null;
  const places: PlanPlace[] = plan.data ? plan.data[kind] : [];
  const picked = places.filter((p) => chosen.includes(p.id));
  const one = picked.length === 1 ? picked[0]! : null;
  const word = kind === "flats" ? "flat" : "room";
  const match = one ? review.matches.find((m) => m.place === one.id) : undefined;
  const hasFlats = review.existing.length > 0;

  const pick = (p: PlanPlace | null, additive: boolean) => {
    if (!p) return reset();
    setCut(null);
    setName(p.name);
    setChosen((c) => (!additive ? [p.id] : c.includes(p.id) ? c.filter((id) => id !== p.id) : [...c, p.id]));
  };

  return (
    <section className="card">
      <div className="panel-head">
        <h3>Flats and rooms</h3>
        <div className="tabs small-tabs">
          {floors.map((f) => (
            <button
              key={f.key}
              className={`link-button tab${f.key === floor.key ? " active" : ""}`}
              onClick={() => {
                setKey(f.key);
                reset();
              }}
            >
              {f.name} ({f.flatCount})
            </button>
          ))}
        </div>
      </div>
      <div className="form-row">
        <label className="toggle">
          <input type="radio" checked={kind === "flats"} onChange={() => (setKind("flats"), reset())} /> Flats
        </label>
        <label className="toggle">
          <input type="radio" checked={kind === "rooms"} onChange={() => (setKind("rooms"), reset())} /> Rooms ({floor.roomCount})
        </label>
      </div>
      <ErrorBox error={plan.error ?? edit.error} />
      {plan.isPending && <Loading what="Loading the plan" />}
      {plan.data && (
        <>
          <SystemToggles plan={plan.data} systems={review.systems} visible={visible} onChange={setVisible} />
          <FloorPlanView
            plan={plan.data}
            systems={review.systems}
            visible={visible}
            places={kind}
            selected={new Set(chosen)}
            onPick={pick}
            onPoint={cut ? (p) => setCut((c) => (c && c.length < 2 ? [...c, p] : [p])) : undefined}
            overlay={(mpp) =>
              cut && (
                <g stroke="#e5484d" strokeWidth={2.5 * mpp} fill="#e5484d">
                  {cut.map((p, i) => (
                    <circle key={i} cx={p.x * plan.data.widthM} cy={p.y * plan.data.depthM} r={4 * mpp} />
                  ))}
                  {cut.length === 2 && (
                    <line x1={cut[0]!.x * plan.data.widthM} y1={cut[0]!.y * plan.data.depthM} x2={cut[1]!.x * plan.data.widthM} y2={cut[1]!.y * plan.data.depthM} />
                  )}
                </g>
              )
            }
            testId="draft-plan"
          />
          {editable && (
            <div className="place-tools" data-testid="place-tools">
              {picked.length === 0 && <p className="muted small">Click a {word} to rename, cut or remove it. Hold Shift and click to choose several and merge them.</p>}
              {one && !cut && (
                <>
                  <form
                    className="form-row"
                    onSubmit={(e) => {
                      e.preventDefault();
                      edit.mutate({ kind: "Rename", places: [one.id], name });
                    }}
                  >
                    <label>
                      Name of this {word}
                      {one.areaM2 ? ` (${one.areaM2.toFixed(0)} m²)` : ""}
                      <input value={name} onChange={(e) => setName(e.target.value)} aria-label={`Name of this ${word}`} />
                    </label>
                    <button className="button button-primary" disabled={edit.isPending || !name.trim()}>
                      Save name
                    </button>
                    <button type="button" className="button" onClick={() => setCut([])}>
                      Cut in two
                    </button>
                    <button type="button" className="button button-danger" disabled={edit.isPending} onClick={() => edit.mutate({ kind: "Delete", places: [one.id] })}>
                      Not a {word}
                    </button>
                  </form>
                  {kind === "flats" && hasFlats && (
                    <label>
                      This is the same flat as (its photos and reports stay with it)
                      <select value={match?.existing ?? ""} disabled={edit.isPending} onChange={(e) => edit.mutate({ kind: "Link", places: [one.id], existing: e.target.value || null })}>
                        <option value="">A new flat</option>
                        {review.existing.map((x) => (
                          <option key={x.id} value={x.id}>
                            {x.where} / {x.name}
                            {x.archived ? " (archived)" : ""}
                          </option>
                        ))}
                      </select>
                    </label>
                  )}
                </>
              )}
              {one && cut && (
                <div className="form-row">
                  <span>{cut.length < 2 ? `Click ${cut.length === 0 ? "the first" : "the second"} point of the line to cut along.` : "Cut along this line?"}</span>
                  <button
                    className="button button-primary"
                    disabled={cut.length < 2 || edit.isPending}
                    onClick={() => edit.mutate({ kind: "Split", places: [one.id], line: [cut[0]!.x, cut[0]!.y, cut[1]!.x, cut[1]!.y] })}
                  >
                    Cut
                  </button>
                  <button className="button" onClick={() => setCut(null)}>
                    Cancel
                  </button>
                </div>
              )}
              {picked.length > 1 && (
                <button className="button button-primary" disabled={edit.isPending} onClick={() => edit.mutate({ kind: "Merge", places: chosen })}>
                  Merge {picked.map((p) => p.name || "?").join(" + ")} into one {word}
                </button>
              )}
            </div>
          )}
        </>
      )}
    </section>
  );
}

const number = (text: string) => (text.trim() === "" ? null : Number(text.replace(",", ".")));

/** Names, order, elevations and heights. The list goes from the top floor down, like the building. */
function FloorsCard({ review, path, editable, onChanged }: CardProps) {
  const [rows, setRows] = useState(() => review.floors.map((f) => ({ ...f, elevationText: f.elevation?.toString() ?? "", heightText: f.height?.toString() ?? "" })));
  const save = useMutation({
    mutationFn: () =>
      unwrap(
        api.PUT("/api/v1/projects/{projectId}/drawings/{drawingId}/floors", {
          params: { path },
          body: { version: review.version, floors: rows.map((f) => ({ key: f.key, name: f.name, elevation: number(f.elevationText), height: number(f.heightText), skip: f.skip })) },
        }),
      ),
    onSuccess: onChanged,
  });
  const bad = rows.some((f) => [f.elevationText, f.heightText].some((t) => Number.isNaN(number(t))));
  const set = (key: string, patch: Partial<(typeof rows)[number]>) => setRows((r) => r.map((f) => (f.key === key ? { ...f, ...patch } : f)));
  const move = (i: number, by: number) =>
    setRows((r) => {
      const next = [...r];
      const [f] = next.splice(i, 1);
      next.splice(i + by, 0, f!);
      return next;
    });
  return (
    <section className="card">
      <h3>Floors</h3>
      <p className="muted small">
        The highest floor is at the top. {review.buildingHeight ? `Building height: ${review.buildingHeight.toFixed(2)} m.` : "Fill in the missing heights to get the building height."} "Leave out" is for
        sheets that are not a floor.
      </p>
      <table className="table">
        <thead>
          <tr>
            <th>Name</th>
            <th>Elevation (m)</th>
            <th>Floor height (m)</th>
            <th>Flats</th>
            <th>Leave out</th>
            <th />
          </tr>
        </thead>
        <tbody>
          {rows
            .map((f, i) => ({ f, i }))
            .reverse()
            .map(({ f, i }) => (
              <tr key={f.key}>
                <td>
                  <input value={f.name} disabled={!editable} aria-label={`Name of ${f.key}`} onChange={(e) => set(f.key, { name: e.target.value })} />
                </td>
                <td>
                  <input size={7} value={f.elevationText} disabled={!editable} aria-label={`Elevation of ${f.name}`} onChange={(e) => set(f.key, { elevationText: e.target.value })} />
                </td>
                <td>
                  <input
                    size={7}
                    value={f.heightText}
                    disabled={!editable}
                    className={!f.skip && !f.heightText ? "missing" : ""}
                    aria-label={`Height of ${f.name}`}
                    onChange={(e) => set(f.key, { heightText: e.target.value })}
                  />
                </td>
                <td>{f.flatCount}</td>
                <td>
                  <input type="checkbox" checked={f.skip} disabled={!editable} aria-label={`Leave out ${f.name}`} onChange={(e) => set(f.key, { skip: e.target.checked })} />
                </td>
                <td>
                  {editable && (
                    <>
                      <button className="link-button small" aria-label={`Move ${f.name} up`} disabled={i === rows.length - 1} onClick={() => move(i, 1)}>
                        ↑
                      </button>
                      <button className="link-button small" aria-label={`Move ${f.name} down`} disabled={i === 0} onClick={() => move(i, -1)}>
                        ↓
                      </button>
                    </>
                  )}
                </td>
              </tr>
            ))}
        </tbody>
      </table>
      <ErrorBox error={save.error} />
      {editable && (
        <button className="button button-primary" disabled={bad || save.isPending} onClick={() => save.mutate()}>
          Save floors
        </button>
      )}
    </section>
  );
}

const lineText: Record<string, string> = { Single: "one line = one pipe", Double: "two lines = one duct", Symbols: "small drawings of devices", Ignore: "ignore plain lines" };
const typeText = (t: string) => t.replace(/([a-z])([A-Z])/g, "$1 $2").replace(/^Ac /, "AC ");

/** What the layers and blocks mean. Saving reads the file again. */
function MappingCard({ review, path, editable, onChanged }: CardProps) {
  const [layers, setLayers] = useState(review.layers);
  const [blocks, setBlocks] = useState(review.blocks);
  const [all, setAll] = useState(false);
  const [unit, setUnit] = useState(review.unitToMetres);
  const changed = useMemo(() => layers !== review.layers || blocks !== review.blocks || unit !== review.unitToMetres, [layers, blocks, unit, review]);
  useEffect(() => {
    if (!changed) return;
    const warn = (e: BeforeUnloadEvent) => e.preventDefault();
    window.addEventListener("beforeunload", warn);
    return () => window.removeEventListener("beforeunload", warn);
  }, [changed]);
  const save = useMutation({
    mutationFn: () =>
      unwrap(
        api.PUT("/api/v1/projects/{projectId}/drawings/{drawingId}/mapping", {
          params: { path },
          body: {
            version: review.version,
            unitToMetres: unit,
            layers: layers.map((l) => ({ name: l.name, category: l.category, system: l.system, lines: l.lines })),
            blocks: blocks.map((b) => ({ name: b.name, type: b.type, ignored: b.ignored })),
          },
        }),
      ),
    onSuccess: onChanged,
  });
  const withWork = (c: string) => c === "Pipes" || c === "Cables" || c === "Other";
  const open = review.blocks.filter((b) => !b.type && !b.ignored);
  const shownLayers = all ? layers : layers.filter((l) => review.layers.find((x) => x.name === l.name)!.category !== "Ignore");
  const setLayer = (name: string, patch: Partial<Review["layers"][number]>) => setLayers((ls) => ls.map((l) => (l.name === name ? { ...l, ...patch } : l)));
  return (
    <details className="card">
      <summary>
        What the layers and symbols mean: {review.layers.filter((l) => l.category !== "Ignore").length} layers used, {open.length} symbols without a type
      </summary>
      <p className="muted small">
        Your choices are remembered for the next upload. Saving reads the file again, and <strong>undoes corrections made to flats and rooms</strong>, so do this first.
      </p>
      <label className="form-row">
        One unit in the drawing is
        <select value={unit} disabled={!editable} onChange={(e) => setUnit(Number(e.target.value))}>
          {[
            [0.001, "a millimetre"],
            [0.01, "a centimetre"],
            [1, "a metre"],
            [0.0254, "an inch"],
            [0.3048, "a foot"],
          ].map(([v, t]) => (
            <option key={v} value={v}>
              {t}
            </option>
          ))}
          {![0.001, 0.01, 1, 0.0254, 0.3048].includes(unit) && <option value={unit}>{unit} m</option>}
        </select>
      </label>
      <h4>Layers</h4>
      <label className="toggle">
        <input type="checkbox" checked={all} onChange={(e) => setAll(e.target.checked)} /> Show ignored layers too ({review.layers.filter((l) => l.category === "Ignore").length})
      </label>
      <div className="scroll">
        <table className="table">
          <thead>
            <tr>
              <th>Layer</th>
              <th>What is on it</th>
              <th>Meaning</th>
              <th>System</th>
              <th>Lines</th>
            </tr>
          </thead>
          <tbody>
            {shownLayers.map((l) => (
              <tr key={l.name}>
                <td>
                  {l.name}
                  {!l.info.visible && <span className="muted small"> (hidden)</span>}
                </td>
                <td className="muted small">
                  {l.info.lines} lines, {l.info.blocks} symbols, {l.info.texts} texts
                  {l.info.sampleTexts.length > 0 && ` (${l.info.sampleTexts.slice(0, 3).join(", ")})`}
                </td>
                <td>
                  <select
                    value={l.category}
                    disabled={!editable}
                    aria-label={`Meaning of ${l.name}`}
                    onChange={(e) =>
                      setLayer(l.name, { category: e.target.value, system: withWork(e.target.value) ? (l.system ?? (e.target.value === "Cables" ? "electrical" : e.target.value === "Other" ? "building" : "water")) : null })
                    }
                  >
                    {review.categories.map((c) => (
                      <option key={c}>{c}</option>
                    ))}
                  </select>
                </td>
                <td>
                  {withWork(l.category) && (
                    <select value={l.system ?? ""} disabled={!editable} aria-label={`System of ${l.name}`} onChange={(e) => setLayer(l.name, { system: e.target.value })}>
                      {review.systems.map((s) => (
                        <option key={s.code} value={s.code}>
                          {s.name}
                        </option>
                      ))}
                    </select>
                  )}
                </td>
                <td>
                  {withWork(l.category) && (
                    <select value={l.lines} disabled={!editable} aria-label={`Lines on ${l.name}`} onChange={(e) => setLayer(l.name, { lines: e.target.value })}>
                      {review.lineKinds.map((k) => (
                        <option key={k} value={k}>
                          {lineText[k] ?? k}
                        </option>
                      ))}
                    </select>
                  )}
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
      <h4>Symbols (blocks)</h4>
      <p className="muted small">Symbols without a type are left out of the plan. Choose a type, or Ignore for notes and arrows.</p>
      <div className="scroll">
        <table className="table">
          <thead>
            <tr>
              <th>Name in the drawing</th>
              <th>Count</th>
              <th>System</th>
              <th>Type</th>
            </tr>
          </thead>
          <tbody>
            {blocks.map((b) => (
              <tr key={b.name}>
                <td>{b.name}</td>
                <td>{b.count}</td>
                <td className="muted small">{b.systems.join(", ")}</td>
                <td>
                  <select
                    value={b.ignored ? "ignore" : (b.type ?? "")}
                    disabled={!editable}
                    className={!b.ignored && !b.type ? "missing" : ""}
                    aria-label={`Type of ${b.name}`}
                    onChange={(e) => setBlocks((bs) => bs.map((x) => (x.name === b.name ? { ...x, ignored: e.target.value === "ignore", type: e.target.value === "ignore" ? null : e.target.value || null } : x)))}
                  >
                    <option value="">Not decided</option>
                    <option value="ignore">Ignore</option>
                    {review.elementTypes.map((t) => (
                      <option key={t} value={t}>
                        {typeText(t)}
                      </option>
                    ))}
                  </select>
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
      <ErrorBox error={save.error} />
      {editable && (
        <button className="button button-primary" disabled={!changed || save.isPending} onClick={() => save.mutate()}>
          Save and read the drawing again
        </button>
      )}
    </details>
  );
}

function ChangesCard({ changes }: { changes: S["DrawingChange"][] }) {
  const tone: Record<string, string> = { Added: "ok", Removed: "bad", Renamed: "info", Changed: "warn" };
  return (
    <details className="card" open={changes.length < 30}>
      <summary>What publishing changes in the project ({changes.length})</summary>
      {changes.length === 0 && <p className="muted">Nothing.</p>}
      <div className="scroll">
        <table className="table" data-testid="changes">
          <tbody>
            {changes.map((c, i) => (
              <tr key={i}>
                <td>
                  <Badge tone={tone[c.kind]}>{c.kind}</Badge>
                </td>
                <td>{c.what === "Element" ? "Planned work" : c.what}</td>
                <td className="muted small">{c.where}</td>
                <td>{[c.before, c.after].filter(Boolean).join(" → ")}</td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
    </details>
  );
}

function CountsCard({ review }: { review: Review }) {
  const system = new Map(review.systems.map((s) => [s.code, s.name]));
  const places = new Map<string, S["ReviewCount"][]>();
  for (const c of review.counts) places.set(c.where, [...(places.get(c.where) ?? []), c]);
  return (
    <details className="card">
      <summary>Planned work per flat and room</summary>
      <div className="scroll">
        <table className="table small">
          <tbody>
            {[...places].map(([where, counts]) => (
              <tr key={where}>
                <td className="nowrap">{where}</td>
                <td>{counts.map((c) => `${system.get(c.system) ?? c.system} ${typeText(c.type).toLowerCase()} ${formatQuantity(c.quantity, c.unit)}`).join(" · ")}</td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
    </details>
  );
}
