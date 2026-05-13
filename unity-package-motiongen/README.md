# MotionGen

MotionGen brings text-to-motion generation, clip editing, composition, path editing, and post-processing into the Unity Editor. It pairs a Unity package with a local gRPC backend so you can generate humanoid animation clips without leaving your project.

## Install

Add the package from its local path or Git URL in the Unity Package Manager, then import the sample if you want a reference scene.

## Backend setup

The Unity package talks to the local backend in `motion-backend/`. Set up the Python environment there, download the required checkpoints, and start the backend before generating clips.

## Quickstart

1. Open `Window > MotionGen`.
2. Enter a motion prompt.
3. Choose a model and output settings.
4. Click the generate action in the MotionGen window.
5. Review the imported BVH and converted humanoid clip in the library.

## Features

| Feature | Status |
| --- | --- |
| Generate BVH batches | Available |
| Edit selected clips | Available |
| Multi-segment composition | Available |
| Path editing and bake | Available |
| Post-process contacts and smoothing | Available |

## License

This package is distributed under the MIT license. See the repository-root LICENSE file for details.
