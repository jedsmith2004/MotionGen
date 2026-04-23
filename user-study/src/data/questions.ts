// All question banks from the current MotionGen vs UnityAI study plan.

export interface QuestionDef {
  id: string;
  text: string;
  type: 'radio' | 'checkbox' | 'text' | 'likert7' | 'likert5' | 'comparison7' | 'nasaTlx';
  options?: string[];
  required?: boolean;
}

// ─── 10.1 Pre-Study ─────────────────────────────────────────────────

export const PRE_STUDY_QUESTIONS: QuestionDef[] = [
  {
    id: 'PS1',
    text: 'What is your age range?',
    type: 'radio',
    options: ['18-24', '25-34', '35-44', '45+'],
    required: true,
  },
  {
    id: 'PS2',
    text: 'What is your current role, course, or area of study?',
    type: 'text',
    required: true,
  },
  {
    id: 'PS3',
    text: 'How would you describe your experience with the Unity Editor?',
    type: 'radio',
    options: ['None', 'Beginner', 'Intermediate', 'Advanced'],
    required: true,
  },
  {
    id: 'PS4',
    text: 'How would you describe your experience with character animation?',
    type: 'radio',
    options: ['None', 'Beginner', 'Intermediate', 'Advanced'],
    required: true,
  },
  {
    id: 'PS5',
    text: 'Which of these have you used before?',
    type: 'checkbox',
    options: [
      'Unity Animation window',
      'Timeline',
      'Animator Controller setup',
      'AI-assisted animation tools',
      'Motion capture',
      'DCC tools (e.g. Blender, Maya)',
      'Other',
    ],
  },
  {
    id: 'PS6',
    text: 'How familiar are you with UnityAI or Muse Animate?',
    type: 'radio',
    options: ['Never used', 'Tried once or twice', 'Use occasionally', 'Use regularly'],
    required: true,
  },
  {
    id: 'PS7',
    text: 'How familiar are you with prompt-based text-to-motion tools?',
    type: 'radio',
    options: ['Never used', 'Tried once or twice', 'Use occasionally', 'Use regularly'],
    required: true,
  },
  {
    id: 'PS8',
    text: 'On a scale from 1 to 7, how confident are you that you could create a usable character animation for a Unity prototype?',
    type: 'likert7',
    required: true,
  },
];

// ─── 10.2 Task-Level Quick Ratings ──────────────────────────────────

export const TASK_RATING_SHARED: QuestionDef[] = [
  { id: 'TQ1', text: 'I am satisfied with the final result for this task.', type: 'likert7', required: true },
  { id: 'TQ2', text: 'This task was easy to complete with this tool.', type: 'likert7', required: true },
];

export const TASK_SPECIFIC_QUESTIONS: Record<number, QuestionDef> = {
  1: { id: 'TQ3', text: 'It was easy to compare alternatives and choose one.', type: 'likert7', required: true },
  2: { id: 'TQ3', text: 'It was easy to turn the written brief into a readable motion sequence.', type: 'likert7', required: true },
  3: { id: 'TQ3', text: 'It was easy to place the motion relative to the target object.', type: 'likert7', required: true },
  4: { id: 'TQ3', text: 'It was easy to express the intended nuance in the prompt.', type: 'likert7', required: true },
};

// ─── 10.3 SUS (5-point) ─────────────────────────────────────────────

export const SUS_QUESTIONS: QuestionDef[] = [
  { id: 'SUS1', text: 'I think that I would like to use this system frequently.', type: 'likert5' },
  { id: 'SUS2', text: 'I found the system unnecessarily complex.', type: 'likert5' },
  { id: 'SUS3', text: 'I thought the system was easy to use.', type: 'likert5' },
  { id: 'SUS4', text: 'I think that I would need the support of a technical person to be able to use this system.', type: 'likert5' },
  { id: 'SUS5', text: 'I found the various functions in this system were well integrated.', type: 'likert5' },
  { id: 'SUS6', text: 'I thought there was too much inconsistency in this system.', type: 'likert5' },
  { id: 'SUS7', text: 'I would imagine that most people would learn to use this system very quickly.', type: 'likert5' },
  { id: 'SUS8', text: 'I found the system very cumbersome to use.', type: 'likert5' },
  { id: 'SUS9', text: 'I felt very confident using the system.', type: 'likert5' },
  { id: 'SUS10', text: 'I needed to learn a lot of things before I could get going with this system.', type: 'likert5' },
];

// ─── 10.3 Custom shared per-tool items (7-point) ────────────────────

export const CUSTOM_TOOL_QUESTIONS: QuestionDef[] = [
  { id: 'PT1', text: 'I could get from prompt to a usable animation quickly.', type: 'likert7' },
  { id: 'PT2', text: 'Comparing candidates and choosing a clip was straightforward.', type: 'likert7' },
  { id: 'PT3', text: 'I could refine the motion to fit the scene without excessive effort.', type: 'likert7' },
  { id: 'PT4', text: 'I felt in control of the final animation result.', type: 'likert7' },
  { id: 'PT5', text: 'The workflow fit naturally into Unity.', type: 'likert7' },
  { id: 'PT6', text: 'I would consider using this workflow in a real Unity project.', type: 'likert7' },
];

// ─── 10.4 MotionGen-only diagnostic (7-point + N/A) ─────────────────

export const MOTIONGEN_DIAGNOSTIC_QUESTIONS: QuestionDef[] = [
  { id: 'MG1', text: 'Automatic ranking helped me shortlist promising clips quickly.', type: 'likert7' },
  { id: 'MG2', text: 'The path editor made scene-fit correction straightforward.', type: 'likert7' },
  { id: 'MG3', text: 'MotionGen made nuanced prompt refinement manageable.', type: 'likert7' },
  { id: 'MG4', text: 'The Library made it easy to manage generated clips and refinements.', type: 'likert7' },
  { id: 'MG5', text: 'Segment regeneration would be useful in a real production workflow.', type: 'likert7' },
  { id: 'MG6', text: 'In-betweening would be useful in a real production workflow.', type: 'likert7' },
  { id: 'MG7', text: 'MotionGen offered useful workflow support beyond what I could do with UnityAI.', type: 'likert7' },
];

// ─── 10.5 Direct Comparison (7-point: 1=UnityAI, 7=MotionGen) ──

export const DIRECT_COMPARISON_QUESTIONS: QuestionDef[] = [
  { id: 'DC1', text: 'Which workflow was faster for getting to a first usable clip?', type: 'comparison7' },
  { id: 'DC2', text: 'Which workflow made it easier to compare alternative generations?', type: 'comparison7' },
  { id: 'DC3', text: 'Which workflow made it easier to place motion accurately in the scene?', type: 'comparison7' },
  { id: 'DC4', text: 'Which workflow made it easier to refine a nuanced prompt into an acceptable result?', type: 'comparison7' },
  { id: 'DC5', text: 'Which workflow made it easier to author a compound prompt sequence?', type: 'comparison7' },
  { id: 'DC6', text: 'Which workflow gave you more control over the final result?', type: 'comparison7' },
  { id: 'DC7', text: 'Which workflow felt lower effort overall?', type: 'comparison7' },
  { id: 'DC8', text: 'Which workflow would you prefer to use in your own Unity projects?', type: 'comparison7' },
];

// ─── 10.6 NASA-TLX dimensions ────────────────────────────────────────

export const NASA_TLX_DIMENSIONS = [
  { id: 'mentalDemand', label: 'Mental Demand', lowLabel: 'Very Low', highLabel: 'Very High', description: 'How mentally demanding was the task?' },
  { id: 'physicalDemand', label: 'Physical Demand', lowLabel: 'Very Low', highLabel: 'Very High', description: 'How physically demanding was the task?' },
  { id: 'temporalDemand', label: 'Temporal Demand', lowLabel: 'Very Low', highLabel: 'Very High', description: 'How hurried or rushed was the pace of the task?' },
  { id: 'performance', label: 'Performance', lowLabel: 'Perfect', highLabel: 'Failure', description: 'How successful were you in accomplishing what you were asked to do?' },
  { id: 'effort', label: 'Effort', lowLabel: 'Very Low', highLabel: 'Very High', description: 'How hard did you have to work to accomplish your level of performance?' },
  { id: 'frustration', label: 'Frustration', lowLabel: 'Very Low', highLabel: 'Very High', description: 'How insecure, discouraged, irritated, stressed, and annoyed were you?' },
] as const;

// ─── 10.7 Open-ended questions ───────────────────────────────────────

export const OPEN_ENDED_QUESTIONS: QuestionDef[] = [
  { id: 'OQ1', text: 'What part of MotionGen most improved your workflow compared with UnityAI?', type: 'text' },
  { id: 'OQ2', text: 'What part of MotionGen was most confusing or frustrating?', type: 'text' },
  { id: 'OQ3', text: 'Were there tasks or moments where UnityAI was clearly stronger? If so, which ones and why?', type: 'text' },
  { id: 'OQ4', text: 'Which MotionGen capability felt most valuable, and why?', type: 'text' },
  { id: 'OQ5', text: 'What would you change before using MotionGen in a real project?', type: 'text' },
  { id: 'OQ6', text: 'Any other comments about either workflow?', type: 'text' },
];

// ─── 10.8 Semi-structured interview prompts ──────────────────────────

export const INTERVIEW_PROMPTS: string[] = [
  'Which step in MotionGen saved you the most time, if any?',
  'Which part of MotionGen felt least predictable or least trustworthy?',
  'Did the automatic ranking change how you evaluated generated results?',
  'How did MotionGen path editing compare with fitting the UnityAI result into the scene?',
  'How did the nuanced prompt-refinement task feel in MotionGen compared with UnityAI?',
  'Did the compound-prompt task feel more manageable in one workflow than the other?',
  'If you saw the supplementary MotionGen-only demonstrations, how valuable did segment regeneration and in-betweening seem for real work?',
  'In a real production setting, when would you choose MotionGen and when would you choose UnityAI?',
];
