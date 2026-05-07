import json
import logging
import os
from typing import List, Tuple, TypeVar

import grpc

import motion_pb2

T = TypeVar("T")

LOGGER = logging.getLogger("motiongen.backend")

DEFAULT_FPS = max(1, int(os.getenv("MOTIONGEN_DEFAULT_FPS", "20")))
MAX_FPS = max(DEFAULT_FPS, int(os.getenv("MOTIONGEN_MAX_FPS", "60")))
MIN_DURATION_SECONDS = max(0.05, float(os.getenv("MOTIONGEN_MIN_DURATION_SECONDS", "0.1")))
MAX_DURATION_SECONDS = max(MIN_DURATION_SECONDS, float(os.getenv("MOTIONGEN_MAX_DURATION_SECONDS", "9.8")))
DEFAULT_BATCH_COUNT = 1
MAX_BATCH_COUNT = max(DEFAULT_BATCH_COUNT, int(os.getenv("MOTIONGEN_MAX_BATCH_COUNT", "16")))
MAX_PROMPT_LENGTH = max(1, int(os.getenv("MOTIONGEN_MAX_PROMPT_LENGTH", "400")))
MAX_COMPOSE_SEGMENTS = max(1, int(os.getenv("MOTIONGEN_MAX_COMPOSE_SEGMENTS", "12")))
MAX_TRANSITION_DURATION_SECONDS = max(0.0, float(os.getenv("MOTIONGEN_MAX_TRANSITION_DURATION_SECONDS", "2.0")))
MAX_INBETWEEN_DURATION_SECONDS = min(
    MAX_DURATION_SECONDS,
    max(MIN_DURATION_SECONDS, float(os.getenv("MOTIONGEN_MAX_INBETWEEN_DURATION_SECONDS", "4.0"))),
)
MAX_SEED = 2_147_483_647


def build_batch_filename(filename: str, index: int, seed: int) -> str:
    stem, ext = os.path.splitext(filename or "generated.bvh")
    safe_ext = ext or ".bvh"
    safe_stem = stem or "generated"
    return f"{safe_stem}_v{index + 1:03d}_s{seed}{safe_ext}"


def try_parse_meta(meta: str) -> dict:
    if not meta:
        return {}

    try:
        parsed = json.loads(meta)
    except json.JSONDecodeError:
        return {"raw_meta": meta}

    return parsed if isinstance(parsed, dict) else {"raw_meta": meta}


def with_batch_meta(meta: str, index: int, count: int, resolved_seed: int, use_random_seed: bool) -> str:
    meta_dict = try_parse_meta(meta)
    meta_dict["batch_index"] = index
    meta_dict["batch_count"] = count
    meta_dict["resolved_seed"] = resolved_seed
    meta_dict["seed_mode"] = "random" if use_random_seed else "incrementing"
    return json.dumps(meta_dict)


def resolve_generator(model: int, generators: dict):
    if model in generators:
        return generators[model]
    if model == 0:
        return generators.get(motion_pb2.T2M_GPT)
    return None


def model_name(model: int) -> str:
    try:
        return motion_pb2.MotionModel.Name(model)
    except ValueError:
        return str(model)


def parse_joint_sequence(
    source_motion: motion_pb2.MotionJointSequence,
    *,
    field_name: str = "source_motion",
    min_frame_count: int = 4,
    expected_joint_count: int = 22,
):
    import numpy as np

    if source_motion is None:
        raise ValueError(f"{field_name} is required.")

    frame_count = int(source_motion.frame_count)
    joint_count = int(source_motion.joint_count)
    source_fps = max(1, int(source_motion.fps or 20))

    if frame_count < min_frame_count:
        raise ValueError(f"{field_name}.frame_count must be at least {min_frame_count}.")
    if joint_count != expected_joint_count:
        raise ValueError(f"{field_name}.joint_count must be {expected_joint_count}.")

    expected_values = frame_count * joint_count * 3
    values = list(source_motion.joint_positions)
    if len(values) != expected_values:
        raise ValueError(
            f"{field_name}.joint_positions length mismatch: expected {expected_values}, got {len(values)}."
        )

    joints = np.asarray(values, dtype=np.float32).reshape(frame_count, joint_count, 3)
    return joints, source_fps


def normalize_edit_ranges(edit_ranges: List[motion_pb2.EditRange]) -> List[Tuple[float, float]]:
    if not edit_ranges:
        raise ValueError("At least one edit range is required.")

    normalized: List[Tuple[float, float]] = []
    for entry in edit_ranges:
        start = max(0.0, float(entry.start_seconds))
        end = max(start, float(entry.end_seconds))
        if end <= start:
            continue
        normalized.append((start, end))

    if not normalized:
        raise ValueError("Edit ranges must contain at least one non-empty interval.")

    return normalized


def validate_prompt(prompt: str, *, field_name: str = "prompt", max_length: int = MAX_PROMPT_LENGTH) -> str:
    normalized = (prompt or "").strip()
    if not normalized:
        raise ValueError(f"{field_name} must not be empty.")
    if len(normalized) > max_length:
        raise ValueError(f"{field_name} must be at most {max_length} characters long.")
    return normalized


def normalize_optional_text(text: str, *, field_name: str = "value", max_length: int = MAX_PROMPT_LENGTH) -> str:
    normalized = (text or "").strip()
    if not normalized:
        return ""
    if len(normalized) > max_length:
        raise ValueError(f"{field_name} must be at most {max_length} characters long.")
    return normalized


def validate_fps(fps: int, *, field_name: str = "fps", default: int = DEFAULT_FPS) -> int:
    value = int(fps or 0)
    if value == 0:
        return default
    if value < 0:
        raise ValueError(f"{field_name} must be greater than 0.")
    if value > MAX_FPS:
        raise ValueError(f"{field_name} must be less than or equal to {MAX_FPS}.")
    return value


def validate_duration_seconds(
    duration_seconds: float,
    *,
    field_name: str = "duration_seconds",
    default: float | None = None,
    min_value: float = MIN_DURATION_SECONDS,
    max_value: float = MAX_DURATION_SECONDS,
) -> float:
    value = float(duration_seconds or 0.0)
    if value == 0.0 and default is not None:
        return float(default)
    if value < 0.0:
        raise ValueError(f"{field_name} must be greater than 0.")
    if value < min_value or value > max_value:
        raise ValueError(f"{field_name} must be between {min_value:.2f} and {max_value:.2f} seconds.")
    return value


def validate_batch_count(count: int, *, field_name: str = "count", default: int = DEFAULT_BATCH_COUNT) -> int:
    value = int(count or 0)
    if value == 0:
        return default
    if value < 0:
        raise ValueError(f"{field_name} must be greater than 0.")
    if value > MAX_BATCH_COUNT:
        raise ValueError(f"{field_name} must be less than or equal to {MAX_BATCH_COUNT}.")
    return value


def validate_seed(seed: int, *, field_name: str = "seed") -> int:
    value = int(seed or 0)
    if value < 0:
        raise ValueError(f"{field_name} must be greater than or equal to 0.")
    if value > MAX_SEED:
        raise ValueError(f"{field_name} must be less than or equal to {MAX_SEED}.")
    return value


def validate_transition_duration(duration_seconds: float, *, field_name: str = "transition.duration_seconds") -> float:
    value = float(duration_seconds or 0.0)
    if value < 0.0:
        raise ValueError(f"{field_name} must be greater than or equal to 0.")
    if value == 0.0:
        return 0.0
    if value > MAX_TRANSITION_DURATION_SECONDS:
        raise ValueError(
            f"{field_name} must be less than or equal to {MAX_TRANSITION_DURATION_SECONDS:.2f} seconds."
        )
    return value


def resolve_seed(index: int, base_seed: int, use_random_seed: bool, rng) -> int:
    if use_random_seed:
        return rng.randint(0, 2_147_483_647)
    return base_seed + index


def reply_error(context, code: grpc.StatusCode, details: str, empty_reply: T) -> T:
    context.set_code(code)
    context.set_details(details)
    return empty_reply


def validate_generator(
    *,
    model: int,
    output_format: int,
    generators: dict,
    context,
    empty_reply: T,
    require_edit: bool,
    require_inbetween: bool = False,
    require_bvh_export: bool = False,
):
    generator = resolve_generator(model, generators)
    if generator is None:
        return None, reply_error(
            context,
            grpc.StatusCode.INVALID_ARGUMENT,
            f"Unsupported motion model: {model_name(model)}.",
            empty_reply,
        )

    if require_edit and not hasattr(generator, "edit_bvh"):
        return None, reply_error(
            context,
            grpc.StatusCode.INVALID_ARGUMENT,
            f"Model {model_name(model)} does not support text-guided editing.",
            empty_reply,
        )

    if require_inbetween and not (
        hasattr(generator, "inbetween_bvh")
        or (hasattr(generator, "edit_joints") and hasattr(generator, "joints_to_bvh"))
    ):
        return None, reply_error(
            context,
            grpc.StatusCode.INVALID_ARGUMENT,
            f"Model {model_name(model)} does not support pose-constrained in-betweening.",
            empty_reply,
        )

    if require_bvh_export and not hasattr(generator, "joints_to_bvh"):
        return None, reply_error(
            context,
            grpc.StatusCode.FAILED_PRECONDITION,
            f"Model {model_name(model)} cannot export joints to BVH.",
            empty_reply,
        )

    if output_format not in (motion_pb2.BVH, 0):
        return None, reply_error(
            context,
            grpc.StatusCode.INVALID_ARGUMENT,
            "Only BVH output is supported by the active MotionGen pipeline.",
            empty_reply,
        )

    return generator, None


def wrap_generation_exception(context, ex: Exception, empty_reply: T) -> T:
    if isinstance(ex, ValueError):
        return reply_error(context, grpc.StatusCode.INVALID_ARGUMENT, str(ex), empty_reply)
    if isinstance(ex, (RuntimeError, ModuleNotFoundError, ImportError)):
        return reply_error(context, grpc.StatusCode.FAILED_PRECONDITION, str(ex), empty_reply)
    LOGGER.exception("Unhandled backend exception", exc_info=ex)
    return reply_error(context, grpc.StatusCode.INTERNAL, "Internal backend error. See backend logs for details.", empty_reply)
