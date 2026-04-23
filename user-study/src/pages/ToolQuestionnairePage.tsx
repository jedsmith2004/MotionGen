import { useParams, useNavigate } from 'react-router-dom';
import { useStudy } from '../context/useStudy';
import PageShell from '../components/PageShell';
import LikertScale from '../components/LikertScale';
import { TOOL_LABELS, type ToolId, type SusValue, type LikertValue } from '../types/study';
import { SUS_QUESTIONS, CUSTOM_TOOL_QUESTIONS } from '../data/questions';
import { TOTAL_STEPS } from '../App';

export default function ToolQuestionnairePage() {
  const { toolId } = useParams<{ toolId: string }>();
  const tool = toolId as ToolId;
  const { state, dispatch } = useStudy();
  const navigate = useNavigate();

  const toolIndex = state.toolOrder.indexOf(tool);
  const step = toolIndex === 0 ? 11 : state.toolOrder[0] === 'motiongen' ? 22 : 21;

  const sus = state[tool].questionnaire.sus;
  const custom = state[tool].questionnaire.custom;

  const handleNext = () => {
    dispatch({ type: 'SET_STEP', step: step + 1 });
    if (toolIndex === 0) {
      // If this was the MotionGen block, go to MG diagnostic; otherwise go to second tool briefing
      if (tool === 'motiongen') {
        navigate('/motiongen-diagnostic');
      } else {
        navigate(`/briefing/${state.toolOrder[1]}`);
      }
    } else {
      // Second tool done
      if (tool === 'motiongen') {
        navigate('/motiongen-diagnostic');
      } else {
        navigate('/nasa-tlx');
      }
    }
  };

  return (
    <PageShell
      title={`${TOOL_LABELS[tool]} Questionnaire`}
      subtitle="System usability and workflow evaluation"
      step={step}
      totalSteps={TOTAL_STEPS}
      onNext={handleNext}
    >
      <h2 className="section-title">System Usability Scale (SUS)</h2>
      <p className="section-hint">Rate each statement from 1 (Strongly disagree) to 5 (Strongly agree).</p>

      {SUS_QUESTIONS.map((q) => {
        const key = q.id as keyof typeof sus;
        return (
          <div key={q.id} className="question-block">
            <label className="question-label">{q.id}. {q.text}</label>
            <LikertScale
              id={`${tool}-${q.id}`}
              points={5}
              value={sus[key]}
              onChange={(v) => dispatch({ type: 'SET_SUS', tool, data: { [key]: v as SusValue } })}
              lowLabel="Strongly disagree"
              highLabel="Strongly agree"
            />
          </div>
        );
      })}

      <hr className="section-divider" />

      <h2 className="section-title">Workflow Evaluation</h2>
      <p className="section-hint">Rate each statement from 1 (Strongly disagree) to 7 (Strongly agree).</p>

      {CUSTOM_TOOL_QUESTIONS.map((q) => {
        const key = q.id as keyof typeof custom;
        return (
          <div key={q.id} className="question-block">
            <label className="question-label">{q.id}. {q.text}</label>
            <LikertScale
              id={`${tool}-${q.id}`}
              points={7}
              value={custom[key]}
              onChange={(v) => dispatch({ type: 'SET_CUSTOM_TOOL', tool, data: { [key]: v as LikertValue } })}
              lowLabel="Strongly disagree"
              highLabel="Strongly agree"
            />
          </div>
        );
      })}
    </PageShell>
  );
}
