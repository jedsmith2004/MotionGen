import { BrowserRouter, Routes, Route, Navigate } from 'react-router-dom';
import { StudyProvider } from './context/StudyContext';
import WelcomePage from './pages/WelcomePage';
import PreStudyPage from './pages/PreStudyPage';
import ToolBriefingPage from './pages/ToolBriefingPage';
import TaskPage from './pages/TaskPage';
import TaskRatingPage from './pages/TaskRatingPage';
import ToolQuestionnairePage from './pages/ToolQuestionnairePage';
import MotionGenDiagnosticPage from './pages/MotionGenDiagnosticPage';
import NasaTlxPage from './pages/NasaTlxPage';
import DirectComparisonPage from './pages/DirectComparisonPage';
import SupplementaryMotionGenPage from './pages/SupplementaryMotionGenPage';
import OpenEndedPage from './pages/OpenEndedPage';
import InterviewPage from './pages/InterviewPage';
import CompletionPage from './pages/CompletionPage';
import ResearcherPanel from './pages/ResearcherPanel';
import ScrollToTop from './components/ScrollToTop';

/*
  Step count (used for progress bar):
  1  = Pre-study
  2  = Tool A briefing
  3-10 = Tool A Tasks (4 tasks × 2 pages: task + rating)
  11 = Tool A questionnaire
  12 = Tool B briefing
  13-20 = Tool B Tasks (4 tasks × 2 pages: task + rating)
  21 = Tool B questionnaire
  22 = NASA-TLX
  23 = Direct comparison
  24 = Optional supplementary MotionGen-only tasks
  25 = MotionGen diagnostic
  26 = Open-ended
  27 = Interview

  Researcher observations are in a separate panel at /researcher
*/
export const TOTAL_STEPS = 27;

export default function App() {
  return (
    <StudyProvider>
      <BrowserRouter>
        <ScrollToTop />
        <Routes>
          <Route path="/" element={<WelcomePage />} />
          <Route path="/pre-study" element={<PreStudyPage />} />
          <Route path="/briefing/:toolId" element={<ToolBriefingPage />} />
          <Route path="/task/:toolId/:taskId" element={<TaskPage />} />
          <Route path="/task-rating/:toolId/:taskId" element={<TaskRatingPage />} />
          <Route path="/tool-questionnaire/:toolId" element={<ToolQuestionnairePage />} />
          <Route path="/motiongen-diagnostic" element={<MotionGenDiagnosticPage />} />
          <Route path="/nasa-tlx" element={<NasaTlxPage />} />
          <Route path="/direct-comparison" element={<DirectComparisonPage />} />
          <Route path="/supplementary-motiongen" element={<SupplementaryMotionGenPage />} />
          <Route path="/open-ended" element={<OpenEndedPage />} />
          <Route path="/interview" element={<InterviewPage />} />
          <Route path="/complete" element={<CompletionPage />} />
          <Route path="/researcher" element={<ResearcherPanel />} />
          <Route path="*" element={<Navigate to="/" replace />} />
        </Routes>
      </BrowserRouter>
    </StudyProvider>
  );
}
