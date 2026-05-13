import { useState } from 'react';
import { useNavigate } from 'react-router-dom';
import { useStudy } from '../context/useStudy';
import { downloadCsv } from '../utils/csv';
import { clearSession } from '../utils/storage';
import './CompletionPage.css';

export default function CompletionPage() {
  const { state, dispatch } = useStudy();
  const navigate = useNavigate();
  const [showConfirm, setShowConfirm] = useState(false);

  const handleDownload = () => {
    downloadCsv(state);
  };

  const handleNewSession = () => {
    if (!showConfirm) {
      setShowConfirm(true);
      return;
    }
    clearSession();
    dispatch({ type: 'RESET' });
    navigate('/');
  };

  return (
    <div className="completion-page">
      <div className="completion-card">
        <div className="completion-icon">✓</div>
        <h1>Session Complete</h1>
        <p>
          Participant <strong>{state.participantId}</strong> ({state.participantName}) has completed the study session.
        </p>

        <div className="completion-actions">
          <button className="btn btn-primary btn-large" onClick={handleDownload}>
            Download CSV
          </button>

          <button
            className={`btn btn-large ${showConfirm ? 'btn-danger' : 'btn-secondary'}`}
            onClick={handleNewSession}
          >
            {showConfirm ? 'Confirm - Clear Data & Start New' : 'Start New Participant'}
          </button>

          {showConfirm && (
            <button className="btn btn-secondary" onClick={() => setShowConfirm(false)}>
              Cancel
            </button>
          )}
        </div>

        <p className="completion-hint">
          Always download the CSV before starting a new session. Data cannot be recovered after clearing.
        </p>
      </div>
    </div>
  );
}
