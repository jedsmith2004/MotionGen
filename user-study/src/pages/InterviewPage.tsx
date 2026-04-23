import { useNavigate } from 'react-router-dom';
import { useStudy } from '../context/useStudy';
import PageShell from '../components/PageShell';
import { INTERVIEW_PROMPTS } from '../data/questions';
import { TOTAL_STEPS } from '../App';

export default function InterviewPage() {
  const { state, dispatch } = useStudy();
  const navigate = useNavigate();
  const step = 26;

  const handleNext = () => {
    dispatch({ type: 'END_SESSION' });
    dispatch({ type: 'SET_STEP', step: step + 1 });
    navigate('/complete');
  };

  return (
    <PageShell
      title="Semi-Structured Interview"
      subtitle="Researcher: use these prompts to guide the debrief conversation. Type notes below."
      step={step}
      totalSteps={TOTAL_STEPS}
      onNext={handleNext}
      nextLabel="Finish Session"
    >
      <div className="info-card">
        <h3>Interview Prompts</h3>
        <ol>
          {INTERVIEW_PROMPTS.map((p, i) => (
            <li key={i} style={{ marginBottom: '0.5rem' }}>{p}</li>
          ))}
        </ol>
      </div>

      <div className="question-block">
        <label className="question-label">Researcher Notes</label>
        <textarea
          rows={12}
          value={state.interviewNotes}
          onChange={(e) => dispatch({ type: 'SET_INTERVIEW_NOTES', notes: e.target.value })}
          placeholder="Type interview notes here..."
        />
      </div>
    </PageShell>
  );
}
