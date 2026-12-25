/** App-private file storage. The app uses expo-file-system (document directory); tests use memory. */
export interface FileStore {
  /** Directory URI/path under which photos are kept, never the gallery. */
  readonly root: string;
  path(name: string): string;
  exists(path: string): Promise<boolean>;
  size(path: string): Promise<number | null>;
  write(path: string, bytes: Uint8Array): Promise<void>;
  read(path: string): Promise<Uint8Array>;
  move(from: string, to: string): Promise<void>;
  delete(path: string): Promise<void>;
  sha256(path: string): Promise<string>;
}

/** Small persistent key-value store (AsyncStorage in the app). */
export interface KeyValueStore {
  get(key: string): Promise<string | null>;
  set(key: string, value: string): Promise<void>;
  remove(key: string): Promise<void>;
}

export interface NetworkMonitor {
  isOnline(): Promise<boolean>;
  subscribe(listener: (online: boolean) => void): () => void;
}
