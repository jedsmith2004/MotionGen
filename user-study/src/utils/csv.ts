import type { StudySession, ToolId } from '../types/study';
import { TASKS } from '../data/tasks';

/**
 * Flatten a StudySession into a single CSV row (header + data).
 * Returns a string with two lines: headers and values.
 */
export function sessionToCsv(session: StudySession): string {
  const headers: string[] = [];
  const values: string[] = [];

  const add = (h: string, v: string | number | boolean | null | undefined) => {
    headers.push(h);
    values.push(v == null ? '' : String(v));
  };

  // ── Participant info ──
  add('participantId', session.participantId);
  add('participantName', session.participantName);
  add('toolOrder', session.toolOrder.join(' → '));
  add('sessionStartTime', session.sessionStartTime);
  add('sessionEndTime', session.sessionEndTime);

  // ── Pre-study ──
  add('PS1', session.preStudy.PS1);
  add('PS2', session.preStudy.PS2);
  add('PS3', session.preStudy.PS3);
  add('PS4', session.preStudy.PS4);
  add('PS5', session.preStudy.PS5.join('; '));
  add('PS6', session.preStudy.PS6);
  add('PS7', session.preStudy.PS7);
  add('PS8', session.preStudy.PS8);

  // ── Per-tool data ──
  const tools: ToolId[] = ['motiongen', 'unityai'];
  for (const tool of tools) {
    const prefix = tool === 'motiongen' ? 'MG' : 'UA';
    const block = session[tool];

    for (const task of TASKS) {
      const t = block.tasks[task.id];
      const tp = `${prefix}_T${task.id}`;
      add(`${tp}_startTime`, t.observation.taskStartTime);
      add(`${tp}_endTime`, t.observation.taskEndTime);
      add(`${tp}_generationsAttempted`, t.observation.generationsAttempted);
      add(`${tp}_variantsReviewed`, t.observation.variantsReviewed);
      add(`${tp}_helpRequests`, t.observation.helpRequests);
      add(`${tp}_completed`, t.observation.taskCompleted);
      add(`${tp}_skipped`, t.observation.skipped);
      add(`${tp}_confusionNotes`, t.observation.confusionNotes);
      add(`${tp}_TQ1`, t.rating.TQ1);
      add(`${tp}_TQ2`, t.rating.TQ2);
      add(`${tp}_TQ3`, t.rating.TQ3);
    }

    // SUS
    for (let i = 1; i <= 10; i++) {
      const key = `SUS${i}` as keyof typeof block.questionnaire.sus;
      add(`${prefix}_SUS${i}`, block.questionnaire.sus[key]);
    }

    // Custom tool items
    for (let i = 1; i <= 6; i++) {
      const key = `PT${i}` as keyof typeof block.questionnaire.custom;
      add(`${prefix}_PT${i}`, block.questionnaire.custom[key]);
    }
  }

  // ── MotionGen diagnostic ──
  for (let i = 1; i <= 7; i++) {
    const key = `MG${i}` as keyof typeof session.motiongenDiagnostic;
    add(`DIAG_MG${i}`, session.motiongenDiagnostic[key]);
  }

  // ── NASA-TLX ──
  for (const tool of tools) {
    const prefix = tool === 'motiongen' ? 'MG' : 'UA';
    const tlx = session.nasaTlx[tool];
    add(`${prefix}_TLX_mentalDemand`, tlx.mentalDemand);
    add(`${prefix}_TLX_physicalDemand`, tlx.physicalDemand);
    add(`${prefix}_TLX_temporalDemand`, tlx.temporalDemand);
    add(`${prefix}_TLX_performance`, tlx.performance);
    add(`${prefix}_TLX_effort`, tlx.effort);
    add(`${prefix}_TLX_frustration`, tlx.frustration);
  }

  // ── Direct comparison ──
  for (let i = 1; i <= 8; i++) {
    const key = `DC${i}` as keyof typeof session.directComparison;
    add(`DC${i}`, session.directComparison[key]);
  }

  // ── Open-ended ──
  for (let i = 1; i <= 6; i++) {
    const key = `OQ${i}` as keyof typeof session.openEnded;
    add(`OQ${i}`, session.openEnded[key]);
  }

  // ── Interview notes ──
  add('interviewNotes', session.interviewNotes);

  const escape = (v: string) => {
    if (v.includes(',') || v.includes('"') || v.includes('\n')) {
      return `"${v.replace(/"/g, '""')}"`;
    }
    return v;
  };

  return headers.map(escape).join(',') + '\n' + values.map(escape).join(',');
}

export function downloadCsv(session: StudySession): void {
  const csv = sessionToCsv(session);
  const blob = new Blob([csv], { type: 'text/csv;charset=utf-8;' });
  const url = URL.createObjectURL(blob);
  const a = document.createElement('a');
  a.href = url;
  a.download = `user-study-${session.participantId || 'unknown'}-${Date.now()}.csv`;
  a.click();
  URL.revokeObjectURL(url);
}

/**
 * Append a session to an existing aggregate CSV.
 * If no existing CSV is provided, creates one with headers.
 */
export function appendToCsv(existingCsv: string | null, session: StudySession): string {
  const csv = sessionToCsv(session);
  const [headers, row] = csv.split('\n');
  if (!existingCsv) {
    return headers + '\n' + row;
  }
  // Existing CSV already has headers — just append the row
  return existingCsv.trimEnd() + '\n' + row;
}

/**
 * Generate a CSV with one row per participant from all stored sessions.
 */
export function allSessionsToCsv(sessions: Record<string, StudySession>): string {
  const entries = Object.values(sessions).filter((s) => s.participantId);
  if (entries.length === 0) return '';
  const rows = entries.map((s) => sessionToCsv(s));
  const header = rows[0].split('\n')[0];
  const dataRows = rows.map((r) => r.split('\n')[1]);
  return header + '\n' + dataRows.join('\n');
}
