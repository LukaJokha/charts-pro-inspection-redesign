import { useEffect, useMemo, useRef, useState, type ComponentRef } from "react";
import { Animated, PanResponder, Pressable, Text, View, type GestureResponderEvent } from "react-native";
import Svg, { Path } from "react-native-svg";
import { placeAt, pointsPath, ringsPath, systemPath, wallPaths, type FloorPlan, type PlanPlace, type Schemas, type ViewBox } from "@inspection/shared";
import { applyGesture, fitView, gesture, toMetres, toScreen, type ScreenSize, type Touch, type Transform } from "../core/planGesture";
import { colors } from "./ui";

export interface PlaceTag {
  text: string;
  testID: string;
  tone?: "plain" | "info" | "ok" | "bad";
}

/**
 * One floor or one flat, drawn from the drawing. Pinch zooms, dragging moves, a tap picks the flat or room under the
 * finger. Names are real buttons on top of the plan, which also makes small rooms easy to hit.
 */
export function FloorPlanView(props: {
  plan: FloorPlan;
  places: PlanPlace[];
  view: ViewBox;
  selected: string | null;
  fill: (p: PlanPlace) => string;
  tag: (p: PlanPlace) => PlaceTag;
  systems: Schemas["SystemDto"][];
  visible: ReadonlySet<string>;
  onPick: (p: PlanPlace | null) => void;
}) {
  const [screen, setScreen] = useState<ScreenSize | null>(null);
  return (
    <View
      style={{ flex: 1, backgroundColor: "#fff", overflow: "hidden" }}
      testID="floor-plan"
      onLayout={(e) => {
        const { width, height } = e.nativeEvent.layout;
        if (width > 0 && height > 0) setScreen((s) => (s?.width === width && s.height === height ? s : { width, height }));
      }}
    >
      {screen && <Canvas key={`${props.plan.floorId}-${screen.width}x${screen.height}`} {...props} screen={screen} />}
    </View>
  );
}

const still: Transform = { scale: 1, dx: 0, dy: 0 };

function Canvas(props: Parameters<typeof FloorPlanView>[0] & { screen: ScreenSize }) {
  const { plan, screen, places } = props;
  const full = useMemo(() => fitView(props.view, screen), [props.view, screen]);
  const [view, setView] = useState(full);
  const wrapper = useRef<ComponentRef<typeof View>>(null);
  const anim = useRef({ scale: new Animated.Value(1), dx: new Animated.Value(0), dy: new Animated.Value(0) }).current;
  const latest = useRef({ view, full, props });
  latest.current = { view, full, props };

  const responder = useMemo(() => {
    let origin = { x: 0, y: 0 }; // where the plan is on the screen
    let from: Touch[] = [];
    let now: Transform = still;
    let travelled = false;
    const touches = (e: GestureResponderEvent): Touch[] => e.nativeEvent.touches.slice(0, 2).map((t) => ({ x: t.pageX - origin.x, y: t.pageY - origin.y }));
    const show = (t: Transform) => {
      now = t;
      anim.scale.setValue(t.scale);
      anim.dx.setValue(t.dx);
      anim.dy.setValue(t.dy);
    };
    const commit = () => {
      if (now === still) return;
      const next = applyGesture(latest.current.view, now, screen);
      latest.current.view = next;
      setView(next);
      show(still);
    };
    return PanResponder.create({
      onStartShouldSetPanResponder: () => true,
      // A finger that starts on a name button but then moves is dragging the plan.
      onMoveShouldSetPanResponderCapture: (e, g) => e.nativeEvent.touches.length > 1 || Math.hypot(g.dx, g.dy) > 8,
      onPanResponderTerminationRequest: () => false,
      onPanResponderGrant: (e, g) => {
        wrapper.current?.measure((_x, _y, _w, _h, px, py) => (origin = { x: px, y: py }));
        from = touches(e);
        travelled = Math.hypot(g.dx, g.dy) > 8 || from.length > 1;
        show(still);
      },
      onPanResponderMove: (e, g) => {
        const to = touches(e);
        if (to.length !== from.length) {
          // A finger was added or lifted: keep what was done and continue from here.
          commit();
          from = to;
          travelled = true;
          return;
        }
        if (!travelled && Math.hypot(g.dx, g.dy) <= 8) return;
        travelled = true;
        const { view: v, full: f } = latest.current;
        const zoom = f.width / v.width; // 1 = whole plan
        show(gesture(from, to, screen, { min: 0.8 / zoom, max: 30 / zoom }));
      },
      onPanResponderRelease: (e) => {
        if (travelled) return commit();
        const m = toMetres(latest.current.view, screen, { x: e.nativeEvent.pageX - origin.x, y: e.nativeEvent.pageY - origin.y });
        const { plan: p, places: all, onPick } = latest.current.props;
        onPick(placeAt(all, m.x / p.widthM, m.y / p.depthM));
      },
      onPanResponderTerminate: commit,
    });
  }, [screen, anim]);

  useEffect(() => setView(full), [full]);

  const walls = useMemo(() => wallPaths(plan), [plan]);
  const outlines = useMemo(() => places.map((p) => ({ p, d: ringsPath(p.outline, plan.widthM, plan.depthM) })), [places, plan]);
  const runs = useMemo(
    () =>
      props.systems
        .filter((s) => props.visible.has(s.code))
        .map((s) => {
          const mine = plan.elements.filter((e) => e.system === s.code);
          return { ...s, lines: systemPath(mine, plan), points: pointsPath(mine, plan) };
        }),
    [plan, props.systems, props.visible],
  );
  const px = view.width / screen.width; // metres per point: line widths stay the same on screen

  return (
    <View ref={wrapper} collapsable={false} style={{ flex: 1 }} {...responder.panHandlers}>
      <Animated.View style={{ width: screen.width, height: screen.height, transform: [{ translateX: anim.dx }, { translateY: anim.dy }, { scale: anim.scale }] }}>
        <View pointerEvents="none">
          <Svg width={screen.width} height={screen.height} viewBox={`${view.x} ${view.y} ${view.width} ${view.height}`}>
            {outlines.map(({ p, d }) => (
              <Path key={p.id} d={d} fill={props.selected === p.id ? "#93c5fd" : props.fill(p)} stroke={props.selected === p.id ? colors.accent : "#64748b"} strokeWidth={(props.selected === p.id ? 3 : 1.2) * px} />
            ))}
            <Path d={walls.solid} fill="#374151" fillRule="evenodd" />
            <Path d={walls.lines} fill="none" stroke="#6b7280" strokeWidth={px} />
            {runs.map((s) => [
              <Path key={`${s.code}-l`} d={s.lines} fill="none" stroke={s.color} strokeWidth={2 * px} />,
              <Path key={`${s.code}-p`} d={s.points} fill={s.color} />,
            ])}
          </Svg>
        </View>
        {places.map((p) => {
          const at = toScreen(view, screen, { x: p.labelX * plan.widthM, y: p.labelY * plan.depthM });
          const tag = props.tag(p);
          const chosen = props.selected === p.id;
          const tone = tag.tone === "ok" ? colors.ok : tag.tone === "bad" ? colors.bad : tag.tone === "info" ? colors.accent : "#475569";
          return (
            <View key={p.id} style={{ position: "absolute", left: at.x - 70, top: at.y - 16, width: 140, height: 32, alignItems: "center", justifyContent: "center" }} pointerEvents="box-none">
              <Pressable
                testID={tag.testID}
                accessibilityRole="button"
                accessibilityLabel={tag.text}
                onPress={() => props.onPick(p)}
                style={{ backgroundColor: chosen ? colors.accent : "#ffffffee", borderColor: chosen ? colors.accent : tone, borderWidth: 1.5, borderRadius: 999, paddingHorizontal: 9, paddingVertical: 3 }}
              >
                <Text style={{ fontSize: 13, fontWeight: "700", color: chosen ? "#fff" : tone }} numberOfLines={1}>
                  {tag.text}
                </Text>
              </Pressable>
            </View>
          );
        })}
      </Animated.View>
    </View>
  );
}
