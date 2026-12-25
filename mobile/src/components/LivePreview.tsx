import { useCallback, useEffect, useState } from "react";
import { ActivityIndicator, Text, View } from "react-native";
import { useEvent } from "expo";
import { VideoView, useVideoPlayer } from "expo-video";
import type { IGoProCamera } from "../gopro/types";
import { Button, Row, colors } from "./ui";

type State = { kind: "starting" } | { kind: "playing"; url: string; attempt: number } | { kind: "none" } | { kind: "error"; message: string };

/**
 * Live viewfinder: what the GoPro sees, streamed over its Wi-Fi (Open GoPro preview stream, low resolution,
 * about a second behind). Only for framing: photos are still taken and downloaded at full quality.
 * Starts when mounted (the camera must be connected) and stops the stream when unmounted.
 */
export function LivePreview({ camera }: { camera: IGoProCamera }) {
  const [state, setState] = useState<State>({ kind: "starting" });
  const [attempt, setAttempt] = useState(0);

  const start = useCallback(async () => {
    setState({ kind: "starting" });
    try {
      const url = await camera.startPreview();
      setState(url ? { kind: "playing", url, attempt: Date.now() } : { kind: "none" });
    } catch (e) {
      setState({ kind: "error", message: e instanceof Error ? e.message : String(e) });
    }
  }, [camera]);

  useEffect(() => {
    void start();
  }, [start, attempt]);

  useEffect(() => () => void camera.stopPreview(), [camera]);

  const restart = () => setAttempt((n) => n + 1);

  return (
    <View style={{ gap: 6 }} testID="live-preview">
      <View style={{ aspectRatio: 16 / 9, backgroundColor: "#000", borderRadius: 8, overflow: "hidden", justifyContent: "center", alignItems: "center" }}>
        {state.kind === "playing" && <PreviewPlayer key={state.attempt} url={state.url} onError={(m) => setState({ kind: "error", message: m })} />}
        {state.kind === "starting" && <ActivityIndicator color="#fff" />}
        {state.kind === "none" && <Text style={{ color: "#cbd5e1", padding: 12, textAlign: "center" }}>Live preview is not available with this camera or phone.</Text>}
        {state.kind === "error" && (
          <Text style={{ color: "#fca5a5", padding: 12, textAlign: "center" }}>Live preview stopped: {state.message}</Text>
        )}
      </View>
      <Row style={{ justifyContent: "space-between" }}>
        <Text style={{ color: colors.muted, fontSize: 13, flexShrink: 1 }}>Live preview (low resolution, slight delay). Photos are full quality.</Text>
        {state.kind !== "none" && <Button testID="restart-preview" title="Restart preview" onPress={restart} style={{ minHeight: 32, paddingVertical: 4 }} />}
      </Row>
    </View>
  );
}

function PreviewPlayer({ url, onError }: { url: string; onError: (message: string) => void }) {
  const player = useVideoPlayer({ uri: url }, (p) => {
    p.muted = true;
    // Keep the buffer tiny: this is a live viewfinder, not a recording to watch smoothly.
    p.bufferOptions = { minBufferForPlayback: 0.1, preferredForwardBufferDuration: 1, waitsToMinimizeStalling: false };
    p.play();
  });
  const { status, error } = useEvent(player, "statusChange", { status: player.status });

  useEffect(() => {
    if (status === "error") onError(error?.message ?? "the stream could not be played");
  }, [status, error, onError]);

  return (
    <>
      <VideoView player={player} nativeControls={false} contentFit="contain" style={{ width: "100%", height: "100%" }} />
      {status === "loading" && (
        <View style={{ position: "absolute" }}>
          <ActivityIndicator color="#fff" />
        </View>
      )}
    </>
  );
}
