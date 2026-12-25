import { useState } from "react";
import { Alert, RefreshControl, ScrollView, Text, TextInput, View } from "react-native";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { countIn, decideWords, findingNumbers, findingPlaces, findingsByGroup, groupHint, groupLabel, groupOf, unwrap, type FindingGroup, type ReportFinding, type Schemas } from "@inspection/shared";
import { useServices } from "../services";
import type { ScreenProps } from "../navigation";
import { ComparisonPanel, Photos, ProgressPanel, ReportHeader } from "../components/ReportParts";
import { FindingBody, GroupFindings, GroupTabs, findingStyle } from "../components/FindingGroups";
import { DrawingCheckCard } from "../components/DrawingCheckCard";
import { InstalledCard } from "../components/InstalledCard";
import { ScheduleCard } from "../components/ScheduleCard";
import { Button, Card, ErrorText, H2, Muted, Row, colors, s } from "../components/ui";

const busy = (p: Schemas["ReportPhoto"]) => p.status === "Waiting" || p.status === "Analyzing";

/** UC-07 to UC-10 and UC-12 on the phone: approve or reject group by group, Approve all, progress, comparison, submit. */
export function ReviewScreen({ route, navigation }: ScreenProps<"Review">) {
  const { auth } = useServices();
  const api = auth.client;
  const { projectId, visitId } = route.params;
  const qc = useQueryClient();
  const key = ["review", projectId, visitId];
  const path = { projectId, visitId };
  const [selected, setSelected] = useState<string | null>(null);
  const [rejecting, setRejecting] = useState<string | null>(null);
  const [comment, setComment] = useState("");
  const [group, setGroup] = useState<FindingGroup>("Issue");

  const review = useQuery({
    queryKey: key,
    queryFn: () => unwrap(api.GET("/api/v1/projects/{projectId}/visits/{visitId}/review", { params: { path } })),
    refetchInterval: (q) => {
      const d = q.state.data;
      return d && (d.report.photos.some(busy) || d.review.comparisonState === "Pending") ? 3_000 : false;
    },
  });
  const refresh = () => qc.invalidateQueries({ queryKey: key });

  const decide = useMutation({
    mutationFn: (v: { id: string; approve: boolean; comment?: string }) =>
      v.approve
        ? unwrap(api.POST("/api/v1/projects/{projectId}/findings/{findingId}/approve", { params: { path: { projectId, findingId: v.id } } }))
        : unwrap(api.POST("/api/v1/projects/{projectId}/findings/{findingId}/reject", { params: { path: { projectId, findingId: v.id } }, body: { comment: v.comment || null } })),
    onSuccess: (_, { id }) => {
      // The next finding's form may be open already while this one was being saved.
      setRejecting((r) => (r === id ? null : r));
      refresh();
    },
  });
  const photoAction = useMutation({
    mutationFn: (v: { photoId: string; retry: boolean }) =>
      v.retry
        ? unwrap(api.POST("/api/v1/projects/{projectId}/photos/{photoId}/retry", { params: { path: { projectId, photoId: v.photoId } } }))
        : unwrap(api.POST("/api/v1/projects/{projectId}/photos/{photoId}/dismiss", { params: { path: { projectId, photoId: v.photoId } } })),
    onSuccess: refresh,
  });
  const [actionError, setActionError] = useState<unknown>(null);

  const approveAll = async (missing: number) => {
    setActionError(null);
    try {
      const preview = await unwrap(api.GET("/api/v1/projects/{projectId}/visits/{visitId}/approve-all", { params: { path, query: { group } } }));
      Alert.alert(
        `Approve all ${groupLabel[group]}?`,
        `${preview.toApprove} finding(s) still waiting in ${groupLabel[group]} will be approved. The other groups do not change.` +
          (missing ? `\n${missing} of them say that something planned is missing. Approving means: it is really missing.` : "") +
          (preview.alreadyRejected ? `\n${preview.alreadyRejected} rejected finding(s) stay rejected.` : ""),
        [
          { text: "Cancel", style: "cancel" },
          {
            text: `Approve ${preview.toApprove}`,
            onPress: async () => {
              try {
                await unwrap(api.POST("/api/v1/projects/{projectId}/visits/{visitId}/approve-all", { params: { path }, body: { group: preview.group, expectedCount: preview.toApprove } }));
              } catch (e) {
                setActionError(e);
              }
              refresh();
            },
          },
        ],
      );
    } catch (e) {
      setActionError(e);
    }
  };

  const submit = () =>
    Alert.alert("Submit this report?", "The report is saved exactly as it is now and nobody can change it afterwards.", [
      { text: "Cancel", style: "cancel" },
      {
        text: "Submit (final)",
        onPress: async () => {
          try {
            await unwrap(api.POST("/api/v1/projects/{projectId}/visits/{visitId}/submit", { params: { path } }));
            qc.invalidateQueries({ queryKey: ["drafts", projectId] });
            qc.invalidateQueries({ queryKey: ["reports", projectId] });
            navigation.replace("Report", { projectId, visitId });
          } catch (e) {
            setActionError(e);
            refresh();
          }
        },
      },
    ]);

  if (review.isPending) return <Muted>Loading…</Muted>;
  if (review.isError)
    return (
      <View style={s.content}>
        <ErrorText error={review.error} />
      </View>
    );
  const { report: doc, review: info } = review.data;
  const numbers = findingNumbers(doc);
  const places = findingPlaces(doc);
  const mine = findingsByGroup(doc)[group];

  const row = (f: ReportFinding) => {
    const words = decideWords(f.kind);
    return (
      <View key={f.id} testID={`finding-${f.title}`} style={findingStyle(f)} onTouchStart={() => setSelected(f.id)}>
        <FindingBody doc={doc} f={f} n={numbers.get(f.id)} />
        <Row>
          {f.decision !== "Approved" && <Button testID={`approve-${f.title}`} title={words.approve} kind="ok" onPress={() => decide.mutate({ id: f.id, approve: true })} />}
          {f.decision !== "Rejected" && rejecting !== f.id && (
            <Button
              testID={`reject-${f.title}`}
              title={words.reject}
              onPress={() => {
                setRejecting(f.id);
                setComment("");
              }}
            />
          )}
        </Row>
        {rejecting === f.id && (
          <View style={{ gap: 6 }}>
            <TextInput style={s.input} placeholder={f.kind === "Missing" ? "Where is it? (optional)" : "Why? (optional)"} maxLength={500} value={comment} onChangeText={setComment} />
            <Row>
              <Button testID="confirm-reject" title={f.kind === "Missing" ? "Confirm: it is there" : "Confirm reject"} kind="danger" onPress={() => decide.mutate({ id: f.id, approve: false, comment })} />
              <Button title="Cancel" onPress={() => setRejecting(null)} />
            </Row>
          </View>
        )}
      </View>
    );
  };

  return (
    <ScrollView style={s.screen} contentContainerStyle={s.content} refreshControl={<RefreshControl refreshing={review.isFetching} onRefresh={refresh} />}>
      <ReportHeader doc={doc} />
      {doc.photos.some(busy) && <Text style={{ color: colors.warn }}>The AI is analyzing the photos. This screen updates by itself.</Text>}
      <ErrorText error={actionError ?? decide.error ?? photoAction.error} />
      <Photos
        doc={doc}
        projectId={projectId}
        selectedId={selected}
        onSelect={(id) => {
          // A tap on a circle opens the group its finding is in.
          setSelected(id);
          const f = doc.findings.find((x) => x.id === id);
          if (f) setGroup(groupOf(f));
        }}
        showStatus
        actions={(p) =>
          p.status === "Failed" ? (
            <Row>
              <Button title="Retry analysis" onPress={() => photoAction.mutate({ photoId: p.id, retry: true })} />
              <Button title="Dismiss" kind="danger" onPress={() => photoAction.mutate({ photoId: p.id, retry: false })} />
            </Row>
          ) : null
        }
      />
      <Card testID="findings">
        <GroupTabs groups={info.groups} waiting={info.waiting} value={group} onChange={setGroup} />
        <Muted>{groupHint[group]}</Muted>
        {group !== "Uncertain" && (
          <Row>
            <Button testID="approve-all" title={`Approve all ${groupLabel[group]}`} disabled={countIn(info.waiting, group) === 0} onPress={() => void approveAll(mine.filter((f) => f.kind === "Missing" && f.decision === "Pending").length)} />
          </Row>
        )}
        {mine.length === 0 && !doc.photos.some(busy) && <Muted testID="group-empty">{doc.findings.length === 0 ? "The AI found no visible issues." : "Nothing here."}</Muted>}
        <GroupFindings doc={doc} group={group} row={row} />
      </Card>
      {!doc.photos.some(busy) && info.secondReviewState === "Pending" && <Text style={{ color: colors.warn }}>The AI is taking a second look at its findings. Some may disappear or be joined.</Text>}
      {doc.drawingCheck && <DrawingCheckCard check={doc.drawingCheck} places={places} />}
      {doc.schedule && <ScheduleCard schedule={doc.schedule} places={places} />}
      {doc.installed && <InstalledCard list={doc.installed} photos={doc.photos} />}
      <ProgressPanel doc={doc} />
      <ComparisonPanel
        doc={doc}
        projectId={projectId}
        onDefect={(id, close) => {
          setActionError(null);
          const p = { projectId, defectId: id };
          (close
            ? unwrap(api.POST("/api/v1/projects/{projectId}/defects/{defectId}/close", { params: { path: p }, body: { comment: null, visitId } }))
            : unwrap(api.POST("/api/v1/projects/{projectId}/defects/{defectId}/reopen", { params: { path: p } }))
          ).then(refresh, setActionError);
        }}
      />
      {doc.comparison.kind === "Failed" && (
        <Button title="Retry comparison" onPress={() => unwrap(api.POST("/api/v1/projects/{projectId}/visits/{visitId}/comparison/retry", { params: { path } })).then(refresh, setActionError)} />
      )}
      <Card>
        <H2>Submit report</H2>
        {info.blockers.map((b) => (
          <Text key={b} style={{ color: colors.warn }}>
            • {b}
          </Text>
        ))}
        <Button testID="submit" title="Submit report" kind="primary" disabled={!info.canSubmit} onPress={submit} />
      </Card>
    </ScrollView>
  );
}
