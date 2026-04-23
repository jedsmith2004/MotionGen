import { useNavigate } from 'react-router-dom';
import { useStudy } from '../context/useStudy';
import PageShell from '../components/PageShell';
import RadioGroup from '../components/RadioGroup';
import CheckboxGroup from '../components/CheckboxGroup';
import LikertScale from '../components/LikertScale';
import { PRE_STUDY_QUESTIONS } from '../data/questions';
import { TOTAL_STEPS } from '../App';
import type { PreStudyResponses, LikertValue } from '../types/study';

export default function PreStudyPage() {
  const { state, dispatch } = useStudy();
  const navigate = useNavigate();
  const ps = state.preStudy;

  const update = (data: Partial<PreStudyResponses>) => {
    dispatch({ type: 'SET_PRE_STUDY', data });
  };

  const required = PRE_STUDY_QUESTIONS.filter((q) => q.required);
  const allFilled = required.every((q) => {
    const val = ps[q.id as keyof PreStudyResponses];
    if (val === null || val === undefined) return false;
    if (typeof val === 'string' && val === '') return false;
    return true;
  });

  const handleNext = () => {
    dispatch({ type: 'SET_STEP', step: 2 });
    // Navigate to first tool briefing
    navigate(`/briefing/${state.toolOrder[0]}`);
  };

  return (
    <PageShell
      title="Pre-Study Questionnaire"
      subtitle="Please answer these background questions before we begin."
      step={1}
      totalSteps={TOTAL_STEPS}
      onNext={handleNext}
      nextDisabled={!allFilled}
      hideBack
    >
      {PRE_STUDY_QUESTIONS.map((q) => (
        <div key={q.id} className="question-block">
          <label className="question-label">
            {q.id}. {q.text}
            {q.required && <span className="required">*</span>}
          </label>

          {q.type === 'radio' && q.options && (
            <RadioGroup
              name={q.id}
              options={q.options}
              value={ps[q.id as keyof PreStudyResponses] as string}
              onChange={(v) => update({ [q.id]: v })}
            />
          )}

          {q.type === 'checkbox' && q.options && (
            <CheckboxGroup
              name={q.id}
              options={q.options}
              values={ps[q.id as keyof PreStudyResponses] as string[]}
              onChange={(v) => update({ [q.id]: v })}
            />
          )}

          {q.type === 'text' && (
            <input
              type="text"
              className="text-input"
              value={ps[q.id as keyof PreStudyResponses] as string}
              onChange={(e) => update({ [q.id]: e.target.value })}
              placeholder="Type your answer..."
            />
          )}

          {q.type === 'likert7' && (
            <LikertScale
              id={q.id}
              points={7}
              value={ps[q.id as keyof PreStudyResponses] as LikertValue}
              onChange={(v) => update({ [q.id]: v as LikertValue })}
              lowLabel="Not confident"
              highLabel="Very confident"
            />
          )}
        </div>
      ))}
    </PageShell>
  );
}
