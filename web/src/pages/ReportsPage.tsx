import { Link, useSearchParams } from "react-router";
import { useQuery } from "@tanstack/react-query";
import { formatPercent, formatPoints, formatVisit, groupCountsText } from "@inspection/shared";
import { api, unwrap } from "../api";
import { Badge, ErrorBox, Loading } from "../components/ui";
import { useProject } from "./ProjectLayout";

/** UC-11: submitted reports, newest first, filterable by floor, flat and date. */
export function ReportsPage() {
  const { project, projectId, isSupervisor } = useProject();
  const [params, setParams] = useSearchParams();
  const floorId = params.get("floorId") ?? "";
  const flatId = params.get("flatId") ?? "";
  const from = params.get("from") ?? "";
  const to = params.get("to") ?? "";
  const reversed = !!from && !!to && from > to;
  const filtered = !!(floorId || flatId || from || to);
  const reports = useQuery({
    enabled: !reversed,
    queryKey: ["reports", projectId, floorId, flatId, from, to],
    queryFn: () =>
      unwrap(
        api.GET("/api/v1/projects/{projectId}/reports", {
          params: { path: { projectId }, query: { floorId: floorId || undefined, flatId: flatId || undefined, from: from || undefined, to: to || undefined } },
        }),
      ),
    refetchInterval: 10_000,
  });
  const set = (k: string, v: string) => {
    const next = new URLSearchParams(params);
    if (v) next.set(k, v);
    else next.delete(k);
    if (k === "floorId") next.delete("flatId");
    setParams(next, { replace: true });
  };
  const flats = project.floors.filter((f) => !floorId || f.id === floorId).flatMap((f) => f.flats.map((x) => ({ ...x, floorName: f.name })));

  return (
    <>
      <div className="section-title">
        <h2>Inspection reports</h2>
        {reports.data && !reversed && <span className="count">{reports.data.reports.length}</span>}
      </div>
      <section className="report-list">
      <form className="filters" onSubmit={(e) => e.preventDefault()}>
        <label>
          Floor
          <select value={floorId} onChange={(e) => set("floorId", e.target.value)} aria-label="Filter by floor">
            <option value="">All floors</option>
            {project.floors.map((f) => (
              <option key={f.id} value={f.id}>
                {f.name}
              </option>
            ))}
          </select>
        </label>
        <label>
          Flat
          <select value={flatId} onChange={(e) => set("flatId", e.target.value)} aria-label="Filter by flat">
            <option value="">All flats</option>
            {flats.map((f) => (
              <option key={f.id} value={f.id}>
                {f.floorName} / {f.name}
              </option>
            ))}
          </select>
        </label>
        <label>
          From
          <input type="date" value={from} onChange={(e) => set("from", e.target.value)} aria-invalid={reversed} aria-label="From date" />
        </label>
        <label>
          To
          <input type="date" value={to} onChange={(e) => set("to", e.target.value)} aria-invalid={reversed} aria-label="To date" />
        </label>
        {filtered && <button type="button" className="button" onClick={() => setParams({}, { replace: true })}>Clear filters</button>}
      </form>
      {reversed && <p className="alert alert-error" role="alert">Start date must be on or before the end date.</p>}
      {!reversed && reports.isPending && <Loading />}
      <ErrorBox error={reports.error} />
      {!reversed && reports.data && (
        <>
          {isSupervisor && reports.data.draftVisitsInProgress > 0 && (
            <p className="alert alert-info small" data-testid="drafts-in-progress">
              {reports.data.draftVisitsInProgress} visit(s) in progress, not submitted yet.
            </p>
          )}
          {reports.data.reports.length === 0 ? (
            <div className="empty-reports">
              <svg width="72" height="72" viewBox="0 0 72 72" fill="none" stroke="currentColor" strokeWidth="2" aria-hidden="true">
                <circle cx="36" cy="36" r="35" fill="#e9f1ff" stroke="none"/>
                <rect x="20" y="16" width="32" height="42" rx="4" fill="white"/>
                <rect x="29" y="12" width="14" height="8" rx="3" fill="#d4e5ff"/>
                <path d="M27 30h18m-18 7h11m-11 7h7" strokeLinecap="round"/>
                <circle cx="49" cy="48" r="11" fill="#2861db" stroke="none"/><path d="m44 48 3 3 6-6" stroke="white"/>
              </svg>
            <p data-testid="no-reports">
              No submitted reports{floorId || flatId || from || to ? " match these filters" : " yet"}.
            </p>
            {filtered ? <button className="link-button" onClick={() => setParams({})}>Show all reports</button> :
              <span className="muted small">Reports will appear here after an inspector submits a visit.</span>}
            </div>
          ) : (
            <table className="table" data-testid="reports-table">
              <thead>
                <tr>
                  <th>Date</th>
                  <th>Floor / flat</th>
                  <th>Employee</th>
                  <th>Progress</th>
                  <th>Change</th>
                  <th>Findings</th>
                  <th />
                </tr>
              </thead>
              <tbody>
                {reports.data.reports.map((r) => (
                  <tr key={r.visitId} data-testid="report-row">
                    <td>{formatVisit(r.visitDate, r.visitNumber)}</td>
                    <td>
                      <Link to={`../flats/${r.flatId}`} relative="path">
                        {r.floorName} / {r.flatName}
                      </Link>
                    </td>
                    <td data-testid="row-employee">{r.employee?.name}</td>
                    <td data-testid="row-progress">{formatPercent(r.progress)}<span className="meter"><i style={{ width: Math.min(100, Math.max(0,r.progress)) + "%" }} /></span></td>
                    <td data-testid="row-change">{r.firstInspection ? <span className="muted">First inspection</span> : formatPoints(r.changePoints)}</td>
                    <td>
                      <span data-testid="row-groups">{groupCountsText(r.groups)}</span>
                      {r.rejectedFindings > 0 && <span className="muted small"> ({r.rejectedFindings} rejected)</span>}
                      {r.demoAi && (
                        <>
                          {" "}
                          <Badge tone="info">Demo AI</Badge>
                        </>
                      )}
                    </td>
                    <td>
                      <Link className="button small" to={{ pathname: r.visitId, search: params.toString() }}>
                        Open
                      </Link>
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          )}
        </>
      )}
      </section>
    </>
  );
}
