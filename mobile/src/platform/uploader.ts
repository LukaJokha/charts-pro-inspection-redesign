import { File, UploadType } from "expo-file-system";
import type { QueueItem, UploadOutcome, Uploader } from "../core/uploadQueue";
import type { AuthSession } from "../api/session";

/**
 * Sends the same multipart request the backend tests send: the original bytes,
 * the phone's SHA-256, the flat, camera model and serial, and the GoPro file name.
 */
export class HttpUploader implements Uploader {
  constructor(private readonly auth: AuthSession) {}

  async upload(item: QueueItem): Promise<UploadOutcome> {
    // Signed out: do not send the photo at all (it would only come back as 401, again and again).
    const signedOut: UploadOutcome = { kind: "retry", message: "Sign in again to upload." };
    const token = await this.auth.accessToken();
    if (!token) return signedOut;
    let res = await this.send(item, token);
    if (res.status === 401) {
      const fresh = await this.auth.refresh();
      if (!fresh) return signedOut;
      res = await this.send(item, fresh);
    }
    const problem = () => {
      try {
        const p = JSON.parse(res.body);
        return (p.detail ?? p.title ?? `HTTP ${res.status}`) as string;
      } catch {
        return `HTTP ${res.status}`;
      }
    };
    if (res.status === 200 || res.status === 201) {
      const photo = JSON.parse(res.body);
      return { kind: "ok", photoId: photo.id, visitId: photo.visitId, duplicate: !!photo.duplicate };
    }
    if (res.status === 422) return { kind: "hash-mismatch", message: problem() };
    if (res.status === 401) return signedOut;
    if (res.status === 408 || res.status === 429 || res.status >= 500) return { kind: "retry", message: problem() };
    return { kind: "rejected", status: res.status, message: problem() };
  }

  private send(item: QueueItem, token: string) {
    const name = item.goProFileName.split("/").pop() ?? "photo.jpg";
    return new File(item.localPath).upload(`${this.auth.serverUrl}/api/v1/projects/${item.projectId}/photos`, {
      httpMethod: "POST",
      uploadType: UploadType.MULTIPART,
      fieldName: "file",
      mimeType: "image/jpeg",
      headers: { Authorization: `Bearer ${token}`, "X-File-Name": name },
      parameters: {
        sha256: item.sha256,
        flatId: item.flatId,
        ...(item.roomId ? { roomId: item.roomId } : {}),
        cameraModel: item.cameraModel,
        cameraSerial: item.cameraSerial,
        goProFileName: item.goProFileName,
      },
    });
  }
}
