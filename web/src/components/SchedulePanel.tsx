import { expectedLabel, placeView, resultColors, resultText, resultTone, ringsPath, scheduleChangeText, seenLabel, sinceTone, sortChecks, wallPaths, type PackageCheck, type ScheduleSection } from "@inspection/shared";
import { Badge } from "./ui";

/**
 * "Schedule": per work package what the schedule expects by the visit date, what the photos show, and the result.
 * @param places Finding → where it is listed: "Finding 3, in Deadlines".
 */
export function SchedulePanel({ schedule, places }: { schedule: ScheduleSection; places?: Map<string, string> }) {
  const items = sortChecks(schedule.items);
  const late = items.filter((i) => i.result === "Late");
  return (
    <section className="card" id="schedule" data-testid="schedule">
      <h3>Schedule (revision {schedule.revision})</h3>
      <p className="muted small">
        What should be done by the visit date, compared with what the photos show. Work that is not due yet is never a problem. A place without photos is “not checked”, never late.
        {schedule.comparedWith && ` Changes are since the visit of ${schedule.comparedWith}.`}
      </p>
      {late.length > 0 && (
        <p className="alert alert-error" data-testid="late-summary">
          {late.length} late: {late.map((i) => `${i.package}${i.room ? ` (${i.room.name})` : ""}, due ${i.dueLabel}, ${i.daysLate} days late`).join("; ")}.
        </p>
      )}
      <div className="two-col">
        {schedule.plan ? <SchedulePlan schedule={schedule} /> : <p className="muted">No drawing: no plan to mark.</p>}
        <ul className="check-list">
          {items.map((i) => (
            <Row key={i.id} item={i} where={i.findingId ? places?.get(i.findingId) : undefined} />
          ))}
        </ul>
      </div>
    </section>
  );
}

function Row({ item, where }: { item: PackageCheck; where?: string }) {
  const change = scheduleChangeText(item);
  return (
    <li data-testid={`package-${item.package}${item.room ? `-${item.room.name}` : ""}`} data-result={item.result}>
      <div className="row-between">
        <span>
          <span className="swatch" style={{ background: resultColors[item.result] }} /> <strong>{item.package}</strong>
          {item.room && <span className="muted"> · {item.room.name}</span>}
        </span>
        <Badge tone={resultTone[item.result]} testId="result">
          {resultText(item)}
        </Badge>
      </div>
      <p className="small muted">
        Planned {item.startLabel} – {item.finishLabel}. By the visit it {expectedLabel[item.expected]}
        {item.expected !== "NotDue" ? ` (due ${item.dueLabel})` : ""}; seen: {seenLabel[item.seen]}. {item.note}
      </p>
      {change && (
        <Badge tone={sinceTone(item.change!)} testId="change">
          {change}
        </Badge>
      )}
      {where && <span className="small"> {where}.</span>}
    </li>
  );
}

/** The flat's plan; a red marker where late work is expected, an orange one where it was not checked. */
function SchedulePlan({ schedule }: { schedule: ScheduleSection }) {
  const plan = schedule.plan!;
  const flat = plan.flats[0];
  if (!flat) return <p className="muted">This flat has no outline in the drawing.</p>;
  const v = placeView(flat, plan, 0.6);
  const walls = wallPaths(plan);
  const px = v.width / 560;
  const markers = schedule.items.filter((i) => i.result === "Late").flatMap((i) => i.markers.map((m) => ({ m, i })));
  return (
    <figure className="check-plan">
      <svg viewBox={`${v.x} ${v.y} ${v.width} ${v.height}`} role="img" aria-label="Plan of the flat with late work marked">
        <path d={ringsPath(flat.outline, plan.widthM, plan.depthM)} fill="#f8fafc" stroke="#94a3b8" strokeWidth={1.5 * px} />
        <path d={ringsPath(plan.rooms.flatMap((r) => r.outline), plan.widthM, plan.depthM)} fill="none" stroke="#cbd5e1" strokeWidth={px} />
        <path d={walls.solid} fill="#475569" fillRule="evenodd" />
        <path d={walls.lines} fill="none" stroke="#94a3b8" strokeWidth={px} />
        {plan.rooms.map((r) => (
          <text key={r.id} x={r.labelX * plan.widthM} y={r.labelY * plan.depthM} fontSize={13 * px} strokeWidth={3 * px} className="plan-label">
            {r.name}
          </text>
        ))}
        {markers.map(({ m, i }, k) => (
          <g key={k} data-testid="late-marker">
            <circle cx={m[0]! * plan.widthM} cy={m[1]! * plan.depthM} r={9 * px} fill={resultColors.Late} stroke="#fff" strokeWidth={2 * px} />
            <title>{`${i.package}: due ${i.dueLabel}, ${i.daysLate} days late`}</title>
          </g>
        ))}
      </svg>
      <figcaption className="legend">
        <span>
          <span className="swatch" style={{ background: resultColors.Late }} /> late work, where the drawing has it
        </span>
      </figcaption>
    </figure>
  );
}
