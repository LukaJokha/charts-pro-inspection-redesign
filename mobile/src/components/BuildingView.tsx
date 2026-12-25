import { Pressable, Text, View } from "react-native";
import { useQuery } from "@tanstack/react-query";
import { floorBarHeights, unwrap } from "@inspection/shared";
import { useServices } from "../services";
import { ErrorText, Muted, colors } from "./ui";

/** Drawing data stays available while the tablet is on the GoPro's Wi-Fi, which has no internet. */
const KEEP = 24 * 60 * 60 * 1000;

export function useBuilding(projectId: string) {
  const { auth } = useServices();
  return useQuery({
    queryKey: ["building", projectId],
    queryFn: () => unwrap(auth.client.GET("/api/v1/projects/{projectId}/building", { params: { path: { projectId } } })),
    gcTime: KEEP,
  });
}

export function useFloorPlan(projectId: string, floorId: string, revision: number | null | undefined) {
  const { auth } = useServices();
  return useQuery({
    queryKey: ["plan", projectId, floorId, revision],
    queryFn: () => unwrap(auth.client.GET("/api/v1/projects/{projectId}/floors/{floorId}/plan", { params: { path: { projectId, floorId } } })),
    enabled: !!revision,
    staleTime: KEEP, // the plan of a published revision does not change
    gcTime: KEEP,
  });
}

/** The building from the side: floors stacked by their real heights, the highest on top. Tap one to open its plan. */
export function BuildingView({ projectId, onPick }: { projectId: string; onPick: (floorId: string, floorName: string) => void }) {
  const building = useBuilding(projectId);
  if (!building.data) return building.error ? <ErrorText error={building.error} /> : <Muted>Loading the building…</Muted>;
  const floors = building.data.floors;
  const heights = floorBarHeights(floors.map((f) => f.height), 17, 52);
  return (
    <View style={{ borderWidth: 2, borderColor: "#475569", borderRadius: 6, overflow: "hidden" }} testID="building">
      {floors
        .map((f, i) => ({ f, height: heights[i] }))
        .reverse()
        .map(({ f, height }, row) => {
          const today = f.flats.filter((x) => x.visitToday).length;
          return (
            <Pressable
              key={f.id}
              testID={`floor-${f.name}`}
              accessibilityRole="button"
              onPress={() => onPick(f.id, f.name)}
              style={({ pressed }) => ({
                height,
                flexDirection: "row",
                alignItems: "center",
                justifyContent: "space-between",
                paddingHorizontal: 14,
                borderTopWidth: row === 0 ? 0 : 2,
                borderColor: "#475569",
                backgroundColor: pressed ? "#dbeafe" : f.flats.length === 0 ? "#f1f5f9" : colors.card,
              })}
            >
              <Text style={{ fontSize: 17, fontWeight: "700", color: colors.text }}>{f.name}</Text>
              <Text style={{ color: colors.muted }}>
                {f.flats.length === 0 ? "no flats" : `${f.flats.length} flats`}
                {today ? ` · ${today} visited today` : ""}
              </Text>
            </Pressable>
          );
        })}
    </View>
  );
}
