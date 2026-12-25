import type { S } from "../api";

type Package = S["WorkPackageDto"];
type Schedule = S["ScheduleDto"];
type Option = S["DeliverableOption"];

/** The AI photo stages whose status tells about a trade, as the server judges it; empty when photos alone cannot tell. */
export function stagesOf(trade: string, s: Schedule): string[] {
  return s.trades.find((t) => t.code === trade)?.stages ?? [];
}

/** Pipes, ducts and cables are followed as runs (metres) rather than counted one by one. */
export const isRunType = (t: string) => t === "Pipe" || t === "Duct" || t === "Cable";

/** "Socket" -> "Sockets"; run types read as "Pipes (any system)": every pipe in the drawing, whatever the system. */
export function typeText(o: Option): string {
  const plural = o.label.endsWith("s") ? o.label : `${o.label}s`;
  return isRunType(o.value) ? `${plural} (any system)` : plural;
}

type Run = S["RunOption"];

/** The system a drawing layer belongs to ("Heating pipes"); a package that picks a layer checks that whole system. */
export function runOf(layer: string, s: Schedule): Run | undefined {
  return s.runs.find((r) => r.layers.includes(layer));
}

/** Picked when any of its layers is picked (older packages may hold only some of them). */
export const runPicked = (r: Run, layers: Set<string>) => r.layers.some((l) => layers.has(l));

const metres = (m: number) => `${Math.round(m).toLocaleString("en")} m`;

/** What a system means for flats: "3,101 m in 44 flats", or why photos of flats cannot check it. */
export function runNote(r: Run): { text: string; checkable: boolean } {
  if (r.inFlatsM < 1 || r.inFlatsM < r.lengthM * 0.02)
    return { text: `${metres(r.lengthM)} in the drawing, ${r.inFlatsM > 0 ? "almost all " : ""}outside the flats (corridors, shafts). Photos of flats can't check it.`, checkable: false };
  return { text: `${metres(r.inFlatsM)} inside ${r.flats} flat${r.flats === 1 ? "" : "s"}`, checkable: true };
}

/** The drawing items a package must show, in words: ["Sockets", "Heating pipes"]. */
export function deliverableTexts(types: Iterable<string>, layers: Iterable<string>, s: Schedule): string[] {
  const t = [...types].map((v) => {
    const o = s.elementTypes.find((x) => x.value === v);
    return o ? typeText(o) : v;
  });
  // Layers by system: "Heating pipes", whatever the number of CAD layers behind it.
  const systems = new Set<string>();
  const unknown: string[] = [];
  for (const v of layers) {
    const r = runOf(v, s);
    if (r) systems.add(r.label);
    else unknown.push(`layer “${v}”`);
  }
  return [...t, ...systems, ...unknown];
}

/** "Sewer pipes" → "sewer pipes", but "AC units" stays: an acronym keeps its capitals. */
export const lowerFirst = (s: string) => (/^[A-Z]{2}/.test(s) ? s : s.charAt(0).toLowerCase() + s.slice(1));

/** "a", "a and b", "a, b and c". */
export function joinAnd(items: string[]): string {
  if (items.length <= 1) return items.join("");
  return `${items.slice(0, -1).join(", ")} and ${items[items.length - 1]}`;
}

/**
 * Which drawing items usually belong to a trade: device types, and the building systems whose pipe/cable layers it
 * installs. Used only to suggest what a package delivers; the supervisor decides.
 */
const TRADE_ITEMS: Record<string, { types: string[]; systems: string[] }> = {
  heating: { types: ["Boiler", "Radiator", "TowelRail"], systems: ["heating"] },
  plumbing: { types: ["SanitaryFixture", "FloorDrain", "Pump"], systems: ["water", "sewer", "storm"] },
  ventilation: { types: ["Damper", "AcUnit"], systems: ["ventilation", "smoke", "cooling"] },
  electrical: { types: ["Socket", "Switch", "Light", "ElectricalPanel"], systems: ["electrical"] },
  windows: { types: ["Window"], systems: [] },
  fixtures: { types: ["SanitaryFixture", "Door"], systems: [] },
};

/** The drawing items of this schedule that a trade usually delivers. */
export function suggestedFor(trade: string, s: Schedule): { types: string[]; layers: string[] } {
  const t = TRADE_ITEMS[trade];
  if (!t) return { types: [], layers: [] };
  return {
    types: s.elementTypes.filter((o) => t.types.includes(o.value)).map((o) => o.value),
    // Only systems that are inside flats: the rest can never be seen on photos of a flat.
    layers: s.runs.filter((r) => t.systems.includes(r.system) && runNote(r).checkable).flatMap((r) => r.layers),
  };
}

/** Items of the trade in the drawing that the package does not check (empty when it checks at least one). */
export function uncheckedTradeItems(p: Pick<Package, "trade" | "elementTypes" | "layers">, s: Schedule): string[] {
  if (p.elementTypes.length + p.layers.length > 0) return [];
  const sug = suggestedFor(p.trade, s);
  return deliverableTexts(sug.types, sug.layers, s);
}

/** How a package is judged done: by the AI stage, by drawing items, both, or not at all. */
export function checkedBy(p: Pick<Package, "trade" | "elementTypes" | "layers">, s: Schedule) {
  const stages = stagesOf(p.trade, s);
  const items = deliverableTexts(p.elementTypes, p.layers, s);
  return { stages, items, checkable: stages.length > 0 || items.length > 0 };
}
