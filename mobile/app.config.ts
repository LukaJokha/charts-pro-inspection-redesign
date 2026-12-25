import type { ExpoConfig } from "expo/config";

// Development build (not Expo Go): the app needs native Bluetooth and Wi-Fi modules.
// EXPO_PUBLIC_FAKE_GOPRO=1 builds with the fake GoPro (Maestro / emulator); leave it unset for a real camera.
const config: ExpoConfig = {
  name: "Charts-PRO Inspection",
  slug: "charts-pro-inspection",
  version: "0.1.0",
  orientation: "portrait",
  userInterfaceStyle: "light",
  scheme: "chartsproinspection",
  ios: {
    bundleIdentifier: "ai.chartspro.inspection",
    supportsTablet: false,
    infoPlist: {
      NSBluetoothAlwaysUsageDescription: "Bluetooth is used to find and pair your GoPro, press its shutter and switch on its Wi-Fi.",
      NSLocalNetworkUsageDescription: "The app downloads photos straight from your GoPro over the camera's own Wi-Fi.",
      NSLocationWhenInUseUsageDescription: "iOS needs location access to read the name of the Wi-Fi network the phone is on (the GoPro's network).",
      NSAppTransportSecurity: {
        // The GoPro speaks plain HTTP on 10.5.5.9; the development API also runs on the local network.
        NSAllowsLocalNetworking: true,
        NSExceptionDomains: {
          "10.5.5.9": { NSExceptionAllowsInsecureHTTPLoads: true, NSIncludesSubdomains: false },
        },
      },
    },
    entitlements: {
      // Join the camera's Wi-Fi with NEHotspotConfiguration.
      "com.apple.developer.networking.HotspotConfiguration": true,
      "com.apple.developer.networking.wifi-info": true,
    },
  },
  android: {
    package: "ai.chartspro.inspection",
    permissions: [
      "android.permission.BLUETOOTH_SCAN",
      "android.permission.BLUETOOTH_CONNECT",
      "android.permission.ACCESS_FINE_LOCATION",
      "android.permission.ACCESS_COARSE_LOCATION",
      "android.permission.NEARBY_WIFI_DEVICES",
      "android.permission.ACCESS_WIFI_STATE",
      "android.permission.CHANGE_WIFI_STATE",
      "android.permission.ACCESS_NETWORK_STATE",
      "android.permission.CHANGE_NETWORK_STATE",
      "android.permission.INTERNET",
    ],
    // Photos never go through the phone's gallery or shared storage.
    blockedPermissions: [
      "android.permission.READ_EXTERNAL_STORAGE",
      "android.permission.WRITE_EXTERNAL_STORAGE",
      "android.permission.READ_MEDIA_IMAGES",
      "android.permission.CAMERA",
      "android.permission.RECORD_AUDIO",
    ],
  },
  plugins: [
    [
      "react-native-ble-plx",
      {
        isBackgroundEnabled: false,
        modes: [],
        neverForLocation: false,
        bluetoothAlwaysPermission: "Bluetooth is used to find and pair your GoPro, press its shutter and switch on its Wi-Fi.",
      },
    ],
    // Plain HTTP to the GoPro (10.5.5.9) and to the development API.
    ["expo-build-properties", { android: { usesCleartextTraffic: true } }],
    "expo-secure-store",
  ],
};

export default config;
