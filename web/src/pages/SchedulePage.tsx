import { useEffect, useRef, useState, type ReactNode } from "react";
import { Link } from "react-router";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { floorBarHeights, resultColors, resultLabel, timelineRange, timelineX, worstResult, type ScheduleResult } from "@inspection/shared";
import { api, unwrap, type S } from "../api";
import { FloorPlanView } from "../components/FloorPlanView";
import { Badge, ConfirmDialog, ErrorBox, Loading } from "../components/ui";
import { useBuilding, useFloorPlan } from "./BuildingPage";
import { useProject } from "./ProjectLayout";
import { checkedBy, deliverableTexts, isRunType, joinAnd, lowerFirst, runNote, runPicked, stagesOf, suggestedFor, typeText, uncheckedTradeItems } from "./scheduleText";

type Package = S["WorkPackageDto"];
type Schedule = S["ScheduleDto"];

/** The work schedule: which work must be finished where and by when. Supervisor only (the server enforces it). */
export function SchedulePage() {
  const { project, projectId, isSupervisor } = useProject();
  const qc = useQueryClient();
  const path = { projectId };
  const schedule = useQuery({ queryKey: ["schedule", projectId], queryFn: () => unwrap(api.GET("/api/v1/projects/{projectId}/schedule", { params: { path } })), enabled: isSupervisor });
  const overview = useQuery({
    queryKey: ["schedule-overview", projectId, schedule.data?.publishedRevision],
    queryFn: () => unwrap(api.GET("/api/v1/projects/{projectId}/schedule/overview", { params: { path } })),
    enabled: isSupervisor && !!schedule.data?.publishedRevision,
  });
  const building = useBuilding(projectId);
  const [editing, setEditing] = useState<Package | "new" | null>(null);
  const [confirm, setConfirm] = useState<"publish" | "discard" | null>(null);
  const done = (s: Schedule) => {
    qc.setQueryData(["schedule", projectId], s);
    qc.invalidateQueries({ queryKey: ["project", projectId] });
    qc.invalidateQueries({ queryKey: ["schedule-overview", projectId] });
  };
  const publish = useMutation({ mutationFn: () => unwrap(api.POST("/api/v1/projects/{projectId}/schedule/publish", { params: { path } })), onSuccess: (s) => (done(s), setConfirm(null)) });
  const discard = useMutation({ mutationFn: () => unwrap(api.POST("/api/v1/projects/{projectId}/schedule/discard", { params: { path } })), onSuccess: (s) => (done(s), setConfirm(null)) });
  const remove = useMutation({
    mutationFn: (key: string) => unwrap(api.DELETE("/api/v1/projects/{projectId}/schedule/packages/{key}", { params: { path: { projectId, key } } })),
    onSuccess: done,
  });

  if (!isSupervisor) return <p className="muted">Only the project's supervisor can see and change the work schedule.</p>;
  if (!project.drawingRevision) return <p className="alert alert-info">The schedule is made on the building from the drawing. Upload and publish the drawing first (Setup).</p>;
  if (schedule.isPending || building.isPending) return <Loading />;
  if (schedule.isError) return <ErrorBox error={schedule.error} />;
  if (building.isError) return <ErrorBox error={building.error} />;
  const s = schedule.data;
  const b = building.data;
  const step = s.packages.length === 0 ? 1 : !s.publishedRevision || s.draftRevision ? 2 : 3;

  return (
    <div className="setup" data-testid="schedule-page">
      <section className="card">
        <div className="row-between">
          <h2>Work schedule</h2>
          <span className="badges">
            {s.publishedRevision ? <Badge tone="ok">Published: revision {s.publishedRevision}</Badge> : <Badge tone="warn">Not published</Badge>}
            {s.draftRevision && <Badge tone="warn" testId="draft-badge">Unpublished changes (revision {s.draftRevision})</Badge>}
          </span>
        </div>
        <p className="lead">Say which work must be finished where in the building, and by when. Every inspection report then checks the photos against it and points out work that is late.</p>

        <ol className="steps" aria-label="How the schedule works">
          <Step n={1} title="Plan the work" active={step === 1} done={step > 1}>
            Add a <strong>work package</strong> for each job: what it is, where in the building, and its planned start and finish.
          </Step>
          <Step n={2} title="Publish" active={step === 2} done={step > 2}>
            Employees can take photos only once a schedule is published. Changes stay a draft until you publish them again.
          </Step>
          <Step n={3} title="Reports check it" active={step === 3}>
            Each report marks every package{" "}
            <ResultDot r="OnTrack" /> on track, <ResultDot r="Late" /> late, <ResultDot r="NotChecked" /> not checked (no photos of that place) or <ResultDot r="NotDue" /> not due yet.
          </Step>
        </ol>

        {s.draftRevision && s.publishedRevision && (
          <p className="alert alert-warn small">Reports still use revision {s.publishedRevision}. Publish to make your changes count; submitted reports keep the revision they were judged against.</p>
        )}

        <div className="finding-actions">
          <button className="button button-primary" onClick={() => setEditing("new")} data-testid="add-package">
            + Add work package
          </button>
          {s.draftRevision && (
            <>
              <button className="button button-ok" onClick={() => setConfirm("publish")} disabled={s.packages.length === 0} data-testid="publish-schedule">
                Publish schedule
              </button>
              {s.publishedRevision && (
                <button className="button" onClick={() => setConfirm("discard")}>
                  Discard changes
                </button>
              )}
            </>
          )}
          {s.publishedRevision && (
            <Link to="../late" className="button">
              See late work
            </Link>
          )}
        </div>
        <ErrorBox error={publish.error ?? discard.error ?? remove.error} />
      </section>

      {editing && <PackageEditor key={editing === "new" ? "new" : editing.key} projectId={projectId} schedule={s} building={b} pkg={editing === "new" ? null : editing} onDone={(x) => (done(x), setEditing(null))} onCancel={() => setEditing(null)} />}

      {s.packages.length === 0 && !editing && (
        <section className="card empty-state">
          <h3>No work packages yet</h3>
          <p className="muted">Start with the first job on site, for example “Monolith” for the whole building or “Blocks” on Floor 2.</p>
          <button className="button button-primary" onClick={() => setEditing("new")}>
            + Add the first work package
          </button>
        </section>
      )}

      {s.packages.length > 0 && (
        <>
          <section className="card">
            <h3>Work packages{s.draftRevision ? " (unpublished draft)" : ""}</h3>
            <p className="muted small">
              <strong>How it’s checked</strong> is what a report looks for in the photos to decide the work is done: the AI’s construction stage for the trade, items from the drawing that must be visible, or both.
            </p>
            <div className="table-wrap">
              <table className="table packages-table" data-testid="packages">
                <thead>
                  <tr>
                    <th>Work package</th>
                    <th>Planned</th>
                    <th>Where</th>
                    <th>How it’s checked</th>
                    <th />
                  </tr>
                </thead>
                <tbody>
                  {s.packages.map((p) => (
                    <tr key={p.key} data-testid={`package-row-${p.name}`} className={editing !== "new" && editing?.key === p.key ? "row-editing" : undefined}>
                      <td>
                        <strong>{p.name}</strong>
                        <div className="muted small">{s.trades.find((t) => t.code === p.trade)?.name ?? p.trade}</div>
                        {p.dependsOn.length > 0 && <div className="muted small">After {p.dependsOn.map((k) => s.packages.find((x) => x.key === k)?.name).join(", ")}</div>}
                        {/* "Always not checked" is shown in the How it's checked cell instead. */}
                        {p.warnings.filter((w) => !w.startsWith("Nothing in the drawing")).map((w) => (
                          <div key={w} className="small check-warn">
                            ⚠ {w}
                          </div>
                        ))}
                        {uncheckedTradeItems(p, s).length > 0 && (
                          <div className="small check-warn" data-testid="unchecked-items">
                            ⚠ The drawing has {joinAnd(uncheckedTradeItems(p, s))} for this trade, but none are checked: if they are missing, reports will not say so.{" "}
                            <button className="link-button small" onClick={() => setEditing(p)}>
                              Pick them
                            </button>
                          </div>
                        )}
                      </td>
                      <td className="nowrap">
                        {p.startLabel} → <strong>{p.finishLabel}</strong>
                      </td>
                      <td>{scopeText(p, b)}</td>
                      <td>
                        <CheckedBy pkg={p} schedule={s} />
                      </td>
                      <td className="nowrap">
                        <button className="link-button" onClick={() => setEditing(p)}>
                          Edit
                        </button>{" "}
                        <button className="link-button danger" onClick={() => remove.mutate(p.key)} disabled={remove.isPending}>
                          Remove
                        </button>
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          </section>
          <Timeline schedule={s} building={b} overview={overview.data} />
          <ByFloor schedule={s} building={b} overview={overview.data} />
        </>
      )}

      {confirm && (
        <ConfirmDialog
          open
          error={publish.error ?? discard.error}
          title={confirm === "publish" ? "Publish the schedule?" : "Discard the unpublished changes?"}
          confirmLabel={confirm === "publish" ? "Publish" : "Discard"}
          busy={publish.isPending || discard.isPending}
          onConfirm={() => (confirm === "publish" ? publish.mutate() : discard.mutate())}
          onCancel={() => {
            setConfirm(null);
            publish.reset();
            discard.reset();
          }}
        >
          {confirm === "publish"
            ? "Open drafts are judged against it at once. Submitted reports keep the schedule they were judged against. Employees can take photos once a schedule is published."
            : "The schedule goes back to the published revision."}
        </ConfirmDialog>
      )}
    </div>
  );
}

function Step({ n, title, active, done, children }: { n: number; title: string; active?: boolean; done?: boolean; children: ReactNode }) {
  return (
    <li className={`step${active ? " active" : ""}${done ? " done" : ""}`}>
      <span className="step-n">{done ? "✓" : n}</span>
      <div>
        <strong>{title}</strong>
        <p className="small muted">{children}</p>
      </div>
    </li>
  );
}

function ResultDot({ r }: { r: ScheduleResult }) {
  return <span className="swatch" style={{ background: resultColors[r] }} aria-hidden />;
}

/** The "How it's checked" cell: stage from the photos, drawing items, or a warning when nothing can tell. */
function CheckedBy({ pkg, schedule }: { pkg: Package; schedule: Schedule }) {
  const { stages, items, checkable } = checkedBy(pkg, schedule);
  if (!checkable) return <span className="small check-warn">Nothing can tell: always “not checked”</span>;
  return (
    <ul className="checked-by">
      {stages.length > 0 && (
        <li>
          <span className="tag tag-photo">Photo stage</span> {stages.join(", ")} done
        </li>
      )}
      {items.length > 0 && (
        <li>
          <span className="tag tag-drawing">From drawing</span> {items.join(", ")}
        </li>
      )}
    </ul>
  );
}

function scopeText(p: Package, b: S["BuildingDto"]): string {
  if (p.wholeBuilding) return "Whole building";
  const floors = b.floors.filter((f) => p.floorIds.includes(f.id)).map((f) => f.name);
  const flats = b.floors.flatMap((f) => f.flats).filter((f) => p.flatIds.includes(f.id)).map((f) => `flat ${f.name}`);
  return [...floors, ...flats].join(", ");
}

type Overview = S["ScheduleOverview"] | undefined;

/** The worst latest result of a package on a floor (or a flat). */
function resultOn(overview: Overview, key: string, floorId: string | null, flatId?: string): { result: ScheduleResult; days: number | null } | null {
  const seen = overview?.packages.find((p) => p.key === key)?.seen.filter((x) => (flatId ? x.flatId === flatId : x.floorId === floorId)) ?? [];
  const result = worstResult(seen.map((x) => x.result));
  if (!result) return null;
  const days = Math.max(0, ...seen.map((x) => x.daysLate ?? 0));
  return { result, days: result === "Late" ? days : null };
}

const RESULTS: ScheduleResult[] = ["OnTrack", "Late", "NotChecked", "NotDue"];

function ResultLegend() {
  return (
    <ul className="legend">
      {RESULTS.map((r) => (
        <li key={r}>
          <ResultDot r={r} /> {resultLabel[r]}
        </li>
      ))}
    </ul>
  );
}

/** Rows per package, a bar from start to finish; next to it the latest seen state per floor, coloured by result. */
function Timeline({ schedule, building, overview }: { schedule: Schedule; building: S["BuildingDto"]; overview: Overview }) {
  const range = timelineRange(schedule.packages.flatMap((p) => [p.startOn, p.finishOn]));
  const { project } = useProject();
  const [clock, setClock] = useState(() => new Date());
  useEffect(() => {
    const timer = window.setInterval(() => setClock(new Date()), 60_000);
    return () => window.clearInterval(timer);
  }, []);
  const today = new Intl.DateTimeFormat("sv-SE", { timeZone: project.timeZone }).format(clock);
  const W = 640;
  const floors = [...building.floors].reverse();
  const nowX = timelineX(today, range.from, range.to) * W;
  const showNow = nowX >= 0 && nowX <= W;
  const anyResult = schedule.packages.some((p) => floors.some((f) => resultOn(overview, p.key, f.id)));
  return (
    <section className="card" data-testid="timeline">
      <h3>Timeline</h3>
      <p className="muted small">
        Each bar runs from the planned start to the finish{showNow ? "; the dashed line is today" : ""}. On the right, one square per floor shows the latest result from submitted reports (the number is the floor).
      </p>
      <ResultLegend />
      <div className="timeline" tabIndex={0} role="region" aria-label="Work timeline">
        <div className="timeline-row timeline-head">
          <span className="small muted">Package</span>
          <svg viewBox={`0 0 ${W} 18`} className="timeline-axis" preserveAspectRatio="none">
            {range.years.map((y) => {
              const x = timelineX(`${y}-01-01`, range.from, range.to) * W;
              return (
                <g key={y}>
                  <line x1={x} x2={x} y1={12} y2={18} stroke="#94a3b8" />
                  <text x={x + 3} y={11} fontSize={11} fill="#64748b">
                    {y}
                  </text>
                </g>
              );
            })}
          </svg>
          <span className="small muted">Latest result per floor</span>
        </div>
        {schedule.packages.map((p) => {
          const x1 = timelineX(p.startOn, range.from, range.to) * W;
          const x2 = Math.max(x1 + 3, timelineX(p.finishOn, range.from, range.to) * W);
          const chips = floors.map((f) => ({ f, r: resultOn(overview, p.key, f.id) })).filter((x) => x.r);
          return (
            <div key={p.key} className="timeline-row" data-testid={`timeline-${p.name}`}>
              <span className="timeline-name" title={p.name}>
                {p.name}
              </span>
              <svg viewBox={`0 0 ${W} 20`} className="timeline-bar" preserveAspectRatio="none">
                <rect x={0} y={9} width={W} height={2} fill="#eef0f3" />
                <rect x={x1} y={4} width={x2 - x1} height={12} rx={3} fill="#3878ef" />
                {showNow && <line x1={nowX} x2={nowX} y1={0} y2={20} stroke="#0f172a" strokeDasharray="2 2" />}
                <title>{`${p.name}: ${p.startLabel} – ${p.finishLabel}`}</title>
              </svg>
              <span className="timeline-floors">
                {chips.length === 0 && <span className="small muted">no reports yet</span>}
                {chips.map(({ f, r }) => (
                  <span key={f.id} className="timeline-chip" style={{ background: resultColors[r!.result] }} title={`${f.name}: ${resultLabel[r!.result]}${r!.days ? `, ${r!.days} days late` : ""}`} data-testid={`chip-${p.name}-${f.name}`} data-result={r!.result}>
                    {f.name.replace(/^Floor\s*/i, "")}
                  </span>
                ))}
              </span>
            </div>
          );
        })}
      </div>
      {!anyResult && <p className="muted small">Results appear here once employees submit reports for flats where these packages apply.</p>}
    </section>
  );
}

/** The building by floor: for each package, when it is due on the floor and how far the flats are. */
function ByFloor({ schedule, building, overview }: { schedule: Schedule; building: S["BuildingDto"]; overview: Overview }) {
  const floors = [...building.floors].reverse();
  return (
    <section className="card" data-testid="by-floor">
      <h3>By floor</h3>
      <p className="muted small">Top floor first. Each cell shows when the package is due on that floor and, once reports are in, the latest result and any late flats. “—” means the package does not apply there.</p>
      <div className="table-wrap">
        <table className="table">
          <thead>
            <tr>
              <th>Floor</th>
              {schedule.packages.map((p) => (
                <th key={p.key}>{p.name}</th>
              ))}
            </tr>
          </thead>
          <tbody>
            {floors.map((f) => (
              <tr key={f.id}>
                <th>{f.name}</th>
                {schedule.packages.map((p) => {
                  const here = p.wholeBuilding || p.floorIds.includes(f.id) || f.flats.some((x) => p.flatIds.includes(x.id));
                  if (!here) return <td key={p.key} className="muted">—</td>;
                  const r = resultOn(overview, p.key, f.id);
                  const lateFlats = f.flats.filter((x) => resultOn(overview, p.key, null, x.id)?.result === "Late").map((x) => x.name);
                  return (
                    <td key={p.key} style={r ? { boxShadow: `inset 4px 0 0 ${resultColors[r.result]}` } : undefined} data-testid={`cell-${f.name}-${p.name}`}>
                      due {p.finishLabel}
                      {r && <div className="small">{resultLabel[r.result]}{r.days ? `, ${r.days} days` : ""}</div>}
                      {lateFlats.length > 0 && <div className="small check-bad">late: {lateFlats.join(", ")}</div>}
                    </td>
                  );
                })}
              </tr>
            ))}
          </tbody>
        </table>
      </div>
    </section>
  );
}

/** Add or change one package. Where it applies is picked on the building and the floor plans, not from lists. */
function PackageEditor(props: { projectId: string; schedule: Schedule; building: S["BuildingDto"]; pkg: Package | null; onDone: (s: Schedule) => void; onCancel: () => void }) {
  const { schedule, building, pkg } = props;
  const [name, setName] = useState(pkg?.name ?? "");
  const [trade, setTrade] = useState(pkg?.trade ?? "structure");
  const [start, setStart] = useState(pkg?.start ?? "");
  const [finish, setFinish] = useState(pkg?.finish ?? "");
  const [whole, setWhole] = useState(pkg?.wholeBuilding ?? false);
  const [floorIds, setFloorIds] = useState(new Set(pkg?.floorIds ?? []));
  const [flatIds, setFlatIds] = useState(new Set(pkg?.flatIds ?? []));
  const [types, setTypes] = useState(new Set(pkg?.elementTypes ?? []));
  const [layers, setLayers] = useState(new Set(pkg?.layers ?? []));
  // A new package gets its trade's drawing items ticked until the supervisor picks items by hand.
  const [picked, setPicked] = useState(!!pkg);
  const applySuggestion = (t: string) => {
    const sug = suggestedFor(t, schedule);
    setTypes(new Set(sug.types));
    setLayers(new Set(sug.layers));
  };
  const changeTrade = (t: string) => {
    setTrade(t);
    if (!picked) applySuggestion(t);
  };
  const [after, setAfter] = useState(new Set(pkg?.dependsOn ?? []));
  // Open on the floor the package already covers (a chosen flat's floor, then a chosen floor), else the first floor with flats.
  const [focus, setFocus] = useState<string | null>(
    (building.floors.find((f) => f.flats.some((x) => pkg?.flatIds.includes(x.id))) ?? building.floors.find((f) => pkg?.floorIds.includes(f.id) && f.flats.length > 0) ?? building.floors.find((f) => f.flats.length > 0))?.id ?? null,
  );
  const plan = useFloorPlan(props.projectId, focus, building.drawingRevision);
  const ref = useRef<HTMLElement>(null);
  // Braces: scrollIntoView returns a Promise in newer browsers, and React would call an effect's return value as its cleanup.
  useEffect(() => {
    ref.current?.scrollIntoView({ behavior: "smooth", block: "start" });
  }, []);
  const toggle = (set: Set<string>, put: (s: Set<string>) => void, v: string) => {
    const n = new Set(set);
    if (n.has(v)) n.delete(v);
    else n.add(v);
    put(n);
  };
  const save = useMutation({
    mutationFn: () => {
      const body = { name, trade, start, finish, wholeBuilding: whole, floorIds: [...floorIds], flatIds: [...flatIds], elementTypes: [...types], layers: [...layers], dependsOn: [...after], sortOrder: pkg?.sortOrder ?? null };
      return pkg
        ? unwrap(api.PUT("/api/v1/projects/{projectId}/schedule/packages/{key}", { params: { path: { projectId: props.projectId, key: pkg.key } }, body }))
        : unwrap(api.POST("/api/v1/projects/{projectId}/schedule/packages", { params: { path: { projectId: props.projectId } }, body }));
    },
    onSuccess: props.onDone,
  });
  const heights = floorBarHeights(building.floors.map((f) => f.height), 14, 34);
  const focusFloor = building.floors.find((f) => f.id === focus);
  const floorChosen = (id: string) => whole || floorIds.has(id);

  const stages = stagesOf(trade, schedule);
  const suggested = suggestedFor(trade, schedule);
  const suggestion = [...suggested.types, ...suggested.layers];
  const suggestionPicked = suggested.types.every((t) => types.has(t)) && suggested.layers.every((l) => layers.has(l));
  const tradeName = schedule.trades.find((t) => t.code === trade)?.name ?? trade;
  const devices = schedule.elementTypes.filter((o) => !isRunType(o.value));
  const anyRuns = schedule.elementTypes.filter((o) => isRunType(o.value));
  const toggleRun = (r: S["RunOption"], on: boolean) => {
    const next = new Set(layers);
    for (const l of r.layers) if (on) next.delete(l); else next.add(l);
    setLayers(next);
  };
  const orphanLayers = [...layers].filter((l) => !schedule.runs.some((r) => r.layers.includes(l))).sort();
  const items = deliverableTexts(types, layers, schedule);
  const where = whole
    ? "the whole building"
    : joinAnd([...building.floors.filter((f) => floorIds.has(f.id)).map((f) => f.name), ...building.floors.flatMap((f) => f.flats).filter((f) => flatIds.has(f.id)).map((f) => `flat ${f.name}`)]);
  const doneWhen = [...(items.length ? [`the photos show all the planned ${joinAnd(items.map(lowerFirst))}`] : []), ...(stages.length ? [`the AI sees the “${stages.join("” or “")}” stage as done`] : [])];

  return (
    <section ref={ref} className="card package-editor" data-testid="package-editor">
      <div className="row-between">
        <h3>{pkg ? `Change “${pkg.name}”` : "New work package"}</h3>
        <button className="link-button" onClick={props.onCancel}>
          Close
        </button>
      </div>

      <fieldset className="editor-step">
        <legend>
          <span className="step-n">1</span> What and when
        </legend>
        <div className="form-grid">
          <label>
            Name
            <input value={name} onChange={(e) => setName(e.target.value)} placeholder="e.g. Blocks" maxLength={100} data-testid="package-name" />
          </label>
          <label>
            Trade
            <select value={trade} onChange={(e) => changeTrade(e.target.value)} data-testid="package-trade">
              {schedule.trades.map((t) => (
                <option key={t.code} value={t.code}>
                  {t.name}
                </option>
              ))}
            </select>
          </label>
          <label>
            Planned start
            <input value={start} onChange={(e) => setStart(e.target.value)} placeholder="2026-07" data-testid="package-start" />
          </label>
          <label>
            Planned finish (deadline)
            <input value={finish} onChange={(e) => setFinish(e.target.value)} placeholder="2027-03-31" data-testid="package-finish" />
          </label>
        </div>
        <p className="muted small">Type a year (2027), a month (2027-03) or a day (2027-03-31). As a finish, a year means 31 December and a month its last day.</p>
      </fieldset>

      <fieldset className="editor-step">
        <legend>
          <span className="step-n">2</span> Where in the building
        </legend>
        <label className="toggle">
          <input type="checkbox" checked={whole} onChange={(e) => setWhole(e.target.checked)} data-testid="whole-building" /> Whole building
        </label>
        {!whole && <p className="muted small">Click a floor on the left to choose all of it, or click flats on the plan to choose only those. Click again to undo. “plan” shows a floor’s plan without choosing it.</p>}
        <div className="building">
          <aside>
            <div className="stack">
              {building.floors
                .map((f, i) => ({ f, h: heights[i] }))
                .reverse()
                .map(({ f, h }) => (
                  <div key={f.id} className="scope-floor">
                    <button
                      style={{ height: h }}
                      className={`stack-floor${floorChosen(f.id) ? " chosen" : ""}${focus === f.id ? " selected" : ""}`}
                      disabled={whole}
                      onClick={() => (toggle(floorIds, setFloorIds, f.id), setFocus(f.id))}
                      data-testid={`scope-floor-${f.name}`}
                    >
                      <strong>{f.name}</strong>
                      <span className="small">{floorChosen(f.id) ? "✓ chosen" : f.flats.some((x) => flatIds.has(x.id)) ? `${f.flats.filter((x) => flatIds.has(x.id)).length} flat(s)` : ""}</span>
                    </button>
                    {f.flats.length > 0 && (
                      <button className="link-button small" onClick={() => setFocus(f.id)} data-testid={`show-plan-${f.name}`}>
                        plan
                      </button>
                    )}
                  </div>
                ))}
            </div>
          </aside>
          <div>
            {focusFloor && <h4>{focusFloor.name}</h4>}
            {plan.data && focusFloor && (
              <FloorPlanView
                plan={plan.data}
                systems={building.systems}
                visible={new Set()}
                selected={new Set([...flatIds])}
                fill={(p) => (floorChosen(focusFloor.id) || flatIds.has(p.id) ? "#bfdbfe" : undefined)}
                onPick={(p) => p && !whole && !floorChosen(focusFloor.id) && toggle(flatIds, setFlatIds, p.id)}
                testId="scope-plan"
              />
            )}
          </div>
        </div>
      </fieldset>

      <fieldset className="editor-step">
        <legend>
          <span className="step-n">3</span> How a report tells it’s done
        </legend>
        <div className={`check-source ${stages.length ? "ok" : "none"}`}>
          <span className="tag tag-photo">Photo stage</span>{" "}
          {stages.length ? (
            <>
              Automatic for {tradeName}: the AI rates the “{stages.join("” / “")}” stage on each photo.
            </>
          ) : (
            <>No AI stage covers {tradeName}. Pick drawing items below, or this package can never be checked.</>
          )}
        </div>
        <p className="small">
          <span className="tag tag-drawing">From drawing</span> Pick the items from the published drawing that must be <strong>visible in the photos</strong> once the work is done. Only these are compared with the photos for this package: an item left unticked is never reported as missing. Only items planned inside the chosen flats count.
        </p>
        {suggestion.length > 0 && !suggestionPicked && (
          <div className="alert alert-info small" data-testid="suggest-items">
            The drawing has {joinAnd(deliverableTexts(suggested.types, suggested.layers, schedule))} for {tradeName}.{" "}
            <button className="link-button small" onClick={() => (applySuggestion(trade), setPicked(true))} data-testid="pick-suggested">
              Tick these
            </button>
          </div>
        )}
        {devices.length > 0 && (
          <div className="deliver-group">
            <h4>Devices, counted one by one</h4>
            <div className="checks">
              {devices.map((o) => (
                <label key={o.value} className="toggle">
                  <input type="checkbox" checked={types.has(o.value)} onChange={() => (setPicked(true), toggle(types, setTypes, o.value))} data-testid={`type-${o.value}`} /> {typeText(o)}
                </label>
              ))}
            </div>
          </div>
        )}
        {schedule.runs.length > 0 && (
          <div className="deliver-group">
            <h4>Pipes, ducts and cables</h4>
            <p className="muted small">Tick a system to check that its pipes, ducts or cables show on the photos. Only the part inside the chosen flats is compared.</p>
            <div className="run-list">
              {schedule.runs.map((r) => {
                const note = runNote(r);
                const on = runPicked(r, layers);
                return (
                  <label key={r.system} className={`run-option${note.checkable ? "" : " run-outside"}${on ? " run-on" : ""}`} data-testid={`run-${r.system}`}>
                    <input type="checkbox" checked={on} onChange={() => (setPicked(true), toggleRun(r, on))} />
                    <span className="run-swatch" style={{ background: r.color }} />
                    <span className="run-text">
                      <strong>{r.label}</strong>
                      <span className="small">{note.text}</span>
                    </span>
                  </label>
                );
              })}
            </div>
            {/* Older packages may hold "every pipe, whatever the system"; keep it visible there so it can be removed. */}
            {anyRuns.filter((o) => types.has(o.value)).map((o) => (
              <label key={o.value} className="toggle small">
                <input type="checkbox" checked onChange={() => (setPicked(true), toggle(types, setTypes, o.value))} data-testid={`type-${o.value}`} /> Every {o.label.toLowerCase()}, whatever the system
              </label>
            ))}
            <details className="small muted run-layers">
              <summary>Which drawing layers are these?</summary>
              <ul>
                {schedule.runs.map((r) => (
                  <li key={r.system}>
                    <strong>{r.label}:</strong> {r.layerNames.join(", ")}
                  </li>
                ))}
              </ul>
            </details>
          </div>
        )}
        {/* Layers an older package picked that no system above covers any more: shown so they can be removed. */}
        {orphanLayers.length > 0 && (
          <div className="deliver-group">
            <h4>Layers no longer in the drawing's systems</h4>
            {orphanLayers.map((l) => (
              <label key={l} className="toggle small">
                <input type="checkbox" checked onChange={() => (setPicked(true), toggle(layers, setLayers, l))} data-testid={`layer-${l}`} /> layer “{l}”
              </label>
            ))}
          </div>
        )}
        {devices.length + schedule.runs.length === 0 && <p className="muted small">The published drawing has no devices, pipes or cables to pick.</p>}
      </fieldset>

      {schedule.packages.filter((p) => p.key !== pkg?.key).length > 0 && (
        <fieldset className="editor-step">
          <legend>
            <span className="step-n">4</span> Comes after <span className="muted small">(optional)</span>
          </legend>
          <p className="muted small">Only used to warn you when this package is planned to start before another one finishes.</p>
          <div className="checks">
            {schedule.packages
              .filter((p) => p.key !== pkg?.key)
              .map((p) => (
                <label key={p.key} className="toggle">
                  <input type="checkbox" checked={after.has(p.key)} onChange={() => toggle(after, setAfter, p.key)} /> {p.name}
                </label>
              ))}
          </div>
        </fieldset>
      )}

      <div className={`summary-box${doneWhen.length ? "" : " warn"}`} data-testid="package-summary">
        <strong>In short:</strong> {name.trim() || "This package"} ({tradeName}) must be finished {finish.trim() ? `by ${finish.trim()}` : "by the planned finish"} in {where || "… (choose where above)"}.{" "}
        {doneWhen.length ? (
          <>
            A report counts it as done when {joinAnd(doneWhen)}. After the deadline anything less is <strong>late</strong>; between start and finish it is late only if nothing has started.
          </>
        ) : (
          <>Nothing can tell whether it is done, so reports will always show it as “not checked”.</>
        )}
      </div>

      <ErrorBox error={save.error} />
      <div className="finding-actions">
        <button className="button button-primary" onClick={() => save.mutate()} disabled={save.isPending} data-testid="save-package">
          {pkg ? "Save" : "Add"}
        </button>
        <button className="button" onClick={props.onCancel}>
          Cancel
        </button>
      </div>
    </section>
  );
}
