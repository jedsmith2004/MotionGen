import { useNavigate } from 'react-router-dom';
import { useStudy } from '../context/useStudy';
import PageShell from '../components/PageShell';
import { TOOL_LABELS, type ToolId } from '../types/study';
import { NASA_TLX_DIMENSIONS } from '../data/questions';
import { TOTAL_STEPS } from '../App';
import './NasaTlxPage.css';

export default function NasaTlxPage() {
  const { state, dispatch } = useStudy();
  const navigate = useNavigate();

  const step = 22;

  const handleNext = () => {
    dispatch({ type: 'SET_STEP', step: step + 1 });
    navigate('/direct-comparison');
  };

  const tools: ToolId[] = ['motiongen', 'unityai'];

  return (
    <PageShell
      title="NASA Task Load Index (NASA-TLX)"
      subtitle="Rate the workload you experienced with each tool on a scale of 1 to 21."
      step={step}
      totalSteps={TOTAL_STEPS}
      onNext={handleNext}
    >
      {tools.map((tool) => (
        <div key={tool} className="tlx-tool-section">
          <h2 className="section-title">{TOOL_LABELS[tool]}</h2>
          {NASA_TLX_DIMENSIONS.map((dim) => {
            const val = state.nasaTlx[tool][dim.id as keyof typeof state.nasaTlx[typeof tool]];
            return (
              <div key={dim.id} className="question-block tlx-dimension">
                <label className="question-label">{dim.label}</label>
                <p className="tlx-description">{dim.description}</p>
                <div className="tlx-slider-row">
                  <span className="tlx-endpoint">{dim.lowLabel}</span>
                  <input
                    type="range"
                    min={1}
                    max={21}
                    value={val ?? 11}
                    className={val === null ? 'tlx-slider unset' : 'tlx-slider'}
                    onChange={(e) =>
                      dispatch({
                        type: 'SET_NASA_TLX',
                        tool,
                        data: { [dim.id]: Number(e.target.value) },
                      })
                    }
                  />
                  <span className="tlx-endpoint">{dim.highLabel}</span>
                  <span className="tlx-value">{val ?? '—'}</span>
                </div>
              </div>
            );
          })}
        </div>
      ))}
    </PageShell>
  );
}
