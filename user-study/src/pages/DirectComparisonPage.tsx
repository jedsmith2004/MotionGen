import { useNavigate } from 'react-router-dom';
import { useStudy } from '../context/useStudy';
import PageShell from '../components/PageShell';
import LikertScale from '../components/LikertScale';
import { DIRECT_COMPARISON_QUESTIONS } from '../data/questions';
import { TOOL_LABELS, type DirectComparison, type LikertValue } from '../types/study';
import { TOTAL_STEPS } from '../App';

export default function DirectComparisonPage() {
  const { state, dispatch } = useStudy();
  const navigate = useNavigate();
  const step = 23;

  const dc = state.directComparison;

  const handleNext = () => {
    dispatch({ type: 'SET_STEP', step: step + 1 });
    navigate('/supplementary-motiongen');
  };

  return (
    <PageShell
      title="Direct Comparison"
      subtitle="Compare the two workflows on each dimension."
      step={step}
      totalSteps={TOTAL_STEPS}
      onNext={handleNext}
    >
      <p className="section-hint">
        1 = Strongly prefer <strong>{TOOL_LABELS.unityai}</strong> &nbsp;|&nbsp;
        4 = No preference &nbsp;|&nbsp;
        7 = Strongly prefer <strong>MotionGen</strong>
      </p>

      {DIRECT_COMPARISON_QUESTIONS.map((q) => {
        const key = q.id as keyof DirectComparison;
        return (
          <div key={q.id} className="question-block">
            <label className="question-label">{q.id}. {q.text}</label>
            <LikertScale
              id={`dc-${q.id}`}
              points={7}
              value={dc[key]}
              onChange={(v) => dispatch({ type: 'SET_DIRECT_COMPARISON', data: { [key]: v as LikertValue } })}
              lowLabel={`Strongly prefer ${TOOL_LABELS.unityai}`}
              midLabel="No preference"
              highLabel="Strongly prefer MotionGen"
            />
          </div>
        );
      })}
    </PageShell>
  );
}
