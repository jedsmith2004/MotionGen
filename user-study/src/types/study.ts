// ─── Tool identifiers ───────────────────────────────────────────────
export type ToolId = 'motiongen' | 'unityai';

export const TOOL_LABELS: Record<ToolId, string> = {
  motiongen: 'MotionGen',
  unityai: 'UnityAI',
};

// ─── Question response types ────────────────────────────────────────
export type LikertValue = 1 | 2 | 3 | 4 | 5 | 6 | 7 | null;
export type SusValue = 1 | 2 | 3 | 4 | 5 | null;

export interface PreStudyResponses {
  PS1: string; // age range
  PS2: string; // role / course
  PS3: string; // Unity experience
  PS4: string; // animation experience
  PS5: string[]; // tools used before (checklist)
  PS6: string; // UnityAI familiarity
  PS7: string; // text-to-motion familiarity
  PS8: LikertValue; // confidence
}

export interface TaskRating {
  TQ1: LikertValue; // satisfaction
  TQ2: LikertValue; // ease
  TQ3: LikertValue; // task-specific
}

export interface ResearcherObservation {
  taskStartTime: string;
  taskEndTime: string;
  generationsAttempted: number | null;
  variantsReviewed: number | null;
  helpRequests: number | null;
  taskCompleted: boolean | null;
  confusionNotes: string;
  skipped: boolean;
}

export interface TaskData {
  observation: ResearcherObservation;
  rating: TaskRating;
}

export interface SusResponses {
  SUS1: SusValue;
  SUS2: SusValue;
  SUS3: SusValue;
  SUS4: SusValue;
  SUS5: SusValue;
  SUS6: SusValue;
  SUS7: SusValue;
  SUS8: SusValue;
  SUS9: SusValue;
  SUS10: SusValue;
}

export interface CustomToolResponses {
  PT1: LikertValue;
  PT2: LikertValue;
  PT3: LikertValue;
  PT4: LikertValue;
  PT5: LikertValue;
  PT6: LikertValue;
}

export interface ToolQuestionnaire {
  sus: SusResponses;
  custom: CustomToolResponses;
}

export interface MotionGenDiagnostic {
  MG1: LikertValue | 'N/A';
  MG2: LikertValue | 'N/A';
  MG3: LikertValue | 'N/A';
  MG4: LikertValue | 'N/A';
  MG5: LikertValue | 'N/A';
  MG6: LikertValue | 'N/A';
  MG7: LikertValue | 'N/A';
}

export interface NasaTlxDimension {
  mentalDemand: number | null;    // 1-21
  physicalDemand: number | null;
  temporalDemand: number | null;
  performance: number | null;
  effort: number | null;
  frustration: number | null;
}

export interface DirectComparison {
  DC1: LikertValue;
  DC2: LikertValue;
  DC3: LikertValue;
  DC4: LikertValue;
  DC5: LikertValue;
  DC6: LikertValue;
  DC7: LikertValue;
  DC8: LikertValue;
}

export interface OpenEndedResponses {
  OQ1: string;
  OQ2: string;
  OQ3: string;
  OQ4: string;
  OQ5: string;
  OQ6: string;
}

export interface ToolBlock {
  tasks: Record<number, TaskData>; // 1-4
  questionnaire: ToolQuestionnaire;
}

export interface StudySession {
  // Participant info
  participantId: string;
  participantName: string;
  toolOrder: [ToolId, ToolId]; // first tool, second tool
  sessionStartTime: string;

  // Pre-study
  preStudy: PreStudyResponses;

  // Per-tool data
  motiongen: ToolBlock;
  unityai: ToolBlock;

  // MotionGen-only diagnostic
  motiongenDiagnostic: MotionGenDiagnostic;

  // Post-study (collected once after both tools)
  nasaTlx: Record<ToolId, NasaTlxDimension>;
  directComparison: DirectComparison;
  openEnded: OpenEndedResponses;
  interviewNotes: string;

  // Meta
  sessionEndTime: string;
  currentStep: number;
}

// ─── Defaults ───────────────────────────────────────────────────────

export function createEmptyTaskData(): TaskData {
  return {
    observation: {
      taskStartTime: '',
      taskEndTime: '',
      generationsAttempted: null,
      variantsReviewed: null,
      helpRequests: null,
      taskCompleted: null,
      confusionNotes: '',
      skipped: false,
    },
    rating: { TQ1: null, TQ2: null, TQ3: null },
  };
}

export function createEmptyToolBlock(): ToolBlock {
  return {
    tasks: {
      1: createEmptyTaskData(),
      2: createEmptyTaskData(),
      3: createEmptyTaskData(),
      4: createEmptyTaskData(),
    },
    questionnaire: {
      sus: {
        SUS1: null, SUS2: null, SUS3: null, SUS4: null, SUS5: null,
        SUS6: null, SUS7: null, SUS8: null, SUS9: null, SUS10: null,
      },
      custom: { PT1: null, PT2: null, PT3: null, PT4: null, PT5: null, PT6: null },
    },
  };
}

export function createEmptyNasaTlx(): NasaTlxDimension {
  return {
    mentalDemand: null,
    physicalDemand: null,
    temporalDemand: null,
    performance: null,
    effort: null,
    frustration: null,
  };
}

export function createEmptySession(): StudySession {
  return {
    participantId: '',
    participantName: '',
    toolOrder: ['motiongen', 'unityai'],
    sessionStartTime: '',
    preStudy: {
      PS1: '', PS2: '', PS3: '', PS4: '',
      PS5: [], PS6: '', PS7: '', PS8: null,
    },
    motiongen: createEmptyToolBlock(),
    unityai: createEmptyToolBlock(),
    motiongenDiagnostic: {
      MG1: null, MG2: null, MG3: null, MG4: null,
      MG5: null, MG6: null, MG7: null,
    },
    nasaTlx: {
      motiongen: createEmptyNasaTlx(),
      unityai: createEmptyNasaTlx(),
    },
    directComparison: {
      DC1: null, DC2: null, DC3: null, DC4: null, DC5: null,
      DC6: null, DC7: null, DC8: null,
    },
    openEnded: { OQ1: '', OQ2: '', OQ3: '', OQ4: '', OQ5: '', OQ6: '' },
    interviewNotes: '',
    sessionEndTime: '',
    currentStep: 0,
  };
}
