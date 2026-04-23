import type { StudySession, ToolBlock, ToolId, NasaTlxDimension } from '../types/study';
import { createEmptyNasaTlx, createEmptyToolBlock } from '../types/study';

export const STORAGE_KEY = 'motiongen-user-study-session';

function migrateToolId(tool: unknown): ToolId {
  return tool === 'unityai' || tool === 'saymotion' || tool === 'museAnimate'
    ? 'unityai'
    : 'motiongen';
}

function migrateToolBlock(block: unknown): ToolBlock {
  return (block as ToolBlock | undefined) ?? createEmptyToolBlock();
}

function migrateNasaTlx(value: unknown): NasaTlxDimension {
  return (value as NasaTlxDimension | undefined) ?? createEmptyNasaTlx();
}

function migrateSession(raw: unknown): StudySession | null {
  if (!raw || typeof raw !== 'object') return null;

  const legacy = raw as Record<string, unknown>;
  const toolOrderRaw = Array.isArray(legacy.toolOrder) ? legacy.toolOrder : ['motiongen', 'unityai'];
  const nasaTlxRaw = legacy.nasaTlx && typeof legacy.nasaTlx === 'object'
    ? legacy.nasaTlx as Record<string, unknown>
    : {};
  const base = { ...(legacy as unknown as StudySession) } as StudySession & Record<string, unknown>;
  delete base.saymotion;
  delete base.museAnimate;
  const unityaiBlock = migrateToolBlock(legacy.unityai ?? legacy.saymotion ?? legacy.museAnimate);
  const unityaiNasaTlx = nasaTlxRaw.unityai ?? nasaTlxRaw.saymotion ?? nasaTlxRaw.museAnimate;

  return {
    ...base,
    toolOrder: [
      migrateToolId(toolOrderRaw[0]),
      migrateToolId(toolOrderRaw[1]),
    ],
    unityai: unityaiBlock,
    nasaTlx: {
      motiongen: migrateNasaTlx(nasaTlxRaw.motiongen),
      unityai: migrateNasaTlx(unityaiNasaTlx),
    },
  };
}

export function saveSession(session: StudySession): void {
  try {
    localStorage.setItem(STORAGE_KEY, JSON.stringify(session));
  } catch {
    console.warn('Failed to save session to localStorage');
  }
}

export function loadSession(): StudySession | null {
  try {
    const raw = localStorage.getItem(STORAGE_KEY);
    if (!raw) return null;
    return migrateSession(JSON.parse(raw));
  } catch {
    return null;
  }
}

export function clearSession(): void {
  localStorage.removeItem(STORAGE_KEY);
}
