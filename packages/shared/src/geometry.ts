/**
 * Finding ellipses are stored in coordinates from 0 to 1 relative to the photo
 * (after EXIF rotation): cx, cy is the centre, rx, ry the radii as fractions of
 * the photo's width and height. These helpers turn them into pixels for any
 * displayed size, so web (SVG over <img>) and mobile (react-native-svg over
 * <Image>) draw the circle in the same place.
 */

export interface Ellipse {
  cx: number;
  cy: number;
  rx: number;
  ry: number;
}

export interface Size {
  width: number;
  height: number;
}

export interface Box {
  x: number;
  y: number;
  width: number;
  height: number;
}

/** Scales a 0–1 ellipse to pixels of a photo drawn at `size`. */
export function ellipseToPixels(e: Ellipse, size: Size): Ellipse {
  return {
    cx: e.cx * size.width,
    cy: e.cy * size.height,
    rx: e.rx * size.width,
    ry: e.ry * size.height,
  };
}

/** Where a photo of `image` size lands inside `container` with object-fit: contain. */
export function containBox(image: Size, container: Size): Box {
  if (image.width <= 0 || image.height <= 0) return { x: 0, y: 0, width: 0, height: 0 };
  const scale = Math.min(container.width / image.width, container.height / image.height);
  const width = image.width * scale;
  const height = image.height * scale;
  return { x: (container.width - width) / 2, y: (container.height - height) / 2, width, height };
}

/** True when the 0–1 point lies inside the 0–1 ellipse. */
export function pointInEllipse(e: Ellipse, x: number, y: number): boolean {
  if (e.rx <= 0 || e.ry <= 0) return false;
  const dx = (x - e.cx) / e.rx;
  const dy = (y - e.cy) / e.ry;
  return dx * dx + dy * dy <= 1;
}

/** Bounding box of the ellipse in 0–1 coordinates, clipped to the photo. */
export function ellipseBounds(e: Ellipse): Box {
  const x0 = Math.max(0, e.cx - e.rx);
  const y0 = Math.max(0, e.cy - e.ry);
  const x1 = Math.min(1, e.cx + e.rx);
  const y1 = Math.min(1, e.cy + e.ry);
  return { x: x0, y: y0, width: Math.max(0, x1 - x0), height: Math.max(0, y1 - y0) };
}

/** True when the whole ellipse lies inside the photo (with a small tolerance). */
export function ellipseInsidePhoto(e: Ellipse, tolerance = 1e-6): boolean {
  return (
    e.cx - e.rx >= -tolerance &&
    e.cy - e.ry >= -tolerance &&
    e.cx + e.rx <= 1 + tolerance &&
    e.cy + e.ry <= 1 + tolerance
  );
}

/**
 * Pixel position for the finding's number badge: just above the ellipse, or
 * below it when there is no room above. Keeps the badge inside the photo.
 */
export function badgePosition(e: Ellipse, size: Size, badgeRadius: number): { x: number; y: number } {
  const p = ellipseToPixels(e, size);
  const clampX = (x: number) => Math.min(size.width - badgeRadius, Math.max(badgeRadius, x));
  const above = p.cy - p.ry - badgeRadius - 2;
  const y = above >= badgeRadius ? above : Math.min(size.height - badgeRadius, p.cy + p.ry + badgeRadius + 2);
  return { x: clampX(p.cx), y };
}

/** Stroke width that stays readable whatever size the photo is drawn at. */
export function strokeWidthFor(size: Size): number {
  return Math.max(2, Math.round(Math.min(size.width, size.height) / 200));
}
