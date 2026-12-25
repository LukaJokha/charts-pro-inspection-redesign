import { checkChangeLabel, describeCheck, elementsByTone, formatDate, placeView, plannedText, pointsPath, ringsPath, sinceTone, systemPath, wallPaths, type DrawingCheck, type ReportCheck } from "@inspection/shared";
import { Badge } from "./ui";

/**
 * "Compared with drawing": what is planned in the flat, what the photos show, and the plan in the same colours. What is missing
 * is also a finding; it is approved or rejected there.
 * @param scheduled The project has a published schedule: its due packages decide what is checked, not Setup.
 * @param places Finding → where it is listed: "Finding 3, in Issues".
 */
export function DrawingCheckPanel({ check, scheduled = false, places: listed }: { check: DrawingCheck; scheduled?: boolean; places?: Map<string, string> }) {
  const places = [...new Map(check.items.map((i) => [i.room?.id ?? "", i.room?.name ?? "Whole flat"])).entries()];
  const due = check.items.filter((i) => i.status !== "NotDue");
  const later = check.items.length - due.length;
  return (
    <section className="card" id="drawing-check" data-testid="drawing-check">
      <h3>Compared with the drawing (revision {check.revision})</h3>
      <p className="muted small">
        The AI lists what it sees, without knowing what is planned. “Not seen” can also mean that nobody photographed that corner, so a person decides.
        {check.comparedWith && ` Changes are since the visit of ${formatDate(check.comparedWith)}.`}
      </p>
      {due.length === 0 && (
        <p className="alert alert-info" data-testid="nothing-checked">
          {scheduled
            ? "Nothing from the drawing is due yet: no work package with drawing items is due by the visit date in the schedule."
            : "Nothing is checked yet. The supervisor chooses what is due under Setup → What to check now."}
        </p>
      )}
      <div className="two-col">
        <CheckPlan check={check} />
        <div>
          {places.map(([id, name]) => {
            const items = due.filter((i) => (i.room?.id ?? "") === id);
            if (items.length === 0) return null;
            return (
              <div key={id}>
                {places.length > 1 && <h4>{name}</h4>}
                {items.some((i) => i.fewPhotos && i.status !== "NotChecked") && <p className="muted small">Only one photo of this place, so the result is uncertain.</p>}
                <ul className="check-list">
                  {items.map((i) => (
                    <CheckRow key={i.id} item={i} where={i.findingId ? listed?.get(i.findingId) : undefined} placedOn={(check.placed ?? []).filter((m) => m.checkId === i.id).length} placing={check.placing ?? false} />
                  ))}
                </ul>
              </div>
            );
          })}
          {later > 0 && due.length > 0 && <p className="muted small">{later} other planned item(s) are not due yet.</p>}
          {check.notInDrawing.length > 0 && (
            <p className="small" data-testid="not-in-drawing">
              <strong>Seen, but not planned in this flat:</strong> {check.notInDrawing.map((x) => (x.count > 1 ? `${x.label} × ${x.count}` : x.label)).join(", ")}. This is only for information.
            </p>
          )}
        </div>
      </div>
    </section>
  );
}

function CheckRow({ item, where, placedOn = 0, placing = false }: { item: ReportCheck; where?: string; placedOn?: number; placing?: boolean }) {
  const v = describeCheck(item);
  return (
    <li data-testid={`check-${item.label}`} data-status={item.status}>
      <div className="row-between">
        <span>
          <span className="swatch" style={{ background: v.color }} /> <strong>{item.label}</strong> <span className="muted small">{plannedText(item)}</span>
        </span>
        <span className={`check-${v.tone}`}>{v.text}</span>
      </div>
      {item.change && <Badge tone={sinceTone(item.change)}>{checkChangeLabel[item.change]}</Badge>}
      {where && <span className="small muted"> {where}.</span>}
      {item.comment && <p className="small muted">Comment: {item.comment}</p>}
      {item.status === "Missing" && !item.present && placedOn > 0 && (
        <p className="small placed-note" data-testid="placed-note">
          <span className="placed-swatch" /> Marked on {placedOn === 1 ? "a photo" : `${placedOn} photos`} where it should be (dashed blue, an AI estimate).
        </p>
      )}
      {item.status === "Missing" && !item.present && placedOn === 0 && placing && <p className="small muted">Marking where it should be on the photos…</p>}
    </li>
  );
}

function CheckPlan({ check }: { check: DrawingCheck }) {
  const { plan } = check;
  const flat = plan.flats[0];
  if (!flat) return <p className="muted">This flat has no outline in the drawing.</p>;
  const v = placeView(flat, plan, 0.6);
  const walls = wallPaths(plan);
  const px = v.width / 560;
  return (
    <figure className="check-plan">
      <svg viewBox={`${v.x} ${v.y} ${v.width} ${v.height}`} role="img" aria-label="Plan of the flat with what was seen and what was not">
        <path d={ringsPath(flat.outline, plan.widthM, plan.depthM)} fill="#f8fafc" stroke="#94a3b8" strokeWidth={1.5 * px} />
        <path d={ringsPath(plan.rooms.flatMap((r) => r.outline), plan.widthM, plan.depthM)} fill="none" stroke="#cbd5e1" strokeWidth={px} />
        <path d={walls.solid} fill="#475569" fillRule="evenodd" />
        <path d={walls.lines} fill="none" stroke="#94a3b8" strokeWidth={px} />
        {elementsByTone(plan.elements, check.items).map((g) => (
          <g key={g.tone} data-testid={`plan-${g.tone}`}>
            <path d={systemPath(g.elements, plan)} fill="none" stroke={g.color} strokeWidth={(g.tone === "neutral" ? 1.5 : 3) * px} />
            <path d={pointsPath(g.elements, plan, 0.2)} fill={g.color} stroke="#fff" strokeWidth={px} />
          </g>
        ))}
        {plan.rooms.map((r) => (
          <text key={r.id} x={r.labelX * plan.widthM} y={r.labelY * plan.depthM} fontSize={13 * px} strokeWidth={3 * px} className="plan-label">
            {r.name}
          </text>
        ))}
      </svg>
      <figcaption className="legend">
        <span>
          <span className="swatch" style={{ background: "#16a34a" }} /> seen
        </span>
        <span>
          <span className="swatch" style={{ background: "#dc2626" }} /> not seen
        </span>
        <span>
          <span className="swatch" style={{ background: "#d97706" }} /> unclear
        </span>
        <span>
          <span className="swatch" style={{ background: "#9ca3af" }} /> not checked
        </span>
        <span>When 1 of 3 is not seen, all 3 are red: a photo does not tell which one.</span>
      </figcaption>
    </figure>
  );
}
