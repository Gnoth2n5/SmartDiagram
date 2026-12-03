import { openDB } from 'idb';
import type { WorkspaceFileInput } from '../types/flowGraph';

export interface PersistedWorkspace {
  tabs: WorkspaceFileInput[];
  activeTabId: string;
  updatedAt: number;
}

const DB_NAME = 'smartdiagram-db';
const STORE_NAME = 'workspace';
const KEY_CURRENT = 'current';

async function getDb() {
  return openDB(DB_NAME, 1, {
    upgrade(db) {
      if (!db.objectStoreNames.contains(STORE_NAME)) {
        db.createObjectStore(STORE_NAME);
      }
    },
  });
}

export async function loadWorkspaceFromDb(): Promise<PersistedWorkspace | null> {
  try {
    const db = await getDb();
    const record = await db.get(STORE_NAME, KEY_CURRENT);
    if (record && Array.isArray(record.tabs) && record.tabs.length > 0) {
      return record as PersistedWorkspace;
    }
    return null;
  } catch {
    return null;
  }
}

export async function saveWorkspaceToDb(data: PersistedWorkspace): Promise<void> {
  try {
    const db = await getDb();
    await db.put(STORE_NAME, data, KEY_CURRENT);
  } catch {
    // IndexedDB unavailable in restricted browsing contexts
  }
}
