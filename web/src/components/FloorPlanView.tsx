import { useEffect, useMemo, useRef, useState, type ReactNode } from "react";
import { placeAt, pointsPath, ringsPath, systemPath, wallPaths, type FloorPlan, type PlanPlace, type ViewBox } from "@inspection/shared";
import type { S } from "../api";

export interface PlanPoint {
  x: number;
  y: number;
}

/**
 * One floor, drawn in metres. Wheel or pinch zooms, dragging moves, a click picks the flat (or room) under it.
 * The parent decides colours and what a click means.
 */
export function FloorPlanView(props: {
  plan: FloorPlan;
  systems: S["SystemDto"][];
  /** Codes of the systems to draw. */
  visible: ReadonlySet<string>;
  places?: "flats" | "rooms";
  selected?: ReadonlySet<string>;
  fill?: (place: PlanPlace) => string | undefined;
  label?: (place: PlanPlace) => string;
  /** Marks the places it returns true for and greys out the others. */
  highlight?: (place: PlanPlace) => boolean;
  onPick?: (place: PlanPlace | null, additive: boolean) => void;
  /** Gets every click as a 0–1 point, instead of onPick (used to draw a cutting line). */
  onPoint?: (p: PlanPoint) => void;
  overlay?: (metresPerPixel: number) => ReactNode;
  view?: ViewBox;
  testId?: string;
}) {
  const { plan } = props;
  const full: ViewBox = props.view ?? { x: 0, y: 0, width: plan.widthM, height: plan.depthM };
  const [view, setView] = useState(full);
  const svg = useRef<SVGSVGElement>(null);
  const pointers = useRef(new Map<number, { x: number; y: number }>());
  const moved = useRef(0);
  const [pixels, setPixels] = useState({ width: 800, height: 600 });

  const start = `${plan.floorId}|${full.x}|${full.y}|${full.width}|${full.height}`;
  useEffect(() => {
    setView(full);
  }, [start]); // eslint-disable-line -- a different floor starts unzoomed

  useEffect(() => {
    const el = svg.current;
    if (!el) return;
    const size = new ResizeObserver(() => {
      const width = el.clientWidth || 800;
      const height = el.clientHeight || 600;
      setPixels(old => old.width === width && old.height === height ? old : { width, height });
    });
    size.observe(el);
    // React attaches wheel listeners as passive, which cannot stop the page from scrolling.
    const wheel = (e: WheelEvent) => {
      e.preventDefault();
      zoomAt(toMetres(e.clientX, e.clientY), Math.exp(e.deltaY * 0.0015));
    };
    el.addEventListener("wheel", wheel, { passive: false });
    return () => {
      size.disconnect();
      el.removeEventListener("wheel", wheel);
    };
  }, [start]);

  const toMetres = (cx: number, cy: number) => {
    const m = svg.current!.getScreenCTM()!.inverse();
    return { x: m.a * cx + m.c * cy + m.e, y: m.b * cx + m.d * cy + m.f };
  };
  const zoomAt = (at: PlanPoint, factor: number) =>
    setView((v) => {
      const width = Math.min(full.width * 1.2, Math.max(full.width / 40, v.width * factor));
      const f = width / v.width;
      return { x: at.x - (at.x - v.x) * f, y: at.y - (at.y - v.y) * f, width, height: v.height * f };
    });

  const walls = useMemo(() => wallPaths(plan), [plan]);
  const places = props.places === "rooms" ? plan.rooms : plan.flats;
  const outlines = useMemo(() => places.map((p) => ({ p, d: ringsPath(p.outline, plan.widthM, plan.depthM) })), [places, plan]);
  const runs = useMemo(
    () =>
      props.systems.filter(s => props.visible.has(s.code)).map((s) => {
        const mine = plan.elements.filter((e) => e.system === s.code);
        return { ...s, lines: systemPath(mine, plan), points: pointsPath(mine, plan) };
      }),
    [plan, props.systems, props.visible],
  );
  const mpp = Math.max(view.width / pixels.width, view.height / pixels.height); // metres per pixel: keeps labels and lines the same size on screen

  return (
    <div className="plan" data-testid={props.testId}>
      <svg
        ref={svg}
        viewBox={`${view.x} ${view.y} ${view.width} ${view.height}`}
        style={{ aspectRatio: `${full.width} / ${full.height}` }}
        role="img"
        aria-label={`Plan of ${plan.floorName}`}
        onPointerDown={(e) => {
          pointers.current.set(e.pointerId, { x: e.clientX, y: e.clientY });
          moved.current = pointers.current.size > 1 ? 100 : 0;
        }}
        onPointerMove={(e) => {
          const before = pointers.current.get(e.pointerId);
          if (!before) return;
          const other = [...pointers.current.entries()].find(([id]) => id !== e.pointerId)?.[1];
          if (other) {
            const was = Math.hypot(before.x - other.x, before.y - other.y), now = Math.hypot(e.clientX - other.x, e.clientY - other.y);
            if (was > 0 && now > 0) zoomAt(toMetres(other.x, other.y), was / now);
          } else {
            moved.current += Math.hypot(e.clientX - before.x, e.clientY - before.y);
            if (moved.current > 5) {
              svg.current?.setPointerCapture(e.pointerId);
              setView((v) => ({ ...v, x: v.x - (e.clientX - before.x) * mpp, y: v.y - (e.clientY - before.y) * mpp }));
            }
          }
          pointers.current.set(e.pointerId, { x: e.clientX, y: e.clientY });
        }}
        onPointerUp={(e) => {
          const tapped = pointers.current.delete(e.pointerId) && moved.current <= 5;
          if (!tapped) return;
          const m = toMetres(e.clientX, e.clientY);
          const at = { x: m.x / plan.widthM, y: m.y / plan.depthM };
          if (props.onPoint) props.onPoint(at);
          else props.onPick?.(placeAt(places, at.x, at.y), e.shiftKey || e.metaKey || e.ctrlKey);
        }}
        onPointerCancel={(e) => pointers.current.delete(e.pointerId)}
      >
        {outlines.map(({ p, d }) => {
          const chosen = props.selected?.has(p.id);
          const on = props.highlight?.(p);
          return (
            <path
              key={p.id}
              d={d}
              className={`plan-place${chosen ? " selected" : ""}${p.name ? "" : " unnamed"}${on === false ? " off" : ""}`}
              style={{ fill: chosen || on === false ? undefined : props.fill?.(p), strokeWidth: (chosen || on ? 3 : 1.5) * mpp }}
              data-testid={`place-${p.name}`}
              data-highlighted={on}
            />
          );
        })}
        {props.places === "rooms" && <path d={ringsPath(plan.flats.flatMap((f) => f.outline), plan.widthM, plan.depthM)} fill="none" stroke="#94a3b8" strokeWidth={1.5 * mpp} />}
        <path d={walls.solid} fill="#374151" fillRule="evenodd" pointerEvents="none" />
        <path d={walls.lines} fill="none" stroke="#6b7280" strokeWidth={1 * mpp} pointerEvents="none" />
        {runs
          .filter((s) => props.visible.has(s.code))
          .map((s) => (
            <g key={s.code} pointerEvents="none">
              <path d={s.lines} fill="none" stroke={s.color} strokeWidth={2 * mpp} strokeLinejoin="round" />
              <path d={s.points} fill={s.color} fillOpacity={0.85} stroke="#fff" strokeWidth={0.5 * mpp} />
            </g>
          ))}
        {places.map((p) => (
          <text key={p.id} x={p.labelX * plan.widthM} y={p.labelY * plan.depthM} fontSize={13 * mpp} className={`plan-label${props.highlight?.(p) === false ? " off" : ""}`} strokeWidth={3 * mpp} data-testid={`plan-label-${p.name}`}>
            {props.label?.(p) ?? (p.name || "?")}
          </text>
        ))}
        {props.overlay?.(mpp)}
      </svg>
      <div className="plan-zoom">
        <button className="button small" aria-label="Zoom in" onClick={() => zoomAt({ x: view.x + view.width / 2, y: view.y + view.height / 2 }, 0.7)}>
          +
        </button>
        <button className="button small" aria-label="Zoom out" onClick={() => zoomAt({ x: view.x + view.width / 2, y: view.y + view.height / 2 }, 1 / 0.7)}>
          −
        </button>
        <button className="button small" onClick={() => setView(full)}>
          Whole plan
        </button>
      </div>
    </div>
  );
}

/** Checkboxes for the pipes, cables and devices that exist on this plan. */
export function SystemToggles(props: { plan: FloorPlan; systems: S["SystemDto"][]; visible: ReadonlySet<string>; onChange: (v: Set<string>) => void }) {
  const present = props.systems.filter((s) => props.plan.elements.some((e) => e.system === s.code));
  if (present.length === 0) return <p className="muted small">No pipes or cables on this floor.</p>;
  return (
    <div className="system-toggles">
      {present.map((s) => (
        <label key={s.code} className="toggle">
          <input
            type="checkbox"
            checked={props.visible.has(s.code)}
            onChange={(e) => {
              const next = new Set(props.visible);
              if (e.target.checked) next.add(s.code);
              else next.delete(s.code);
              props.onChange(next);
            }}
          />
          <span className="swatch" style={{ background: s.color }} /> {s.name}
        </label>
      ))}
    </div>
  );
}
