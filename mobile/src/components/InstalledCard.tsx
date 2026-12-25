import { Text, View } from "react-native";
import { changeText, formatDate, notSeenNow, seenChangeView, seenNow, type InstalledList, type Schemas } from "@inspection/shared";
import { Badge, Card, H2, Muted, Row, colors, s } from "./ui";

const tones = { ok: colors.ok, bad: colors.bad, neutral: colors.muted };

/** "What's there" on the tablet: everything the photos show, drawing or not, and what changed since the last visit. */
export function InstalledCard({ list, photos }: { list: InstalledList; photos: Schemas["ReportPhoto"][] }) {
  const name = new Map(photos.map((p) => [p.id, p.goProFileName?.split("/").pop() ?? "photo"]));
  const now = seenNow(list);
  const gone = notSeenNow(list);
  return (
    <Card testID="installed">
      <H2>What's there</H2>
      <Muted>{list.comparedWith ? `What the photos show. Changes are since the visit of ${formatDate(list.comparedWith)}.` : "What the photos show. First visit of this flat, nothing to compare with yet."}</Muted>
      {now.length === 0 && <Muted>No pipes, cables or devices were seen on these photos.</Muted>}
      {now.map((i) => {
        const change = i.change && i.change !== "Same" ? seenChangeView[i.change] : null;
        return (
          <View key={i.key} testID={`seen-${i.label}`} style={{ borderTopWidth: 1, borderTopColor: colors.border, paddingTop: 8, gap: 4 }}>
            <Row style={{ justifyContent: "space-between" }}>
              <Text style={[s.text, { fontWeight: "700", flexShrink: 1 }]}>{i.label}</Text>
              <Text style={{ color: change ? tones[change.tone] : colors.text, fontWeight: "600" }}>{changeText(i)}</Text>
            </Row>
            <Muted>
              {i.what}
              {name.get(i.photoId) ? ` (${name.get(i.photoId)})` : ""}
            </Muted>
            {i.unfinished && (
              <Text style={s.text}>
                {i.unfinished.state === "Loose" ? "Loose: " : "Started: "}
                {i.unfinished.what}
                {name.get(i.unfinished.photoId) ? ` (${name.get(i.unfinished.photoId)})` : ""}
              </Text>
            )}
            {change && <Badge text={change.label} tone={change.tone} />}
          </View>
        );
      })}
      {gone.length > 0 && <Muted>Seen last time, not on these photos: {gone.map((i) => `${i.label} (${changeText(i)})`).join(", ")}. Maybe nobody photographed that part.</Muted>}
    </Card>
  );
}
