import type { ReactNode } from "react";
import { ActivityIndicator, Pressable, StyleSheet, Text, View, type StyleProp, type ViewStyle } from "react-native";

export const colors = {
  bg: "#f6f7f9",
  card: "#ffffff",
  text: "#1c2024",
  muted: "#60646c",
  border: "#e0e1e6",
  accent: "#0d74ce",
  ok: "#18794e",
  okBg: "#e6f6eb",
  warn: "#ad5700",
  warnBg: "#fff1e1",
  bad: "#ce2c31",
  badBg: "#feebec",
  red: "#e5484d",
};

export function Button(props: {
  title: string;
  onPress: () => void;
  kind?: "primary" | "default" | "danger" | "ok";
  disabled?: boolean;
  busy?: boolean;
  testID?: string;
  style?: StyleProp<ViewStyle>;
}) {
  const kind = props.kind ?? "default";
  const disabled = props.disabled || props.busy;
  return (
    <Pressable
      testID={props.testID}
      accessibilityRole="button"
      accessibilityState={{ disabled: !!disabled }}
      onPress={disabled ? undefined : props.onPress}
      style={({ pressed }) => [s.button, s[`button_${kind}`], disabled && s.disabled, pressed && s.pressed, props.style]}
    >
      {props.busy ? (
        <ActivityIndicator color={kind === "primary" ? "#fff" : colors.accent} />
      ) : (
        <Text style={[s.buttonText, kind === "primary" && { color: "#fff" }, kind === "danger" && { color: colors.bad }, kind === "ok" && { color: colors.ok }]}>
          {props.title}
        </Text>
      )}
    </Pressable>
  );
}

export function Card({ children, style, testID }: { children: ReactNode; style?: StyleProp<ViewStyle>; testID?: string }) {
  return (
    <View style={[s.card, style]} testID={testID}>
      {children}
    </View>
  );
}

export const H1 = ({ children }: { children: ReactNode }) => <Text style={s.h1}>{children}</Text>;
export const H2 = ({ children }: { children: ReactNode }) => <Text style={s.h2}>{children}</Text>;
export const Muted = ({ children, testID }: { children: ReactNode; testID?: string }) => (
  <Text style={s.muted} testID={testID}>
    {children}
  </Text>
);

export function Badge({ text, tone = "neutral", testID }: { text: string; tone?: "neutral" | "ok" | "warn" | "bad"; testID?: string }) {
  const bg = { neutral: "#eceef2", ok: colors.okBg, warn: colors.warnBg, bad: colors.badBg }[tone];
  const fg = { neutral: colors.muted, ok: colors.ok, warn: colors.warn, bad: colors.bad }[tone];
  return (
    <Text testID={testID} style={[s.badge, { backgroundColor: bg, color: fg }]}>
      {text}
    </Text>
  );
}

export function ErrorText({ error }: { error: unknown }) {
  if (!error) return null;
  const msg = error instanceof Error ? error.message : String(error);
  return (
    <Text style={s.error} accessibilityRole="alert">
      {msg}
    </Text>
  );
}

export const Row = ({ children, style }: { children: ReactNode; style?: StyleProp<ViewStyle> }) => <View style={[s.row, style]}>{children}</View>;

export const s = StyleSheet.create({
  screen: { flex: 1, backgroundColor: colors.bg },
  content: { padding: 16, gap: 12, paddingBottom: 48 },
  card: { backgroundColor: colors.card, borderRadius: 10, borderWidth: 1, borderColor: colors.border, padding: 14, gap: 8 },
  h1: { fontSize: 22, fontWeight: "700", color: colors.text },
  h2: { fontSize: 17, fontWeight: "600", color: colors.text },
  muted: { color: colors.muted, fontSize: 14 },
  text: { color: colors.text, fontSize: 15 },
  error: { color: colors.bad, fontSize: 14 },
  row: { flexDirection: "row", alignItems: "center", gap: 8, flexWrap: "wrap" },
  button: { borderRadius: 8, paddingVertical: 11, paddingHorizontal: 16, borderWidth: 1, borderColor: colors.border, backgroundColor: colors.card, alignItems: "center", justifyContent: "center", minHeight: 44 },
  button_primary: { backgroundColor: colors.accent, borderColor: colors.accent },
  button_default: {},
  button_danger: { borderColor: colors.bad },
  button_ok: { borderColor: colors.ok },
  buttonText: { fontSize: 15, fontWeight: "600", color: colors.text },
  disabled: { opacity: 0.45 },
  pressed: { opacity: 0.75 },
  badge: { fontSize: 12, fontWeight: "600", paddingHorizontal: 8, paddingVertical: 2, borderRadius: 999, overflow: "hidden", alignSelf: "flex-start" },
  input: { borderWidth: 1, borderColor: colors.border, borderRadius: 8, paddingHorizontal: 12, paddingVertical: 10, backgroundColor: "#fff", fontSize: 15, color: colors.text },
  label: { fontSize: 13, color: colors.muted, marginBottom: 4 },
});
