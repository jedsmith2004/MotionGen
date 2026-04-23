import { useParams, useNavigate } from 'react-router-dom';
import { useStudy } from '../context/useStudy';
import PageShell from '../components/PageShell';
import LikertScale from '../components/LikertScale';
import { TOOL_LABELS, type ToolId, type LikertValue } from '../types/study';
import { TASK_RATING_SHARED, TASK_SPECIFIC_QUESTIONS } from '../data/questions';
import { TASKS } from '../data/tasks';
import { TOTAL_STEPS } from '../App';

export default function TaskRatingPage() {
  const { toolId, taskId: taskIdStr } = useParams<{ toolId: string; taskId: string }>();
  const tool = toolId as ToolId;
  const taskId = Number(taskIdStr);
  const task = TASKS.find((t) => t.id === taskId)!;
  const { state, dispatch } = useStudy();
  const navigate = useNavigate();

  const toolIndex = state.toolOrder.indexOf(tool);
  const baseStep = toolIndex === 0 ? 4 : state.toolOrder[0] === 'motiongen' ? 15 : 14;
  const step = baseStep + (taskId - 1) * 2;

  const rating = state[tool].tasks[taskId].rating;
  const specific = TASK_SPECIFIC_QUESTIONS[taskId];

  const allQuestions = [...TASK_RATING_SHARED, specific];
  const allFilled = rating.TQ1 !== null && rating.TQ2 !== null && rating.TQ3 !== null;

  const update = (key: 'TQ1' | 'TQ2' | 'TQ3', v: LikertValue) => {
    dispatch({ type: 'SET_TASK_RATING', tool, taskId, data: { [key]: v } });
  };

  const handleNext = () => {
    dispatch({ type: 'SET_STEP', step: step + 1 });
    if (taskId < TASKS[TASKS.length - 1].id) {
      navigate(`/task/${tool}/${taskId + 1}`);
    } else {
      navigate(`/tool-questionnaire/${tool}`);
    }
  };

  return (
    <PageShell
      title={`Task ${taskId} Rating`}
      subtitle={`${task.title} — ${TOOL_LABELS[tool]}`}
      step={step}
      totalSteps={TOTAL_STEPS}
      onNext={handleNext}
      nextDisabled={!allFilled}
    >
      <p className="section-hint">Rate your experience on a scale of 1 (Strongly disagree) to 7 (Strongly agree).</p>

      {allQuestions.map((q, i) => {
        const key = q.id as 'TQ1' | 'TQ2' | 'TQ3';
        return (
          <div key={q.id} className="question-block">
            <label className="question-label">{q.text}</label>
            <LikertScale
              id={`${tool}-${taskId}-${q.id}-${i}`}
              points={7}
              value={rating[key]}
              onChange={(v) => update(key, v as LikertValue)}
              lowLabel="Strongly disagree"
              highLabel="Strongly agree"
            />
          </div>
        );
      })}
    </PageShell>
  );
}
