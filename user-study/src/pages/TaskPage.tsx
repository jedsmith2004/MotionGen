import { useParams, useNavigate } from 'react-router-dom';
import { useStudy } from '../context/useStudy';
import PageShell from '../components/PageShell';
import { TOOL_LABELS, type ToolId } from '../types/study';
import { TASKS } from '../data/tasks';
import { TOTAL_STEPS } from '../App';
import './TaskPage.css';

export default function TaskPage() {
  const { toolId, taskId: taskIdStr } = useParams<{ toolId: string; taskId: string }>();
  const tool = toolId as ToolId;
  const taskId = Number(taskIdStr);
  const task = TASKS.find((t) => t.id === taskId)!;
  const { state, dispatch } = useStudy();
  const navigate = useNavigate();

  const toolIndex = state.toolOrder.indexOf(tool);
  const baseStep = toolIndex === 0 ? 3 : 13;
  const step = baseStep + (taskId - 1) * 2;
  const isLastTask = taskId === TASKS[TASKS.length - 1].id;

  const handleNext = () => {
    dispatch({ type: 'SET_STEP', step: step + 1 });
    navigate(`/task-rating/${tool}/${taskId}`);
  };

  return (
    <PageShell
      title={`Task ${taskId}: ${task.title}`}
      subtitle={`Using ${TOOL_LABELS[tool]}`}
      step={step}
      totalSteps={TOTAL_STEPS}
      onNext={handleNext}
      nextLabel="Task Complete — Rate"
    >
      <div className="task-info">
        <div className="info-card">
          <h3>Goal</h3>
          <p>{task.goal}</p>
        </div>

        <div className="info-card">
          <h3>{task.promptLabel ?? 'Prompt'}</h3>
          <p className="task-prompt">{task.prompt}</p>
        </div>

        {task.note && (
          <div className="info-card">
            <h3>{task.noteLabel ?? 'Note'}</h3>
            <p>{task.note}</p>
          </div>
        )}

        <div className="info-card">
          <h3>Workflow Steps ({TOOL_LABELS[tool]})</h3>
          <ol>
            {task.workflows[tool].map((s, i) => (
              <li key={i}>{s.text}</li>
            ))}
          </ol>
        </div>

        {isLastTask && (
          <div className="info-card">
            <strong>Final comparative task.</strong> Any optional MotionGen-only supplementary tasks are handled after the main comparison.
          </div>
        )}
      </div>
    </PageShell>
  );
}
