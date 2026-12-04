import type { WorkspaceFileInput } from '../types/flowGraph';

export interface PersistedWorkspace {
  tabs: WorkspaceFileInput[];
  activeTabId: string;
  updatedAt: number;
}

const DB_NAME = 'smartdiagram-db';
const STORE_NAME = 'workspace';
const KEY_CURRENT = 'current';

function withStore<T>(
  mode: IDBTransactionMode,
  run: (store: IDBObjectStore) => IDBRequest<T>
): Promise<T> {
  return new Promise((resolve, reject) => {
    const req = indexedDB.open(DB_NAME, 1);
    req.onupgradeneeded = () => {
      if (!req.result.objectStoreNames.contains(STORE_NAME)) {
        req.result.createObjectStore(STORE_NAME);
      }
    };
    req.onerror = () => reject(req.error);
    req.onsuccess = () => {
      const db = req.result;
      const tx = db.transaction(STORE_NAME, mode);
      const op = run(tx.objectStore(STORE_NAME));
      op.onsuccess = () => resolve(op.result);
      op.onerror = () => reject(op.error);
      tx.oncomplete = () => db.close();
    };
  });
}

export async function loadWorkspaceFromDb(): Promise<PersistedWorkspace | null> {
  try {
    const record = await withStore<PersistedWorkspace | undefined>('readonly', (s) =>
      s.get(KEY_CURRENT)
    );
    return record && Array.isArray(record.tabs) && record.tabs.length > 0 ? record : null;
  } catch {
    return null;
  }
}

export async function saveWorkspaceToDb(data: PersistedWorkspace): Promise<void> {
  try {
    await withStore('readwrite', (s) => s.put(data, KEY_CURRENT));
  } catch {
    // IndexedDB unavailable in restricted browsing contexts
  }
}
