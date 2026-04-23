import type { ToolId, ResearcherObservation } from '../types/study';
import { TASKS } from '../data/tasks';

const RESEARCHER_KEY = 'motiongen-researcher-observations';

export interface ResearcherParticipantData {
  participantId: string;
  toolOrder: [ToolId, ToolId];
  observations: Record<ToolId, Record<number, ResearcherObservation>>;
}

function migrateToolId(tool: unknown): ToolId {
  return tool === 'unityai' || tool === 'saymotion' || tool === 'museAnimate'
    ? 'unityai'
    : 'motiongen';
}

function createEmptyObs(): ResearcherObservation {
  return {
    taskStartTime: '',
    taskEndTime: '',
    generationsAttempted: null,
    variantsReviewed: null,
    helpRequests: null,
    taskCompleted: null,
    confusionNotes: '',
    skipped: false,
  };
}

export function createParticipantData(pid: string, toolOrder: [ToolId, ToolId]): ResearcherParticipantData {
  const makeTasks = () =>
    Object.fromEntries(TASKS.map((t) => [t.id, createEmptyObs()])) as Record<number, ResearcherObservation>;
  return {
    participantId: pid,
    toolOrder,
    observations: { motiongen: makeTasks(), unityai: makeTasks() },
  };
}

function migrateParticipantData(raw: unknown, fallbackId: string): ResearcherParticipantData | null {
  if (!raw || typeof raw !== 'object') return null;

  const legacy = raw as Record<string, unknown>;
  const toolOrderRaw = Array.isArray(legacy.toolOrder) ? legacy.toolOrder : ['motiongen', 'unityai'];
  const migratedToolOrder: [ToolId, ToolId] = [
    migrateToolId(toolOrderRaw[0]),
    migrateToolId(toolOrderRaw[1]),
  ];
  const base = createParticipantData(String(legacy.participantId ?? fallbackId), migratedToolOrder);
  const observations = legacy.observations && typeof legacy.observations === 'object'
    ? legacy.observations as Record<string, Record<number, ResearcherObservation>>
    : {};

  return {
    participantId: base.participantId,
    toolOrder: migratedToolOrder,
    observations: {
      motiongen: { ...base.observations.motiongen, ...(observations.motiongen ?? {}) },
      unityai: {
        ...base.observations.unityai,
        ...(observations.unityai ?? observations.saymotion ?? observations.museAnimate ?? {}),
      },
    },
  };
}

// ─── Persistence ────────────────────────────────────────────────────

export function loadResearcherStore(): Record<string, ResearcherParticipantData> {
  try {
    const raw = localStorage.getItem(RESEARCHER_KEY);
    if (!raw) return {};

    const parsed = JSON.parse(raw) as Record<string, unknown>;
    return Object.fromEntries(
      Object.entries(parsed).flatMap(([participantId, data]) => {
        const migrated = migrateParticipantData(data, participantId);
        return migrated ? [[participantId, migrated]] : [];
      }),
    );
  } catch {
    return {};
  }
}

export function saveResearcherStore(store: Record<string, ResearcherParticipantData>): void {
  try {
    localStorage.setItem(RESEARCHER_KEY, JSON.stringify(store));
  } catch {
    console.warn('Failed to save researcher observations');
  }
}

// ─── CSV export ─────────────────────────────────────────────────────

export function researcherStoreToCsv(store: Record<string, ResearcherParticipantData>): string {
  const entries = Object.values(store).filter((p) => p.participantId);
  if (!entries.length) return '';

  const headers: string[] = ['participantId', 'toolOrder'];
  const tools: ToolId[] = ['motiongen', 'unityai'];
  for (const tool of tools) {
    const prefix = tool === 'motiongen' ? 'MG' : 'UA';
    for (const task of TASKS) {
      const tp = `${prefix}_T${task.id}`;
      headers.push(
        `${tp}_startTime`, `${tp}_endTime`,
        `${tp}_generationsAttempted`, `${tp}_variantsReviewed`,
        `${tp}_helpRequests`, `${tp}_completed`, `${tp}_skipped`, `${tp}_notes`,
      );
    }
  }

  const escape = (v: string) =>
    v.includes(',') || v.includes('"') || v.includes('\n')
      ? `"${v.replace(/"/g, '""')}"`
      : v;

  const rows = entries.map((p) => {
    const vals: string[] = [p.participantId, p.toolOrder.join(' \u2192 ')];
    for (const tool of tools) {
      for (const task of TASKS) {
        const obs = p.observations[tool]?.[task.id];
        if (!obs) {
          vals.push('', '', '', '', '', '', '', '');
          continue;
        }
        vals.push(
          obs.taskStartTime,
          obs.taskEndTime,
          obs.generationsAttempted == null ? '' : String(obs.generationsAttempted),
          obs.variantsReviewed == null ? '' : String(obs.variantsReviewed),
          obs.helpRequests == null ? '' : String(obs.helpRequests),
          obs.taskCompleted == null ? '' : String(obs.taskCompleted),
          String(obs.skipped),
          obs.confusionNotes,
        );
      }
    }
    return vals.map(escape).join(',');
  });

  return headers.map(escape).join(',') + '\n' + rows.join('\n');
}
