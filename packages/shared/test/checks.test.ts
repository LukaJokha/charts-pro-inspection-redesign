import { describe, expect, it } from "vitest";
import { checkOf, describeCheck, elementsByTone, type ReportCheck } from "../src/checks";
import type { PlanElement } from "../src/plan";

const check = (over: Partial<ReportCheck>): ReportCheck =>
  ({ id: "1", key: "|Radiator", room: null, system: "", type: "Radiator", label: "Radiator", unit: "pcs", planned: 3, seen: 2, status: "Missing", source: "Ai", decision: "Pending", present: false, comment: null, fewPhotos: false, photoId: null, change: null, ...over }) as ReportCheck;
const element = (over: Partial<PlanElement>): PlanElement => ({ flatId: "f", roomId: null, system: "heating", type: "Radiator", name: "Radiator", unit: "pcs", quantity: 3, lines: [], points: [], ...over }) as PlanElement;

describe("comparison with the drawing", () => {
  it("says what was seen in words", () => {
    expect(describeCheck(check({}))).toMatchObject({ tone: "bad", text: "2 of 3 seen" });
    expect(describeCheck(check({ decision: "Approved" })).text).toBe("2 of 3 seen, missing");
    expect(describeCheck(check({ decision: "Rejected", present: true }))).toMatchObject({ tone: "ok", text: "there, says the employee" });
    expect(describeCheck(check({ status: "Present", seen: 5, present: true })).text).toBe("3 of 3 seen");
    expect(describeCheck(check({ unit: "m", status: "Missing", seen: 0 })).text).toBe("not seen");
    expect(describeCheck(check({ status: "NotChecked" })).tone).toBe("neutral"); // never red without photos
  });
  it("colours planned elements by their own room, or by flat", () => {
    const bed = check({ id: "bed", room: { id: "bed", name: "Bedroom" } });
    const bath = check({ id: "bath", room: { id: "bath", name: "Bathroom" }, status: "NotChecked" });
    expect(checkOf(element({ roomId: "bath" }), [bed, bath])?.id).toBe("bath");
    expect(checkOf(element({ roomId: "bath" }), [check({ id: "flat" })])?.id).toBe("flat");
    expect(checkOf(element({ unit: "m", type: "Pipe" }), [check({})])).toBeUndefined();
    expect(elementsByTone([element({ roomId: "bed" }), element({ roomId: "bath" })], [bed, bath]).map((g) => [g.tone, g.elements.length])).toEqual([["neutral", 1], ["ok", 0], ["warn", 0], ["bad", 1]]);
  });
});
