import type { ViewBox } from "@inspection/shared";

/** Pinch and drag on a floor plan. Pure maths, so it can be tested without a phone. Screen units are points. */

export interface ScreenSize {
  width: number;
  height: number;
}
export interface Touch {
  x: number;
  y: number;
}
export interface Transform {
  scale: number;
  dx: number;
  dy: number;
}

/** Widens a view until it has the screen's proportions, so that metres and points relate by one number. */
export function fitView(v: ViewBox, screen: ScreenSize): ViewBox {
  const metres = Math.max(v.width / screen.width, v.height / screen.height);
  const width = metres * screen.width;
  const height = metres * screen.height;
  return { x: v.x - (width - v.width) / 2, y: v.y - (height - v.height) / 2, width, height };
}

/** What a gesture has done so far: the content under the fingers stays under the fingers. */
export function gesture(from: readonly Touch[], to: readonly Touch[], screen: ScreenSize, limits: { min: number; max: number }): Transform {
  const middle = (t: readonly Touch[]) => ({ x: t.reduce((s, p) => s + p.x, 0) / t.length, y: t.reduce((s, p) => s + p.y, 0) / t.length });
  const spread = (t: readonly Touch[]) => (t.length < 2 ? 0 : Math.hypot(t[0]!.x - t[1]!.x, t[0]!.y - t[1]!.y));
  const a = middle(from);
  const b = middle(to);
  const before = spread(from);
  const after = spread(to);
  const scale = before > 0 && after > 0 ? Math.min(limits.max, Math.max(limits.min, after / before)) : 1;
  const c = { x: screen.width / 2, y: screen.height / 2 };
  return { scale, dx: b.x - c.x - scale * (a.x - c.x), dy: b.y - c.y - scale * (a.y - c.y) };
}

/** The view after a gesture. A transform moves a point p to c + d + scale·(p − c), with c the middle of the screen. */
export function applyGesture(v: ViewBox, t: Transform, screen: ScreenSize): ViewBox {
  const metres = v.width / screen.width;
  const c = { x: screen.width / 2, y: screen.height / 2 };
  const left = c.x - (c.x + t.dx) / t.scale;
  const top = c.y - (c.y + t.dy) / t.scale;
  return { x: v.x + left * metres, y: v.y + top * metres, width: v.width / t.scale, height: v.height / t.scale };
}

/** Point on the screen → metres on the floor. */
export const toMetres = (v: ViewBox, screen: ScreenSize, p: Touch): Touch => ({ x: v.x + (p.x / screen.width) * v.width, y: v.y + (p.y / screen.height) * v.height });
/** Metres on the floor → point on the screen. */
export const toScreen = (v: ViewBox, screen: ScreenSize, m: Touch): Touch => ({ x: ((m.x - v.x) / v.width) * screen.width, y: ((m.y - v.y) / v.height) * screen.height });
