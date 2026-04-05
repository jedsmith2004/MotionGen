import argparse
import json
import os
import sys
from pathlib import Path

import numpy as np


SCRIPT_DIR = Path(__file__).resolve().parent
REPO_ROOT = SCRIPT_DIR.parent
SERVER_DIR = REPO_ROOT / "server"
if str(SERVER_DIR) not in sys.path:
    sys.path.insert(0, str(SERVER_DIR))

from momask_bvh import MoMaskBvhGenerator
from t2mgpt_exact_bvh import T2MGPTExactBvhGenerator


PROMPTS = {
    "walk": "walk forward",
    "run": "run forward",
    "jog": "jog forward",
    "shuffle": "shuffle forward",
}


def measure_displacement(joints: np.ndarray) -> float:
    if joints.ndim != 3 or joints.shape[0] < 2:
        return 0.0

    start = joints[0, 0, [0, 2]]
    end = joints[-1, 0, [0, 2]]
    return float(np.linalg.norm(end - start))


def build_generator(model_name: str):
    model_key = model_name.upper()
    if model_key == "MOMASK":
        return MoMaskBvhGenerator()
    if model_key == "T2M_GPT":
        return T2MGPTExactBvhGenerator()
    raise ValueError(f"Unsupported model '{model_name}'.")


def generate_joints(generator, model_name: str, prompt: str, duration_seconds: float, seed: int) -> np.ndarray:
    if model_name.upper() == "MOMASK":
        return generator.generate_exact_joints(prompt=prompt, duration_seconds=duration_seconds, seed=seed)
    return generator.generate_exact_joints(prompt=prompt, seed=seed)


def main() -> int:
    parser = argparse.ArgumentParser(description="Measure root displacement coverage statistics for generated motion clips.")
    parser.add_argument("--model", choices=["MOMASK", "T2M_GPT"], required=True)
    parser.add_argument("--samples", type=int, default=30)
    parser.add_argument("--duration", type=float, default=2.0)
    parser.add_argument("--seed", type=int, default=1234)
    parser.add_argument("--output", type=str, default="")
    args = parser.parse_args()

    generator = build_generator(args.model)
    results = {}

    for prompt_name, prompt in PROMPTS.items():
        displacements = []
        for index in range(max(1, args.samples)):
            joints = generate_joints(generator, args.model, prompt, args.duration, args.seed + index)
            displacements.append(measure_displacement(joints))

        values = np.asarray(displacements, dtype=np.float32)
        results[prompt_name] = {
            "mean": float(np.mean(values)),
            "std": float(np.std(values)),
            "samples": int(values.shape[0]),
            "prompt": prompt,
        }

    payload = {
        "model": args.model,
        "duration_seconds": float(args.duration),
        "base_seed": int(args.seed),
        "results": results,
    }

    if args.output:
        output_path = Path(args.output)
        if not output_path.is_absolute():
            output_path = REPO_ROOT / output_path
        output_path.write_text(json.dumps(payload, indent=2), encoding="utf-8")

    print(json.dumps(payload, indent=2))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())