import { useState } from "react";
import { Link, useParams, useLocation } from "react-router";
import { useQuery } from "@tanstack/react-query";
import { decisionText, findingNumbers, findingPlaces, findingsByGroup, groupHint, groupLabel, groupOrder, type ReportFinding } from "@inspection/shared";
import { api, unwrap } from "../api";
import { Badge, ErrorBox, Loading } from "../components/ui";
import { FindingBody, GroupFindings, useShowFinding } from "../components/FindingGroups";
import { AiNotice, ComparisonPanel, PhotosWithFindings, ProgressPanel, ReportHeader } from "../components/ReportParts";
import { DrawingCheckPanel } from "../components/DrawingCheckPanel";
import { InstalledPanel } from "../components/InstalledPanel";
import { SchedulePanel } from "../components/SchedulePanel";
import { useProject } from "./ProjectLayout";

/** UC-11/UC-13: a submitted report, read from its stored snapshot. Read-only for everyone. */
export function ReportPage() {
  const { projectId } = useProject();
  const { search } = useLocation();
  const { visitId = "" } = useParams();
  const [selected, setSelected] = useState<string | null>(null);
  const showFinding = useShowFinding();
  const report = useQuery({
    queryKey: ["report", projectId, visitId],
    queryFn: () => unwrap(api.GET("/api/v1/projects/{projectId}/reports/{visitId}", { params: { path: { projectId, visitId } } })),
    staleTime: Infinity, // a submitted report never changes
  });
  if (report.isPending) return <Loading />;
  if (report.isError) return <ErrorBox error={report.error} />;
  const doc = report.data;
  const numbers = findingNumbers(doc);
  const findings = findingsByGroup(doc);
  const row = (f: ReportFinding) => (
    <li key={f.id} id={`finding-${f.id}`} className={`finding ${f.decision === "Rejected" ? "rejected" : ""} ${selected === f.id ? "selected" : ""}`} data-testid="finding" data-decision={f.decision} onMouseEnter={() => setSelected(f.id)}>
      <FindingBody doc={doc} f={f} n={numbers.get(f.id)} />
      <p className="muted small">
        <Badge tone={f.decision === "Rejected" ? "neutral" : "ok"} testId="decision">
          {decisionText(f)}
        </Badge>
        {f.decidedInBulk ? " with Approve all" : ""} by {f.decidedBy?.name}
      </p>
      {f.comment && <p className="small">Comment: “{f.comment}”</p>}
    </li>
  );

  return (
    <div className="report">
      <div className="row-between">
        <Link to={{ pathname: "..", search }} relative="path" className="small">
          ← Submitted reports
        </Link>
        <Link to={`../../flats/${doc.flat.id}`} relative="path" className="small" data-testid="flat-link">
          {doc.floor.name} / {doc.flat.name}: progress over time →
        </Link>
      </div>
      <ReportHeader doc={doc} />
      <p className="muted small">Project: {doc.project.name}</p>
      <AiNotice doc={doc} />
      <div className="review-grid">
        <PhotosWithFindings doc={doc} projectId={projectId} selectedId={selected} onSelect={(id) => { setSelected(id); showFinding(id); }} />
        <div>
          {groupOrder.map((g) => (
            <section key={g} className="card" data-testid={`group-${g}`}>
              <h3>
                {groupLabel[g]} ({findings[g].length})
              </h3>
              <p className="muted small">{findings[g].length === 0 ? "None." : groupHint[g]}</p>
              <GroupFindings doc={doc} group={g} row={row} />
            </section>
          ))}
        </div>
      </div>
      {doc.drawingCheck && <DrawingCheckPanel check={doc.drawingCheck} scheduled={!!doc.schedule} places={findingPlaces(doc)} />}
      {doc.schedule && <SchedulePanel schedule={doc.schedule} places={findingPlaces(doc)} />}
      {doc.installed && <InstalledPanel list={doc.installed} photos={doc.photos} />}
      <div className="two-col">
        <ProgressPanel doc={doc} />
        <ComparisonPanel doc={doc} projectId={projectId} />
      </div>
    </div>
  );
}
