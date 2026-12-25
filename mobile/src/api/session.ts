import AsyncStorage from "@react-native-async-storage/async-storage";
import * as SecureStore from "expo-secure-store";
import { Platform } from "react-native";
import { createInspectionClient, type InspectionClient } from "@inspection/shared";

interface Tokens {
  accessToken: string;
  refreshToken: string;
  expiresAt: number;
}

const TOKENS = "auth.tokens.v1";
const SERVER = "server-url.v1";

export const defaultServerUrl =
  process.env.EXPO_PUBLIC_API_URL ?? (Platform.OS === "android" ? "http://10.0.2.2:5080" : "http://localhost:5080");

/**
 * Identity bearer + refresh tokens, kept in the platform's secure storage
 * (Keychain / Android Keystore). The server URL is kept in AsyncStorage.
 */
export class AuthSession {
  private tokens: Tokens | null = null;
  serverUrl = defaultServerUrl;
  private refreshing: Promise<string | null> | null = null;
  private listeners = new Set<(signedIn: boolean) => void>();
  readonly client: InspectionClient;

  constructor() {
    this.client = createInspectionClient({
      baseUrl: "",
      fetch: async (input, init) => {
        // Resolve the relative /api/v1 URL against the configured server at call time. Method, headers and body
        // are copied explicitly: on React Native `new Request(url, otherRequest)` silently drops the body.
        const req = input instanceof Request ? input : new Request(String(input), init);
        const path = req.url.replace(/^https?:\/\/[^/]+/, "");
        const hasBody = req.method !== "GET" && req.method !== "HEAD";
        return fetch(`${this.serverUrl}${path}`, {
          method: req.method,
          headers: req.headers,
          body: hasBody ? await req.text() : undefined,
        });
      },
      getAccessToken: () => this.accessToken(),
      onUnauthorized: () => void this.refresh(),
    });
  }

  async load() {
    this.serverUrl = (await AsyncStorage.getItem(SERVER)) ?? defaultServerUrl;
    const raw = await SecureStore.getItemAsync(TOKENS);
    this.tokens = raw ? JSON.parse(raw) : null;
    return !!this.tokens;
  }

  get signedIn() {
    return !!this.tokens;
  }

  /** Current token for image requests (Authorization header). */
  get currentToken() {
    return this.tokens?.accessToken ?? null;
  }

  onChange(l: (signedIn: boolean) => void) {
    this.listeners.add(l);
    return () => this.listeners.delete(l);
  }

  private async save(t: Tokens | null) {
    this.tokens = t;
    if (t) await SecureStore.setItemAsync(TOKENS, JSON.stringify(t));
    else await SecureStore.deleteItemAsync(TOKENS);
    for (const l of this.listeners) l(!!t);
  }

  async signIn(serverUrl: string, email: string, password: string) {
    const url = serverUrl.trim().replace(/\/+$/, "");
    const res = await fetch(`${url}/api/v1/auth/login`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ email: email.trim(), password }),
    });
    if (!res.ok) {
      const problem = await res.json().catch(() => null);
      throw new Error(problem?.detail ?? `Sign-in failed (HTTP ${res.status}).`);
    }
    const body = await res.json();
    this.serverUrl = url;
    await AsyncStorage.setItem(SERVER, url);
    await this.save({ accessToken: body.accessToken, refreshToken: body.refreshToken, expiresAt: Date.now() + body.expiresIn * 1000 });
  }

  async accessToken(): Promise<string | null> {
    if (!this.tokens) return null;
    if (Date.now() < this.tokens.expiresAt - 60_000) return this.tokens.accessToken;
    return this.refresh();
  }

  refresh(): Promise<string | null> {
    if (this.refreshing) return this.refreshing;
    this.refreshing = (async () => {
      if (!this.tokens) return null;
      try {
        const res = await fetch(`${this.serverUrl}/api/v1/auth/refresh`, {
          method: "POST",
          headers: { "Content-Type": "application/json" },
          body: JSON.stringify({ refreshToken: this.tokens.refreshToken }),
        });
        if (res.status === 401) {
          await this.save(null);
          return null;
        }
        if (!res.ok) return this.tokens.accessToken; // offline or server trouble: keep the old token
        const b = await res.json();
        await this.save({ accessToken: b.accessToken, refreshToken: b.refreshToken, expiresAt: Date.now() + b.expiresIn * 1000 });
        return b.accessToken as string;
      } catch {
        return this.tokens?.accessToken ?? null;
      } finally {
        this.refreshing = null;
      }
    })();
    return this.refreshing;
  }

  async signOut() {
    await this.save(null);
  }
}
