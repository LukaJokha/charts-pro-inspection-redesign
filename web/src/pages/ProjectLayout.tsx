import { Icon, Skyline } from "../components/Identity";
import { Link, NavLink, Navigate, Outlet, useOutletContext, useParams } from "react-router";
import { useQuery } from "@tanstack/react-query";
import { api, unwrap, type S } from "../api";
import { ErrorBox, Loading } from "../components/ui";

export interface ProjectContext {
  project: S["ProjectDetail"];
  projectId: string;
  isSupervisor: boolean;
  isEmployee: boolean;
}

export function useProjectQuery(projectId: string) {
  return useQuery({
    queryKey: ["project", projectId],
    queryFn: () => unwrap(api.GET("/api/v1/projects/{projectId}", { params: { path: { projectId } } })),
  });
}

export function useProject() {
  return useOutletContext<ProjectContext>();
}

export function ProjectLayout() {
  const { projectId = "" } = useParams();
  const q = useProjectQuery(projectId);
  if (q.isPending) return <Loading />;
  if (q.isError) return <ErrorBox error={q.error} />;
  const project = q.data;
  const ctx: ProjectContext = {
    project,
    projectId,
    isSupervisor: project.myRole === "Supervisor",
    isEmployee: project.myRole === "Employee",
  };
  const tab = ({ isActive }: { isActive: boolean }) => (isActive ? "tab active" : "tab");
  return (
    <>
      <section className="project-mast">
        <Skyline />
        <Link className="back-projects" to="/"><Icon name="projects"/> All projects</Link>
        <div className="project-head">
        <h1 data-testid="project-name">{project.name}</h1>
        <span className="badge badge-neutral">{project.myRole}</span>
        </div>
        <div className="project-meta">{project.floors.length} floors <span>·</span> {project.floors.reduce((n,f)=>n+f.flats.length,0)} flats <span>·</span> {project.stages.length} stages</div>
      </section>
      <nav aria-label="Project" className="tabs project-tabs">
        {ctx.isEmployee && (
          <NavLink to="drafts" className={tab}><Icon name="drafts"/>
            Drafts to review
          </NavLink>
        )}
        <NavLink to="reports" className={tab}><Icon name="reports"/>
          Submitted reports
        </NavLink>
        <NavLink to="flats" className={tab}><Icon name="flats"/>
          {project.drawingRevision ? "Building" : "Flats"}
        </NavLink>
        {ctx.isSupervisor && !!project.drawingRevision && (
          <NavLink to="schedule" className={tab}><Icon name="schedule"/>
            Schedule
          </NavLink>
        )}
        {ctx.isSupervisor && !!project.scheduleRevision && (
          <NavLink to="late" className={tab}><Icon name="late"/>
            Late work
          </NavLink>
        )}
        {ctx.isSupervisor && (
          <NavLink to="setup" className={tab}><Icon name="setup"/>
            Setup
          </NavLink>
        )}
        {ctx.isSupervisor && (
          <NavLink to="audit" className={tab}><Icon name="audit"/>
            History
          </NavLink>
        )}
      </nav>
      {!project.photosAllowed && (
        <p className="alert alert-warn" data-testid="schedule-not-ready">
          Schedule not ready yet: no photos can be taken until the supervisor publishes the work schedule.
          {ctx.isSupervisor && (
            <>
              {" "}
              <NavLink to="schedule">Make the schedule</NavLink>
            </>
          )}
        </p>
      )}
      <Outlet context={ctx} />
    </>
  );
}

export function ProjectHome() {
  const { isEmployee } = useProject();
  return <Navigate to={isEmployee ? "drafts" : "reports"} replace />;
}
