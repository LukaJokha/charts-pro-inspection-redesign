/**
 * Waits until a Wi-Fi network with the given SSID shows up in scan results.
 *
 * Why: after the GoPro accepts "Wi-Fi on" over Bluetooth, its access point needs a few more seconds to start
 * broadcasting. Asking Android to join before that makes the system picker report "No devices found".
 *
 * `scan` returns the SSIDs it saw, or null when the OS refused a fresh scan (Android allows a foreground app
 * 4 scans per 2 minutes); errors from `scan` other than the ones it rethrows itself are treated like an empty scan.
 */
export async function waitForNetwork(options: {
  ssid: string;
  scan: () => Promise<string[] | null>;
  timeoutMs: number;
  intervalMs: number;
  now?: () => number;
  sleep?: (ms: number) => Promise<void>;
}): Promise<boolean> {
  const now = options.now ?? Date.now;
  const sleep = options.sleep ?? ((ms: number) => new Promise<void>((r) => setTimeout(r, ms)));
  const until = now() + options.timeoutMs;
  for (;;) {
    const seen = await options.scan();
    if (seen?.includes(options.ssid)) return true;
    if (now() + options.intervalMs > until) return false;
    await sleep(options.intervalMs);
  }
}
