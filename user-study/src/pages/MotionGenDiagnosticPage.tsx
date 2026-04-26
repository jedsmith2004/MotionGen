import { useNavigate } from 'react-router-dom';
import { useStudy } from '../context/useStudy';
import PageShell from '../components/PageShell';
import LikertScale from '../components/LikertScale';
import { MOTIONGEN_DIAGNOSTIC_QUESTIONS } from '../data/questions';
import type { MotionGenDiagnostic, LikertValue } from '../types/study';
import { TOTAL_STEPS } from '../App';

export default function MotionGenDiagnosticPage() {
  const { state, dispatch } = useStudy();
  const navigate = useNavigate();

  const diag = state.motiongenDiagnostic;

  const step = 25;

  const handleNext = () => {
    dispatch({ type: 'SET_STEP', step: step + 1 });
    navigate('/open-ended');
  };

  return (
    <PageShell
      title="MotionGen-Only Diagnostic Items"
      subtitle="Rate each MotionGen-specific feature after the full study. Select N/A if you did not use it, including the optional supplementary tasks."
      step={step}
      totalSteps={TOTAL_STEPS}
      onNext={handleNext}
    >
      {MOTIONGEN_DIAGNOSTIC_QUESTIONS.map((q) => {
        const key = q.id as keyof MotionGenDiagnostic;
        const val = diag[key];
        const isNA = val === 'N/A';
        const numVal = typeof val === 'number' ? val : null;

        return (
          <div key={q.id} className="question-block">
            <label className="question-label">{q.id}. {q.text}</label>
            <LikertScale
              id={`diag-${q.id}`}
              points={7}
              value={numVal}
              onChange={(v) => dispatch({ type: 'SET_MG_DIAGNOSTIC', data: { [key]: v as LikertValue } })}
              lowLabel="Strongly disagree"
              highLabel="Strongly agree"
              showNA
              naSelected={isNA}
              onNAChange={(na) => {
                if (na) dispatch({ type: 'SET_MG_DIAGNOSTIC', data: { [key]: 'N/A' } });
              }}
            />
          </div>
        );
      })}
    </PageShell>
  );
}
