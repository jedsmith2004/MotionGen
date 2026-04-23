import { useNavigate } from 'react-router-dom';
import { useStudy } from '../context/useStudy';
import PageShell from '../components/PageShell';
import { OPEN_ENDED_QUESTIONS } from '../data/questions';
import type { OpenEndedResponses } from '../types/study';
import { TOTAL_STEPS } from '../App';

export default function OpenEndedPage() {
  const { state, dispatch } = useStudy();
  const navigate = useNavigate();
  const step = 25;
  const oe = state.openEnded;

  const handleNext = () => {
    dispatch({ type: 'SET_STEP', step: step + 1 });
    navigate('/interview');
  };

  return (
    <PageShell
      title="Open-Ended Questions"
      subtitle="Please share your thoughts in your own words."
      step={step}
      totalSteps={TOTAL_STEPS}
      onNext={handleNext}
    >
      {OPEN_ENDED_QUESTIONS.map((q) => {
        const key = q.id as keyof OpenEndedResponses;
        return (
          <div key={q.id} className="question-block">
            <label className="question-label">{q.id}. {q.text}</label>
            <textarea
              rows={3}
              value={oe[key]}
              onChange={(e) => dispatch({ type: 'SET_OPEN_ENDED', data: { [key]: e.target.value } })}
              placeholder="Type your answer..."
            />
          </div>
        );
      })}
    </PageShell>
  );
}
