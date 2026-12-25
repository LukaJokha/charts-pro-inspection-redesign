import { changeText, formatDate, notSeenNow, seenChangeView, seenNow, type InstalledList, type SeenItem } from "@inspection/shared";
import type { Schemas } from "@inspection/shared";
import { Badge } from "./ui";

/** "What's there": everything the photos show, drawing or not, and what changed since the last visit. */
export function InstalledPanel({ list, photos }: { list: InstalledList; photos: Schemas["ReportPhoto"][] }) {
  const name = new Map(photos.map((p) => [p.id, p.goProFileName?.split("/").pop() ?? "photo"]));
  const now = seenNow(list);
  const gone = notSeenNow(list);
  return (
    <section className="card" data-testid="installed">
      <h3>What's there</h3>
      <p className="muted small">
        What the AI saw on this visit's photos from inside the flat.
        {list.comparedWith ? ` Changes are since the visit of ${formatDate(list.comparedWith)}.` : " This is the first visit of this flat, so there is nothing to compare with yet."}
      </p>
      {now.length === 0 && <p className="muted">No pipes, cables or devices were seen on these photos.</p>}
      <ul className="check-list">
        {now.map((i) => (
          <Row key={i.key} item={i} names={name} />
        ))}
      </ul>
      {gone.length > 0 && (
        <p className="small muted" data-testid="not-seen-now">
          <strong>Seen last time, not on these photos:</strong> {gone.map((i) => `${i.label} (${changeText(i)})`).join(", ")}. Maybe nobody photographed that part this time.
        </p>
      )}
    </section>
  );
}

function Row({ item, names }: { item: SeenItem; names: Map<string, string> }) {
  const photo = names.get(item.photoId);
  const change = item.change && item.change !== "Same" ? seenChangeView[item.change] : null;
  return (
    <li data-testid={`seen-${item.label}`} data-change={item.change ?? ""}>
      <div className="row-between">
        <strong>{item.label}</strong>
        <span className={change?.tone === "ok" ? "check-ok" : change?.tone === "bad" ? "check-bad" : ""}>{changeText(item)}</span>
      </div>
      <p className="small muted">
        {item.what}
        {photo ? ` (${photo})` : ""}
      </p>
      {item.unfinished && (
        <p className="small" data-testid="unfinished">
          <strong>{item.unfinished.state === "Loose" ? "Loose" : "Started"}:</strong> {item.unfinished.what}
          {names.get(item.unfinished.photoId) ? ` (${names.get(item.unfinished.photoId)})` : ""}
        </p>
      )}
      {change && <Badge tone={change.tone}>{change.label}</Badge>}
    </li>
  );
}
