# MotionGen

MotionGen is a Unity editor workflow for generating, editing, composing, and post-processing humanoid motion clips from text prompts. It ships as a Unity package paired with a local Python gRPC backend.

## Repository layout

- `unity-package-motiongen/`: Unity Package Manager package for the editor tooling
- `motion-backend/`: local gRPC backend and model management scripts
- `user-study/`: participant-study web app source and analysis scripts (sensitive outputs excluded)
- `ethics/`: blank participant-facing study forms only

## Clone

Clone the repository with its model submodules before packaging or moving it elsewhere:

```powershell
git clone --recurse-submodules <repo-url> motiongen
cd motiongen
```

If you already cloned without submodules:

```powershell
git submodule update --init --recursive
```

## Quick start

1. Set up and start the backend in `motion-backend/`.
2. Add `unity-package-motiongen/` to your Unity project from a local path or Git URL.
3. Open `Window > MotionGen` in Unity.
4. Enter a prompt and generate a clip.

## Submission note

For an offline dissertation submission bundle, zip a clone that already has the submodules checked out. This repository includes the Unity/package/backend code, the user-study app source, blank participant-facing ethics forms, and the consolidated local-planner benchmark result artefacts. The dissertation report, sensitive participant data, filled consent forms, recordings, and planning/review documents are intentionally excluded. Model checkpoints are not stored in this repository; use the backend manifest tooling in `motion-backend/` to download them after unpacking.

## License

This repository is distributed under the MIT license. See `LICENSE` for details.
