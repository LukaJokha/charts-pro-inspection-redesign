import { createInspectionClient, unwrap, ApiError, type Schemas } from "@inspection/shared";

/** Same-origin client: the browser sends the auth cookie; Vite proxies /api in development. */
export const api = createInspectionClient({ baseUrl: "" });
export { unwrap, ApiError };
export type S = Schemas;

export const photoPreviewUrl = (projectId: string, photoId: string) =>
  `/api/v1/projects/${projectId}/photos/${photoId}/preview`;
export const photoOriginalUrl = (projectId: string, photoId: string) =>
  `/api/v1/projects/${projectId}/photos/${photoId}/original`;

export function errorMessage(error: unknown): string {
  if (error instanceof ApiError) return error.message;
  if (error instanceof Error) return error.message;
  return "Something went wrong.";
}
