import { useEffect, useState } from "react";
import { ActivityIndicator, Alert, Image, Pressable, ScrollView, Text, View } from "react-native";
import { CaptureSession, locationText } from "../core/captureSession";
import { stepLabel } from "../core/goproController";
import { FakeGoProCamera } from "../gopro/FakeGoProCamera";
import { LivePreview } from "../components/LivePreview";
import { useController, useQueueItems, useServices } from "../services";
import type { ScreenProps } from "../navigation";
import { Badge, Button, Card, H2, Muted, Row, colors, s } from "../components/ui";

/**
 * UC-14 and UC-05: pair and connect the GoPro, take photos for the chosen floor
 * and flat, download them straight from the camera into private storage, and
 * release them for upload with "Done".
 */
export function CameraScreen({ route, navigation }: ScreenProps<"Camera">) {
  const { location } = route.params;
  const { controller, camera, files, queue, session } = useServices();
  const state = useController();
  const items = useQueueItems();
  const canChangeRoom = navigation.getState().routes.some((r) => r.name === "FlatRooms");
  const [busy, setBusy] = useState<string | null>(null);
  const [, force] = useState(0);
  const current = session.current;
  const otherSession = current && current.location.flatId !== location.flatId ? current : null;

  // Another room of the same flat was tapped on the plan while the camera stays connected.
  const roomId = location.roomId;
  useEffect(() => {
    if (!current || current.location.flatId !== location.flatId || current.location.roomId === roomId) return;
    current
      .setRoom(location, controller.state.phase === "connected")
      .catch((e) => controller.report(e))
      .finally(() => force((n) => n + 1));
  }, [current, location, roomId, controller]);
  // What photos are really filed under, which is what the banner must show.
  const filed = current && !otherSession ? current.location : location;

  const startSession = async () => {
    if (!controller.state.paired) return;
    const s = new CaptureSession(camera, files, queue, location, controller.state.paired);
    await s.start();
    session.current = s;
    force((n) => n + 1);
  };

  const connect = async () => {
    setBusy("connect");
    try {
      if (await controller.connect()) {
        if (current && !otherSession && controller.state.paired?.serial === current.cameraInfo.serial) await current.sync();
        else await startSession();
      }
    } catch (e) {
      controller.report(e);
      // Connected but the card could not be read: without a session the screen has no controls, so start over.
      if (!session.current) await controller.disconnect();
    } finally {
      setBusy(null);
    }
  };

  const finish = async (active: CaptureSession, skipCheck = false) => {
    setBusy("done");
    try {
      await active.done(skipCheck);
      session.current = null;
      await controller.disconnect();
      if (active === otherSession) force(n => n + 1);
      else navigation.replace("Uploads");
    } catch (error) {
      controller.report(error);
      if (!skipCheck) Alert.alert("Could not verify all photos", "Retry the camera check, or upload only saved photos. Uncopied photos will remain on the camera.", [
        { text: "Cancel", style: "cancel" },
        { text: "Retry", onPress: () => void finish(active) },
        { text: "Saved only", onPress: () => void finish(active, true) },
      ]);
    } finally {
      setBusy(null);
    }
  };

  // Polling every few seconds picks up photos taken with the GoPro's own button.
  useEffect(() => {
    if (state.phase !== "connected") return;
    const t = setInterval(() => {
      const s = session.current;
      if (!s || s.location.flatId !== location.flatId) return;
      s.sync().catch((e) => controller.report(e));
    }, 3_000);
    return () => clearInterval(t);
  }, [state.phase, session, location.flatId, controller]);

  const sessionItems = current && !otherSession ? items.filter((i) => current.itemIds.includes(i.id)) : [];

  return (
    <View style={s.screen}>
      <View style={{ backgroundColor: "#111827", paddingHorizontal: 16, paddingVertical: 10 }} testID="location-banner">
        <Text style={{ color: "#fff", fontSize: 18, fontWeight: "700" }}>
          {locationText(filed)}
        </Text>
        <Text style={{ color: "#cbd5e1", fontSize: 13 }}>Every photo taken now is recorded for {filed.roomName ? "this room" : "this flat"}.</Text>
        {filed.roomId !== location.roomId && (
          <Text style={{ color: "#fcd34d", fontSize: 13 }}>Could not change the room: the camera did not answer. Go back and tap the room again.</Text>
        )}
        {canChangeRoom && (
          <Button testID="change-room" title="Change room" style={{ minHeight: 36, paddingVertical: 6, marginTop: 8, alignSelf: "flex-start" }} onPress={() => navigation.goBack()} />
        )}
      </View>
      <ScrollView contentContainerStyle={s.content}>
        {camera.isFake && <Badge text="Fake GoPro (test build)" tone="warn" />}

        {otherSession && (
          <Card style={{ backgroundColor: colors.warnBg }}>
            <Text style={{ color: colors.warn }}>
              A capture for {otherSession.location.floorName} / {otherSession.location.flatName} is still open. Finish it first.
            </Text>
            <Button
              title={`Done with ${otherSession.location.flatName}`}
              disabled={!!busy}
              onPress={() => void finish(otherSession)}
            />
          </Card>
        )}

        {state.error && (
          <Card style={{ backgroundColor: colors.badBg }} testID="gopro-error">
            <Text style={{ color: colors.bad, fontWeight: "700" }}>{state.error.title}</Text>
            <Text style={{ color: colors.text }}>{state.error.message}</Text>
            <Row>
              {state.error.canOpenSettings && <Button testID="open-settings" title="Open settings" onPress={() => controller.openSettings()} />}
              {state.error.canRetry && <Button testID="dismiss-error" title="OK" onPress={() => controller.dismissError()} />}
            </Row>
          </Card>
        )}

        {!state.paired ? (
          <Card>
            <H2>Pair a GoPro</H2>
            <Muted>Turn on Bluetooth and Location on this device. Then put the GoPro in pairing mode: on HERO12/HERO13 swipe down on the rear screen, swipe left and tap Pair Device; on HERO9–HERO11 Preferences → Wireless Connections → Connect Device → GoPro Quik App. Pairing is needed once per device and camera.</Muted>
            <Button testID="scan" title="Find GoPros nearby" kind="primary" busy={state.phase === "scanning"} onPress={() => controller.scan()} />
            {state.devices.map((d) => (
              <Button key={d.id} testID={`device-${d.name}`} title={`Pair ${d.name}`} busy={state.phase === "pairing"} onPress={() => controller.pair(d)} />
            ))}
          </Card>
        ) : (
          <Card>
            <Row style={{ justifyContent: "space-between" }}>
              <H2>{state.paired.name}</H2>
              <Badge text={state.phase === "connected" ? "Connected" : "Not connected"} tone={state.phase === "connected" ? "ok" : "neutral"} testID="connection-state" />
            </Row>
            <Muted>
              {state.paired.model} · serial {state.paired.serial}
            </Muted>
            {state.phase === "connecting" && (
              <Row>
                <ActivityIndicator />
                <Muted>{state.step ? stepLabel[state.step] : "Connecting…"}</Muted>
              </Row>
            )}
            {state.phase !== "connected" && !otherSession && (
              <Row>
                <Button testID="connect" title="Connect GoPro" kind="primary" busy={busy === "connect" || state.phase === "connecting"} onPress={connect} />
                <Button
                  title="Forget camera"
                  onPress={() =>
                    Alert.alert("Forget this GoPro?", "You will need to pair it again.", [
                      { text: "Cancel", style: "cancel" },
                      { text: "Forget", style: "destructive", onPress: () => controller.forget() },
                    ])
                  }
                />
              </Row>
            )}
          </Card>
        )}

        {state.phase === "connected" && current && !otherSession && (
          <>
            <LivePreview camera={camera} />
            <Button
              testID="shutter"
              title={busy === "shutter" ? "Taking photo…" : "Take photo"}
              kind="primary"
              disabled={!!busy}
              busy={busy === "shutter"}
              style={{ minHeight: 64 }}
              onPress={async () => {
                setBusy("shutter");
                try {
                  await current.shutter();
                } catch (e) {
                  controller.report(e);
                } finally {
                  setBusy(null);
                }
              }}
            />
            <Muted>You can also press the GoPro's own shutter button; those photos appear here too. Older photos on the card are ignored.</Muted>
            {camera instanceof FakeGoProCamera && (
              <Button
                testID="fake-camera-button"
                title="Fake: press the camera's own button"
                onPress={() => {
                  camera.pressCameraButton();
                  current.sync().catch((e) => controller.report(e));
                }}
              />
            )}
          </>
        )}

        {sessionItems.length > 0 && (
          <Card>
            <H2>Photos on this phone ({sessionItems.length})</H2>
            <View style={{ flexDirection: "row", flexWrap: "wrap", gap: 10 }}>
              {sessionItems.map((i) => (
                <View key={i.id} style={{ width: 150, gap: 4 }} testID={`thumb-${i.goProFileName}`}>
                  <Image source={{ uri: i.localPath }} style={{ width: 150, height: 112, borderRadius: 6, backgroundColor: "#ddd" }} />
                  <Text style={{ fontSize: 12, fontWeight: "600" }}>
                    {i.floorName} / {i.flatName}
                    {i.roomName ? ` / ${i.roomName}` : ""}
                  </Text>
                  <Text style={{ fontSize: 12, color: colors.muted }}>{i.goProFileName}</Text>
                  {i.status === "captured" && (
                    <Pressable
                      onPress={() =>
                        Alert.alert("Delete this photo from the phone?", "It stays on the GoPro's card and will not be uploaded.", [
                          { text: "Cancel", style: "cancel" },
                          { text: "Delete", style: "destructive", onPress: () => current?.removePhoto(i.id).then(() => force((n) => n + 1)) },
                        ])
                      }
                    >
                      <Text style={{ color: colors.bad, fontSize: 13 }}>Delete</Text>
                    </Pressable>
                  )}
                </View>
              ))}
            </View>
          </Card>
        )}

        {current && !otherSession && (
          <Button
            testID="done"
            title="Done — upload photos"
            kind="primary"
            busy={busy === "done"}
            disabled={!!busy}
            onPress={() => void finish(current)}
          />
        )}
      </ScrollView>
    </View>
  );
}
