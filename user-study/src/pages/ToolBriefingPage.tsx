import { useParams, useNavigate } from 'react-router-dom';
import { useStudy } from '../context/useStudy';
import PageShell from '../components/PageShell';
import { TOOL_LABELS, type ToolId } from '../types/study';
import { TOTAL_STEPS } from '../App';

const TOOL_DESCRIPTIONS: Record<ToolId, string> = {
  motiongen: 'MotionGen is a Unity Editor workflow for prompt-based motion generation, candidate comparison, ranking, prompt refinement, and scene-fit editing.',
  unityai: 'UnityAI in this study uses Muse Animate inside the Unity Editor to generate humanoid animation clips from prompts and apply them in Unity.',
};

export default function ToolBriefingPage() {
  const { toolId } = useParams<{ toolId: string }>();
  const tool = toolId as ToolId;
  const { state, dispatch } = useStudy();
  const navigate = useNavigate();

  const toolIndex = state.toolOrder.indexOf(tool);
  const isFirst = toolIndex === 0;
  const step = isFirst ? 2 : state.toolOrder[0] === 'motiongen' ? 13 : 12;

  const handleNext = () => {
    dispatch({ type: 'SET_STEP', step: step + 1 });
    navigate(`/task/${tool}/1`);
  };

  return (
    <PageShell
      title={`Tool Briefing: ${TOOL_LABELS[tool]}`}
      subtitle="The researcher will now give a short guided demo of this tool. Please watch and ask questions."
      step={step}
      totalSteps={TOTAL_STEPS}
      onNext={handleNext}
      nextLabel="Ready — Begin Tasks"
      hideBack={isFirst}
    >
      <div className="briefing-content">
        <div className="info-card">
          <h3>About {TOOL_LABELS[tool]}</h3>
          <p>{TOOL_DESCRIPTIONS[tool]}</p>
        </div>

        <div className="info-card">
          <h3>What to expect</h3>
          <ul>
            <li>You will complete <strong>4 comparative tasks</strong> with this tool.</li>
            <li>After each task, you will rate your experience with a few quick questions.</li>
            <li>Please <strong>think aloud</strong> as you work — describe what you're doing and why.</li>
            <li>You may ask for help at any time. Help requests are recorded but not judged.</li>
            <li>There is no time pressure, but please work at a natural pace.</li>
          </ul>
        </div>

        <div className="info-card">
          <h3>Study scope</h3>
          <p>
            The main study covers 4 shared tasks. If time allows, the researcher may show short
            MotionGen-only demonstrations of segment regeneration or in-betweening afterwards, but those are not part
            of the core comparison.
          </p>
        </div>

        <p className="briefing-note">
          Press <strong>"Ready — Begin Tasks"</strong> when the demo is complete and the participant is ready.
        </p>
      </div>
    </PageShell>
  );
}
