import { createContext, type Dispatch } from 'react';
import type {
  StudySession, ToolId, TaskRating, ResearcherObservation,
  SusResponses, CustomToolResponses, MotionGenDiagnostic, NasaTlxDimension,
  DirectComparison, OpenEndedResponses, PreStudyResponses,
} from '../types/study';

export type StudyAction =
  | { type: 'INIT_SESSION'; participantId: string; participantName: string; toolOrder: [ToolId, ToolId] }
  | { type: 'SET_STEP'; step: number }
  | { type: 'SET_PRE_STUDY'; data: Partial<PreStudyResponses> }
  | { type: 'SET_TASK_OBSERVATION'; tool: ToolId; taskId: number; data: Partial<ResearcherObservation> }
  | { type: 'SET_TASK_RATING'; tool: ToolId; taskId: number; data: Partial<TaskRating> }
  | { type: 'SET_SUS'; tool: ToolId; data: Partial<SusResponses> }
  | { type: 'SET_CUSTOM_TOOL'; tool: ToolId; data: Partial<CustomToolResponses> }
  | { type: 'SET_MG_DIAGNOSTIC'; data: Partial<MotionGenDiagnostic> }
  | { type: 'SET_NASA_TLX'; tool: ToolId; data: Partial<NasaTlxDimension> }
  | { type: 'SET_DIRECT_COMPARISON'; data: Partial<DirectComparison> }
  | { type: 'SET_OPEN_ENDED'; data: Partial<OpenEndedResponses> }
  | { type: 'SET_INTERVIEW_NOTES'; notes: string }
  | { type: 'END_SESSION' }
  | { type: 'RESET' };

export interface StudyContextValue {
  state: StudySession;
  dispatch: Dispatch<StudyAction>;
}

export const StudyContext = createContext<StudyContextValue | null>(null);