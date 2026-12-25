import { useLayoutEffect } from "react";
import { Pressable, RefreshControl, ScrollView, Text, View } from "react-native";
import { useQuery } from "@tanstack/react-query";
import { formatVisit, openText, unwrap } from "@inspection/shared";
import { useQueueItems, useServices } from "../services";
import type { ScreenProps } from "../navigation";
import { BuildingView } from "../components/BuildingView";
import { Badge, Button, Card, ErrorText, H2, Muted, Row, colors, s } from "../components/ui";

export function ProjectsScreen({ navigation }: ScreenProps<"Projects">) {
  const { auth } = useServices();
  const projects = useQuery({ queryKey: ["projects"], queryFn: () => unwrap(auth.client.GET("/api/v1/projects")) });
  useLayoutEffect(() => {
    navigation.setOptions({ headerRight: () => <Button title="Sign out" onPress={() => auth.signOut()} style={{ minHeight: 32, paddingVertical: 4 }} /> });
  }, [navigation, auth]);
  return (
    <ScrollView style={s.screen} contentContainerStyle={s.content} refreshControl={<RefreshControl refreshing={projects.isFetching} onRefresh={() => void projects.refetch()} />}>
      <UploadBanner onPress={() => navigation.navigate("Uploads")} />
      <ErrorText error={projects.error} />
      {projects.data?.length === 0 && <Muted>You are not assigned to any project yet.</Muted>}
      {projects.data?.map((p) => (
        <Pressable key={p.id} testID={`project-${p.name}`} onPress={() => navigation.navigate("Project", { projectId: p.id, name: p.name })}>
          <Card>
            <H2>{p.name}</H2>
            <Muted>
              {p.floorCount} floors · {p.flatCount} flats · {p.stageCount} stages
            </Muted>
            <Badge text={p.myRole} />
          </Card>
        </Pressable>
      ))}
    </ScrollView>
  );
}

/** Shows how many photos are still on the phone; tapping opens the upload list. */
export function UploadBanner({ onPress }: { onPress: () => void }) {
  const items = useQueueItems();
  const pending = items.filter((i) => i.status !== "uploaded").length;
  const captured = items.filter(i => i.status === "captured").length;
  const failed = items.filter((i) => i.status === "failed").length;
  if (pending === 0) return null;
  return (
    <Pressable onPress={onPress} testID="upload-banner">
      <Card style={{ backgroundColor: failed ? colors.badBg : colors.warnBg }}>
        <Text style={{ fontWeight: "600", color: failed ? colors.bad : colors.warn }}>
          {pending} photo(s) on this phone not uploaded yet{captured ? `, ${captured} awaiting confirmation` : ""}{failed ? `, ${failed} failed` : ""}. Tap to see them.
        </Text>
      </Card>
    </Pressable>
  );
}

export function ProjectScreen({ route, navigation }: ScreenProps<"Project">) {
  const { auth } = useServices();
  const { projectId } = route.params;
  const project = useQuery({
    queryKey: ["project", projectId],
    queryFn: () => unwrap(auth.client.GET("/api/v1/projects/{projectId}", { params: { path: { projectId } } })),
  });
  const isEmployee = project.data?.myRole === "Employee";
  const drafts = useQuery({
    queryKey: ["drafts", projectId],
    queryFn: () => unwrap(auth.client.GET("/api/v1/projects/{projectId}/visits/drafts", { params: { path: { projectId } } })),
    enabled: isEmployee,
    refetchInterval: 5_000,
  });

  return (
    <ScrollView
      style={s.screen}
      contentContainerStyle={s.content}
      refreshControl={<RefreshControl refreshing={project.isFetching} onRefresh={() => void Promise.all([project.refetch(), drafts.refetch()])} />}
    >
      <UploadBanner onPress={() => navigation.navigate("Uploads")} />
      <ErrorText error={project.error ?? drafts.error} />
      {isEmployee && project.data && (
        <Card>
          <H2>Take photos with the GoPro</H2>
          {!project.data.photosAllowed && (
            <Text testID="schedule-not-ready" style={[s.text, { color: colors.warn, fontWeight: "600" }]}>
              Schedule not ready yet. The supervisor has to publish the work schedule before photos can be taken. Pull down to check again.
            </Text>
          )}
          {project.data.photosAllowed && <Muted>{project.data.drawingRevision ? "Tap the floor you are on." : "Choose the floor and flat first."}</Muted>}
          {!!project.data.drawingRevision && project.data.photosAllowed && <BuildingView projectId={projectId} onPick={(floorId, floorName) => navigation.navigate("FloorPlan", { projectId, floorId, floorName })} />}
          {!project.data.drawingRevision && project.data.floors.map((floor) => (
            <View key={floor.id} style={{ gap: 6 }}>
              <Text style={[s.text, { fontWeight: "600" }]}>{floor.name}</Text>
              <Row>
                {floor.flats.map((flat) => (
                  <Button
                    key={flat.id}
                    testID={`flat-${floor.name}-${flat.name}`}
                    title={flat.name}
                    onPress={() =>
                      navigation.navigate("Camera", {
                        location: { projectId, floorId: floor.id, floorName: floor.name, flatId: flat.id, flatName: flat.name },
                      })
                    }
                  />
                ))}
                {floor.flats.length === 0 && <Muted>No flats.</Muted>}
              </Row>
            </View>
          ))}
        </Card>
      )}
      {isEmployee && (
        <Card>
          <H2>Drafts to review</H2>
          {drafts.data?.length === 0 && <Muted>No draft reports.</Muted>}
          {drafts.data?.map((d) => (
            <Pressable key={d.visitId} testID={`draft-${d.floorName}-${d.flatName}`} onPress={() => navigation.navigate("Review", { projectId, visitId: d.visitId })}>
              <View style={{ borderTopWidth: 1, borderTopColor: colors.border, paddingVertical: 8 }}>
                <Text style={[s.text, { fontWeight: "600" }]}>
                  {d.floorName} / {d.flatName} · {formatVisit(d.visitDate, d.visitNumber)}
                </Text>
                <Muted>
                  {d.photoCount} photo(s){d.photosInProgress ? `, ${d.photosInProgress} analyzing` : ""}
                  {d.photosFailed ? `, ${d.photosFailed} failed` : ""} · {openText(d.waiting) || "no findings"} to review
                </Muted>
              </View>
            </Pressable>
          ))}
        </Card>
      )}
      <Button testID="open-reports" title="Submitted reports" onPress={() => navigation.navigate("Reports", { projectId })} />
      {project.data && !isEmployee && <Muted>Supervisors set up projects in the web app. Reports can be viewed here.</Muted>}
    </ScrollView>
  );
}
