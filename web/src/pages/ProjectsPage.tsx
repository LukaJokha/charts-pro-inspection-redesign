import { Icon, Skyline } from "../components/Identity";
import { useState } from "react";
import { Link, useNavigate } from "react-router";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { api, unwrap } from "../api";
import { useMe } from "../auth";
import { ErrorBox, Loading } from "../components/ui";

export function ProjectsPage() {
  const me = useMe();
  const [search, setSearch] = useState("");
  const projects = useQuery({ queryKey: ["projects"], queryFn: () => unwrap(api.GET("/api/v1/projects")) });
  const visible = projects.data?.filter(p => p.name.toLowerCase().includes(search.trim().toLowerCase()));
  return (
    <>
      <section className="portfolio">
        <Skyline />
        <h1>Projects</h1>
        <div className="totals">
          <span><b>{projects.data?.length ?? "–"}</b> Projects</span>
          <span><b>{projects.data?.reduce((n,p) => n+p.floorCount,0) ?? "–"}</b> Floors</span>
          <span><b>{projects.data?.reduce((n,p) => n+p.flatCount,0) ?? "–"}</b> Flats</span>
        </div>
      </section>
      {me.data?.canCreateProjects && <CreateProject />}
      {projects.isPending && <Loading />}
      <ErrorBox error={projects.error} />
      {projects.data?.length === 0 && (
        <p className="muted" data-testid="no-projects">
          {me.data?.canCreateProjects ? "No projects yet. Create the first one above." : "You are not assigned to any project yet."}
        </p>
      )}
      {!!projects.data?.length && <div className="section-title project-tools">
        <h2>All projects</h2>
        <label className="finder"><Icon name="search"/><input type="search" placeholder="Search projects" aria-label="Search projects" value={search} onChange={e=>setSearch(e.target.value)}/></label>
      </div>}
      {!!projects.data?.length && visible?.length === 0 && <p role="status">No projects match this search.</p>}
      <ul className="cards project-cards">
        {visible?.map((p) => (
          <li key={p.id} className="card">
            <div className="card-strip"><span className="building-icon"><Icon name="flats"/></span>
              <span className="badge badge-neutral">{p.myRole}</span>
            </div>
            <Link to={`/projects/${p.id}`} className="card-title">
              {p.name}
            </Link>
            <p className="muted">
              {p.floorCount} floors · {p.flatCount} flats · {p.stageCount} stages
            </p>
            <Icon name="arrow"/>
          </li>
        ))}
      </ul>
    </>
  );
}

function CreateProject() {
  const qc = useQueryClient();
  const navigate = useNavigate();
  const [name, setName] = useState("");
  const [timeZone, setTimeZone] = useState("Asia/Tbilisi");
  const create = useMutation({
    mutationFn: () => unwrap(api.POST("/api/v1/projects", { body: { name: name.trim(), timeZone } })),
    onSuccess: (p) => {
      qc.invalidateQueries({ queryKey: ["projects"] });
      navigate(`/projects/${p.id}/setup`);
    },
  });
  return (
    <form
      className="card form-row create-project"
      onSubmit={(e) => {
        e.preventDefault();
        create.mutate();
      }}
    >
      <label>
        New project name
        <input value={name} onChange={(e) => setName(e.target.value)} placeholder="Demo Site" required />
      </label>
      <label>
        Time zone
        <input value={timeZone} onChange={(e) => setTimeZone(e.target.value)} placeholder="Asia/Tbilisi" />
      </label>
      <button className="button button-primary" disabled={create.isPending}>
        <Icon name="plus"/> Create project
      </button>
      <ErrorBox error={create.error} />
    </form>
  );
}
