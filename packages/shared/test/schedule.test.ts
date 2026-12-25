import { describe, expect, it } from "vitest";
import { lateLine, resultText, scheduleChangeText, timelineRange, timelineX, worstResult, type PackageCheck } from "../src/schedule";

const check = (p: Partial<PackageCheck>): PackageCheck => ({
  id: "c", packageKey: "k", package: "Blocks", trade: "masonry", room: null, startLabel: "Jul 2026", finishLabel: "31 Mar 2027", dueLabel: "31 Mar 2027",
  expected: "Done", seen: "InProgress", result: "Late", daysLate: 31, note: "", findingId: null, markers: [], change: null, doneDaysLate: null, ...p,
});

describe("schedule", () => {
  it("says late work the way the supervisor reads it", () => {
    expect(lateLine(check({}))).toBe("Blocks: due 31 Mar 2027, 31 days late");
    expect(resultText(check({}))).toBe("Late, 31 days");
    expect(resultText(check({ result: "NotDue", daysLate: null }))).toBe("Not due yet");
    expect(scheduleChangeText(check({ change: "DoneLate", doneDaysLate: 12, result: "OnTrack" }))).toBe("Done, 12 days late");
    expect(scheduleChangeText(check({ change: "StillLate" }))).toBe("Still late");
    // Started is not done, and a moved date is not done either.
    expect(scheduleChangeText(check({ change: "StartedLate", doneDaysLate: 1, seen: "InProgress", result: "OnTrack" }))).toBe("Started, 1 day late");
    expect(scheduleChangeText(check({ change: "DateMoved", result: "OnTrack" }))).toBe("Not late any more: the date was moved");
  });
  it("puts dates on a timeline of whole years", () => {
    const r = timelineRange(["2026-07-01", "2027-03-31"]);
    expect(r).toEqual({ from: "2026-01-01", to: "2028-01-01", years: [2026, 2027, 2028] });
    expect(timelineX("2027-01-01", r.from, r.to)).toBeCloseTo(0.5, 2);
    expect(worstResult(["OnTrack", "Late", "NotDue"])).toBe("Late");
    expect(worstResult([])).toBeNull();
  });
});
