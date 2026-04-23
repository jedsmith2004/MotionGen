import { useContext } from 'react';
import { StudyContext } from './studyContextShared';

export function useStudy() {
  const ctx = useContext(StudyContext);
  if (!ctx) throw new Error('useStudy must be used within StudyProvider');
  return ctx;
}