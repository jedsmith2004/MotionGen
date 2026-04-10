import json
import os
import re
import tempfile
import threading
from pathlib import Path
from typing import Optional, Tuple

import numpy as np
import torch

from model_paths import MOMASK_DIR, T2MGPT_DIR, momask_path, serialized_cwd, t2mgpt_path


# Import MoMask's Joint2BVH converter with isolated path
with momask_path():
    from visualization.joints2bvh import Joint2BVHConvertor  # type: ignore[reportMissingImports]


class T2MGPTExactBvhGenerator:
    """Generate the exact recover_from_ric joint motion and convert it to BVH.

    This is the authoritative pipeline used by the Unity MotionGen panel:
    T2M-GPT -> exact recover_from_ric joints -> MoMask IK BVH conversion.
    """

    def __init__(self) -> None:
        self._loaded = False
        self._load_lock = threading.Lock()
        self._inference_lock = threading.Lock()
        self._clip_model = None
        self._vq_model = None
        self._trans_encoder = None
        self._mean: Optional[np.ndarray] = None
        self._std: Optional[np.ndarray] = None
        self._clip_module = None
        self._recover_from_ric = None
        self._vq_checkpoint_path = self._resolve_configured_path(
            os.getenv("T2MGPT_VQ_CKPT", str(T2MGPT_DIR / "pretrained" / "VQVAE" / "net_last.pth"))
        )
        self._transformer_checkpoint_path = self._resolve_configured_path(
            os.getenv(
                "T2MGPT_TRANS_CKPT",
                str(T2MGPT_DIR / "pretrained" / "VQTransformer_corruption05" / "net_best_fid.pth"),
            )
        )
        self._mean_path = T2MGPT_DIR / "dataset" / "HumanML3D" / "Mean.npy"
        self._std_path = T2MGPT_DIR / "dataset" / "HumanML3D" / "Std.npy"

    def _resolve_configured_path(self, configured_path: str) -> Path:
        candidate = Path(configured_path)
        if candidate.is_absolute():
            return candidate
        return T2MGPT_DIR.parents[1] / candidate

    def _relative_backend_path(self, path: Path) -> str:
        return os.path.relpath(path, T2MGPT_DIR.parents[1]).replace("\\", "/")

    def _validate_runtime_layout(self) -> None:
        required_paths = [
            self._vq_checkpoint_path,
            self._transformer_checkpoint_path,
            self._mean_path,
            self._std_path,
        ]
        missing = [self._relative_backend_path(path) for path in required_paths if not path.exists()]
        if missing:
            raise RuntimeError(
                "T2M-GPT runtime assets are incomplete. Missing: "
                + ", ".join(missing)
                + ". Install T2M-GPT from Unity Settings or run scripts/model_manager.py install --manifest packaging/backend_manifest.json --model t2m_gpt."
            )

    def _ensure_loaded(self, device: torch.device) -> None:
        if self._loaded:
            return

        with self._load_lock:
            if self._loaded:
                return

            self._validate_runtime_layout()

            import clip  # type: ignore[reportMissingImports]
            from types import SimpleNamespace

            # Load T2M-GPT modules with isolated path.
            with t2mgpt_path():
                import models.t2m_trans as trans  # type: ignore[reportMissingImports]
                import models.vqvae as vqvae  # type: ignore[reportMissingImports]
                from utils.motion_process import recover_from_ric  # type: ignore[reportMissingImports]

            clip_model, _ = clip.load("ViT-B/32", device=device, jit=False)
            clip.model.convert_weights(clip_model)
            clip_model.eval()

            args = SimpleNamespace(
                dataname="t2m",
                nb_code=512,
                code_dim=512,
                output_emb_width=512,
                down_t=2,
                stride_t=2,
                width=512,
                depth=3,
                dilation_growth_rate=3,
                vq_act="relu",
                quantizer="ema_reset",
                mu=0.99,
                block_size=51,
                embed_dim_gpt=1024,
                clip_dim=512,
                num_layers=9,
                n_head_gpt=16,
                drop_out_rate=0.1,
                ff_rate=4,
            )

            vq_model = vqvae.HumanVQVAE(args, 512, 512, 512, 2, 2, 512, 3, 3)
            vq_ckpt = torch.load(self._vq_checkpoint_path, map_location="cpu")
            vq_model.load_state_dict(vq_ckpt["net"], strict=True)
            vq_model.eval().to(device)

            trans_encoder = trans.Text2Motion_Transformer(
                num_vq=512,
                embed_dim=1024,
                clip_dim=512,
                block_size=51,
                num_layers=9,
                n_head=16,
                drop_out_rate=0.1,
                fc_rate=4,
            )
            trans_ckpt = torch.load(self._transformer_checkpoint_path, map_location="cpu")
            trans_encoder.load_state_dict(trans_ckpt["trans"], strict=True)
            trans_encoder.eval().to(device)

            self._clip_module = clip
            self._clip_model = clip_model
            self._vq_model = vq_model
            self._trans_encoder = trans_encoder
            self._mean = np.load(self._mean_path)
            self._std = np.load(self._std_path)
            self._recover_from_ric = recover_from_ric
            self._loaded = True

    @torch.no_grad()
    def generate_exact_joints(self, prompt: str, seed: int) -> np.ndarray:
        device = torch.device("cuda" if torch.cuda.is_available() else "cpu")
        self._ensure_loaded(device)

        assert self._clip_module is not None
        assert self._clip_model is not None
        assert self._vq_model is not None
        assert self._trans_encoder is not None
        assert self._mean is not None
        assert self._std is not None
        assert self._recover_from_ric is not None

        with self._inference_lock:
            torch.manual_seed(seed)
            np.random.seed(seed)

            text_tokens = self._clip_module.tokenize([prompt], truncate=True).to(device)
            feat_clip = self._clip_model.encode_text(text_tokens).float()
            index_motion = self._trans_encoder.sample(feat_clip, if_categorial=True)
            pred_pose = self._vq_model.forward_decoder(index_motion)

            pred_np = pred_pose[0].detach().cpu().numpy().astype(np.float32)
            pred_denorm = pred_np * self._std + self._mean
            pred_tensor = torch.from_numpy(pred_denorm).unsqueeze(0).float().to(device)

            joints = self._recover_from_ric(pred_tensor, 22)[0].detach().cpu().numpy().astype(np.float32)
            joints[:, 0, 1] = (joints[:, 1, 1] + joints[:, 2, 1]) / 2.0
            return joints

    def joints_to_bvh(self, joints: np.ndarray, fps: int, filename: str) -> bytes:
        requested_fps = max(1, int(fps or 20))

        with tempfile.TemporaryDirectory(prefix="motiongen_exact_bvh_") as temp_dir:
            output_path = Path(temp_dir) / filename

            with serialized_cwd(MOMASK_DIR):
                converter = Joint2BVHConvertor()
                converter.convert(joints, filename=str(output_path), iterations=100, foot_ik=False)

            bvh_text = output_path.read_text(encoding="utf-8")
            bvh_text = re.sub(
                r"(Frame Time:\s+)([\d\.]+)",
                lambda m: f"{m.group(1)}{1.0 / requested_fps:.8f}",
                bvh_text,
                count=1,
            )
            return bvh_text.encode("utf-8")

    def generate_bvh(self, prompt: str, fps: int, duration_seconds: float, seed: int) -> Tuple[bytes, str, str]:
        joints = self.generate_exact_joints(prompt=prompt, seed=seed)
        requested_fps = max(1, int(fps or 20))
        data = self.joints_to_bvh(joints, fps=requested_fps, filename="t2mgpt_generated_exact.bvh")

        meta = json.dumps(
            {
                "model": "T2M-GPT",
                "pipeline": "exact_recover_from_ric_to_momask_bvh",
                "prompt": prompt,
                "seed": seed,
                "requested_fps": requested_fps,
                "native_frame_count": int(joints.shape[0]),
                "native_joint_count": int(joints.shape[1]),
                "duration_seconds_request": float(duration_seconds or 0.0),
            }
        )
        return data, "t2mgpt_generated_exact.bvh", meta
