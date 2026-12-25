import { useEffect, useMemo, useState } from "react";
import { ActivityIndicator, Button, Text, View } from "react-native";
import { NavigationContainer } from "@react-navigation/native";
import { createNativeStackNavigator } from "@react-navigation/native-stack";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { StatusBar } from "expo-status-bar";
import { SafeAreaProvider } from "react-native-safe-area-context";
import { ServicesContext, createServices } from "./services";
import type { RootStack } from "./navigation";
import { SignInScreen } from "./screens/SignInScreen";
import { ProjectsScreen, ProjectScreen } from "./screens/ProjectScreens";
import { FlatRoomsScreen, FloorPlanScreen } from "./screens/PlanScreens";
import { CameraScreen } from "./screens/CameraScreen";
import { UploadsScreen } from "./screens/UploadsScreen";
import { ReviewScreen } from "./screens/ReviewScreen";
import { FlatHistoryScreen, ReportScreen, ReportsScreen } from "./screens/ReportScreens";

const Stack = createNativeStackNavigator<RootStack>();
const queryClient = new QueryClient({ defaultOptions: { queries: { retry: 1, staleTime: 5_000 } } });

function QueueUnavailable() {
  return <Text style={{ padding: 20 }}>Camera and uploads will be available once saved photos are loaded.</Text>;
}

export default function App() {
  const services = useMemo(createServices, []);
  const [ready, setReady] = useState(false);
  const [signedIn, setSignedIn] = useState(false);
  const [queueState, setQueueState] = useState<"loading" | "ready" | "error">("loading");

  useEffect(() => {
    let alive = true;
    (async () => {
      // Unreadable saved state must not leave the app on its loading screen for ever.
      let ok = false;
      try { ok = await services.auth.load(); } catch (e) { console.error("Could not read the saved sign-in", e); }
      try { await services.controller.init(); } catch (e) { console.error("Could not read the paired camera", e); }
      if (alive) {
        setSignedIn(ok);
        setReady(true);
      }
    })();
    const off = services.auth.onChange((v) => {
      setSignedIn(v);
      if (!v) queryClient.clear();
    });
    return () => {
      alive = false;
      off();
    };
  }, [services]);

  // Keep reports available if storage fails. Never start uploads before auth is restored.
  useEffect(() => {
    if (!ready || queueState !== "loading") return;
    let active = true;
    services.queue.load().then(() => {
      if (active) setQueueState("ready");
    }, (error) => {
      console.error("Could not read the upload queue", error);
      if (active) setQueueState("error");
    });
    return () => { active = false; };
  }, [ready, queueState, services]);

  useEffect(() => {
    if (queueState !== "ready") return;
    void services.queue.start().catch(console.error);
    return () => services.queue.stop();
  }, [queueState, services]);

  if (!ready)
    return (
      <View style={{ flex: 1, alignItems: "center", justifyContent: "center" }}>
        <ActivityIndicator />
      </View>
    );

  return (
    <SafeAreaProvider>
      <ServicesContext.Provider value={services}>
        <QueryClientProvider client={queryClient}>
          {signedIn && queueState === "error" && (
            <View style={{ padding: 16, backgroundColor: "#fff3df" }}>
              <Text accessibilityRole="alert">Could not read saved uploads. New photos are paused to protect your files.</Text>
              <Button title="Retry loading uploads" onPress={() => setQueueState("loading")} />
            </View>
          )}
          <NavigationContainer>
            <StatusBar style="dark" />
            <Stack.Navigator>
              {!signedIn ? (
                <Stack.Screen name="SignIn" component={SignInScreen} options={{ title: "Sign in" }} />
              ) : (
                <>
                  <Stack.Screen name="Projects" component={ProjectsScreen} options={{ title: "Projects" }} />
                  <Stack.Screen name="Project" component={ProjectScreen} options={({ route }) => ({ title: route.params.name })} />
                  <Stack.Screen name="FloorPlan" component={FloorPlanScreen} options={({ route }) => ({ title: route.params.floorName })} />
                  <Stack.Screen name="FlatRooms" component={FlatRoomsScreen} options={({ route }) => ({ title: `${route.params.floorName} / ${route.params.flatName}` })} />
                  <Stack.Screen name="Camera" component={queueState === "ready" ? CameraScreen : QueueUnavailable} options={{ title: "GoPro" }} />
                  <Stack.Screen name="Uploads" component={queueState === "ready" ? UploadsScreen : QueueUnavailable} options={{ title: "Uploads" }} />
                  <Stack.Screen name="Review" component={ReviewScreen} options={{ title: "Review" }} />
                  <Stack.Screen name="Reports" component={ReportsScreen} options={{ title: "Submitted reports" }} />
                  <Stack.Screen name="Report" component={ReportScreen} options={{ title: "Report" }} />
                  <Stack.Screen name="FlatHistory" component={FlatHistoryScreen} options={{ title: "Flat history" }} />
                </>
              )}
            </Stack.Navigator>
          </NavigationContainer>
        </QueryClientProvider>
      </ServicesContext.Provider>
    </SafeAreaProvider>
  );
}
