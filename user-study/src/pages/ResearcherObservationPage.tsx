import { useParams, useNavigate } from 'react-router-dom';
import { useStudy } from '../context/useStudy';
import PageShell from '../components/PageShell';
import { TOOL_LABELS, type ToolId } from '../types/study';
import { TASKS } from '../data/tasks';
import { TOTAL_STEPS } from '../App';
import './TaskPage.css';

export default function ResearcherObservationPage() {
  const { toolId, taskId: taskIdStr } = useParams<{ toolId: string; taskId: string }>();
  const tool = toolId as ToolId;
  const taskId = Number(taskIdStr);
  const task = TASKS.find((t) => t.id === taskId)!;
  const { state, dispatch } = useStudy();
  const navigate = useNavigate();

  const toolIndex = state.toolOrder.indexOf(tool);
  const baseStep = toolIndex === 0 ? 5 : 23;
  const step = baseStep + (taskId - 1) * 3;

  const obs = state[tool].tasks[taskId].observation;

  const updateObs = (data: Partial<typeof obs>) => {
    dispatch({ type: 'SET_TASK_OBSERVATION', tool, taskId, data });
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
      title={`Task ${taskId}: Researcher Observations`}
      subtitle={`${task.title} — ${TOOL_LABELS[tool]}`}
      step={step}
      totalSteps={TOTAL_STEPS}
      onNext={handleNext}
      nextLabel={taskId < TASKS[TASKS.length - 1].id ? 'Next Task' : 'Finish Tool Block'}
    >
      <p className="section-hint">
        Fill in these fields based on what you observed during the task.
        This page is for the researcher only.
      </p>

      <div className="obs-grid">
        <div className="form-group">
          <label>Task Start Time</label>
          <input type="text" placeholder="e.g. 14:05" value={obs.taskStartTime}
            onChange={(e) => updateObs({ taskStartTime: e.target.value })} />
        </div>
        <div className="form-group">
          <label>Task End Time</label>
          <input type="text" placeholder="e.g. 14:12" value={obs.taskEndTime}
            onChange={(e) => updateObs({ taskEndTime: e.target.value })} />
        </div>

        {task.observationFields.generationsAttempted && (
          <div className="form-group">
            <label>Generations Attempted</label>
            <input type="number" min={0} value={obs.generationsAttempted ?? ''}
              onChange={(e) => updateObs({ generationsAttempted: e.target.value === '' ? null : Number(e.target.value) })} />
          </div>
        )}

        {task.observationFields.variantsReviewed && (
          <div className="form-group">
            <label>Variants Reviewed</label>
            <input type="number" min={0} value={obs.variantsReviewed ?? ''}
              onChange={(e) => updateObs({ variantsReviewed: e.target.value === '' ? null : Number(e.target.value) })} />
          </div>
        )}

        <div className="form-group">
          <label>Help Requests</label>
          <input type="number" min={0} value={obs.helpRequests ?? ''}
            onChange={(e) => updateObs({ helpRequests: e.target.value === '' ? null : Number(e.target.value) })} />
        </div>

        <div className="form-group">
          <label>Task Completed?</label>
          <div className="radio-inline">
            <label className={`radio-option ${obs.taskCompleted === true ? 'selected' : ''}`}>
              <input type="radio" name={`completed-${tool}-${taskId}`}
                checked={obs.taskCompleted === true}
                onChange={() => updateObs({ taskCompleted: true })} />
              <span>Yes</span>
            </label>
            <label className={`radio-option ${obs.taskCompleted === false ? 'selected' : ''}`}>
              <input type="radio" name={`completed-${tool}-${taskId}`}
                checked={obs.taskCompleted === false}
                onChange={() => updateObs({ taskCompleted: false })} />
              <span>No</span>
            </label>
          </div>
        </div>
      </div>

      <div className="form-group">
        <label>Confusion / Recovery / Think-Aloud Notes</label>
        <textarea
          rows={4}
          placeholder="Notable observations, confusion points, recovery behaviours, think-aloud comments..."
          value={obs.confusionNotes}
          onChange={(e) => updateObs({ confusionNotes: e.target.value })}
        />
      </div>
    </PageShell>
  );
}
