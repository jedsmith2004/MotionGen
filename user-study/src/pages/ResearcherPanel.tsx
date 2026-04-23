import { useState, useEffect, useCallback } from 'react';
import { TOOL_LABELS, type ToolId, type ResearcherObservation } from '../types/study';
import { TASKS, type TaskDef } from '../data/tasks';
import {
  loadResearcherStore, saveResearcherStore,
  createParticipantData, researcherStoreToCsv,
  type ResearcherParticipantData,
} from '../utils/researcherStorage';
import './ResearcherPanel.css';

// ─── Per-task observation card ──────────────────────────────────────

interface CardProps {
  tool: ToolId;
  task: TaskDef;
  data: ResearcherParticipantData;
  onUpdate: (tool: ToolId, taskId: number, data: Partial<ResearcherObservation>) => void;
}

function createInitialResearcherPanelState() {
  const loaded = loadResearcherStore();
  const ids = Object.keys(loaded);
  return {
    store: loaded,
    selectedId: ids.length > 0 ? ids[ids.length - 1] : '',
  };
}

function TaskObservationCard({ tool, task, data, onUpdate }: CardProps) {
  const obs = data.observations[tool][task.id];

  return (
    <div className={`obs-card ${obs.skipped ? 'obs-card-skipped' : ''}`}>
      <h4>Task {task.id}: {task.title} {obs.skipped && <span className="badge-skipped">Skipped</span>}</h4>

      <div className="obs-grid">
        <div className="obs-field">
          <label>Start Time</label>
          <input type="text" placeholder="e.g. 14:05" value={obs.taskStartTime}
            onChange={(e) => onUpdate(tool, task.id, { taskStartTime: e.target.value })} />
        </div>
        <div className="obs-field">
          <label>End Time</label>
          <input type="text" placeholder="e.g. 14:12" value={obs.taskEndTime}
            onChange={(e) => onUpdate(tool, task.id, { taskEndTime: e.target.value })} />
        </div>

        {task.observationFields.generationsAttempted && (
          <div className="obs-field">
            <label>Generations</label>
            <input type="number" min={0} value={obs.generationsAttempted ?? ''}
              onChange={(e) => onUpdate(tool, task.id, { generationsAttempted: e.target.value === '' ? null : Number(e.target.value) })} />
          </div>
        )}

        {task.observationFields.variantsReviewed && (
          <div className="obs-field">
            <label>Variants</label>
            <input type="number" min={0} value={obs.variantsReviewed ?? ''}
              onChange={(e) => onUpdate(tool, task.id, { variantsReviewed: e.target.value === '' ? null : Number(e.target.value) })} />
          </div>
        )}

        <div className="obs-field">
          <label>Help Requests</label>
          <input type="number" min={0} value={obs.helpRequests ?? ''}
            onChange={(e) => onUpdate(tool, task.id, { helpRequests: e.target.value === '' ? null : Number(e.target.value) })} />
        </div>

        <div className="obs-field">
          <label>Completed?</label>
          <div className="obs-radio-row">
            <label className={obs.taskCompleted === true ? 'selected' : ''}>
              <input type="radio" name={`completed-${tool}-${task.id}`}
                checked={obs.taskCompleted === true}
                onChange={() => onUpdate(tool, task.id, { taskCompleted: true })} />
              Yes
            </label>
            <label className={obs.taskCompleted === false ? 'selected' : ''}>
              <input type="radio" name={`completed-${tool}-${task.id}`}
                checked={obs.taskCompleted === false}
                onChange={() => onUpdate(tool, task.id, { taskCompleted: false })} />
              No
            </label>
          </div>
        </div>

        <div className="obs-field">
          <label>Skipped?</label>
          <div className="obs-radio-row">
            <label className={obs.skipped ? 'selected' : ''}>
              <input type="checkbox"
                checked={obs.skipped}
                onChange={(e) => onUpdate(tool, task.id, { skipped: e.target.checked })} />
              Skipped
            </label>
          </div>
        </div>
      </div>

      <div className="obs-field obs-field-wide">
        <label>Notes</label>
        <textarea rows={2}
          placeholder="Confusion, recovery, think-aloud comments..."
          value={obs.confusionNotes}
          onChange={(e) => onUpdate(tool, task.id, { confusionNotes: e.target.value })} />
      </div>
    </div>
  );
}

// ─── Main panel ─────────────────────────────────────────────────────

export default function ResearcherPanel() {
  const [{ store: initialStore, selectedId: initialSelectedId }] = useState(createInitialResearcherPanelState);
  const [store, setStore] = useState<Record<string, ResearcherParticipantData>>(initialStore);
  const [selectedId, setSelectedId] = useState(initialSelectedId);
  const [newPid, setNewPid] = useState('');
  const [newOrder, setNewOrder] = useState<'mg-first' | 'ua-first'>('mg-first');

  // ── Persist on every change ──
  useEffect(() => {
    if (Object.keys(store).length > 0) {
      saveResearcherStore(store);
    }
  }, [store]);

  // ── Add participant ──
  const handleAddParticipant = () => {
    const pid = newPid.trim();
    if (!pid) return;
    if (store[pid]) {
      setSelectedId(pid);
      setNewPid('');
      return;
    }
    const toolOrder: [ToolId, ToolId] =
      newOrder === 'mg-first' ? ['motiongen', 'unityai'] : ['unityai', 'motiongen'];
    const data = createParticipantData(pid, toolOrder);
    setStore((prev) => ({ ...prev, [pid]: data }));
    setSelectedId(pid);
    setNewPid('');
  };

  // ── Observation update ──
  const updateObservation = useCallback(
    (tool: ToolId, taskId: number, patch: Partial<ResearcherObservation>) => {
      setStore((prev) => {
        const pdata = prev[selectedId];
        if (!pdata) return prev;
        return {
          ...prev,
          [selectedId]: {
            ...pdata,
            observations: {
              ...pdata.observations,
              [tool]: {
                ...pdata.observations[tool],
                [taskId]: { ...pdata.observations[tool][taskId], ...patch },
              },
            },
          },
        };
      });
    },
    [selectedId],
  );

  // ── CSV download ──
  const handleDownloadAll = () => {
    const csv = researcherStoreToCsv(store);
    if (!csv) return;
    const blob = new Blob([csv], { type: 'text/csv;charset=utf-8;' });
    const url = URL.createObjectURL(blob);
    const a = document.createElement('a');
    a.href = url;
    a.download = `researcher-observations-${Date.now()}.csv`;
    a.click();
    URL.revokeObjectURL(url);
  };

  const handleDownloadSelected = () => {
    const pdata = store[selectedId];
    if (!pdata) return;
    const csv = researcherStoreToCsv({ [selectedId]: pdata });
    if (!csv) return;
    const blob = new Blob([csv], { type: 'text/csv;charset=utf-8;' });
    const url = URL.createObjectURL(blob);
    const a = document.createElement('a');
    a.href = url;
    a.download = `researcher-obs-${selectedId}-${Date.now()}.csv`;
    a.click();
    URL.revokeObjectURL(url);
  };

  // ── Derived ──
  const participantIds = Object.keys(store);
  const selectedData = store[selectedId] || null;

  return (
    <div className="researcher-panel">
      <header className="rp-header">
        <h1>Researcher Observation Panel</h1>
        <p className="rp-hint">
          This panel is independent from the participant's survey. Data is saved in its own storage.
        </p>

        {/* ── Add new participant ── */}
        <div className="rp-add-row">
          <input
            type="text"
            placeholder="Participant ID (e.g. P01)"
            value={newPid}
            onChange={(e) => setNewPid(e.target.value)}
            onKeyDown={(e) => e.key === 'Enter' && handleAddParticipant()}
          />
          <div className="rp-order-toggle">
            <label className={newOrder === 'mg-first' ? 'selected' : ''}>
              <input type="radio" name="new-order" checked={newOrder === 'mg-first'}
                onChange={() => setNewOrder('mg-first')} />
              MG first
            </label>
            <label className={newOrder === 'ua-first' ? 'selected' : ''}>
              <input type="radio" name="new-order" checked={newOrder === 'ua-first'}
                onChange={() => setNewOrder('ua-first')} />
              UnityAI first
            </label>
          </div>
          <button className="btn btn-primary btn-sm" onClick={handleAddParticipant}
            disabled={!newPid.trim()}>
            Add / Select
          </button>
        </div>

        {/* ── Participant list ── */}
        {participantIds.length > 0 && (
          <div className="rp-participant-list">
            {participantIds.map((pid) => (
              <button
                key={pid}
                className={`rp-pid-chip ${pid === selectedId ? 'rp-pid-active' : ''}`}
                onClick={() => setSelectedId(pid)}
              >
                {pid}
              </button>
            ))}
          </div>
        )}

        {/* ── CSV controls ── */}
        <div className="rp-csv-row">
          <button className="btn btn-sm btn-secondary" onClick={handleDownloadAll}
            disabled={participantIds.length === 0}>
            Download All Observations (CSV)
          </button>
          {selectedData && (
            <button className="btn btn-sm btn-secondary" onClick={handleDownloadSelected}>
              Download {selectedId} Only
            </button>
          )}
          <span className="rp-count">{participantIds.length} participant{participantIds.length !== 1 ? 's' : ''}</span>
        </div>
      </header>

      {selectedData ? (
        <>
          <div className="rp-selected-info">
            Viewing: <strong>{selectedId}</strong> &mdash;
            {' '}{TOOL_LABELS[selectedData.toolOrder[0]]} first, then {TOOL_LABELS[selectedData.toolOrder[1]]}
          </div>
          {selectedData.toolOrder.map((tool) => (
            <section key={tool} className="rp-tool-section">
              <h2>{TOOL_LABELS[tool]}</h2>
              {TASKS.map((task) => (
                <TaskObservationCard
                  key={task.id}
                  tool={tool}
                  task={task}
                  data={selectedData}
                  onUpdate={updateObservation}
                />
              ))}
            </section>
          ))}
        </>
      ) : (
        <p className="rp-empty">Add a participant above to begin recording observations.</p>
      )}
    </div>
  );
}
