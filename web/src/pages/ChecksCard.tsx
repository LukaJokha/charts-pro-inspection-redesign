import { useState } from "react";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { formatQuantity } from "@inspection/shared";
import { api, unwrap } from "../api";
import { ErrorBox } from "../components/ui";

/** The supervisor says which planned work must be there by now. Only that can be reported as missing. */
export function ChecksCard({ projectId, revision }: { projectId: string; revision: number }) {
  const qc = useQueryClient();
  const path = { projectId };
  const kinds = useQuery({ queryKey: ["checks", projectId, revision], queryFn: () => unwrap(api.GET("/api/v1/projects/{projectId}/checks", { params: { path } })) });
  const [draft, setDraft] = useState<Set<string> | null>(null);
  const save = useMutation({
    mutationFn: (keys: string[]) => unwrap(api.PUT("/api/v1/projects/{projectId}/checks", { params: { path }, body: { keys } })),
    onSuccess: async () => {
      await qc.invalidateQueries({ queryKey: ["checks", projectId] });
      setDraft(null);
    },
  });
  if (!kinds.data) return <ErrorBox error={kinds.error} />;
  const on = draft ?? new Set(kinds.data.filter((k) => k.due).map((k) => k.key));
  return (
    <section className="card" data-testid="checks-card">
      <h2>What to check now</h2>
      <p className="muted small">
        Choose what should already be installed. After each visit the app compares it with the photos. Leave out work that is not due yet, or every flat will show it as missing.
      </p>
      <ul className="check-kinds">
        {kinds.data.map((k) => (
          <li key={k.key}>
            <label className="toggle">
              <input
                type="checkbox"
                checked={on.has(k.key)}
                onChange={(e) => {
                  const next = new Set(on);
                  if (e.target.checked) next.add(k.key);
                  else next.delete(k.key);
                  setDraft(next);
                }}
              />
              <span>
                {k.label} <span className="muted">{`${formatQuantity(k.quantity, k.unit)} in ${k.flats} flats`}</span>
              </span>
            </label>
          </li>
        ))}
      </ul>
      <p className="muted small">Pipes, ducts and cables are only checked as seen or not seen. Devices, such as radiators, are counted.</p>
      <ErrorBox error={save.error} />
      <button className="button button-primary" disabled={!draft || save.isPending} onClick={() => save.mutate([...on])}>
        Save
      </button>
    </section>
  );
}
