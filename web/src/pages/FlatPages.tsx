import { Link, useParams } from "react-router";
import { useQuery } from "@tanstack/react-query";
import { changeLabel, formatPercent, formatPoints, formatVisit, groupCountsText, type ComparisonChange } from "@inspection/shared";
import { api, unwrap, type S } from "../api";
import { ErrorBox, Loading } from "../components/ui";
import { useProject } from "./ProjectLayout";
import { DefectList } from "../components/DefectList";
import { FlatPlanCard } from "./BuildingPage";

export function FlatsPage() {
  const { project } = useProject();
  return (
    <div className="cards">
      {project.floors.map((floor) => (
        <section key={floor.id} className="card">
          <h3>{floor.name}</h3>
          {floor.flats.length === 0 && <p className="muted small">No flats.</p>}
          <ul className="flat-chips">
            {floor.flats.map((flat) => (
              <li key={flat.id} className="chip">
                <Link to={flat.id}>Flat {flat.name}</Link>
              </li>
            ))}
          </ul>
        </section>
      ))}
    </div>
  );
}

/** UC-13: a flat's submitted visits over time, and what changed between consecutive visits. */
export function FlatHistoryPage() {
  const { projectId } = useProject();
  const { flatId = "" } = useParams();
  const history = useQuery({
    queryKey: ["flat-history", projectId, flatId],
    queryFn: () => unwrap(api.GET("/api/v1/projects/{projectId}/flats/{flatId}/history", { params: { path: { projectId, flatId } } })),
  });
  if (history.isPending) return <Loading />;
  if (history.isError) return <ErrorBox error={history.error} />;
  const h = history.data;
  return (
    <div>
      <Link to=".." relative="path" className="small">
        ← Flats
      </Link>
      <h2 data-testid="flat-title">
        {h.floorName} / Flat {h.flatName}
      </h2>
      <DefectList projectId={projectId} flatId={flatId} />
      <FlatPlanCard projectId={projectId} flatId={flatId} />
      {h.draftVisitsInProgress > 0 && <p className="muted small">{h.draftVisitsInProgress} visit(s) in progress, not submitted yet.</p>}
      {h.visits.length === 0 ? (
        <p className="muted">No submitted visits for this flat yet.</p>
      ) : (
        <>
          <ProgressChart visits={h.visits} />
          <table className="table" data-testid="history-table">
            <thead>
              <tr>
                <th>Date</th>
                <th>Progress</th>
                <th>Change</th>
                <th>Stages done since previous</th>
                <th>Findings</th>
                <th>Defects compared with previous</th>
                <th>Employee</th>
                <th />
              </tr>
            </thead>
            <tbody>
              {h.visits.map((v) => (
                <tr key={v.visitId} data-testid="history-row">
                  <td>{formatVisit(v.visitDate, v.visitNumber)}</td>
                  <td data-testid="history-progress">{formatPercent(v.progress)}</td>
                  <td>{v.comparedWith ? formatPoints(v.changePoints) : <span className="muted">First inspection</span>}</td>
                  <td>{v.comparedWith ? v.stagesDoneSince.join(", ") || "None" : "—"}</td>
                  <td data-testid="history-groups">
                    {groupCountsText(v.groups)}
                    {v.rejectedFindings > 0 && <span className="muted small"> ({v.rejectedFindings} rejected)</span>}
                  </td>
                  <td data-testid="history-changes">{v.comparedWith ? describeChanges(v.findingChanges) : "—"}</td>
                  <td>{v.employee?.name}</td>
                  <td>
                    <Link className="button small" to={`../../reports/${v.visitId}`} relative="path">
                      Open report
                    </Link>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </>
      )}
    </div>
  );
}

function describeChanges(changes: Record<string, number>): string {
  const order: ComparisonChange[] = ["New", "Worse", "Unchanged", "StillVisible", "Better", "Gone", "NotPhotographed"];
  const parts = order.filter((k) => changes[k]).map((k) => `${changes[k]} ${changeLabel[k].toLowerCase()}`);
  return parts.length ? parts.join(", ") : "No findings";
}

function ProgressChart({ visits }: { visits: S["FlatHistoryEntry"][] }) {
  const w = 640;
  const h = 180;
  const pad = 32;
  const n = visits.length;
  const x = (i: number) => (n === 1 ? w / 2 : pad + (i * (w - 2 * pad)) / (n - 1));
  const y = (p: number) => h - pad - (p / 100) * (h - 2 * pad);
  const points = visits.map((v, i) => `${x(i)},${y(v.progress)}`).join(" ");
  return (
    <svg viewBox={`0 0 ${w} ${h}`} className="chart" role="img" aria-label="Progress per visit">
      {[0, 50, 100].map((t) => (
        <g key={t}>
          <line x1={pad} x2={w - pad} y1={y(t)} y2={y(t)} className="chart-grid" />
          <text x={4} y={y(t)} dominantBaseline="central" className="chart-label">
            {t}%
          </text>
        </g>
      ))}
      <polyline points={points} className="chart-line" />
      {visits.map((v, i) => (
        <g key={v.visitId}>
          <circle cx={x(i)} cy={y(v.progress)} r={5} className="chart-dot" />
          <text x={x(i)} y={y(v.progress) - 12} textAnchor="middle" className="chart-value">
            {formatPercent(v.progress)}
          </text>
          <text x={x(i)} y={h - 8} textAnchor="middle" className="chart-label">
            {formatVisit(v.visitDate, v.visitNumber)}
          </text>
        </g>
      ))}
    </svg>
  );
}
