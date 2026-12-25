import { useState } from "react";
import { KeyboardAvoidingView, Platform, ScrollView, Text, TextInput, View } from "react-native";
import { useServices } from "../services";
import { Button, ErrorText, H1, Muted, s } from "../components/ui";

export function SignInScreen() {
  const { auth } = useServices();
  const [server, setServer] = useState(auth.serverUrl);
  const [email, setEmail] = useState("");
  const [password, setPassword] = useState("");
  const [error, setError] = useState<unknown>(null);
  const [busy, setBusy] = useState(false);
  return (
    <KeyboardAvoidingView style={s.screen} behavior={Platform.OS === "ios" ? "padding" : undefined}>
      <ScrollView contentContainerStyle={s.content} keyboardShouldPersistTaps="handled">
        <H1>Charts-PRO Inspection</H1>
        <Muted>Sign in with the account your administrator created.</Muted>
        <View>
          <Text style={s.label}>Server</Text>
          <TextInput testID="server-url" style={s.input} value={server} onChangeText={setServer} autoCapitalize="none" autoCorrect={false} keyboardType="url" />
        </View>
        <View>
          <Text style={s.label}>Email</Text>
          <TextInput testID="email" style={s.input} value={email} onChangeText={setEmail} autoCapitalize="none" autoCorrect={false} keyboardType="email-address" textContentType="username" />
        </View>
        <View>
          <Text style={s.label}>Password</Text>
          <TextInput testID="password" style={s.input} value={password} onChangeText={setPassword} secureTextEntry textContentType="password" />
        </View>
        <ErrorText error={error} />
        <Button
          testID="sign-in"
          title="Sign in"
          kind="primary"
          busy={busy}
          onPress={async () => {
            setBusy(true);
            setError(null);
            try {
              await auth.signIn(server, email, password);
            } catch (e) {
              setError(e);
            } finally {
              setBusy(false);
            }
          }}
        />
      </ScrollView>
    </KeyboardAvoidingView>
  );
}
