import { Link } from "react-router";
import { useQuery } from "@tanstack/react-query";
import { formatVisit, openText } from "@inspection/shared";
import { api, unwrap } from "../api";
import { ErrorBox, Loading } from "../components/ui";
import { PhotoUpload } from "../components/PhotoUpload";
import { useProject } from "./ProjectLayout";

/** The employee's draft visits: photos taken with the GoPro in the mobile app, waiting for review. */
export function DraftsPage() {
  const { project, projectId, isEmployee } = useProject();
  const drafts = useQuery({
    queryKey: ["drafts", projectId],
    queryFn: () => unwrap(api.GET("/api/v1/projects/{projectId}/visits/drafts", { params: { path: { projectId } } })),
    enabled: isEmployee,
    refetchInterval: 5_000,
  });
  if (!isEmployee) return <p className="muted">Draft reports are only visible to employees.</p>;
  return (
    <>
      <p className="muted">
        Take photos with the GoPro in the mobile app, or upload photo files below. Each flat and date becomes one visit; review its findings here or in the app.
      </p>
      <PhotoUpload project={project} />
      {drafts.isPending && <Loading />}
      <ErrorBox error={drafts.error} />
      {drafts.data?.length === 0 && <p className="muted" data-testid="no-drafts">No draft reports yet. Take photos in the mobile app or upload them above.</p>}
      {!!drafts.data?.length && (
        <table className="table">
          <thead>
            <tr>
              <th>Date</th>
              <th>Floor / flat</th>
              <th>Photos</th>
              <th>Findings to review</th>
              <th />
            </tr>
          </thead>
          <tbody>
            {drafts.data.map((d) => (
              <tr key={d.visitId} data-testid="draft-row">
                <td>{formatVisit(d.visitDate, d.visitNumber)}</td>
                <td>
                  {d.floorName} / {d.flatName}
                </td>
                <td>
                  {d.photoCount}
                  {d.photosInProgress > 0 && <span className="muted small"> · {d.photosInProgress} analyzing</span>}
                  {d.photosFailed > 0 && <span className="error small"> · {d.photosFailed} failed</span>}
                </td>
                <td data-testid="draft-waiting">{openText(d.waiting) || "0"}</td>
                <td>
                  <Link className="button small" to={d.visitId}>
                    Review
                  </Link>
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      )}
    </>
  );
}
