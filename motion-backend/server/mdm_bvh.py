import json
import io
import os
import re
import sys
import tempfile
import threading
import warnings
from contextlib import contextmanager, redirect_stderr, redirect_stdout
from pathlib import Path
from types import SimpleNamespace
from typing import Iterator, List, Optional, Tuple

import numpy as np
import torch

from edit_splice import compute_edit_window
from model_paths import MDM_DIR, MOMASK_DIR, mdm_path, momask_path, serialized_cwd

with momask_path():
    from visualization.joints2bvh import Joint2BVHConvertor  # type: ignore[reportMissingImports]


@contextmanager
def _pushd(path: Path) -> Iterator[None]:
    with serialized_cwd(path):
        yield


@contextmanager
def _temporary_argv(argv: list[str]) -> Iterator[None]:
    previous_argv = sys.argv[:]
    try:
        sys.argv = argv
        yield
    finally:
        sys.argv = previous_argv


class MDMBvhGenerator:
    def __init__(self) -> None:
        self._loaded = False
        self._model_path: Optional[Path] = None
        self._guidance_param = float(os.getenv("MDM_GUIDANCE_PARAM", "2.5"))
        self._device_index = int(os.getenv("MDM_DEVICE", "0"))
        self._use_ema = os.getenv("MDM_USE_EMA", "").lower() in ("1", "true", "yes")
        self._native_fps = 20
        self._max_motion_seconds = float(os.getenv("MDM_MAX_MOTION_SECONDS", "9.8"))
        self._load_lock = threading.Lock()
        self._inference_lock = threading.Lock()
        self._quiet_load = os.getenv("MDM_VERBOSE_LOAD", "").lower() not in ("1", "true", "yes")

        self._args = None
        self._sample_model = None
        self._base_model = None
        self._diffusion = None
        self._data = None
        self._dist_util = None
        self._collate = None
        self._recover_from_ric = None
        self._motion_process = None
        self._param_util = None
        self._skeleton_cls = None
        self._humanml_utils = None

    @contextmanager
    def _capture_vendor_output(self) -> Iterator[Optional[io.StringIO]]:
        if not self._quiet_load:
            yield None
            return

        buffer = io.StringIO()
        with redirect_stdout(buffer), redirect_stderr(buffer):
            yield buffer

    def _resolve_model_path(self) -> None:
        """Resolve the MDM checkpoint path at load time (not construction time)
        so that models installed after the server starts are picked up."""
        if self._model_path is not None:
            return

        fast_model_path = MDM_DIR / "save" / "humanml_enc_512_50steps" / "model000750000.pt"
        fallback_model_path = MDM_DIR / "save" / "humanml_trans_enc_512" / "model000200000.pt"
        default_model_path = fast_model_path if fast_model_path.exists() else fallback_model_path

        configured_model_path = Path(
            os.getenv(
                "MDM_MODEL_PATH",
                str(default_model_path),
            )
        )
        if not configured_model_path.is_absolute():
            configured_model_path = MDM_DIR.parents[1] / configured_model_path

        self._model_path = configured_model_path

    def _validate_runtime_layout(self) -> None:
        missing: list[str] = []

        required_paths = [
            self._model_path,
            self._model_path.parent / "args.json",
            MDM_DIR / "dataset" / "HumanML3D" / "test.txt",
            MDM_DIR / "dataset" / "HumanML3D" / "Mean.npy",
            MDM_DIR / "dataset" / "HumanML3D" / "Std.npy",
            MDM_DIR / "body_models" / "smpl" / "SMPL_NEUTRAL.pkl",
            MDM_DIR / "body_models" / "smpl" / "J_regressor_extra.npy",
        ]

        for required_path in required_paths:
            if not required_path.exists():
                missing.append(os.path.relpath(required_path, MDM_DIR.parents[1]).replace("\\", "/"))

        texts_dir = MDM_DIR / "dataset" / "HumanML3D" / "texts"
        if not texts_dir.exists() or not any(texts_dir.glob("*.txt")):
            missing.append("models/MDM/dataset/HumanML3D/texts/*.txt")

        if missing:
            raise RuntimeError(
                "MDM runtime assets are incomplete. Missing: "
                + ", ".join(missing)
                + ". Install MDM from Unity Settings or run scripts/model_manager.py install --manifest packaging/backend_manifest.json --model mdm. If you use a custom checkpoint, set MDM_MODEL_PATH explicitly."
            )

    def _build_base_args(self):
        with mdm_path(), _pushd(MDM_DIR), _temporary_argv(
            [
                "mdm_motiongen",
                "--model_path",
                str(self._model_path),
                "--output_dir",
                str(MDM_DIR / "outputs"),
                "--num_samples",
                "1",
                "--num_repetitions",
                "1",
                "--seed",
                "0",
                "--device",
                str(self._device_index),
            ]
        ):
            from utils.parser_util import generate_args  # type: ignore[reportMissingImports]

            args = generate_args()

        args.output_dir = str(MDM_DIR / "outputs")
        args.num_samples = 1
        args.batch_size = 1
        args.num_repetitions = 1
        args.seed = 0
        args.device = self._device_index
        args.motion_length = min(2.0, self._max_motion_seconds)
        args.text_prompt = ""
        args.input_text = ""
        args.action_name = ""
        args.action_file = ""
        args.use_ema = self._use_ema
        args.guidance_param = 1.0 if getattr(args, "cond_mask_prob", 0.0) == 0 else self._guidance_param
        return args

    def _ensure_loaded(self) -> None:
        if self._loaded:
            return

        with self._load_lock:
            if self._loaded:
                return

            captured_output: Optional[io.StringIO] = None

            try:
                with self._capture_vendor_output() as captured_output, mdm_path(), _pushd(MDM_DIR):
                    self._resolve_model_path()
                    self._validate_runtime_layout()
                    args = self._build_base_args()

                    from data_loaders import humanml_utils  # type: ignore[reportMissingImports]
                    from data_loaders.get_data import get_dataset  # type: ignore[reportMissingImports]
                    from data_loaders.humanml.common.skeleton import Skeleton  # type: ignore[reportMissingImports]
                    from data_loaders.humanml.scripts.motion_process import recover_from_ric  # type: ignore[reportMissingImports]
                    from data_loaders.humanml.scripts import motion_process  # type: ignore[reportMissingImports]
                    from data_loaders.humanml.utils import paramUtil  # type: ignore[reportMissingImports]
                    from data_loaders.tensors import collate  # type: ignore[reportMissingImports]
                    from utils import dist_util  # type: ignore[reportMissingImports]
                    from utils.model_util import create_model_and_diffusion, load_saved_model  # type: ignore[reportMissingImports]
                    from utils.sampler_util import ClassifierFreeSampleModel  # type: ignore[reportMissingImports]

                    dist_util.setup_dist(args.device)
                    device = dist_util.dev()
                    dataset = get_dataset(
                        name=args.dataset,
                        num_frames=196,
                        split="test",
                        hml_mode="text_only",
                        abs_path=".",
                        device=device,
                    )
                    data = SimpleNamespace(dataset=dataset)

                    with warnings.catch_warnings():
                        warnings.filterwarnings(
                            "ignore",
                            message="enable_nested_tensor is True, but self.use_nested_tensor is False because encoder_layer.self_attn.batch_first was not True.*",
                            category=UserWarning,
                        )
                        model, diffusion = create_model_and_diffusion(args, data)

                    load_saved_model(model, args.model_path, use_avg=args.use_ema)

                    sample_model = ClassifierFreeSampleModel(model) if getattr(args, "cond_mask_prob", 0.0) > 0 else model
                    sample_model.to(device)
                    sample_model.eval()
            except Exception:
                if captured_output is not None:
                    buffered = captured_output.getvalue().strip()
                    if buffered:
                        print(buffered, file=sys.stderr)
                raise

            self._args = args
            self._sample_model = sample_model
            self._base_model = model
            self._diffusion = diffusion
            self._data = data
            self._dist_util = dist_util
            self._collate = collate
            self._recover_from_ric = recover_from_ric
            self._motion_process = motion_process
            self._param_util = paramUtil
            self._skeleton_cls = Skeleton
            self._humanml_utils = humanml_utils
            self._loaded = True

    @torch.no_grad()
    def generate_exact_joints(self, prompt: str, duration_seconds: float, seed: int) -> np.ndarray:
        self._ensure_loaded()

        assert self._args is not None
        assert self._sample_model is not None
        assert self._base_model is not None
        assert self._diffusion is not None
        assert self._data is not None
        assert self._dist_util is not None
        assert self._collate is not None
        assert self._recover_from_ric is not None

        with self._inference_lock:
            torch.manual_seed(seed)
            np.random.seed(seed)

            n_frames = max(4, min(196, int(round(max(duration_seconds, 0.2) * self._native_fps))))
            motion_shape = (1, self._sample_model.njoints, self._sample_model.nfeats, n_frames)

            _, model_kwargs = self._collate(
                [
                    {
                        "inp": torch.zeros(n_frames),
                        "tokens": None,
                        "lengths": n_frames,
                        "text": prompt,
                    }
                ]
            )
            model_kwargs["y"] = {
                key: value.to(self._dist_util.dev()) if torch.is_tensor(value) else value
                for key, value in model_kwargs["y"].items()
            }

            if getattr(self._args, "cond_mask_prob", 0.0) > 0:
                model_kwargs["y"]["scale"] = (
                    torch.ones(self._args.batch_size, device=self._dist_util.dev()) * self._args.guidance_param
                )

            model_kwargs["y"]["text_embed"] = self._sample_model.encode_text(model_kwargs["y"]["text"])

            sample = self._diffusion.p_sample_loop(
                self._sample_model,
                motion_shape,
                clip_denoised=False,
                model_kwargs=model_kwargs,
                skip_timesteps=0,
                init_image=None,
                progress=False,
                dump_steps=None,
                noise=None,
                const_noise=False,
            )

            sample = self._data.dataset.t2m_dataset.inv_transform(sample.cpu().permute(0, 2, 3, 1)).float()
            sample = self._recover_from_ric(sample, 22)
            sample = sample.view(-1, *sample.shape[2:]).permute(0, 2, 3, 1)
            joints = sample[0].permute(2, 0, 1).detach().cpu().numpy().astype(np.float32)
            return joints

    def _convert_joints_to_motion_features(self, source_joints: np.ndarray) -> np.ndarray:
        if source_joints.ndim != 3 or source_joints.shape[1] != 22 or source_joints.shape[2] != 3:
            raise RuntimeError("source_motion must be a [frames, 22, 3] joint sequence.")

        assert self._motion_process is not None
        assert self._param_util is not None
        assert self._skeleton_cls is not None

        motion_process = self._motion_process
        param_util = self._param_util

        n_raw_offsets = torch.from_numpy(param_util.t2m_raw_offsets)
        target_skeleton = self._skeleton_cls(n_raw_offsets, param_util.t2m_kinematic_chain, "cpu")
        target_offsets = target_skeleton.get_offsets_joints(torch.from_numpy(source_joints[0]).float())

        motion_process.l_idx1, motion_process.l_idx2 = 5, 8
        motion_process.fid_r, motion_process.fid_l = [8, 11], [7, 10]
        motion_process.face_joint_indx = [2, 1, 17, 16]
        motion_process.r_hip, motion_process.l_hip = 2, 1
        motion_process.n_raw_offsets = n_raw_offsets
        motion_process.kinematic_chain = param_util.t2m_kinematic_chain
        motion_process.tgt_offsets = target_offsets

        features, _, _, _ = motion_process.process_file(source_joints, feet_thre=0.002)
        if features.ndim != 2 or features.shape[1] != 263:
            raise RuntimeError("Failed to convert source joints into MDM feature vectors.")

        return features.astype(np.float32)

    def _build_in_between_mask(
        self,
        max_frames: int,
        motion_length_frames: int,
        source_fps: int,
        edit_ranges: List[Tuple[float, float]],
        device: torch.device,
    ) -> torch.Tensor:
        inpainting_mask = torch.ones((1, 263, 1, max_frames), dtype=torch.bool, device=device)

        for start_seconds, end_seconds in edit_ranges:
            start_seconds = max(0.0, float(start_seconds))
            end_seconds = max(start_seconds, float(end_seconds))
            if end_seconds <= start_seconds:
                continue

            start_frame = int(np.floor(start_seconds * source_fps))
            end_frame = int(np.ceil(end_seconds * source_fps))
            start_frame = max(0, min(motion_length_frames - 1, start_frame))
            end_frame = max(start_frame + 1, min(motion_length_frames, end_frame))
            inpainting_mask[:, :, :, start_frame:end_frame] = False

        if torch.all(inpainting_mask[:, :, :, :motion_length_frames]):
            raise RuntimeError("Edit ranges did not map to any MDM in-between frames.")

        return inpainting_mask

    @torch.no_grad()
    def edit_joints(
        self,
        prompt: str,
        seed: int,
        source_joints: np.ndarray,
        source_fps: int,
        edit_ranges: List[Tuple[float, float]],
    ) -> Tuple[np.ndarray, float]:
        self._ensure_loaded()

        assert self._args is not None
        assert self._sample_model is not None
        assert self._diffusion is not None
        assert self._data is not None
        assert self._dist_util is not None
        assert self._recover_from_ric is not None

        with self._inference_lock:
            torch.manual_seed(seed)
            np.random.seed(seed)

            native_fps = max(1, int(source_fps or self._native_fps))
            source_features = self._convert_joints_to_motion_features(source_joints)
            if source_features.shape[0] < 4:
                raise RuntimeError("source_motion is too short for MDM editing after HumanML conversion.")

            max_frames = 196
            win_start, win_end = compute_edit_window(
                total_frames=source_features.shape[0],
                max_frames=max_frames,
                edit_ranges=edit_ranges,
                fps=native_fps,
            )
            window_features = source_features[win_start:win_end]
            motion_length = max(4, min(max_frames, int(window_features.shape[0])))
            motion_length = max(4, (motion_length // 4) * 4)

            window_features = window_features[:motion_length]
            normalized = (window_features - self._data.dataset.mean) / self._data.dataset.std
            padded = np.zeros((max_frames, normalized.shape[1]), dtype=np.float32)
            padded[:motion_length] = normalized

            device = self._dist_util.dev()
            input_motion = torch.from_numpy(padded.T).unsqueeze(0).unsqueeze(2).to(device)
            lengths = torch.LongTensor([motion_length]).to(device)
            frame_mask = (torch.arange(max_frames, device=device).unsqueeze(0) < lengths.unsqueeze(1)).unsqueeze(1).unsqueeze(1)

            # Remap edit ranges to window-relative times.
            window_start_seconds = win_start / float(native_fps)
            remapped_ranges = [
                (max(0.0, s - window_start_seconds), max(0.0, e - window_start_seconds))
                for s, e in edit_ranges
            ]

            model_kwargs = {
                "y": {
                    "lengths": lengths,
                    "mask": frame_mask,
                    "text": [prompt],
                    "inpainted_motion": input_motion,
                    "inpainting_mask": self._build_in_between_mask(
                        max_frames=max_frames,
                        motion_length_frames=motion_length,
                        source_fps=native_fps,
                        edit_ranges=remapped_ranges,
                        device=device,
                    ),
                }
            }

            if getattr(self._args, "cond_mask_prob", 0.0) > 0:
                guidance_scale = self._args.guidance_param if prompt.strip() else 0.0
                model_kwargs["y"]["scale"] = torch.ones(1, device=device) * guidance_scale

            model_kwargs["y"]["text_embed"] = self._sample_model.encode_text(model_kwargs["y"]["text"])

            sample = self._diffusion.p_sample_loop(
                self._sample_model,
                (1, self._sample_model.njoints, self._sample_model.nfeats, max_frames),
                clip_denoised=False,
                model_kwargs=model_kwargs,
                skip_timesteps=0,
                init_image=None,
                progress=False,
                dump_steps=None,
                noise=None,
                const_noise=False,
            )

            sample = self._data.dataset.t2m_dataset.inv_transform(sample.cpu().permute(0, 2, 3, 1)).float()
            sample = self._recover_from_ric(sample, 22)
            sample = sample.view(-1, *sample.shape[2:]).permute(0, 2, 3, 1)
            joints = sample[0].permute(2, 0, 1).detach().cpu().numpy().astype(np.float32)
            joints = joints[:motion_length]

            return joints, window_start_seconds

    @torch.no_grad()
    def edit_bvh(
        self,
        prompt: str,
        fps: int,
        seed: int,
        source_joints: np.ndarray,
        source_fps: int,
        edit_ranges: List[Tuple[float, float]],
    ) -> Tuple[bytes, str, str]:
        joints, window_start_seconds = self.edit_joints(
            prompt=prompt,
            seed=seed,
            source_joints=source_joints,
            source_fps=source_fps,
            edit_ranges=edit_ranges,
        )
        requested_fps = max(1, int(fps or self._native_fps))
        data = self.joints_to_bvh(joints, fps=requested_fps, filename="mdm_edited.bvh")

        meta = json.dumps(
            {
                "model": "MDM",
                "pipeline": "mdm_text_in_between_edit_to_momask_bvh",
                "prompt": prompt,
                "seed": seed,
                "requested_fps": requested_fps,
                "native_fps": self._native_fps,
                "native_frame_count": int(joints.shape[0]),
                "native_joint_count": int(joints.shape[1]),
                "source_native_frame_count": int(source_joints.shape[0]),
                "source_fps": int(source_fps),
                "window_start_seconds": float(window_start_seconds),
                "edit_mode": "in_between",
                "edit_ranges": [[float(start), float(end)] for start, end in edit_ranges],
                "checkpoint": str(self._model_path),
                "checkpoint_name": self._model_path.name,
                "dataset_family": "humanml",
                "guidance_param": self._args.guidance_param if self._args is not None else self._guidance_param,
                "runtime": "mdm_in_process",
            }
        )
        return data, "mdm_edited.bvh", meta

    def joints_to_bvh(self, joints: np.ndarray, fps: int, filename: str) -> bytes:
        requested_fps = max(1, int(fps or self._native_fps))

        with tempfile.TemporaryDirectory(prefix="motiongen_mdm_bvh_") as temp_dir:
            output_path = Path(temp_dir) / filename

            with _pushd(MOMASK_DIR):
                converter = Joint2BVHConvertor()
                converter.convert(joints, filename=str(output_path), iterations=100, foot_ik=False)

            bvh_text = output_path.read_text(encoding="utf-8")
            bvh_text = re.sub(
                r"(Frame Time:\s+)([\d\.]+)",
                lambda match: f"{match.group(1)}{1.0 / requested_fps:.8f}",
                bvh_text,
                count=1,
            )
            return bvh_text.encode("utf-8")

    def generate_bvh(self, prompt: str, fps: int, duration_seconds: float, seed: int) -> Tuple[bytes, str, str]:
        joints = self.generate_exact_joints(prompt=prompt, duration_seconds=duration_seconds, seed=seed)
        requested_fps = max(1, int(fps or self._native_fps))
        data = self.joints_to_bvh(joints, fps=requested_fps, filename="mdm_generated.bvh")

        meta = json.dumps(
            {
                "model": "MDM",
                "pipeline": "mdm_text_to_motion_to_momask_bvh",
                "prompt": prompt,
                "seed": seed,
                "requested_fps": requested_fps,
                "native_fps": self._native_fps,
                "native_frame_count": int(joints.shape[0]),
                "native_joint_count": int(joints.shape[1]),
                "duration_seconds_request": float(duration_seconds or 0.0),
                "checkpoint": str(self._model_path),
                "checkpoint_name": self._model_path.name,
                "dataset_family": "humanml",
                "guidance_param": self._args.guidance_param if self._args is not None else self._guidance_param,
                "runtime": "mdm_in_process",
            }
        )
        return data, "mdm_generated.bvh", meta