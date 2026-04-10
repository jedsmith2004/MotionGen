# Motion Backend

This backend exposes the MotionGen gRPC service used by the Unity editor. The shipped repo workflow is Windows-first, local-only, and manifest-driven.

Supported models:

- `T2M_GPT`
- `MOMASK`
- `MDM`

Supported workflows:

- BVH generation via `Generate` and `GenerateBatch`
- Text-guided BVH editing via `Edit` and `EditBatch` on `MOMASK`, with MDM support for in-between time-window edits
- Multi-segment composition via `Compose`

The shared protobuf contract lives in `protos/motion.proto` and the Python server entrypoint is `server/app.py`.

## Windows Quick Start

1. Create a local env file only if you need overrides or download credentials.

	```powershell
	Copy-Item .env.example .env
	```

2. Create the local Python environment used by the backend scripts.

	```powershell
	py -3.10 -m venv env/.venv
	.\env\.venv\Scripts\python.exe -m pip install --upgrade pip
	.\env\.venv\Scripts\python.exe -m pip install -r env/requirements.txt
	```

3. Check model status from the manifest.

	```powershell
	.\env\.venv\Scripts\python.exe scripts\model_manager.py status --manifest packaging\backend_manifest.json
	```

4. Install missing runtime assets as needed.

	```powershell
	.\env\.venv\Scripts\python.exe scripts\model_manager.py install --manifest packaging\backend_manifest.json --model t2m_gpt
	.\env\.venv\Scripts\python.exe scripts\model_manager.py install --manifest packaging\backend_manifest.json --model momask
	.\env\.venv\Scripts\python.exe scripts\model_manager.py install --manifest packaging\backend_manifest.json --model mdm
	```

5. Start the backend.

	```powershell
	powershell -ExecutionPolicy Bypass -File scripts\start_local_backend.ps1
	```

6. Verify the service responds before opening generation flows in Unity.

	```powershell
	.\env\.venv\Scripts\python.exe scripts\test_ping.py
	```

The Unity Settings panel uses the same backend manifest and startup flow. The PowerShell entrypoint now checks `env/.venv` first so it matches the documented local environment layout.

## Configuration Contract

- `server/app.py` and `scripts/model_manager.py` both read `motion-backend/.env` through the same loader.
- `motion-backend/.env.example` is the supported template for local overrides.
- Leave variables unset unless you need to override the default runtime layout.
- `GITHUB_CLASSIC_TOKEN` or `GITHUB_TOKEN` is only needed when the model artifact download requires authentication.
- Relative checkpoint paths in `.env` are resolved from the `motion-backend` folder.

## Notes

- The active MotionGen pipeline accepts only `BVH` output.
- `Ping` reports backend version plus CUDA availability.
- `Generate` and `GenerateBatch` route to `T2M_GPT`, `MOMASK`, or `MDM`.
- `Edit` and `EditBatch` require a 22-joint source motion payload and currently target `MOMASK`, with MDM available for in-between time-window edits.
- `Compose` returns generated segment BVHs plus a stitched backend BVH preview assembled from the same segment joints.
- Upper-body MDM edit control is not exposed through the current RPC contract.
