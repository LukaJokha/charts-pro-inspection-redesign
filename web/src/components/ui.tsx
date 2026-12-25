import { useEffect, useId, useRef, useState, type ReactNode } from "react";
import { errorMessage } from "../api";

export function ErrorBox({ error }: { error: unknown }) {
  if (!error) return null;
  return (
    <div className="alert alert-error" role="alert">
      {errorMessage(error)}
    </div>
  );
}

export function Loading({ what = "Loading" }: { what?: string }) {
  return <p className="muted">{what}…</p>;
}

export function Badge({ tone = "neutral", children, testId }: { tone?: string; children: ReactNode; testId?: string }) {
  return (
    <span className={`badge badge-${tone}`} data-testid={testId}>
      {children}
    </span>
  );
}

/** Modal built on <dialog>, used for the confirmations the spec asks for (Approve all, Submit). */
export function ConfirmDialog(props: {
  open: boolean;
  title: string;
  children: ReactNode;
  confirmLabel: string;
  busy?: boolean;
  error?: unknown;
  onConfirm: () => void;
  onCancel: () => void;
}) {
  const ref = useRef<HTMLDialogElement>(null);
  const titleId = useId(); // a page can hold several dialogs
  useEffect(() => {
    const d = ref.current;
    if (!d) return;
    if (props.open && !d.open) d.showModal();
    if (!props.open && d.open) d.close();
  }, [props.open]);
  return (
    <dialog ref={ref} className="dialog" onCancel={props.onCancel} aria-labelledby={titleId}>
      <h2 id={titleId}>{props.title}</h2>
      <div className="dialog-body">{props.children}</div>
      <ErrorBox error={props.error} />
      <div className="dialog-actions">
        <button className="button" onClick={props.onCancel} disabled={props.busy}>
          Cancel
        </button>
        <button className="button button-primary" onClick={props.onConfirm} disabled={props.busy}>
          {props.busy ? "Working…" : props.confirmLabel}
        </button>
      </div>
    </dialog>
  );
}

/** Text with a Rename button that turns into an input. */
export function InlineRename(props: {
  value: string;
  label: string;
  onSave: (name: string) => Promise<unknown>;
  disabled?: boolean;
}) {
  const [editing, setEditing] = useState(false);
  const [text, setText] = useState(props.value);
  const [error, setError] = useState<unknown>(null);
  const [busy, setBusy] = useState(false);
  if (!editing)
    return (
      <span className="inline-rename">
        <span>{props.value}</span>
        {!props.disabled && (
          <button
            className="link-button small"
            aria-label={`Rename ${props.label}`}
            onClick={() => {
              setText(props.value);
              setError(null);
              setEditing(true);
            }}
          >
            Rename
          </button>
        )}
      </span>
    );
  return (
    <form
      className="inline-rename"
      onSubmit={async (e) => {
        e.preventDefault();
        setBusy(true);
        try {
          await props.onSave(text.trim());
          setEditing(false);
        } catch (err) {
          setError(err);
        } finally {
          setBusy(false);
        }
      }}
    >
      <input aria-label={`New name for ${props.label}`} value={text} onChange={(e) => setText(e.target.value)} autoFocus />
      <button className="button small" disabled={busy}>
        Save
      </button>
      <button type="button" className="link-button small" onClick={() => setEditing(false)}>
        Cancel
      </button>
      <ErrorBox error={error} />
    </form>
  );
}

/** One-field form used to add floors, flats and stages. */
export function AddForm(props: { label: string; placeholder: string; onAdd: (name: string) => Promise<unknown>; disabled?: boolean }) {
  const [text, setText] = useState("");
  const [error, setError] = useState<unknown>(null);
  const [busy, setBusy] = useState(false);
  return (
    <form
      className="add-form"
      onSubmit={async (e) => {
        e.preventDefault();
        if (!text.trim()) return;
        setBusy(true);
        setError(null);
        try {
          await props.onAdd(text.trim());
          setText("");
        } catch (err) {
          setError(err);
        } finally {
          setBusy(false);
        }
      }}
    >
      <input aria-label={props.label} placeholder={props.placeholder} value={text} onChange={(e) => setText(e.target.value)} disabled={props.disabled} />
      <button className="button small" disabled={busy || props.disabled}>
        {props.label}
      </button>
      <ErrorBox error={error} />
    </form>
  );
}
