import { badgePosition, ellipseToPixels, strokeWidthFor, type Ellipse } from "@inspection/shared";
import { photoOriginalUrl, photoPreviewUrl } from "../api";

export interface Mark {
  id: string;
  n: number | string;
  ellipse: Ellipse;
  uncertain: boolean;
  rejected?: boolean;
  /** A planned item that was not found: where it should be (an AI estimate). The text is the item, e.g. "Radiator". */
  expected?: string;
  /** The AI's best guess rather than a sure match: shown as "Probably here". */
  likely?: boolean;
}

const RED = "#e5484d";
const GREY = "#9ca3af";
const BLUE = "#2563eb";

/**
 * Labels for "should be here" marks: above the outline when there is room, otherwise below, and moved further out
 * until no two labels overlap.
 */
function expectedLabels(marks: Mark[], size: { width: number; height: number }, stroke: number) {
  const font = stroke * 4.5;
  const h = font * 1.6;
  const gap = stroke;
  const placed: { x: number; y: number; w: number; h: number }[] = [];
  const hits = (x: number, y: number, w: number) => placed.some((r) => x < r.x + r.w && r.x < x + w && y < r.y + r.h + gap && r.y < y + h + gap);
  return marks.map((m) => {
    const p = ellipseToPixels(m.ellipse, size);
    const text = `${m.likely ? "Probably here" : "Should be here"}: ${m.expected}`;
    const w = Math.min(text.length * font * 0.56 + font, size.width);
    const x = Math.min(Math.max(p.cx - w / 2, 0), size.width - w);
    let y = p.cy - p.ry - h - gap * 2;
    while (y >= 0 && hits(x, y, w)) y -= h + gap;
    if (y < 0) {
      y = p.cy + p.ry + gap * 2;
      while (y + h <= size.height && hits(x, y, w)) y += h + gap;
      y = Math.min(y, size.height - h);
    }
    placed.push({ x, y, w, h });
    return { m, p, text, font, x, y, w, h };
  });
}

/**
 * A photo preview with the AI's ellipses drawn over it in an SVG that uses the
 * preview's own pixel size as its viewBox, so the circles stay on the issue at
 * any displayed width.
 */
export function PhotoView(props: {
  projectId: string;
  photo: { id: string; previewWidth: number; previewHeight: number };
  marks: Mark[];
  selectedId?: string | null;
  onSelect?: (id: string) => void;
  caption?: React.ReactNode;
  showOriginalLink?: boolean;
}) {
  const size = { width: props.photo.previewWidth || 1600, height: props.photo.previewHeight || 1200 };
  const stroke = strokeWidthFor(size);
  const badge = stroke * 6;
  const expected = expectedLabels(props.marks.filter((m) => m.expected), size, stroke);
  return (
    <figure className="photo" data-testid="photo">
      <div className="photo-frame">
        <img src={photoPreviewUrl(props.projectId, props.photo.id)} alt="Inspection photo" loading="lazy" />
        <svg viewBox={`0 0 ${size.width} ${size.height}`} preserveAspectRatio="none" className="photo-overlay" role="img" aria-label={`${props.marks.length} finding(s) circled`}>
          {/* Outlines first, labels after, so no outline covers a label. */}
          {expected.map(({ m, p }) => (
            <g key={m.id} className="mark mark-expected" data-testid="expected-mark">
              <ellipse cx={p.cx} cy={p.cy} rx={p.rx} ry={p.ry} fill={BLUE} fillOpacity={m.likely ? 0.03 : 0.06} stroke="#fff" strokeWidth={stroke * 1.2} opacity={0.6} />
              <ellipse cx={p.cx} cy={p.cy} rx={p.rx} ry={p.ry} fill="none" stroke={BLUE} strokeOpacity={0.85} strokeWidth={stroke * 0.6} strokeDasharray={m.likely ? `${stroke * 1.5} ${stroke * 2}` : `${stroke * 4} ${stroke * 2}`} />
            </g>
          ))}
          {expected.map(({ m, text, font, x, y, w, h }) => (
            <g key={`${m.id}-label`} className="mark-expected-label">
              <rect x={x} y={y} width={w} height={h} rx={h / 2} fill={BLUE} fillOpacity={m.likely ? 0.7 : 0.85} stroke="#fff" strokeWidth={stroke / 3} />
              <text x={x + w / 2} y={y + h / 2} fill="#fff" fontSize={font} fontWeight={700} textAnchor="middle" dominantBaseline="central">
                {text}
              </text>
            </g>
          ))}
          {props.marks.filter((m) => !m.expected).map((m, i) => {
            const p = ellipseToPixels(m.ellipse, size);
            const b = badgePosition(m.ellipse, size, badge);
            const selected = props.selectedId === m.id;
            const color = m.rejected ? GREY : RED;
            return (
              <g
                key={`${m.id}-${i}`}
                className="mark"
                data-testid="finding-circle"
                data-uncertain={m.uncertain || undefined}
                onClick={props.onSelect ? () => props.onSelect!(m.id) : undefined}
                style={{ cursor: props.onSelect ? "pointer" : undefined }}
              >
                {selected && <ellipse cx={p.cx} cy={p.cy} rx={p.rx} ry={p.ry} fill="none" stroke="#fff" strokeWidth={stroke * 4} opacity={0.7} />}
                <ellipse
                  cx={p.cx}
                  cy={p.cy}
                  rx={p.rx}
                  ry={p.ry}
                  fill="none"
                  stroke={color}
                  strokeWidth={selected ? stroke * 2 : stroke}
                  strokeDasharray={m.uncertain || m.rejected ? `${stroke * 4} ${stroke * 3}` : undefined}
                />
                {m.n !== "" && (
                  <>
                    <circle cx={b.x} cy={b.y} r={badge} fill={m.uncertain ? "#f5a524" : color} stroke="#fff" strokeWidth={stroke / 2} />
                    <text x={b.x} y={b.y} fill="#fff" fontSize={badge * 1.1} fontWeight={700} textAnchor="middle" dominantBaseline="central">
                      {m.n}
                    </text>
                  </>
                )}
              </g>
            );
          })}
        </svg>
      </div>
      {(props.caption || props.showOriginalLink) && (
        <figcaption>
          {props.caption}
          {props.showOriginalLink && (
            <a href={photoOriginalUrl(props.projectId, props.photo.id)} className="small">
              Download original
            </a>
          )}
        </figcaption>
      )}
    </figure>
  );
}
