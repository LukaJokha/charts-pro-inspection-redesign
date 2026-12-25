import { useState } from "react";
import { useNavigate, useSearchParams } from "react-router";
import { useQuery } from "@tanstack/react-query";
import { countIn, formatPercent, formatQuantity, groupLabel, groupOrder, openText, placeView, plannedWork, progressColor, progressLegend, type FindingGroup } from "@inspection/shared";
import { api, unwrap, type S } from "../api";
import { BuildingStack } from "../components/BuildingStack";
import { FloorPlanView, SystemToggles } from "../components/FloorPlanView";
import { ErrorBox, Loading } from "../components/ui";
import { useProject } from "./ProjectLayout";
import { FlatsPage } from "./FlatPages";

export function useBuilding(projectId: string) {
  return useQuery({
    queryKey: ["building", projectId],
    queryFn: () => unwrap(api.GET("/api/v1/projects/{projectId}/building", { params: { path: { projectId } } })),
  });
}

export function useFloorPlan(projectId: string, floorId: string | null, revision: number | null | undefined) {
  return useQuery({
    queryKey: ["plan", projectId, floorId, revision],
    queryFn: () => unwrap(api.GET("/api/v1/projects/{projectId}/floors/{floorId}/plan", { params: { path: { projectId, floorId: floorId! } } })),
    enabled: !!floorId && !!revision,
    staleTime: Infinity, // the plan of a published revision does not change
  });
}

/** The building and its floor plans, flats coloured by their latest progress. Without a drawing: the plain list. */
export function BuildingPage() {
  const { project, projectId } = useProject();
  const building = useBuilding(projectId);
  if (!project.drawingRevision) return <FlatsPage />;
  if (building.isPending) return <Loading />;
  if (building.isError) return <ErrorBox error={building.error} />;
  return <Building building={building.data} projectId={projectId} />;
}

const late = "#fca5a5";
const groupFill: Record<FindingGroup, string> = { Issue: late, Deadline: late, Uncertain: "#fcd34d" };

function Building({ building, projectId }: { building: S["BuildingDto"]; projectId: string }) {
  const { isSupervisor } = useProject();
  const navigate = useNavigate();
  const [params, setParams] = useSearchParams();
  const [visible, setVisible] = useState<Set<string>>(new Set());
  const floor = building.floors.find((f) => f.id === params.get("floor")) ?? building.floors.find((f) => f.flats.length > 0) ?? building.floors[0];
  const plan = useFloorPlan(projectId, floor?.id ?? null, building.drawingRevision);
  if (!floor) return <p className="muted">The published drawing has no floors.</p>;
  const flats = new Map(floor.flats.map((f) => [f.id, f]));
  // The supervisor's filter: only flats with something open in one group.
  const show = isSupervisor ? groupOrder.find((g) => g === params.get("show")) : undefined;
  const has = (f: S["BuildingFlat"] | undefined, g = show) => !!f && !!g && countIn(f.open, g) > 0;
  const go = (floorId: string, g: FindingGroup | undefined) => setParams(g ? { floor: floorId, show: g } : { floor: floorId }, { replace: true });
  // Opens a floor that has such a flat when the one on screen has none.
  const filter = (g?: FindingGroup) => go((!g || floor.flats.some((f) => has(f, g)) ? floor : (building.floors.find((x) => x.flats.some((f) => has(f, g))) ?? floor)).id, g);
  const listed = floor.flats.filter((f) => !show || has(f));
  const common = plan.data ? plannedWork(plan.data, null).filter((l) => visible.has(l.system)) : [];

  return (
    <div className="building">
      {isSupervisor && (
        <div className="show-flats" role="group" aria-label="Show flats">
          <button className={`button small${show ? "" : " on"}`} aria-pressed={!show} onClick={() => filter()} data-testid="show-all">
            All flats
          </button>
          {groupOrder.map((g) => {
            const n = building.floors.flatMap((f) => f.flats).filter((f) => has(f, g)).length;
            return (
              <button key={g} className={`button small${show === g ? " on" : ""}`} aria-pressed={show === g} onClick={() => filter(g)} data-testid={`show-${g}`}>
                {groupLabel[g]}: {n} {n === 1 ? "flat" : "flats"}
              </button>
            );
          })}
          <span className="muted small">What is open now: defects nobody has closed, and what a flat's latest report confirmed as missing or late.</span>
        </div>
      )}
      <aside>
        <BuildingStack floors={building.floors} selected={floor.id} onPick={(id) => go(id, show)} matching={show && ((f) => f.flats.filter((x) => has(x)).length)} />
        <p className="muted small">
          Drawing revision {building.drawingRevision}
          {building.heightM ? ` · building height ${building.heightM.toFixed(2)} m` : ""}
        </p>
      </aside>
      <section>
        <h2 data-testid="floor-title">{floor.name}</h2>
        {show ? (
          <ul className="legend" data-testid="filter-legend">
            <li>
              <span className="swatch" style={{ background: groupFill[show] }} /> flats with {groupLabel[show]}
            </li>
            <li>
              <span className="swatch" style={{ background: "#f8fafc" }} /> nothing there
            </li>
          </ul>
        ) : (
          <ul className="legend">
            {progressLegend.map((l) => (
              <li key={l.label}>
                <span className="swatch" style={{ background: l.color }} /> {l.label}
              </li>
            ))}
            <li>
              <span className="swatch" style={{ background: late }} /> late work (schedule)
            </li>
            <li>● visit today</li>
            <li>Below the plan: what is open per flat</li>
          </ul>
        )}
        {plan.isPending && <Loading what="Loading the plan" />}
        <ErrorBox error={plan.error} />
        {plan.data && (
          <>
            <SystemToggles plan={plan.data} systems={building.systems} visible={visible} onChange={setVisible} />
            <FloorPlanView
              plan={plan.data}
              systems={building.systems}
              visible={visible}
              fill={(p) => (show ? groupFill[show] : flats.get(p.id)?.late ? late : progressColor(flats.get(p.id)?.progress))}
              highlight={show && ((p) => has(flats.get(p.id)))}
              label={(p) => {
                const f = flats.get(p.id);
                if (show) return has(f) ? `${p.name} · ${openText(f!.open, show)}` : p.name;
                return `${p.name}${f?.progress !== null && f?.progress !== undefined ? ` · ${formatPercent(f.progress)}` : ""}${f?.late ? ` · ${f.late} late` : ""}${f?.openMissing ? ` · ${f.openMissing} missing` : ""}${f?.visitToday ? " ●" : ""}`;
              }}
              onPick={(p) => p && navigate(p.id)}
              testId="floor-plan"
            />
            {common.length > 0 && (
              <p className="muted small">
                Common area: {common.map((l) => `${l.name} ${formatQuantity(l.quantity, l.unit)}`).join(", ")}
              </p>
            )}
          </>
        )}
        {show && listed.length === 0 && (
          <p className="muted" data-testid="no-flats">
            No flat on this floor has open {groupLabel[show]}.
          </p>
        )}
        {listed.length > 0 && (
          <ul className="flat-chips">
            {listed.map((f) => (
              <li key={f.id} className="chip">
                <button className="link-button" onClick={() => navigate(f.id)} data-testid={`flat-${f.name}`}>
                  Flat {f.name}
                </button>
                {openText(f.open) && (
                  <span className="small check-bad" data-testid={`open-${f.name}`}>
                    {openText(f.open)}
                  </span>
                )}
              </li>
            ))}
          </ul>
        )}
      </section>
    </div>
  );
}

/** On a flat's page: where it is, and its planned pipes, cables and devices. */
export function FlatPlanCard({ projectId, flatId }: { projectId: string; flatId: string }) {
  const building = useBuilding(projectId);
  const floor = building.data?.floors.find((f) => f.flats.some((x) => x.id === flatId));
  const plan = useFloorPlan(projectId, floor?.id ?? null, building.data?.drawingRevision);
  const [visible, setVisible] = useState<Set<string> | null>(null);
  if (!building.data?.drawingRevision || !floor || !plan.data) return <ErrorBox error={plan.error} />;
  const flat = plan.data.flats.find((f) => f.id === flatId);
  if (!flat) return null;
  const work = plannedWork(plan.data, flatId);
  const shown = visible ?? new Set(work.map((w) => w.system));
  const mine = { ...plan.data, elements: plan.data.elements.filter((e) => e.flatId === flatId) };
  const name = new Map(building.data.systems.map((s) => [s.code, s.name]));
  return (
    <section className="card" data-testid="flat-plan">
      <h3>
        Planned in the drawing (revision {building.data.drawingRevision}){flat.areaM2 ? ` · ${flat.areaM2.toFixed(0)} m²` : ""}
      </h3>
      <div className="two-col">
        <div>
          <SystemToggles plan={mine} systems={building.data.systems} visible={shown} onChange={setVisible} />
          <FloorPlanView plan={mine} systems={building.data.systems} visible={shown} selected={new Set([flatId])} view={placeView(flat, plan.data)} />
        </div>
        {work.length === 0 ? (
          <p className="muted">The drawing has no pipes, cables or devices in this flat.</p>
        ) : (
          <table className="table" data-testid="planned-work">
            <thead>
              <tr>
                <th>System</th>
                <th>What</th>
                <th>Planned</th>
              </tr>
            </thead>
            <tbody>
              {work.map((w) => (
                <tr key={`${w.system}${w.name}${w.unit}`}>
                  <td>{name.get(w.system) ?? w.system}</td>
                  <td>{w.name}</td>
                  <td className="nowrap">{formatQuantity(w.quantity, w.unit)}</td>
                </tr>
              ))}
            </tbody>
          </table>
        )}
      </div>
    </section>
  );
}
