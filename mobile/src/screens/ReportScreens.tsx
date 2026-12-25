import { Pressable, RefreshControl, ScrollView, Text, View } from "react-native";
import { useQuery } from "@tanstack/react-query";
import { changeLabel, findingNumbers, findingPlaces, findingsByGroup, formatPercent, formatPoints, formatVisit, groupCountsText, groupHint, groupLabel, groupOrder, unwrap, type ComparisonChange } from "@inspection/shared";
import { useServices } from "../services";
import type { ScreenProps } from "../navigation";
import { ComparisonPanel, Photos, ProgressPanel, ReportHeader } from "../components/ReportParts";
import { FindingBody, GroupFindings, findingStyle } from "../components/FindingGroups";
import { Button, Card, ErrorText, H2, Muted, colors, s } from "../components/ui";
import { DrawingCheckCard } from "../components/DrawingCheckCard";
import { InstalledCard } from "../components/InstalledCard";
import { ScheduleCard } from "../components/ScheduleCard";

export function ReportsScreen({ route, navigation }: ScreenProps<"Reports">) {
  const { auth } = useServices();
  const { projectId } = route.params;
  const reports = useQuery({
    queryKey: ["reports", projectId],
    queryFn: () => unwrap(auth.client.GET("/api/v1/projects/{projectId}/reports", { params: { path: { projectId } } })),
  });
  return (
    <ScrollView style={s.screen} contentContainerStyle={s.content} refreshControl={<RefreshControl refreshing={reports.isFetching} onRefresh={() => void reports.refetch()} />}>
      <ErrorText error={reports.error} />
      {reports.data?.reports.length === 0 && <Muted>No submitted reports yet.</Muted>}
      {reports.data?.reports.map((r) => (
        <Pressable key={r.visitId} onPress={() => navigation.navigate("Report", { projectId, visitId: r.visitId })} testID={`report-${r.floorName}-${r.flatName}-${r.visitDate}`}>
          <Card>
            <H2>
              {r.floorName} / {r.flatName} · {formatVisit(r.visitDate, r.visitNumber)}
            </H2>
            <Muted>
              {r.employee?.name} · {formatPercent(r.progress)} · {r.firstInspection ? "First inspection" : formatPoints(r.changePoints)}
            </Muted>
            <Counts of={r} />
          </Card>
        </Pressable>
      ))}
    </ScrollView>
  );
}

/** "Issues 3 · Deadlines 1 · Uncertain 2 (1 rejected)" */
const Counts = ({ of }: { of: { groups: Parameters<typeof groupCountsText>[0]; rejectedFindings: number } }) => (
  <Text testID="row-groups" style={s.text}>
    {groupCountsText(of.groups)}
    {of.rejectedFindings > 0 ? ` (${of.rejectedFindings} rejected)` : ""}
  </Text>
);

export function ReportScreen({ route, navigation }: ScreenProps<"Report">) {
  const { auth } = useServices();
  const { projectId, visitId } = route.params;
  const report = useQuery({
    queryKey: ["report", projectId, visitId],
    queryFn: () => unwrap(auth.client.GET("/api/v1/projects/{projectId}/reports/{visitId}", { params: { path: { projectId, visitId } } })),
    staleTime: Infinity,
  });
  if (report.isPending) return <Muted>Loading…</Muted>;
  if (report.isError) return <ErrorText error={report.error} />;
  const doc = report.data;
  const numbers = findingNumbers(doc);
  const places = findingPlaces(doc);
  const findings = findingsByGroup(doc);
  return (
    <ScrollView style={s.screen} contentContainerStyle={s.content}>
      <ReportHeader doc={doc} />
      <Photos doc={doc} projectId={projectId} />
      {groupOrder.map((g) => (
        <Card key={g} testID={`group-${g}`}>
          <H2>
            {groupLabel[g]} ({findings[g].length})
          </H2>
          <Muted>{findings[g].length === 0 ? "None." : groupHint[g]}</Muted>
          <GroupFindings
            doc={doc}
            group={g}
            row={(f) => (
              <View key={f.id} style={findingStyle(f)}>
                <FindingBody doc={doc} f={f} n={numbers.get(f.id)} />
              </View>
            )}
          />
        </Card>
      ))}
      {doc.drawingCheck && <DrawingCheckCard check={doc.drawingCheck} places={places} />}
      {doc.schedule && <ScheduleCard schedule={doc.schedule} places={places} />}
      {doc.installed && <InstalledCard list={doc.installed} photos={doc.photos} />}
      <ProgressPanel doc={doc} />
      <ComparisonPanel doc={doc} projectId={projectId} />
      <Button title={`${doc.floor.name} / ${doc.flat.name}: progress over time`} onPress={() => navigation.navigate("FlatHistory", { projectId, flatId: doc.flat.id })} />
    </ScrollView>
  );
}

export function FlatHistoryScreen({ route, navigation }: ScreenProps<"FlatHistory">) {
  const { auth } = useServices();
  const { projectId, flatId } = route.params;
  const history = useQuery({
    queryKey: ["flat-history", projectId, flatId],
    queryFn: () => unwrap(auth.client.GET("/api/v1/projects/{projectId}/flats/{flatId}/history", { params: { path: { projectId, flatId } } })),
  });
  if (history.isPending) return <Muted>Loading…</Muted>;
  if (history.isError) return <ErrorText error={history.error} />;
  const h = history.data;
  return (
    <ScrollView style={s.screen} contentContainerStyle={s.content}>
      <Text style={s.h1}>
        {h.floorName} / Flat {h.flatName}
      </Text>
      {h.visits.map((v) => (
        <Pressable key={v.visitId} onPress={() => navigation.navigate("Report", { projectId, visitId: v.visitId })}>
          <Card>
            <H2>
              {formatVisit(v.visitDate, v.visitNumber)} · {formatPercent(v.progress)}
            </H2>
            <View style={{ height: 8, backgroundColor: colors.border, borderRadius: 4 }}>
              <View style={{ width: `${Math.max(0, Math.min(100, v.progress))}%`, height: 8, backgroundColor: colors.accent, borderRadius: 4 }} />
            </View>
            <Counts of={v} />
            {v.comparedWith ? (
              <>
                <Muted>Change {formatPoints(v.changePoints)} · done since: {v.stagesDoneSince.join(", ") || "none"}</Muted>
                <Muted>
                  Defects compared with previous:{" "}
                  {Object.entries(v.findingChanges)
                    .map(([k, n]) => `${n} ${changeLabel[k as ComparisonChange].toLowerCase()}`)
                    .join(", ") || "none"}
                </Muted>
              </>
            ) : (
              <Muted>First inspection</Muted>
            )}
          </Card>
        </Pressable>
      ))}
    </ScrollView>
  );
}
