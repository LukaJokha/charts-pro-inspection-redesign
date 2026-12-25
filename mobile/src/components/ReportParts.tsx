import { Text, View } from "react-native";
import {
  changeCountsText, changesByGroup, changeStateLabel, changeStates, countFindings, formatDate, formatPercent, formatPoints, formatVisit, groupCountsText, groupLabel, groupOrder, marksOn, photoName,
  photoStatusLabel, stageStatusLabel, type GroupChange, type Schemas,
} from "@inspection/shared";
import { Badge, Button, Card, H2, Muted, Row, colors, s } from "./ui";
import { PhotoWithCircles, type Mark } from "./PhotoWithCircles";

type Doc = Schemas["ReportDocument"];

export function ReportHeader({ doc }: { doc: Doc }) {
  return (
    <Card>
      <Text style={s.h1} testID="report-location">
        {doc.floor.name} / Flat {doc.flat.name}
      </Text>
      <Muted>
        Visit of {formatVisit(doc.visitDate, doc.visitNumber)}
        {doc.submittedBy ? ` · submitted by ${doc.submittedBy.name}` : ""}
      </Muted>
      {(doc.findings.length > 0 || doc.status === "Submitted") && (
        <Text testID="group-counts" style={[s.text, { fontWeight: "600" }]}>
          {groupCountsText(countFindings(doc))}
        </Text>
      )}
      <Row>
        <Badge testID="report-status" text={doc.status === "Submitted" ? "Submitted (final)" : "Draft"} tone={doc.status === "Submitted" ? "ok" : "warn"} />
        {doc.ai.demo && <Badge text="Demo AI" />}
      </Row>
      <Muted>{doc.ai.notice}</Muted>
    </Card>
  );
}

export function Photos(props: { doc: Doc; projectId: string; selectedId?: string | null; onSelect?: (id: string) => void; showStatus?: boolean; actions?: (p: Schemas["ReportPhoto"]) => React.ReactNode }) {
  return (
    <View style={{ gap: 12 }}>
      {props.doc.photos.map((photo) => {
        // Late work the model did not locate has no circle: its place is on the floor plan only.
        const marks: Mark[] = marksOn(props.doc, photo.id).map(({ finding: f, n, ellipse }) => ({ id: f.id, n, ellipse, uncertain: f.uncertain, rejected: f.decision === "Rejected" }));
        return (
          <Card key={photo.id}>
            <PhotoWithCircles projectId={props.projectId} photo={photo} marks={marks} selectedId={props.selectedId} onSelect={props.onSelect} />
            <Muted>
              {photo.room ? `${photo.room.name} · ` : ""}
              {photoName(props.doc, photo.id)} · {photo.cameraModel ?? "camera"}
            </Muted>
            {props.showStatus && (
              <Text testID="photo-status" style={{ fontWeight: "600", color: photo.status === "Failed" ? colors.bad : photo.status === "Done" || photo.status === "NoIssuesFound" ? colors.ok : colors.warn }}>
                {photoStatusLabel[photo.status]}
                {photo.statusReason ? ` — ${photo.statusReason}` : ""}
              </Text>
            )}
            {props.actions?.(photo)}
          </Card>
        );
      })}
    </View>
  );
}

export function ProgressPanel({ doc }: { doc: Doc }) {
  const p = doc.progress;
  return (
    <Card testID="progress-panel">
      <Row style={{ justifyContent: "space-between" }}>
        <H2>AI progress estimate</H2>
        <Text style={{ fontSize: 22, fontWeight: "700" }} testID="progress-percent">
          {p.ready ? formatPercent(p.percent) : "—"}
        </Text>
      </Row>
      <Muted>Read-only: this is the AI's estimate.</Muted>
      {p.stages.map((st) => (
        <View key={st.stageId} style={{ borderTopWidth: 1, borderTopColor: colors.border, paddingTop: 6 }} testID={`stage-${st.name}`}>
          <Row style={{ justifyContent: "space-between" }}>
            <Text style={s.text}>{st.name}</Text>
            <Text style={{ fontWeight: "600", color: st.status === "Done" ? colors.ok : st.status === "InProgress" ? colors.warn : colors.muted }}>
              {stageStatusLabel[st.status as keyof typeof stageStatusLabel] ?? st.status}
            </Text>
          </Row>
          {st.label && <Muted>{st.label}</Muted>}
          {st.reason && <Muted>{st.reason}</Muted>}
        </View>
      ))}
    </Card>
  );
}

export function ComparisonPanel({ doc, projectId, onDefect }: { doc: Doc; projectId: string; onDefect?: (defectId: string, close: boolean) => void }) {
  const c = doc.comparison;
  const changes = changesByGroup(doc);
  return (
    <Card testID="comparison-panel">
      <H2>Comparison with the previous visit</H2>
      {c.notSubmittedNotices.map((n) => (
        <Text key={n} style={{ color: colors.warn }}>
          {n}
        </Text>
      ))}
      {c.message && <Text style={c.kind === "Failed" ? s.error : s.text}>{c.message}</Text>}
      {c.kind === "Compared" && (
        <>
          <Text style={{ fontSize: 18, fontWeight: "600" }} testID="progress-change">
            {formatPercent(c.previousPercent)} → {formatPercent(c.currentPercent)} ({formatPoints(c.changePoints)})
          </Text>
          <Muted>Done since {formatVisit(c.baseVisitDate, c.baseVisitNumber)}: {c.stagesDoneSince.join(", ") || "none"}</Muted>
          <Muted>Still remaining: {c.stagesRemaining.join(", ") || "none"}</Muted>
          {groupOrder.every((g) => changes[g].length === 0) && <Muted>No findings on either visit.</Muted>}
          {groupOrder
            .filter((g) => changes[g].length > 0)
            .map((g) => (
              <View key={g} style={{ gap: 8, marginTop: 8 }}>
                <Text style={[s.text, { fontWeight: "700" }]}>{groupLabel[g]}</Text>
                <Muted testID={`changes-${g}`}>{changeCountsText(changes[g])}</Muted>
                {changeStates.map((state) => {
                  const list = changes[g].filter((x) => x.state === state);
                  return (
                    list.length > 0 && (
                      <View key={state} style={{ gap: 8 }}>
                        <Text style={[s.muted, { fontWeight: "600" }]}>{changeStateLabel[state]}</Text>
                        {list.map((x) => (
                          <ChangeRow key={x.key} change={x} doc={doc} projectId={projectId} onDefect={onDefect} />
                        ))}
                      </View>
                    )
                  );
                })}
              </View>
            ))}
        </>
      )}
    </Card>
  );
}

/** One thing that is new, still open or resolved. Defects show the photos of both visits. */
function ChangeRow({ change, doc, projectId, onDefect }: { change: GroupChange; doc: Doc; projectId: string; onDefect?: (defectId: string, close: boolean) => void }) {
  const c = doc.comparison;
  const item = change.defect;
  return (
    <View style={{ borderTopWidth: 1, borderTopColor: colors.border, paddingTop: 8, gap: 6 }} testID="comparison-item">
      <Row>
        <Badge text={change.text} tone={change.tone} />
        <Text style={[s.h2, { flexShrink: 1 }]}>{change.title}</Text>
        {change.room && <Muted>{change.room}</Muted>}
        {change.rejected && <Badge text="Rejected" />}
      </Row>
      {item?.openSince && (
        <>
          <Muted>
            {item.closed ? "Closed: fixed." : `Open since ${formatDate(item.openSince)}.`}
            {!item.closed && item.change === "Gone" ? " The AI does not see it any more. It stays open until somebody closes it." : ""}
          </Muted>
          {onDefect && item.defectId && (
            <Row>
              <Button testID={`${item.closed ? "reopen" : "close"}-${item.previous?.title}`} title={item.closed ? "Open again" : "Fixed, close it"} kind={item.closed ? "default" : "ok"} onPress={() => onDefect(item.defectId!, !item.closed)} />
            </Row>
          )}
        </>
      )}
      {item && (
        <Row style={{ flexWrap: "nowrap", alignItems: "flex-start" }}>
          {[item.previous, item.current].map((side, k) => (
            <View key={k} style={{ flex: 1, gap: 4 }}>
              <Muted>{k === 0 ? (side?.seenOn && side.seenOn !== c.baseVisitDate ? `Last seen (${formatDate(side.seenOn)})` : `Previous (${formatVisit(c.baseVisitDate, c.baseVisitNumber)})`) : `This visit (${formatVisit(doc.visitDate, doc.visitNumber)})`}</Muted>
              {side ? (
                <PhotoWithCircles projectId={projectId} photo={{ id: side.photoId, previewWidth: 1600, previewHeight: 1200 }} marks={[{ id: side.findingId, n: "", ellipse: side.ellipse, uncertain: side.uncertain }]} />
              ) : (
                <Muted>{k === 1 && item.change === "NotPhotographed" ? "Not photographed on this visit" : k === 1 && item.change === "StillVisible" ? "Still visible (no new finding)" : "Not present"}</Muted>
              )}
            </View>
          ))}
        </Row>
      )}
    </View>
  );
}
