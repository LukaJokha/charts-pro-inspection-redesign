import { Alert, Image, ScrollView, Text, View } from "react-native";
import { formatBytes } from "@inspection/shared";
import { statusLabel } from "../core/uploadQueue";
import { useQueueItems, useServices } from "../services";
import { Button, Card, Muted, Row, colors, s } from "../components/ui";

/** Every photo still on the phone (or uploaded in the last day) with its upload status. */
export function UploadsScreen() {
  const { queue } = useServices();
  const items = useQueueItems();
  const visible = [...items].reverse();
  return (
    <ScrollView style={s.screen} contentContainerStyle={s.content}>
      <Muted>Photos upload one by one over the phone's normal connection. Without a connection they wait here, also after the app is closed, and upload by themselves when it returns.</Muted>
      {visible.length === 0 && <Muted>No photos on this phone.</Muted>}
      {visible.map((i) => (
        <Card key={i.id} testID={`upload-${i.goProFileName}`}>
          <Row style={{ alignItems: "flex-start", flexWrap: "nowrap" }}>
            {i.localPath ? <Image source={{ uri: i.localPath }} style={{ width: 72, height: 54, borderRadius: 4, backgroundColor: "#ddd" }} /> : null}
            <View style={{ flex: 1, gap: 2 }}>
              <Text style={[s.text, { fontWeight: "600" }]}>
                {i.floorName} / {i.flatName}
                {i.roomName ? ` / ${i.roomName}` : ""}
              </Text>
              <Muted>
                {i.goProFileName} · {formatBytes(i.sizeBytes)}
              </Muted>
              <Text testID="upload-status" style={{ fontWeight: "600", color: i.status === "failed" ? colors.bad : i.status === "uploaded" ? colors.ok : colors.warn }}>
                {statusLabel[i.status]}
                {i.duplicate ? " (already on the server)" : ""}
              </Text>
              {i.status === "uploaded" && i.localPath && <Muted>Local cleanup pending</Muted>}
              {i.error && i.status !== "uploaded" ? <Muted>{i.error}</Muted> : null}
              <Muted>SHA-256 {i.sha256.slice(0, 16)}…</Muted>
            </View>
          </Row>
          {i.status === "captured" && (
            <Row>
              <Button testID="release" title="Upload" kind="primary" onPress={() => queue.release([i.id])} />
            </Row>
          )}
          {i.status === "failed" && (
            <Row>
              <Button title="Retry" kind="primary" onPress={() => queue.retry(i.id)} />
              <Button
                title="Delete from phone"
                kind="danger"
                onPress={() =>
                  Alert.alert("Delete this photo from the phone?", "It stays on the GoPro's card.", [
                    { text: "Cancel", style: "cancel" },
                    { text: "Delete", style: "destructive", onPress: () => queue.remove(i.id) },
                  ])
                }
              />
            </Row>
          )}
        </Card>
      ))}
    </ScrollView>
  );
}
