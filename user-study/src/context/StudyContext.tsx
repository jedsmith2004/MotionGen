import { useReducer, useEffect, type ReactNode } from 'react';
import type { StudySession, TaskData } from '../types/study';
import { createEmptySession } from '../types/study';
import { saveSession, loadSession } from '../utils/storage';
import { StudyContext, type StudyAction } from './studyContextShared';

// ─── Actions ────────────────────────────────────────────────────────

function reducer(state: StudySession, action: StudyAction): StudySession {
  switch (action.type) {
    case 'INIT_SESSION':
      return {
        ...createEmptySession(),
        participantId: action.participantId,
        participantName: action.participantName,
        toolOrder: action.toolOrder,
        sessionStartTime: new Date().toISOString(),
        currentStep: 1,
      };

    case 'SET_STEP':
      return { ...state, currentStep: action.step };

    case 'SET_PRE_STUDY':
      return { ...state, preStudy: { ...state.preStudy, ...action.data } };

    case 'SET_TASK_OBSERVATION': {
      const tool = action.tool;
      const block = state[tool];
      const task: TaskData = {
        ...block.tasks[action.taskId],
        observation: { ...block.tasks[action.taskId].observation, ...action.data },
      };
      return {
        ...state,
        [tool]: { ...block, tasks: { ...block.tasks, [action.taskId]: task } },
      };
    }

    case 'SET_TASK_RATING': {
      const tool = action.tool;
      const block = state[tool];
      const task: TaskData = {
        ...block.tasks[action.taskId],
        rating: { ...block.tasks[action.taskId].rating, ...action.data },
      };
      return {
        ...state,
        [tool]: { ...block, tasks: { ...block.tasks, [action.taskId]: task } },
      };
    }

    case 'SET_SUS': {
      const tool = action.tool;
      const block = state[tool];
      return {
        ...state,
        [tool]: {
          ...block,
          questionnaire: {
            ...block.questionnaire,
            sus: { ...block.questionnaire.sus, ...action.data },
          },
        },
      };
    }

    case 'SET_CUSTOM_TOOL': {
      const tool = action.tool;
      const block = state[tool];
      return {
        ...state,
        [tool]: {
          ...block,
          questionnaire: {
            ...block.questionnaire,
            custom: { ...block.questionnaire.custom, ...action.data },
          },
        },
      };
    }

    case 'SET_MG_DIAGNOSTIC':
      return { ...state, motiongenDiagnostic: { ...state.motiongenDiagnostic, ...action.data } };

    case 'SET_NASA_TLX':
      return {
        ...state,
        nasaTlx: { ...state.nasaTlx, [action.tool]: { ...state.nasaTlx[action.tool], ...action.data } },
      };

    case 'SET_DIRECT_COMPARISON':
      return { ...state, directComparison: { ...state.directComparison, ...action.data } };

    case 'SET_OPEN_ENDED':
      return { ...state, openEnded: { ...state.openEnded, ...action.data } };

    case 'SET_INTERVIEW_NOTES':
      return { ...state, interviewNotes: action.notes };

    case 'END_SESSION':
      return { ...state, sessionEndTime: new Date().toISOString() };

    case 'RESET':
      return createEmptySession();

    default:
      return state;
  }
}

export function StudyProvider({ children }: { children: ReactNode }) {
  const [state, dispatch] = useReducer(reducer, null, () => {
    return loadSession() || createEmptySession();
  });

  // Auto-save on every state change
  useEffect(() => {
    saveSession(state);
  }, [state]);

  return (
    <StudyContext.Provider value={{ state, dispatch }}>
      {children}
    </StudyContext.Provider>
  );
}
