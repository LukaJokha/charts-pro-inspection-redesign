import { describe, expect, it } from "vitest";
import type { Schemas } from "../src/client";
import { changeCountsText, changesByGroup, countFindings, decideWords, decisionText, findingPhotos, findingsByGroup, findingsWithoutPhoto, groupCountsText, issuesByRoom, lateFacts, marksOn, openText, photoName, uncertainReason, type ReportFinding } from "../src/groups";
import { sinceTone } from "../src/checks";

type Doc = Schemas["ReportDocument"];
const photo = (id: string, room: string | null = null) => ({ id, goProFileName: `${id}.JPG`, room: room && { id: room, name: room } }) as Schemas["ReportPhoto"];
const finding = (id: string, over: Partial<ReportFinding> = {}): ReportFinding =>
  ({ id, photoId: "p1", title: id, description: "", ellipse: null, uncertain: false, decision: "Pending", comment: null, decidedBy: null, decidedAt: null, decidedInBulk: false, kind: "Ai", ...over }) as ReportFinding;
const doc = (over: Partial<Doc>): Doc => ({ photos: [], findings: [], comparison: { findings: [] }, ...over }) as unknown as Doc;
const room = (name: string) => ({ id: name, name });

describe("the groups of findings", () => {
  it("counts every finding once and says it the way lists show it", () => {
    const d = doc({
      findings: [
        finding("crack", { group: "Issue" }),
        finding("blocks", { group: "Deadline", kind: "Overdue", package: "Blocks", due: "31 Mar 2027", daysLate: 31, decision: "Rejected" }),
        finding("debris", { group: "Uncertain", uncertain: true, uncertainReason: "the AI is not sure" }),
        finding("late", { group: "Uncertain", uncertain: true, kind: "Overdue", uncertainReason: "only 1 photo of this room" }),
      ],
    });
    expect(groupCountsText(countFindings(d))).toBe("Issues 1 · Deadlines 1 · Uncertain 2");
    expect(countFindings(d, (f) => f.decision === "Pending")).toEqual({ issues: 1, deadlines: 0, uncertain: 2 });
    expect([openText({ issues: 1, deadlines: 2, uncertain: 0 }), openText({ issues: 0, deadlines: 0, uncertain: 0 })]).toEqual(["1 issue · 2 deadlines", ""]);
    expect(openText({ issues: 1, deadlines: 2, uncertain: 3 }, "Uncertain")).toBe("3 uncertain");
    expect(d.findings.map(uncertainReason)).toEqual([null, null, "the AI is not sure", "only 1 photo of this room"]);
    expect(lateFacts(d, d.findings[1]!)).toEqual({ package: "Blocks", due: "31 Mar 2027", daysLate: 31 });
  });

  it("sorts reports from before the groups by the same rule", () => {
    const d = doc({
      photos: [photo("p1", "Kitchen")],
      findings: [finding("a", { kind: undefined }), finding("b", { uncertain: true, question: "Is it damp?" }), finding("c", { uncertain: true }), finding("d", { kind: "Overdue" }), finding("e", { kind: "Overdue" })],
      schedule: { items: [{ findingId: "d", package: "Blocks", dueLabel: "Mar 2027", daysLate: 5, room: room("Hall") }, { findingId: "e", package: "Plaster", dueLabel: "Feb 2027", daysLate: 40 }] } as unknown as Doc["schedule"],
    });
    const g = findingsByGroup(d);
    expect([g.Issue, g.Deadline, g.Uncertain].map((l) => l.map((f) => f.id))).toEqual([["a"], ["e", "d"], ["b", "c"]]);
    expect(g.Uncertain.map(uncertainReason)).toEqual(["the AI cannot tell from the photo alone", "the AI is not sure"]);
    expect(issuesByRoom(d)[0]!.room).toBe("Kitchen"); // the photo's room
  });

  it("circles a finding on every photo that shows it, and keeps late and missing work off the photos", () => {
    const at = (cx: number) => ({ cx, cy: 0.5, rx: 0.1, ry: 0.1 });
    const d = doc({
      photos: [photo("p1"), { ...photo("p2"), goProFileName: null }, photo("p3")],
      findings: [
        finding("foam", { ellipse: at(0.1), alsoOn: [{ photoId: "p2", ellipse: at(0.2) }, { photoId: "p2", ellipse: at(0.3) }] }),
        finding("mark", { photoId: "p2", ellipse: at(0.4), alsoOn: null }),
        finding("late", { kind: "Overdue" }),
        finding("radiator", { kind: "Missing" }),
      ],
    });
    const on = (id: string) => marksOn(d, id).map((m) => [m.finding.id, m.n, m.ellipse.cx]);
    expect([on("p1"), on("p2"), on("p3")]).toEqual([[["foam", 1, 0.1]], [["foam", 1, 0.2], ["foam", 1, 0.3], ["mark", 2, 0.4]], []]);
    expect(d.findings.map((f) => findingPhotos(d, f))).toEqual([["p1.JPG", "Photo 2"], ["Photo 2"], [], []]);
    expect(findingsWithoutPhoto(d).map((x) => [x.finding.id, x.n])).toEqual([["late", 3], ["radiator", 4]]);
    expect(photoName(d, "gone")).toBe("Photo");
  });

  it("lays issues out by room, then by photo, with missing items after the photos", () => {
    const d = doc({
      photos: [photo("p1"), photo("p2")],
      findings: [
        finding("1", { group: "Issue", room: room("Bedroom") }),
        finding("2", { group: "Issue", room: room("Bedroom"), photoId: "p2" }),
        finding("3", { group: "Issue", room: room("Bedroom") }),
        finding("4", { group: "Issue", room: room("Bedroom"), kind: "Missing" }),
        finding("5", { group: "Issue", room: null }),
        finding("6", { group: "Uncertain", uncertain: true }),
      ],
    });
    expect(issuesByRoom(d).map((r) => [r.room, r.photos.map((p) => [p.photo?.id, p.findings.map((f) => f.id)]), r.missing.map((f) => f.id)])).toEqual([
      ["Bedroom", [["p1", ["1", "3"]], ["p2", ["2"]]], ["4"]],
      ["Whole flat", [["p1", ["5"]]], []],
    ]);
  });

  it("says what deciding about a missing item means", () => {
    expect(decideWords("Missing")).toEqual({ approve: "Really missing", reject: "It is there" });
    expect(decideWords("Overdue").reject).toBe("Reject");
    expect([decisionText(finding("a", { kind: "Missing", decision: "Rejected" })), decisionText(finding("a", { decision: "Rejected" }))]).toEqual(["Rejected: it is there", "Rejected"]);
  });

  it("splits what changed since the last visit into new, still open and resolved, in each group", () => {
    const side = (title: string, over = {}) => ({ findingId: title, photoId: "p", title, uncertain: false, decision: "Approved", ...over });
    const d = doc({
      findings: [finding("overdue", { decision: "Rejected" })],
      comparison: {
        findings: [
          { change: "New", current: side("cable", { decision: "Rejected" }), group: "Issue" },
          { change: "Worse", previous: side("crack"), current: side("crack"), defectId: "d1", group: "Issue" },
          { change: "Gone", previous: side("debris", { uncertain: true }), defectId: "d2" },
          { change: "Gone", previous: side("nail"), defectId: "d3", closed: true, group: "Issue" },
        ],
      } as unknown as Doc["comparison"],
      drawingCheck: { items: [{ id: "c1", label: "Radiator", change: "InstalledSince", group: "Issue", room: room("Hall") }, { id: "c2", label: "Socket", change: null }] } as unknown as Doc["drawingCheck"],
      schedule: {
        items: [
          { id: "s1", package: "Blocks", change: "DoneLate", doneDaysLate: 32, group: "Deadline" },
          { id: "s2", package: "Plaster", change: "NewlyLate", findingId: "overdue", group: "Deadline" },
          { id: "s3", package: "Wiring", change: "NotCheckedNow", group: "Uncertain" },
        ],
      } as unknown as Doc["schedule"],
    });
    const g = changesByGroup(d);
    const lines = (l: typeof g.Issue) => l.map((c) => `${c.state}|${c.title}|${c.text}${c.rejected ? "|rejected" : ""}`);
    expect(lines(g.Issue)).toEqual(["New|cable|New|rejected", "Open|crack|Worse", "Resolved|nail|Gone", "Resolved|Radiator|Installed since last visit"]);
    expect(lines(g.Deadline)).toEqual(["Resolved|Blocks|Done, 32 days late", "New|Plaster|Newly late|rejected"]);
    // Not seen any more, but nobody closed it: still open.
    expect(lines(g.Uncertain)).toEqual(["Open|debris|Gone", "Open|Wiring|Late last time, not checked this time"]);
    expect(changeCountsText(g.Issue)).toBe("New 1 · Still open 1 · Resolved 2");
    expect(["DoneLate", "NotCheckedNow", "StillLate"].map(sinceTone)).toEqual(["ok", "neutral", "bad"]);
  });
});
