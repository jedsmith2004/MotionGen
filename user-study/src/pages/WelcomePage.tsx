import { useState } from 'react';
import { useNavigate } from 'react-router-dom';
import { useStudy } from '../context/useStudy';
import type { ToolId } from '../types/study';
import './WelcomePage.css';

export default function WelcomePage() {
  const { state, dispatch } = useStudy();
  const navigate = useNavigate();

  const [pid, setPid] = useState(state.participantId || '');
  const [name, setName] = useState(state.participantName || '');
  const [order, setOrder] = useState<'mg-first' | 'ua-first'>(
    state.toolOrder[0] === 'unityai' ? 'ua-first' : 'mg-first'
  );

  const canStart = pid.trim() !== '' && name.trim() !== '';

  const handleStart = () => {
    const toolOrder: [ToolId, ToolId] =
      order === 'mg-first' ? ['motiongen', 'unityai'] : ['unityai', 'motiongen'];
    dispatch({ type: 'INIT_SESSION', participantId: pid.trim(), participantName: name.trim(), toolOrder });
    navigate('/pre-study');
  };

  // Resume an existing session
  const hasExisting = state.currentStep > 0;

  return (
    <div className="welcome-page">
      <div className="welcome-card">
        <h1>MotionGen vs UnityAI User Study</h1>
        <p className="welcome-subtitle">
          Comparative study of MotionGen and UnityAI (Muse Animate) animation workflows in Unity
        </p>

        <div className="form-group">
          <label htmlFor="participant-id">Participant ID</label>
          <input
            id="participant-id"
            type="text"
            placeholder="e.g. P01"
            value={pid}
            onChange={(e) => setPid(e.target.value)}
          />
          <span className="form-hint">Use odd IDs for MotionGen-first, even for UnityAI-first (counterbalancing)</span>
        </div>

        <div className="form-group">
          <label htmlFor="participant-name">Participant Name</label>
          <input
            id="participant-name"
            type="text"
            placeholder="First name or initials"
            value={name}
            onChange={(e) => setName(e.target.value)}
          />
        </div>

        <div className="form-group">
          <label>Tool Order</label>
          <div className="order-options">
            <label className={`order-option ${order === 'mg-first' ? 'selected' : ''}`}>
              <input type="radio" name="order" checked={order === 'mg-first'} onChange={() => setOrder('mg-first')} />
              <div>
                <strong>MotionGen first</strong>
                <span>then UnityAI</span>
              </div>
            </label>
            <label className={`order-option ${order === 'ua-first' ? 'selected' : ''}`}>
              <input type="radio" name="order" checked={order === 'ua-first'} onChange={() => setOrder('ua-first')} />
              <div>
                <strong>UnityAI first</strong>
                <span>then MotionGen</span>
              </div>
            </label>
          </div>
        </div>

        <button className="btn btn-primary btn-large" disabled={!canStart} onClick={handleStart}>
          Start New Session
        </button>

        {hasExisting && (
          <button className="btn btn-secondary btn-large" style={{ marginTop: '0.5rem' }}
            onClick={() => navigate('/pre-study')}>
            Resume Existing Session (Step {state.currentStep})
          </button>
        )}

        <hr style={{ margin: '1.5rem 0', border: 'none', borderTop: '1px solid #e2e8f0' }} />
        <button
          className="btn btn-secondary"
          onClick={() => window.open('/researcher', '_blank')}
        >
          Open Researcher Observation Panel
        </button>
        <p className="form-hint" style={{ marginTop: '0.25rem' }}>Opens in a new tab — not visible to participants</p>
      </div>
    </div>
  );
}
