import { useMemo, useState, type ReactNode } from "react";
import { Pressable, ScrollView, Text, View } from "react-native";
import { useSafeAreaInsets } from "react-native-safe-area-context";
import { openText, placeView, progressColor, type FloorPlan, type PlanPlace, type Schemas } from "@inspection/shared";
import type { ScreenProps } from "../navigation";
import { useBuilding, useFloorPlan } from "../components/BuildingView";
import { FloorPlanView } from "../components/FloorPlanView";
import { Button, ErrorText, Muted, colors, s } from "../components/ui";

/** Buttons that show or hide the pipes and cables of each system that is on the plan. */
function Systems(props: { plan: FloorPlan; flatId?: string; systems: Schemas["SystemDto"][]; visible: ReadonlySet<string>; onToggle: (code: string) => void }) {
  const present = props.systems.filter((x) => props.plan.elements.some((e) => e.system === x.code && (!props.flatId || e.flatId === props.flatId)));
  if (present.length === 0) return null;
  return (
    <ScrollView horizontal showsHorizontalScrollIndicator={false} style={{ flexGrow: 0, backgroundColor: colors.card }} contentContainerStyle={{ gap: 8, padding: 8 }}>
      {present.map((x) => {
        const on = props.visible.has(x.code);
        return (
          <Pressable
            key={x.code}
            testID={`system-${x.code}`}
            accessibilityRole="switch"
            accessibilityState={{ checked: on }}
            onPress={() => props.onToggle(x.code)}
            style={{ flexDirection: "row", alignItems: "center", gap: 6, borderWidth: 1.5, borderColor: on ? x.color : colors.border, borderRadius: 999, paddingHorizontal: 12, minHeight: 40, backgroundColor: on ? `${x.color}22` : colors.card }}
          >
            <View style={{ width: 12, height: 12, borderRadius: 3, backgroundColor: x.color }} />
            <Text style={{ color: colors.text, fontWeight: on ? "700" : "400" }}>{x.name}</Text>
          </Pressable>
        );
      })}
    </ScrollView>
  );
}

/** Stays above Android's navigation bar, which is drawn over the app. */
function BottomBar({ children }: { children: ReactNode }) {
  const { bottom } = useSafeAreaInsets();
  return <View style={{ backgroundColor: colors.card, borderTopWidth: 1, borderColor: colors.border, padding: 12, paddingBottom: 12 + bottom, gap: 8 }}>{children}</View>;
}

function useToggles(initial: string[] = []) {
  const [visible, setVisible] = useState<ReadonlySet<string>>(new Set(initial));
  const toggle = (code: string) =>
    setVisible((v) => {
      const next = new Set(v);
      if (!next.delete(code)) next.add(code);
      return next;
    });
  return { visible, toggle };
}

/** Step 2: tap the flat on the floor's plan, see it highlighted, confirm. */
export function FloorPlanScreen({ route, navigation }: ScreenProps<"FloorPlan">) {
  const { projectId, floorId, floorName } = route.params;
  const building = useBuilding(projectId);
  const floor = building.data?.floors.find((f) => f.id === floorId);
  const plan = useFloorPlan(projectId, floorId, building.data?.drawingRevision);
  const [flat, setFlat] = useState<PlanPlace | null>(null);
  const { visible, toggle } = useToggles();
  const view = useMemo(() => ({ x: 0, y: 0, width: plan.data?.widthM ?? 1, height: plan.data?.depthM ?? 1 }), [plan.data]);
  const info = useMemo(() => new Map(floor?.flats.map((f) => [f.id, f])), [floor]);

  if (!plan.data || !building.data) return <View style={[s.screen, s.content]}>{plan.error || building.error ? <ErrorText error={plan.error ?? building.error} /> : <Muted>Loading the plan…</Muted>}</View>;
  const hasRooms = !!flat && plan.data.rooms.some((r) => r.flatId === flat.id);
  const chosen = flat ? info.get(flat.id) : undefined;

  return (
    <View style={s.screen}>
      <Systems plan={plan.data} systems={building.data.systems} visible={visible} onToggle={toggle} />
      <FloorPlanView
        plan={plan.data}
        places={plan.data.flats}
        view={view}
        selected={flat?.id ?? null}
        fill={(p) => progressColor(info.get(p.id)?.progress)}
        tag={(p) => {
          const f = info.get(p.id);
          return { text: f?.visitToday ? `${p.name} · today` : f?.openMissing ? `${p.name} · ${f.openMissing} missing` : f?.submittedReports ? `${p.name} ✓` : p.name, testID: `flat-${floorName}-${p.name}`, tone: f?.visitToday ? "info" : f?.openMissing ? "bad" : f?.submittedReports ? "ok" : "plain" };
        }}
        systems={building.data.systems}
        visible={visible}
        onPick={setFlat}
      />
      <BottomBar>
        {plan.data.flats.length === 0 ? (
          <Muted>The drawing has no flats on this floor.</Muted>
        ) : flat ? (
          <>
            <Text style={s.h2} testID="chosen-flat">
              {floorName} / Flat {flat.name}
            </Text>
            <Muted>
              {flat.areaM2 ? `${Math.round(flat.areaM2)} m²` : ""}
              {chosen?.visitToday ? " · has a visit today" : ""}
              {chosen?.submittedReports ? ` · ${chosen.submittedReports} submitted report(s), last ${chosen.lastVisitDate}` : " · no submitted report yet"}
              {chosen && openText(chosen.open) ? ` · open now: ${openText(chosen.open)}` : ""}
            </Muted>
            <Button
              testID="confirm-flat"
              title={hasRooms ? "This flat — choose the room" : "This flat — take photos"}
              kind="primary"
              onPress={() =>
                hasRooms
                  ? navigation.navigate("FlatRooms", { projectId, floorId, floorName, flatId: flat.id, flatName: flat.name })
                  : navigation.navigate("Camera", { location: { projectId, floorId, floorName, flatId: flat.id, flatName: flat.name } })
              }
            />
          </>
        ) : (
          <Muted>Tap your flat on the plan. Pinch to zoom.</Muted>
        )}
      </BottomBar>
    </View>
  );
}

/** Step 3: tap the room being photographed, or "Whole flat". */
export function FlatRoomsScreen({ route, navigation }: ScreenProps<"FlatRooms">) {
  const { projectId, floorId, floorName, flatId, flatName } = route.params;
  const building = useBuilding(projectId);
  const plan = useFloorPlan(projectId, floorId, building.data?.drawingRevision);
  const { visible, toggle } = useToggles();
  const flat = plan.data?.flats.find((f) => f.id === flatId);
  const rooms = useMemo(() => plan.data?.rooms.filter((r) => r.flatId === flatId) ?? [], [plan.data, flatId]);
  const view = useMemo(() => (flat && plan.data ? placeView(flat, plan.data, 0.5) : null), [flat, plan.data]);
  const open = (room: PlanPlace | null) =>
    navigation.navigate("Camera", { location: { projectId, floorId, floorName, flatId, flatName, roomId: room?.id, roomName: room?.name } });

  if (!plan.data || !building.data || !flat || !view) return <View style={[s.screen, s.content]}>{plan.error ? <ErrorText error={plan.error} /> : <Muted>Loading the plan…</Muted>}</View>;
  return (
    <View style={s.screen}>
      <Systems plan={plan.data} flatId={flatId} systems={building.data.systems} visible={visible} onToggle={toggle} />
      <FloorPlanView
        plan={plan.data}
        places={rooms}
        view={view}
        selected={null}
        fill={() => "#e0f2fe"}
        tag={(r) => ({ text: r.name, testID: `room-${r.name}`, tone: "info" })}
        systems={building.data.systems}
        visible={visible}
        onPick={(r) => r && open(r)}
      />
      <BottomBar>
        <Muted>Tap the room you are photographing.</Muted>
        <Button testID="whole-flat" title="Whole flat" onPress={() => open(null)} />
      </BottomBar>
    </View>
  );
}
