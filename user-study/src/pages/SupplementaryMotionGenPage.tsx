import { useNavigate } from 'react-router-dom';
import { useStudy } from '../context/useStudy';
import PageShell from '../components/PageShell';
import { SUPPLEMENTARY_TASKS } from '../data/tasks';
import { TOTAL_STEPS } from '../App';

export default function SupplementaryMotionGenPage() {
  const { dispatch } = useStudy();
  const navigate = useNavigate();
  const step = 24;

  const handleNext = () => {
    dispatch({ type: 'SET_STEP', step: step + 1 });
    navigate('/motiongen-diagnostic');
  };

  return (
    <PageShell
      title="Optional MotionGen-Only Supplementary Tasks"
      subtitle="Run these only if time allows. They are not part of the primary comparative statistics."
      step={step}
      totalSteps={TOTAL_STEPS}
      onNext={handleNext}
      nextLabel="Continue to MotionGen Diagnostic"
    >
      <div className="info-card">
        <h3>Reporting Rule</h3>
        <p>
          Report these as MotionGen-only exploratory findings and workflow differentiation evidence.
          Do not pool them into the same inferential comparison as the four core tasks.
        </p>
      </div>

      {SUPPLEMENTARY_TASKS.map((task) => (
        <div key={task.id} className="info-card">
          <h3>{task.id}. {task.title}</h3>
          <p><strong>Goal:</strong> {task.goal}</p>
          <p><strong>Example brief:</strong> {task.exampleBrief}</p>
          <p><strong>Why include it:</strong> {task.whyInclude}</p>
          <div>
            <strong>Suggested measures:</strong>
            <ul>
              {task.suggestedMeasures.map((measure) => (
                <li key={measure}>{measure}</li>
              ))}
            </ul>
          </div>
        </div>
      ))}
    </PageShell>
  );
}