import type { ToolId } from '../types/study';

export interface TaskWorkflowStep {
  text: string;
}

export interface TaskDef {
  id: number;
  title: string;
  goal: string;
  prompt: string;
  promptLabel?: string;
  optional: boolean;
  workflows: Record<ToolId, TaskWorkflowStep[]>;
  observationFields: {
    generationsAttempted: boolean;
    variantsReviewed: boolean;
  };
}

export const TASKS: TaskDef[] = [
  {
    id: 1,
    title: 'Single-Action Clip Creation',
    goal: 'Create a short, usable animation clip from a simple prompt and make it available in Unity.',
    prompt: '"a tired person walks forward slowly"',
    optional: false,
    workflows: {
      motiongen: [
        { text: 'Generate 3-4 variants from the prompt.' },
        { text: 'Review the ranked candidates in the Library.' },
        { text: 'Select the preferred result.' },
        { text: 'Preview the final clip on the prepared character in Unity.' },
      ],
      unityai: [
        { text: 'Generate at least 3 attempts in Muse Animate.' },
        { text: 'Review the generated candidates.' },
        { text: 'Save or apply the preferred result in Unity.' },
        { text: 'Preview the final clip on the prepared character in Unity.' },
      ],
    },
    observationFields: { generationsAttempted: true, variantsReviewed: true },
  },
  {
    id: 2,
    title: 'Compound Prompt Sequence',
    goal: 'Create a readable multi-beat motion from a single written brief.',
    prompt: '"walk forward three steps, stop, wave once with the right hand, then turn to face right"',
    optional: false,
    workflows: {
      motiongen: [
        { text: 'Enter the full compound prompt.' },
        { text: 'Generate variants and review the results in the Library.' },
        { text: 'Refine the prompt if the sequence is unclear.' },
        { text: 'Select the best result and preview it in Unity.' },
      ],
      unityai: [
        { text: 'Enter the same compound prompt in Muse Animate.' },
        { text: 'Generate repeated attempts if needed.' },
        { text: 'Review the generated candidates.' },
        { text: 'Save or apply the chosen result in Unity and preview it.' },
      ],
    },
    observationFields: { generationsAttempted: true, variantsReviewed: true },
  },
  {
    id: 3,
    title: 'Spatial Fit and Placement',
    goal: 'Create and place a clip so the character ends in an acceptable interaction position.',
    prompt: '"walk toward the table and reach toward the object"',
    promptLabel: 'Task Brief',
    optional: false,
    workflows: {
      motiongen: [
        { text: 'Generate an approach-and-reach clip from the prompt.' },
        { text: 'Use path editing to place the character relative to the target.' },
        { text: 'Bake the final placement.' },
        { text: 'Preview the result in Unity.' },
      ],
      unityai: [
        { text: 'Generate an approach-and-reach clip in Muse Animate.' },
        { text: 'Save or apply the clip in Unity.' },
        { text: 'Use standard Unity tools such as transforms, clip offsets, Timeline, or animation setup to fit it to the target.' },
        { text: 'Preview the result in Unity.' },
      ],
    },
    observationFields: { generationsAttempted: true, variantsReviewed: false },
  },
  {
    id: 4,
    title: 'Nuanced Prompt Refinement',
    goal: 'Create a single action with specific nuance and refine the prompt until the result is acceptable.',
    prompt: '"a tired person limps forward slowly, favoring the left leg, with slumped shoulders"',
    optional: false,
    workflows: {
      motiongen: [
        { text: 'Generate initial variants from the prompt.' },
        { text: 'Review the candidates in the Library.' },
        { text: 'Revise the prompt if needed, up to a fixed limit of 3 attempts in total.' },
        { text: 'Select the best result and preview it in Unity.' },
      ],
      unityai: [
        { text: 'Generate initial attempts from the same brief in Muse Animate.' },
        { text: 'Review the generated candidates.' },
        { text: 'Revise the prompt if needed, up to a fixed limit of 3 attempts in total.' },
        { text: 'Select the best result and preview it in Unity.' },
      ],
    },
    observationFields: { generationsAttempted: true, variantsReviewed: true },
  },
];
