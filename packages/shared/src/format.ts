/**
 * Number and date formatting shared by web and mobile, so both clients show the
 * same text as the server's report snapshot.
 */

/** Rounds half away from zero (2.25 -> 2.3, -2.25 -> -2.3), like the server's MidpointRounding.AwayFromZero. */
export function roundHalfAwayFromZero(value: number, decimals = 1): number {
  const factor = 10 ** decimals;
  // toPrecision trims binary noise such as 2.2499999999 before rounding.
  const scaled = Number((Math.abs(value) * factor).toPrecision(15));
  return (Math.sign(value) * Math.round(scaled)) / factor;
}

/** "62.5%" with exactly one decimal; "—" when there is no estimate yet. */
export function formatPercent(value: number | null | undefined): string {
  if (value === null || value === undefined || Number.isNaN(value)) return "—";
  return `${roundHalfAwayFromZero(value, 1).toFixed(1)}%`;
}

/** Change in percentage points with a sign: "+12.5 pp", "−3.0 pp", "0.0 pp". */
export function formatPoints(value: number | null | undefined): string {
  if (value === null || value === undefined || Number.isNaN(value)) return "—";
  const rounded = roundHalfAwayFromZero(value, 1);
  const text = Math.abs(rounded).toFixed(1);
  if (rounded > 0) return `+${text} pp`;
  if (rounded < 0) return `−${text} pp`;
  return `${text} pp`;
}

const MONTHS = ["Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec"];

/** "2026-12-14" -> "14 Dec 2026". Works on the date part only, so no time zone can shift the day. */
export function formatDate(isoDate: string | null | undefined): string {
  if (!isoDate) return "—";
  const m = /^(\d{4})-(\d{2})-(\d{2})/.exec(isoDate);
  if (!m) return isoDate;
  return `${Number(m[3])} ${MONTHS[Number(m[2]) - 1]} ${m[1]}`;
}

/**
 * A visit's date, plus its number when the flat had more than one visit that day:
 * "14 Dec 2026", or "14 Dec 2026 (visit 2)".
 */
export function formatVisit(isoDate: string | null | undefined, visitNumber?: number | null): string {
  const date = formatDate(isoDate);
  return visitNumber && visitNumber > 1 ? `${date} (visit ${visitNumber})` : date;
}

/** Formats an instant in a given IANA time zone, e.g. "14 Dec 2026, 10:00". */
export function formatDateTime(iso: string | null | undefined, timeZone?: string): string {
  if (!iso) return "—";
  const d = new Date(iso);
  if (Number.isNaN(d.getTime())) return iso;
  const parts = new Intl.DateTimeFormat("en-GB", {
    timeZone,
    year: "numeric",
    month: "short",
    day: "numeric",
    hour: "2-digit",
    minute: "2-digit",
    hour12: false,
  }).formatToParts(d);
  const get = (t: string) => parts.find((p) => p.type === t)?.value ?? "";
  return `${get("day")} ${get("month")} ${get("year")}, ${get("hour")}:${get("minute")}`;
}

/** "1.3 MB", "820 KB". */
export function formatBytes(bytes: number): string {
  if (bytes >= 1024 * 1024) return `${(bytes / (1024 * 1024)).toFixed(1)} MB`;
  if (bytes >= 1024) return `${Math.round(bytes / 1024)} KB`;
  return `${bytes} B`;
}
