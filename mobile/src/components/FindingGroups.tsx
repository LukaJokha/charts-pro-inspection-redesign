import type { ReactNode } from "react";
import { Pressable, Text, View } from "react-native";
import {
  countIn, daysLateText, decisionText, findingRoom, findingsByGroup, formatDateTime, groupLabel, groupOf, groupOrder, issuesByRoom, kindLabel, lateFacts, photoName, uncertainReason, urgencyLabel,
  type FindingGroup, type GroupCounts, type ReportFinding, type Schemas,
} from "@inspection/shared";
import { Badge, Muted, Row, colors, s } from "./ui";

type Doc = Schemas["ReportDocument"];

/** The three groups as tabs, each with its count and how many findings still wait for a decision. */
export function GroupTabs(props: { groups: GroupCounts; waiting: GroupCounts; value: FindingGroup; onChange: (g: FindingGroup) => void }) {
  return (
    <View style={{ flexDirection: "row", borderBottomWidth: 1, borderColor: colors.border }} accessibilityRole="tablist">
      {groupOrder.map((g) => {
        const on = props.value === g;
        const left = countIn(props.waiting, g);
        return (
          <Pressable
            key={g}
            testID={`tab-${g}`}
            accessibilityRole="tab"
            accessibilityState={{ selected: on }}
            onPress={() => props.onChange(g)}
            style={{ flex: 1, alignItems: "center", paddingVertical: 8, minHeight: 52, borderBottomWidth: 3, borderColor: on ? colors.accent : "transparent" }}
          >
            <Text style={{ fontSize: 16, fontWeight: on ? "700" : "400", color: on ? colors.text : colors.muted }}>
              {groupLabel[g]} ({countIn(props.groups, g)})
            </Text>
            {left > 0 && <Text style={{ fontSize: 13, fontWeight: "600", color: colors.warn }}>{left} waiting</Text>}
          </Pressable>
        );
      })}
    </View>
  );
}

/** The findings of one group, laid out the way it is read: Issues by room and photo, Deadlines the latest first, Uncertain one by one. */
export function GroupFindings({ doc, group, row }: { doc: Doc; group: FindingGroup; row: (f: ReportFinding) => ReactNode }) {
  if (group !== "Issue") return <>{findingsByGroup(doc)[group].map(row)}</>;
  return (
    <>
      {issuesByRoom(doc).map((r) => (
        <View key={r.room} style={{ gap: 8 }}>
          <Text style={[s.text, { fontWeight: "700" }]}>{r.room}</Text>
          {r.photos.map(({ photo, findings }) => (
            <View key={findings[0]!.photoId} style={{ gap: 8 }}>
              <Muted>
                {photoName(doc, findings[0]!.photoId)}
                {photo ? `, ${formatDateTime(photo.capturedAt, doc.timeZone)}` : ""}
              </Muted>
              {findings.map(row)}
            </View>
          ))}
          {r.missing.length > 0 && <Muted>Planned in the drawing, not found on the photos</Muted>}
          {r.missing.map(row)}
        </View>
      ))}
    </>
  );
}

/** What a finding says. Uncertain ones start with the reason and carry a tag with their kind; late work shows the dates. */
export function FindingBody({ doc, f, n }: { doc: Doc; f: ReportFinding; n?: number }) {
  const group = groupOf(f);
  const why = uncertainReason(f);
  const late = f.kind === "Overdue" ? lateFacts(doc, f) : null;
  const onPlan = late ? !!doc.schedule?.plan : f.kind === "Missing" && !!doc.drawingCheck;
  return (
    <View style={{ gap: 4 }}>
      {why && (
        <Text testID="uncertain-reason" style={{ color: colors.warn, fontSize: 15, fontWeight: "600" }}>
          Why uncertain: {why}
        </Text>
      )}
      <Row>
        <Text style={{ backgroundColor: f.uncertain ? "#f5a524" : colors.red, color: "#fff", borderRadius: 12, width: 24, height: 24, textAlign: "center", lineHeight: 24, fontWeight: "700", overflow: "hidden" }}>
          {n}
        </Text>
        <Text style={[s.h2, { flexShrink: 1 }]}>{late?.package ?? f.title}</Text>
        {group === "Uncertain" && <Badge text={kindLabel[f.kind ?? "Ai"]} testID="kind" />}
        {f.urgency && !late && <Badge text={urgencyLabel[f.urgency]} tone={f.urgency === "Now" ? "bad" : f.urgency === "Soon" ? "warn" : "neutral"} />}
        {group !== "Issue" && <Muted>{findingRoom(doc, f)}</Muted>}
      </Row>
      {late && (
        <Text testID="late-facts" style={s.text}>
          <Text style={{ color: colors.bad, fontWeight: "700" }}>{daysLateText(late.daysLate)}</Text>
          {late.due ? ` · due ${late.due}` : ""}
        </Text>
      )}
      <Text style={s.text}>{f.description}</Text>
      {f.question && <Text style={s.text}>To check: {f.question}</Text>}
      {onPlan && <Muted>Marked on the plan below.</Muted>}
      <Muted testID="decision">
        {decisionText(f)}
        {f.decidedInBulk ? " (Approve all)" : ""}
        {f.comment ? ` — “${f.comment}”` : ""}
      </Muted>
    </View>
  );
}

/** A finding's frame in a list; uncertain ones stand out. */
export const findingStyle = (f: ReportFinding) =>
  ({
    borderTopWidth: 1,
    borderTopColor: colors.border,
    paddingVertical: 8,
    gap: 6,
    ...(f.uncertain ? { backgroundColor: "#fffaf4", borderLeftWidth: 3, borderLeftColor: "#f5a524", paddingLeft: 10 } : null),
    ...(f.decision === "Rejected" ? { opacity: 0.75 } : null),
  }) as const;
