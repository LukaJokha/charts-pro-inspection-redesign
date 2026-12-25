import { floorBarHeights } from "@inspection/shared";
import type { S } from "../api";

/**
 * The building from the side: floors stacked by their real heights, the highest on top.
 * @param matching With a filter on: how many flats of a floor it lets through. Floors without any turn grey.
 */
export function BuildingStack(props: { floors: S["BuildingFloor"][]; selected: string | null; onPick: (floorId: string) => void; matching?: (floor: S["BuildingFloor"]) => number }) {
  const heights = floorBarHeights(props.floors.map((f) => f.height), 14, 40);
  return (
    <div className="stack" data-testid="building-stack">
      {props.floors
        .map((f, i) => ({ f, h: heights[i] }))
        .reverse()
        .map(({ f, h }) => {
          const n = props.matching?.(f);
          return (
            <button key={f.id} style={{ height: h }} className={`stack-floor${props.selected === f.id ? " selected" : ""}${n === 0 ? " off" : ""}`} onClick={() => props.onPick(f.id)} data-testid={`stack-${f.name}`}>
              <strong>{f.name}</strong>
              <span className={n ? "small check-bad" : "muted small"}>
                {f.flats.length === 0 ? "no flats" : n === undefined ? `${f.flats.length} flats` : `${n} of ${f.flats.length} flats`}
                {n === undefined && f.elevation !== null && f.elevation !== undefined ? ` · ${f.elevation >= 0 ? "+" : ""}${f.elevation.toFixed(2)} m` : ""}
              </span>
            </button>
          );
        })}
    </div>
  );
}
