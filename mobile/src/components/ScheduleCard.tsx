import { Text, View } from "react-native";
import Svg, { Circle, Path } from "react-native-svg";
import { expectedLabel, placeView, resultColors, resultText, resultTone, ringsPath, scheduleChangeText, seenLabel, sinceTone, sortChecks, wallPaths, type ScheduleSection } from "@inspection/shared";
import { Badge, Card, H2, Muted, Row, colors, s } from "./ui";

/**
 * "Schedule" on the tablet: what should be done by the visit date, what the photos show, and late work on the plan.
 * @param places Finding → where it is listed: "Finding 3, in Deadlines".
 */
export function ScheduleCard({ schedule, places }: { schedule: ScheduleSection; places: Map<string, string> }) {
  const items = sortChecks(schedule.items);
  return (
    <Card testID="schedule">
      <H2>Schedule</H2>
      <Muted>What should be done by the visit date, compared with the photos. Work not due yet is never a problem; a room without photos is "not checked", never late.</Muted>
      {schedule.plan && <LatePlan schedule={schedule} />}
      {items.map((i) => {
        const change = scheduleChangeText(i);
        const where = i.findingId && places.get(i.findingId);
        return (
          <View key={i.id} testID={`package-${i.package}${i.room ? `-${i.room.name}` : ""}`} style={{ borderTopWidth: 1, borderTopColor: colors.border, paddingTop: 8, gap: 4 }}>
            <Row style={{ justifyContent: "space-between" }}>
              <Text style={[s.text, { fontWeight: "700", flexShrink: 1 }]}>
                {i.package}
                {i.room ? ` · ${i.room.name}` : ""}
              </Text>
              <Badge text={resultText(i)} tone={resultTone[i.result]} testID={`result-${i.package}${i.room ? `-${i.room.name}` : ""}`} />
            </Row>
            <Muted>
              {i.expected === "NotDue" ? `Not due yet (planned ${i.startLabel} – ${i.finishLabel})` : `${expectedLabel[i.expected]} by ${i.dueLabel}`}; seen: {seenLabel[i.seen]}. {i.note}
              {where ? ` ${where}.` : ""}
            </Muted>
            {change && <Badge text={change} tone={sinceTone(i.change!)} />}
          </View>
        );
      })}
    </Card>
  );
}

function LatePlan({ schedule }: { schedule: ScheduleSection }) {
  const plan = schedule.plan!;
  const flat = plan.flats[0];
  if (!flat) return null;
  const v = placeView(flat, plan, 0.6);
  const walls = wallPaths(plan);
  const px = v.width / 560;
  const markers = schedule.items.filter((i) => i.result === "Late").flatMap((i) => i.markers);
  if (markers.length === 0) return null;
  return (
    <View>
      <View style={{ width: "100%", aspectRatio: v.width / v.height, maxHeight: 360 }} pointerEvents="none">
        <Svg width="100%" height="100%" viewBox={`${v.x} ${v.y} ${v.width} ${v.height}`}>
          <Path d={ringsPath(flat.outline, plan.widthM, plan.depthM)} fill="#f8fafc" stroke="#94a3b8" strokeWidth={1.5 * px} />
          <Path d={ringsPath(plan.rooms.flatMap((r) => r.outline), plan.widthM, plan.depthM)} fill="none" stroke="#cbd5e1" strokeWidth={px} />
          <Path d={walls.solid} fill="#475569" fillRule="evenodd" />
          <Path d={walls.lines} fill="none" stroke="#94a3b8" strokeWidth={px} />
          {markers.map((m, k) => (
            <Circle key={k} cx={m[0]! * plan.widthM} cy={m[1]! * plan.depthM} r={10 * px} fill={resultColors.Late} stroke="#fff" strokeWidth={2 * px} />
          ))}
        </Svg>
      </View>
      <Row>
        <View style={{ width: 12, height: 12, borderRadius: 6, backgroundColor: resultColors.Late }} />
        <Muted>late work, where the drawing has it</Muted>
      </Row>
    </View>
  );
}
