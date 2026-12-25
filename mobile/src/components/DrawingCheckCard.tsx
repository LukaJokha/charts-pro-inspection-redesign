import { Text, View } from "react-native";
import Svg, { G, Path } from "react-native-svg";
import { checkChangeLabel, checkColors, describeCheck, elementsByTone, formatDate, placeView, plannedText, pointsPath, ringsPath, sinceTone, systemPath, wallPaths, type DrawingCheck } from "@inspection/shared";
import { Badge, Card, H2, Muted, Row, colors, s } from "./ui";

const tones = { ok: colors.ok, bad: colors.bad, warn: colors.warn, neutral: colors.muted };

/**
 * "Compared with the drawing" on the tablet: the flat's plan in colours, and one line per kind of planned work. What is missing
 * is also a finding; it is approved or rejected there.
 * @param places Finding → where it is listed: "Finding 3, in Issues".
 */
export function DrawingCheckCard({ check, places }: { check: DrawingCheck; places: Map<string, string> }) {
  const due = check.items.filter((i) => i.status !== "NotDue");
  const several = check.items.some((i) => i.room);
  return (
    <Card testID="drawing-check">
      <H2>Compared with the drawing</H2>
      {due.length === 0 ? (
        <Muted>Nothing is checked yet. The supervisor chooses in the web app what should be installed by now.</Muted>
      ) : (
        <>
          <Muted>“Not seen” can also mean that nobody photographed that corner. Look around before you approve a missing item.{check.comparedWith ? ` Changes are since the visit of ${formatDate(check.comparedWith)}.` : ""}</Muted>
          <FlatPlan check={check} />
          {due.map((i) => {
            const v = describeCheck(i);
            const where = i.findingId && places.get(i.findingId);
            return (
              <View key={i.id} testID={`check-${i.label}`} style={{ borderTopWidth: 1, borderTopColor: colors.border, paddingTop: 8, gap: 6 }}>
                <Row style={{ justifyContent: "space-between" }}>
                  <Text style={[s.text, { fontWeight: "700", flexShrink: 1 }]}>
                    {several ? `${i.room?.name ?? "Whole flat"}: ` : ""}
                    {i.label}
                  </Text>
                  <Text style={{ color: tones[v.tone], fontWeight: "600" }}>{v.text}</Text>
                </Row>
                <Muted>
                  {plannedText(i)}
                  {i.fewPhotos && i.status !== "NotChecked" ? " · only one photo, uncertain" : ""}
                  {where ? ` · ${where}` : ""}
                </Muted>
                {i.change && <Badge text={checkChangeLabel[i.change] ?? i.change} tone={sinceTone(i.change)} />}
              </View>
            );
          })}
        </>
      )}
      {check.notInDrawing.length > 0 && <Muted>Seen, but not planned in this flat: {check.notInDrawing.map((x) => (x.count > 1 ? `${x.label} × ${x.count}` : x.label)).join(", ")}.</Muted>}
    </Card>
  );
}

function FlatPlan({ check }: { check: DrawingCheck }) {
  const { plan } = check;
  const flat = plan.flats[0];
  if (!flat) return null;
  const v = placeView(flat, plan, 0.6);
  const walls = wallPaths(plan);
  const px = v.width / 560;
  return (
    <View>
      <View style={{ width: "100%", aspectRatio: v.width / v.height, maxHeight: 420 }} pointerEvents="none">
        <Svg width="100%" height="100%" viewBox={`${v.x} ${v.y} ${v.width} ${v.height}`}>
          <Path d={ringsPath(flat.outline, plan.widthM, plan.depthM)} fill="#f8fafc" stroke="#94a3b8" strokeWidth={1.5 * px} />
          <Path d={ringsPath(plan.rooms.flatMap((r) => r.outline), plan.widthM, plan.depthM)} fill="none" stroke="#cbd5e1" strokeWidth={px} />
          <Path d={walls.solid} fill="#475569" fillRule="evenodd" />
          <Path d={walls.lines} fill="none" stroke="#94a3b8" strokeWidth={px} />
          {elementsByTone(plan.elements, check.items).map((g) => (
            <G key={g.tone}>
              <Path d={systemPath(g.elements, plan)} fill="none" stroke={g.color} strokeWidth={(g.tone === "neutral" ? 1.5 : 3) * px} />
              <Path d={pointsPath(g.elements, plan, 0.2)} fill={g.color} />
            </G>
          ))}
        </Svg>
      </View>
      <Row>
        {([["seen", "ok"], ["not seen", "bad"], ["unclear", "warn"], ["not checked", "neutral"]] as const).map(([text, tone]) => (
          <Row key={text}>
            <View style={{ width: 12, height: 12, borderRadius: 3, backgroundColor: checkColors[tone] }} />
            <Muted>{text}</Muted>
          </Row>
        ))}
      </Row>
    </View>
  );
}
