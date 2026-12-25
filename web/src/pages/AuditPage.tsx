import { useInfiniteQuery } from "@tanstack/react-query";
import { api, unwrap } from "../api";
import { Badge, ErrorBox, Loading } from "../components/ui";
import { useProject } from "./ProjectLayout";

const PAGE = 100;

/** The project's audit table: every create, edit, decision, AI result and submission, oldest first, time in UTC. */
export function AuditPage() {
  const { projectId } = useProject();
  const audit = useInfiniteQuery({
    queryKey: ["audit", projectId],
    initialPageParam: 0,
    queryFn: ({ pageParam }) =>
      unwrap(api.GET("/api/v1/projects/{projectId}/audit", { params: { path: { projectId }, query: { afterId: pageParam, take: PAGE } } })),
    getNextPageParam: (last) => (last.length === PAGE ? last[last.length - 1].id : undefined),
  });
  if (audit.isPending) return <Loading />;
  if (audit.isError) return <ErrorBox error={audit.error} />;
  const rows = audit.data.pages.flat();
  return (
    <>
      <table className="table audit" data-testid="audit-table">
        <thead>
          <tr>
            <th>Time (UTC)</th>
            <th>User</th>
            <th>Role</th>
            <th>Action</th>
            <th>What changed</th>
            <th>Reason</th>
          </tr>
        </thead>
        <tbody>
          {rows.map((r) => (
            <tr key={r.id} data-testid="audit-row">
              <td className="nowrap">{r.at.replace("T", " ").replace(/\.\d+/, "").replace(/(Z|\+00:00)$/, "")}</td>
              <td>
                {r.userName} {r.isAi && <Badge tone="info">AI</Badge>}
              </td>
              <td>{r.role}</td>
              <td>
                <code data-testid="audit-action">{r.action}</code>
              </td>
              <td className="small">
                {(r.before || r.after) && (
                  <details>
                    <summary>
                      {r.entity}
                    </summary>
                    {r.before && <pre>Before: {r.before}</pre>}
                    {r.after && <pre>After: {r.after}</pre>}
                  </details>
                )}
              </td>
              <td className="small">{r.reason}</td>
            </tr>
          ))}
        </tbody>
      </table>
      {audit.hasNextPage && (
        <button className="button" onClick={() => audit.fetchNextPage()} disabled={audit.isFetchingNextPage}>
          Load more
        </button>
      )}
    </>
  );
}
