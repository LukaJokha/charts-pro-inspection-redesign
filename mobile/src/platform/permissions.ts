import { Linking, PermissionsAndroid, Platform, type Permission } from "react-native";
import type { PermissionKind, PermissionResult, PermissionService } from "../core/goproController";

const P = PermissionsAndroid.PERMISSIONS;

function androidPermissions(kind: PermissionKind): Permission[] {
  const api = Number(Platform.Version);
  // BLUETOOTH_SCAN is not declared "neverForLocation" (Wi-Fi joining needs location anyway), so scans also need location.
  if (kind === "bluetooth") return api >= 31 ? [P.BLUETOOTH_SCAN, P.BLUETOOTH_CONNECT, P.ACCESS_FINE_LOCATION] : [P.ACCESS_FINE_LOCATION];
  // Joining a Wi-Fi network: nearby Wi-Fi devices on Android 13+, location on older versions (and for wifi-reborn).
  return api >= 33 ? [P.NEARBY_WIFI_DEVICES, P.ACCESS_FINE_LOCATION] : [P.ACCESS_FINE_LOCATION];
}

/**
 * Android asks at run time. On iOS the system shows the Bluetooth prompt when the
 * BLE manager starts (a refusal surfaces as BLE state "Unauthorized") and the
 * Wi-Fi join prompt when the app joins the camera's network.
 */
export const permissions: PermissionService = {
  async request(kind): Promise<PermissionResult> {
    if (Platform.OS !== "android") return "granted";
    const result = await PermissionsAndroid.requestMultiple(androidPermissions(kind));
    const values = Object.values(result);
    if (values.every((v) => v === PermissionsAndroid.RESULTS.GRANTED)) return "granted";
    if (values.some((v) => v === PermissionsAndroid.RESULTS.NEVER_ASK_AGAIN)) return "blocked";
    return "denied";
  },
  openSettings() {
    void Linking.openSettings();
  },
};
