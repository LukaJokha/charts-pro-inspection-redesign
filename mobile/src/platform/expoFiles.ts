import { Directory, File, Paths } from "expo-file-system";
import type { FileStore } from "../core/files";

/**
 * Photos live in the app's private document directory ("gopro-photos"), never in
 * the gallery or shared storage, and are deleted after the server confirms them.
 */
export class ExpoFileStore implements FileStore {
  private dir: Directory;
  constructor(name = "gopro-photos") {
    this.dir = new Directory(Paths.document, name);
    if (!this.dir.exists) this.dir.create({ intermediates: true });
  }
  get root() {
    return this.dir.uri;
  }
  path(name: string) {
    return new File(this.dir, name).uri;
  }
  async exists(p: string) {
    return new File(p).exists;
  }
  async size(p: string) {
    const f = new File(p);
    return f.exists ? f.size : null;
  }
  async write(p: string, bytes: Uint8Array) {
    new File(p).write(bytes);
  }
  async read(p: string) {
    return new File(p).bytes();
  }
  async move(from: string, to: string) {
    const dest = new File(to);
    if (dest.exists) dest.delete();
    new File(from).move(dest);
  }
  async delete(p: string) {
    const f = new File(p);
    if (f.exists) f.delete();
  }
  async sha256(p: string) {
    return (await new File(p).digest("SHA-256")).toLowerCase();
  }
}
