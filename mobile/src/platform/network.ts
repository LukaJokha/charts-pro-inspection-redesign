import NetInfo, { type NetInfoState } from "@react-native-community/netinfo";
import type { NetworkMonitor } from "../core/files";

// On the GoPro's Wi-Fi the phone is "connected" but has no internet; isInternetReachable is false there.
const online = (s: NetInfoState) => !!s.isConnected && s.isInternetReachable !== false;

export const netInfoMonitor: NetworkMonitor = {
  async isOnline() {
    return online(await NetInfo.fetch());
  },
  subscribe(listener) {
    return NetInfo.addEventListener((s) => listener(online(s)));
  },
};
