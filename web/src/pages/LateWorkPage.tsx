import { useState } from "react";
import { Link } from "react-router";
import { useQuery } from "@tanstack/react-query";
import { groupLabel, groupOrder, seenLabel } from "@inspection/shared";
import { api, unwrap, type S } from "../api";
import { ErrorBox, Loading } from "../components/ui";
import { useBuilding } from "./BuildingPage";
import { useProject } from "./ProjectLayout";

/** All late work in the project, from each flat's latest submitted report, most days late first; what the AI was not sure about apart. Supervisor only. */
export function LateWorkPage() {
  const { projectId, isSupervisor } = useProject();
  const [packageKey, setPackage] = useState("");
  const [floorId, setFloor] = useState("");
  const [flatId, setFlat] = useState("");
  const schedule = useQuery({
    queryKey: ["schedule", projectId],
    queryFn: () => unwrap(api.GET("/api/v1/projects/{projectId}/schedule", { params: { path: { projectId } } })),
    enabled: isSupervisor,
  });
  const building = useBuilding(projectId);
  const late = useQuery({
    queryKey: ["late-work", projectId, packageKey, floorId, flatId],
    queryFn: () =>
      unwrap(
        api.GET("/api/v1/projects/{projectId}/late-work", {
          params: { path: { projectId }, query: { packageKey: packageKey || undefined, floorId: floorId || undefined, flatId: flatId || undefined } },
        }),
      ),
    enabled: isSupervisor,
  });
  if (!isSupervisor) return <p className="muted">Only the project's supervisor sees the list of late work.</p>;
  const floors = [...(building.data?.floors ?? [])].reverse();
  const flats = (floorId ? floors.filter((f) => f.id === floorId) : floors).flatMap((f) => f.flats);
  return (
    <section className="card" data-testid="late-work">
      <h2>Late work</h2>
      <p className="muted small">From each flat's latest submitted report. Late items the employee rejected (“the work is there”) are left out.</p>
      <div className="form-grid">
        <label>
          Package
          <select value={packageKey} onChange={(e) => setPackage(e.target.value)} data-testid="filter-package">
            <option value="">All</option>
            {schedule.data?.packages.map((p) => (
              <option key={p.key} value={p.key}>
                {p.name}
              </option>
            ))}
          </select>
        </label>
        <label>
          Floor
          <select value={floorId} onChange={(e) => (setFloor(e.target.value), setFlat(""))} data-testid="filter-floor">
            <option value="">All</option>
            {floors.map((f) => (
              <option key={f.id} value={f.id}>
                {f.name}
              </option>
            ))}
          </select>
        </label>
        <label>
          Flat
          <select value={flatId} onChange={(e) => setFlat(e.target.value)} data-testid="filter-flat">
            <option value="">All</option>
            {flats.map((f) => (
              <option key={f.id} value={f.id}>
                {f.name}
              </option>
            ))}
          </select>
        </label>
      </div>
      {late.isPending && <Loading />}
      <ErrorBox error={late.error} />
      {late.data && late.data.length === 0 && <p className="muted" data-testid="no-late-work">Nothing is late.</p>}
      {groupOrder.map((g) => {
        const mine = (late.data ?? []).filter((i) => i.group === g);
        return (
          mine.length > 0 && (
            <section key={g} className="group-part" data-testid={`late-${g}`}>
              <h3>
                {groupLabel[g]} ({mine.length})
              </h3>
              <LateTable items={mine} why={g === "Uncertain"} />
            </section>
          )
        );
      })}
    </section>
  );
}

function LateTable({ items, why }: { items: S["LateWorkItem"][]; why: boolean }) {
  return (
    <table className="table">
      <thead>
        <tr>
          {why && <th>Why uncertain</th>}
          <th>Days late</th>
          <th>Package</th>
          <th>Where</th>
          <th>Due</th>
          <th>Seen</th>
          <th>Report</th>
        </tr>
      </thead>
      <tbody>
        {items.map((i) => (
          <tr key={`${i.visitId}-${i.packageKey}-${i.room ?? ""}`} data-testid="late-row">
            {why && <td>{i.uncertainReason}</td>}
            <td className="check-bad">
              <strong>{i.daysLate}</strong>
            </td>
            <td>{i.package}</td>
            <td>
              {i.floor} / {i.flat}
              {i.room ? ` / ${i.room}` : ""}
            </td>
            <td>{i.due}</td>
            <td>
              {seenLabel[i.seen]}
              {i.decision === "Approved" ? " · confirmed" : ""}
            </td>
            <td>
              <Link to={`../reports/${i.visitId}`}>{i.visitDate}</Link>
            </td>
          </tr>
        ))}
      </tbody>
    </table>
  );
}
