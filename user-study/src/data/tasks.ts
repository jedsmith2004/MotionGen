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
  noteLabel?: string;
  note?: string;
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
    prompt: '"a person walks forward"',
    optional: false,
    workflows: {
      motiongen: [
        { text: 'In the Generate tab use the prompt to generate the motion, settings: T2M-GPT, FPS 20, Duration 4s, 3 variants.' },
        { text: 'Preview the generated clips in the Library.' },
        { text: 'Pick one favourite clip and apply it to the character.' },
        { text: 'Preview the final clip in the animation timeline.' },
      ],
      unityai: [
        { text: 'Generate 3 candidate motions using the same prompt or equivalent prompt wording.' },
        { text: 'Review the generated candidates in the tool\'s native workflow.' },
        { text: 'Apply the animation to a humanoid character (create an animation controller in files, add it to the animator in the inspector, double click the animation controller, go to the animator tab at the top, drag the animation there).' },
        { text: 'Preview the final clip in the animation timeline.' },
      ],
    },
    observationFields: { generationsAttempted: true, variantsReviewed: true },
  },
  {
    id: 2,
    title: 'Multi-Action Clip Creation',
    goal: 'Create a readable multi-beat motion from one written brief.',
    prompt: '"a person walks forward, waves with their right hand, then does a forward roll"',
    optional: false,
    workflows: {
      motiongen: [
        { text: 'Use the composition workflow or select Auto-decompose under advanced settings in the generation workflow.' },
        { text: 'Enter the full multi-action brief.' },
        { text: 'Review and regenerate/edit if needed up to 3 variants.' },
        { text: 'Preview the final sequence in with MotionGen preview tools.' },
      ],
      unityai: [
        { text: 'Enter the detailed multi-action prompt with a duration of 10 seconds.' },
        { text: 'Generate up to 3 variants and choose the best one.' },
        { text: 'Preview the final sequence in Unity.' },
      ],
    },
    observationFields: { generationsAttempted: true, variantsReviewed: true },
  },
  {
    id: 3,
    title: 'Spatial Object Fit and Interaction Placement',
    goal: 'Create and place a clip so the character approaches one marked target and ends in an acceptable interaction position.',
    prompt: '"a person walks up to the door and knocks on it"',
    noteLabel: 'Scoring Note',
    note: 'This is not an exact-contact physics task. Score it by whether the final placement, facing, and object-relative motion are acceptable for the intended interaction.',
    optional: false,
    workflows: {
      motiongen: [
        { text: 'Add Motion Anchor on the door object in the scene (add component -> motion anchor).' },
        { text: 'Use the composition workflow or select Auto-decompose under advanced settings in the generation workflow.' },
        { text: 'Generate up to 3 times with the prompt.' },
        { text: 'Preview the result in the MotionGen editor.' },
      ],
      unityai: [
        { text: 'Generate up to 3 variants of the prompt in UnityAI.' },
        { text: 'Apply the preferred clip to the humanoid in Unity, click play and switch to scene view.' },
        { text: 'Create a empty parent object (Ctrl+Shift+N), put Banana man under it.' },
        { text: 'Use standard Unity placement tools such as transforms to position the Placement root so that the animation is against the door.' },
      ],
    },
    observationFields: { generationsAttempted: true, variantsReviewed: false },
  },
  {
    id: 4,
    title: 'Nuanced Prompt Refinement',
    goal: 'Create a single action with specific nuance and refine the prompt until the result is acceptable.',
    prompt: '"a tired person limps forward slowly, favoring the left leg, with slumped shoulders"',
    noteLabel: 'Success Criterion',
    note: 'The final clip visibly communicates the limp, slow pace, left-leg bias, and tired posture.',
    optional: false,
    workflows: {
      motiongen: [
        { text: 'Generate initial variants from the prompt.' },
        { text: 'Review the candidates in the Library.' },
        { text: 'Revise the prompt if needed, up to a fixed limit of 3 attempts in total.' },
        { text: 'Select the best result and preview it in Unity.' },
      ],
      unityai: [
        { text: 'Generate initial attempts from the same brief in UnityAI.' },
        { text: 'Review the generated candidates.' },
        { text: 'Revise the prompt if needed, up to a fixed limit of 3 attempts in total.' },
        { text: 'Select the best result and preview it in Unity.' },
      ],
    },
    observationFields: { generationsAttempted: true, variantsReviewed: true },
  },
];

export interface SupplementaryTaskDef {
  id: string;
  title: string;
  goal: string;
  exampleBrief: string;
  whyInclude: string;
  suggestedMeasures: string[];
}

export const SUPPLEMENTARY_TASKS: SupplementaryTaskDef[] = [
  {
    id: 'S1',
    title: 'Segment Regeneration',
    goal: 'Change one segment of a composed multi-beat motion while preserving the rest of the sequence.',
    exampleBrief: 'In a 4-beat sequence, replace the middle beat with a different action without rebuilding the whole animation.',
    whyInclude: 'This showcases one of MotionGen\'s strongest production-facing differentiators: localized regeneration while preserving prior work.',
    suggestedMeasures: [
      'time to updated result',
      'amount of prior work preserved',
      'perceived control',
      'perceived usefulness in a real workflow',
    ],
  },
  {
    id: 'S2',
    title: 'In-Betweening / Transition Repair',
    goal: 'Repair a visible seam between two clips by generating a usable transition.',
    exampleBrief: 'Given two source clips with a noticeable discontinuity, produce a transition that makes the result read as one continuous motion.',
    whyInclude: 'This demonstrates MotionGen\'s transition authoring value without pretending UnityAI has a fair equivalent.',
    suggestedMeasures: [
      'time to usable transition',
      'perceived transition naturalness',
      'perceived usefulness in a real workflow',
      'qualitative comments on where this would matter in production',
    ],
  },
];
