# MotionGen User Study App

This app runs the browser-based data-collection flow for the MotionGen vs UnityAI user study.

It is a React + TypeScript + Vite single-page app that guides a participant through the full study sequence while giving the researcher a separate observation panel.

## Scope

The participant flow covers:

- welcome and session setup
- pre-study questionnaire
- per-tool briefing pages
- four task pages plus per-task ratings for each tool
- per-tool questionnaire blocks
- MotionGen-specific diagnostic items
- NASA-TLX, direct comparison, open-ended responses, and interview notes
- completion screen

The researcher flow is exposed at `/researcher` and supports:

- creating or selecting participants
- recording per-task observations for both tool orders
- keeping researcher notes separate from participant answers
- exporting observation data as CSV

## Storage

Participant and researcher data are stored locally in the browser.

- Participant session key: `motiongen-user-study-session`
- Researcher observations are stored separately and can be exported as CSV from the researcher panel

The participant UI also supports resuming an in-progress session from local storage.

## Development

Install dependencies and start the dev server:

```bash
npm install
npm run dev
```

Useful commands:

```bash
npm run build
npm run lint
npm run preview
```

## Entry Points

- `/` starts the participant study flow
- `/researcher` opens the researcher-only observation panel

## Notes

- Tool order is counterbalanced between MotionGen-first and UnityAI-first sessions.
- Session export is CSV-based and generated client-side.
- This app is intended for supervised local use during the dissertation study rather than public deployment.
