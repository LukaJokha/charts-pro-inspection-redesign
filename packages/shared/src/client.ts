import createClient, { type Middleware } from "openapi-fetch";
import type { paths, components } from "./api-types";

export type Schemas = components["schemas"];
export type ApiPaths = paths;

export interface ProblemDetails {
  type?: string;
  title?: string;
  status?: number;
  detail?: string;
}

export class ApiError extends Error {
  constructor(
    public readonly status: number,
    public readonly problem: ProblemDetails | undefined,
  ) {
    super(problem?.detail ?? problem?.title ?? `Request failed with status ${status}`);
    this.name = "ApiError";
  }
}

export interface ClientOptions {
  /** Server origin, e.g. "http://192.168.1.20:5080". Empty string means same origin (web). */
  baseUrl: string;
  /** Bearer token for mobile. Web leaves this out and uses the auth cookie. */
  getAccessToken?: () => string | null | undefined | Promise<string | null | undefined>;
  /** Called on 401 so the app can refresh the token or show the sign-in screen. */
  onUnauthorized?: () => void;
  fetch?: typeof fetch;
}

/** Typed client for /api/v1, generated from the server's OpenAPI document. */
export function createInspectionClient(options: ClientOptions) {
  const client = createClient<paths>({
    baseUrl: options.baseUrl,
    credentials: options.getAccessToken ? "omit" : "include",
    fetch: options.fetch,
  });
  // Both hooks change nothing they would have to return: returning the object back makes openapi-fetch check
  // `instanceof Request/Response`, which fails on React Native, where Expo's fetch has its own response class.
  const auth: Middleware = {
    async onRequest({ request }) {
      const token = await options.getAccessToken?.();
      if (token) request.headers.set("Authorization", `Bearer ${token}`);
    },
    onResponse({ response }) {
      if (response.status === 401) options.onUnauthorized?.();
    },
  };
  client.use(auth);
  return client;
}

export type InspectionClient = ReturnType<typeof createInspectionClient>;

/**
 * Unwraps an openapi-fetch result: returns data or throws ApiError with the
 * server's problem details, so screens can show the server's own message.
 */
export async function unwrap<T>(promise: Promise<{ data?: T; error?: unknown; response: Response }>): Promise<T> {
  const { data, error, response } = await promise;
  if (!response.ok) throw new ApiError(response.status, (error as ProblemDetails | undefined) ?? undefined);
  return data as T;
}
