# MotionGen Backend

The MotionGen backend is a local gRPC service that generates, edits, and stitches BVH motion clips for the Unity editor tools. It supports T2M-GPT, MoMask, and MDM through a single protobuf contract in `protos/motion.proto`.

## Requirements

- Python 3.10 or newer
- Windows or Linux
- CUDA-capable GPU recommended for practical generation times
- Git with submodule support

## Clone the repository

Clone the repo with its model submodules:

```powershell
git clone --recurse-submodules <repo-url> motiongen
cd motiongen/motion-backend
```

If you already cloned without submodules:

```powershell
git submodule update --init --recursive
```

## Create an environment

```powershell
python -m venv .venv
.\.venv\Scripts\Activate.ps1
python -m pip install --upgrade pip
python -m pip install -e .
```

If you prefer the older requirements flow, `env/requirements.txt` is still present, but `pip install -e .` is the supported path for this repo layout.

## Download checkpoints

The backend does not ship model weights. Use the manifest-driven model manager to inspect status and install the models you need:

```powershell
python scripts/model_manager.py status --manifest packaging/backend_manifest.json
python scripts/model_manager.py install --manifest packaging/backend_manifest.json --model t2m_gpt
```

Repeat the install command for any additional models you want available.

## Configure local overrides

Copy `.env.example` to `.env` only if you need to override defaults:

```powershell
Copy-Item .env.example .env
```

Checkpoint paths in the example file already point at the checked-out submodule layout.

## Start the server

From `motion-backend/`:

```powershell
python -m server
```

Or use the Windows helper:

```powershell
./scripts/start_local_backend.ps1
```

By default the server listens on `localhost:50051`.

## Health check

With the server running, verify connectivity with:

```powershell
python tests/test_ping.py
```

For a generation smoke test:

```powershell
python -m pytest tests/test_generate.py -q
```

## Troubleshooting

- If startup fails on port `50051`, set `MOTIONGEN_BACKEND_PORT` in `.env` to a free port.
- If generation fails immediately, run `python scripts/model_manager.py status --manifest packaging/backend_manifest.json` and confirm required checkpoints are installed.
- If CUDA runs out of memory, lower requested duration or batch count, or switch to a lighter model.
- If MoMask or MDM fail to load, confirm their submodules are present and the checkpoint paths in `.env` point at real files.

## Repository layout

- `server/`: gRPC service implementation and model adapters
- `scripts/`: user-facing helper scripts
- `tests/`: smoke checks for a running backend
- `tools/`: developer-only utilities
- `protos/`: protobuf contract
- `proto-gen/`: regeneration helpers for protobuf stubs
