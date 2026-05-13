import json
import os
import random
import threading
from concurrent import futures
from dataclasses import dataclass
from pathlib import Path
from typing import List

_BACKEND_ROOT = Path(__file__).resolve().parent.parent

from runtime_env import load_backend_environment

import grpc
import numpy as np
import torch

import motion_pb2
import motion_pb2_grpc
from mdm_bvh import MDMBvhGenerator
from momask_bvh import MoMaskBvhGenerator
from service_utils import (
    MAX_INBETWEEN_DURATION_SECONDS as _MAX_INBETWEEN_DURATION_SECONDS,
    MAX_COMPOSE_SEGMENTS as _MAX_COMPOSE_SEGMENTS,
    build_batch_filename as _build_batch_filename,
    model_name as _model_name,
    normalize_edit_ranges as _normalize_edit_ranges,
    normalize_optional_text as _normalize_optional_text,
    parse_joint_sequence as _parse_joint_sequence,
    resolve_generator as _resolve_generator,
    resolve_seed as _resolve_seed,
    validate_batch_count as _validate_batch_count,
    validate_duration_seconds as _validate_duration_seconds,
    validate_fps as _validate_fps,
    validate_generator as _validate_generator,
    validate_prompt as _validate_prompt,
    validate_seed as _validate_seed,
    validate_transition_duration as _validate_transition_duration,
    with_batch_meta as _with_batch_meta,
    wrap_generation_exception as _wrap_generation_exception,
)
from t2mgpt_exact_bvh import T2MGPTExactBvhGenerator

load_backend_environment(_BACKEND_ROOT)

_GENERATORS = {
    motion_pb2.T2M_GPT: T2MGPTExactBvhGenerator(),
    motion_pb2.MOMASK: MoMaskBvhGenerator(),
    motion_pb2.MDM: MDMBvhGenerator(),
}

_UNKNOWN_BACKEND_VERSION = "unknown"


def _load_backend_version() -> str:
    override = (os.getenv("MOTIONGEN_BACKEND_VERSION") or "").strip()
    if override:
        return override

    manifest_path = _BACKEND_ROOT / "packaging" / "backend_manifest.json"
    try:
        with manifest_path.open("r", encoding="utf-8") as handle:
            manifest = json.load(handle)
    except (OSError, json.JSONDecodeError):
        return _UNKNOWN_BACKEND_VERSION

    version = str(manifest.get("version") or "").strip()
    return version or _UNKNOWN_BACKEND_VERSION


_BACKEND_VERSION = _load_backend_version()


@dataclass(frozen=True)
class _ComposeSegment:
    id: int
    prompt: str
    duration_seconds: float
    seed: int


@dataclass(frozen=True)
class _ComposeTransition:
    after_segment_id: int
    prompt: str
    duration_seconds: float


def _should_preload_mdm() -> bool:
    return os.getenv("MOTIONGEN_PRELOAD_MDM", "1").lower() not in ("0", "false", "no")


def _preload_mdm_async() -> None:
    if not _should_preload_mdm():
        return

    generator = _GENERATORS.get(motion_pb2.MDM)
    if not isinstance(generator, MDMBvhGenerator):
        return

    def _worker() -> None:
        try:
            generator._ensure_loaded()
            print(f"[MotionGen] Preloaded MDM from {generator._model_path.name}")
        except Exception as ex:
            print(f"[MotionGen] MDM preload skipped: {ex}")

    threading.Thread(target=_worker, name="motiongen-mdm-preload", daemon=True).start()


class MotionService(motion_pb2_grpc.MotionServiceServicer):
    def Ping(self, request, context):
        cuda_available = torch.cuda.is_available()
        device_name = torch.cuda.get_device_name(0) if cuda_available else "CPU"
        return motion_pb2.PingResponse(
            version=_BACKEND_VERSION,
            cuda_available=cuda_available,
            device_name=device_name,
        )

    def Generate(self, request, context):
        generator, error_reply = _validate_generator(
            model=request.model,
            output_format=request.format,
            generators=_GENERATORS,
            context=context,
            empty_reply=motion_pb2.GenerateReply(),
            require_edit=False,
        )
        if error_reply is not None:
            return error_reply

        try:
            prompt = _validate_prompt(request.prompt)
            fps = _validate_fps(request.fps, field_name="fps")
            duration_seconds = _validate_duration_seconds(
                request.duration_seconds,
                field_name="duration_seconds",
                default=2.0,
            )
            seed = _validate_seed(request.seed, field_name="seed")
            data, filename, meta = generator.generate_bvh(
                prompt=prompt,
                fps=fps,
                duration_seconds=duration_seconds,
                seed=seed,
            )
            return motion_pb2.GenerateReply(
                format=motion_pb2.BVH,
                data=data,
                meta=meta,
                filename=filename,
            )
        except Exception as ex:
            return _wrap_generation_exception(context, ex, motion_pb2.GenerateReply())

    def GenerateBatch(self, request, context):
        generator, error_reply = _validate_generator(
            model=request.model,
            output_format=request.format,
            generators=_GENERATORS,
            context=context,
            empty_reply=motion_pb2.BatchGenerateReply(),
            require_edit=False,
        )
        if error_reply is not None:
            return error_reply

        try:
            prompt = _validate_prompt(request.prompt)
            fps = _validate_fps(request.fps, field_name="fps")
            duration_seconds = _validate_duration_seconds(
                request.duration_seconds,
                field_name="duration_seconds",
                default=2.0,
            )
            count = _validate_batch_count(request.count, field_name="count")
            use_random_seed = request.use_random_seed
            base_seed = _validate_seed(request.seed, field_name="seed")
            rng = random.SystemRandom()
            items = []

            for index in range(count):
                resolved_seed = _resolve_seed(index, base_seed, use_random_seed, rng)
                data, filename, meta = generator.generate_bvh(
                    prompt=prompt,
                    fps=fps,
                    duration_seconds=duration_seconds,
                    seed=resolved_seed,
                )

                items.append(
                    motion_pb2.GenerateReply(
                        format=motion_pb2.BVH,
                        data=data,
                        meta=_with_batch_meta(meta, index, count, resolved_seed, use_random_seed),
                        filename=_build_batch_filename(filename, index, resolved_seed),
                    )
                )

            return motion_pb2.BatchGenerateReply(items=items)
        except Exception as ex:
            return _wrap_generation_exception(context, ex, motion_pb2.BatchGenerateReply())

    def Edit(self, request, context):
        generator, error_reply = _validate_generator(
            model=request.model,
            output_format=request.format,
            generators=_GENERATORS,
            context=context,
            empty_reply=motion_pb2.EditReply(),
            require_edit=True,
        )
        if error_reply is not None:
            return error_reply

        try:
            prompt = _validate_prompt(request.prompt)
            source_joints, source_fps = _parse_joint_sequence(request.source_motion)
            edit_ranges = _normalize_edit_ranges(request.edit_ranges)
            fps = _validate_fps(request.fps, field_name="fps", default=source_fps or 20)
            seed = _validate_seed(request.seed, field_name="seed")
            data, filename, meta = generator.edit_bvh(
                prompt=prompt,
                fps=fps,
                seed=seed,
                source_joints=source_joints,
                source_fps=source_fps,
                edit_ranges=edit_ranges,
            )
            return motion_pb2.EditReply(
                item=motion_pb2.GenerateReply(
                    format=motion_pb2.BVH,
                    data=data,
                    meta=meta,
                    filename=filename,
                )
            )
        except Exception as ex:
            return _wrap_generation_exception(context, ex, motion_pb2.EditReply())

    def EditBatch(self, request, context):
        generator, error_reply = _validate_generator(
            model=request.model,
            output_format=request.format,
            generators=_GENERATORS,
            context=context,
            empty_reply=motion_pb2.BatchEditReply(),
            require_edit=True,
        )
        if error_reply is not None:
            return error_reply

        try:
            prompt = _validate_prompt(request.prompt)
            source_joints, source_fps = _parse_joint_sequence(request.source_motion)
            edit_ranges = _normalize_edit_ranges(request.edit_ranges)
            fps = _validate_fps(request.fps, field_name="fps", default=source_fps or 20)
            count = _validate_batch_count(request.count, field_name="count")
            use_random_seed = request.use_random_seed
            base_seed = _validate_seed(request.seed, field_name="seed")
            rng = random.SystemRandom()
            items = []

            for index in range(count):
                resolved_seed = _resolve_seed(index, base_seed, use_random_seed, rng)
                data, filename, meta = generator.edit_bvh(
                    prompt=prompt,
                    fps=fps,
                    seed=resolved_seed,
                    source_joints=source_joints,
                    source_fps=source_fps,
                    edit_ranges=edit_ranges,
                )

                items.append(
                    motion_pb2.GenerateReply(
                        format=motion_pb2.BVH,
                        data=data,
                        meta=_with_batch_meta(meta, index, count, resolved_seed, use_random_seed),
                        filename=_build_batch_filename(filename, index, resolved_seed),
                    )
                )

            return motion_pb2.BatchEditReply(items=items)
        except Exception as ex:
            return _wrap_generation_exception(context, ex, motion_pb2.BatchEditReply())

    def Inbetween(self, request, context):
        generator, error_reply = _validate_generator(
            model=request.model,
            output_format=request.format,
            generators=_GENERATORS,
            context=context,
            empty_reply=motion_pb2.GenerateReply(),
            require_edit=False,
            require_inbetween=True,
        )
        if error_reply is not None:
            return error_reply

        try:
            prompt = _normalize_optional_text(request.prompt, field_name="prompt")
            start_joints, start_fps = _parse_joint_sequence(
                request.start_pose,
                field_name="start_pose",
                min_frame_count=1,
            )
            end_joints, end_fps = _parse_joint_sequence(
                request.end_pose,
                field_name="end_pose",
                min_frame_count=1,
            )
            fps = _validate_fps(request.fps, field_name="fps", default=max(start_fps, end_fps, 20))
            fill_duration_seconds = _validate_duration_seconds(
                request.fill_duration_seconds,
                field_name="fill_duration_seconds",
                default=1.0,
                max_value=_MAX_INBETWEEN_DURATION_SECONDS,
            )
            seed = _validate_seed(request.seed, field_name="seed")
            data, filename, meta = _generate_inbetween_bvh(
                generator=generator,
                model=request.model,
                prompt=prompt,
                fps=fps,
                fill_duration_seconds=fill_duration_seconds,
                seed=seed,
                start_joints=start_joints,
                end_joints=end_joints,
            )
            return motion_pb2.GenerateReply(
                format=motion_pb2.BVH,
                data=data,
                meta=meta,
                filename=filename,
            )
        except Exception as ex:
            return _wrap_generation_exception(context, ex, motion_pb2.GenerateReply())

    def InbetweenBatch(self, request, context):
        generator, error_reply = _validate_generator(
            model=request.model,
            output_format=request.format,
            generators=_GENERATORS,
            context=context,
            empty_reply=motion_pb2.BatchInbetweenReply(),
            require_edit=False,
            require_inbetween=True,
        )
        if error_reply is not None:
            return error_reply

        try:
            prompt = _normalize_optional_text(request.prompt, field_name="prompt")
            start_joints, start_fps = _parse_joint_sequence(
                request.start_pose,
                field_name="start_pose",
                min_frame_count=1,
            )
            end_joints, end_fps = _parse_joint_sequence(
                request.end_pose,
                field_name="end_pose",
                min_frame_count=1,
            )
            fps = _validate_fps(request.fps, field_name="fps", default=max(start_fps, end_fps, 20))
            fill_duration_seconds = _validate_duration_seconds(
                request.fill_duration_seconds,
                field_name="fill_duration_seconds",
                default=1.0,
                max_value=_MAX_INBETWEEN_DURATION_SECONDS,
            )
            count = _validate_batch_count(request.count, field_name="count")
            use_random_seed = request.use_random_seed
            base_seed = _validate_seed(request.seed, field_name="seed")
            rng = random.SystemRandom()
            items = []

            for index in range(count):
                resolved_seed = _resolve_seed(index, base_seed, use_random_seed, rng)
                data, filename, meta = _generate_inbetween_bvh(
                    generator=generator,
                    model=request.model,
                    prompt=prompt,
                    fps=fps,
                    fill_duration_seconds=fill_duration_seconds,
                    seed=resolved_seed,
                    start_joints=start_joints,
                    end_joints=end_joints,
                )

                items.append(
                    motion_pb2.GenerateReply(
                        format=motion_pb2.BVH,
                        data=data,
                        meta=_with_batch_meta(meta, index, count, resolved_seed, use_random_seed),
                        filename=_build_batch_filename(filename, index, resolved_seed),
                    )
                )

            return motion_pb2.BatchInbetweenReply(items=items)
        except Exception as ex:
            return _wrap_generation_exception(context, ex, motion_pb2.BatchInbetweenReply())

    def Compose(self, request, context):
        generator, error_reply = _validate_generator(
            model=request.model,
            output_format=request.format,
            generators=_GENERATORS,
            context=context,
            empty_reply=motion_pb2.ComposeReply(),
            require_edit=False,
            require_bvh_export=True,
        )
        if error_reply is not None:
            return error_reply

        try:
            segments = _normalize_compose_segments(list(request.segments))
            transition_lookup = _normalize_compose_transitions(list(request.transitions), segments)
            fps = _validate_fps(request.fps, field_name="fps")
            use_random_seed = request.use_random_seed
            base_seed = _validate_seed(request.seed, field_name="seed")
            rng = random.SystemRandom()
            segment_joints = []
            segment_replies = []
            resolved_seeds = []

            for index, segment in enumerate(segments):
                resolved_seed = _resolve_segment_seed(segment, index, base_seed, use_random_seed, rng)
                joints = _generate_segment_joints(generator, request.model, segment, resolved_seed)
                segment_joints.append(joints)
                resolved_seeds.append(resolved_seed)

                segment_meta = json.dumps(
                    {
                        "model": _model_name(request.model),
                        "pipeline": "compose_segment_generation",
                        "prompt": segment.prompt,
                        "seed": resolved_seed,
                        "resolved_seed": resolved_seed,
                        "requested_fps": fps,
                        "native_frame_count": int(joints.shape[0]),
                        "native_joint_count": int(joints.shape[1]),
                        "duration_seconds_request": segment.duration_seconds,
                        "composition_role": "segment",
                        "composition_segment_id": segment.id,
                        "composition_segment_index": index,
                        "composition_segment_count": len(segments),
                    }
                )
                segment_replies.append(
                    motion_pb2.GenerateReply(
                        format=motion_pb2.BVH,
                        data=generator.joints_to_bvh(joints, fps, f"compose_segment_{index + 1:03d}.bvh"),
                        meta=segment_meta,
                        filename=f"compose_segment_{index + 1:03d}.bvh",
                    )
                )

            composed_joints, transition_meta = _stitch_segments(
                generator=generator,
                segments=segments,
                segment_joints=segment_joints,
                transition_lookup=transition_lookup,
                fps=fps,
                base_seed=base_seed,
            )

            composed_reply = motion_pb2.GenerateReply(
                format=motion_pb2.BVH,
                data=generator.joints_to_bvh(composed_joints, fps, "compose_stitched.bvh"),
                meta=json.dumps(
                    {
                        "model": _model_name(request.model),
                        "pipeline": "multi_prompt_compose_backend",
                        "requested_fps": fps,
                        "native_frame_count": int(composed_joints.shape[0]),
                        "native_joint_count": int(composed_joints.shape[1]),
                        "composition_role": "stitched_backend",
                        "segment_count": len(segments),
                        "resolved_seeds": resolved_seeds,
                        "transition_meta": transition_meta,
                    }
                ),
                filename="compose_stitched.bvh",
            )

            return motion_pb2.ComposeReply(
                composed=composed_reply,
                segments=segment_replies,
                meta=json.dumps(
                    {
                        "model": _model_name(request.model),
                        "segment_count": len(segments),
                        "resolved_seeds": resolved_seeds,
                        "transition_count": len(transition_lookup),
                        "fps": fps,
                    }
                ),
            )
        except Exception as ex:
            return _wrap_generation_exception(context, ex, motion_pb2.ComposeReply())


def _normalize_compose_segments(segments: list[motion_pb2.CompositionSegment]) -> List[_ComposeSegment]:
    if not segments:
        raise ValueError("Compose requires at least one segment.")
    if len(segments) > _MAX_COMPOSE_SEGMENTS:
        raise ValueError(f"Compose supports at most {_MAX_COMPOSE_SEGMENTS} segments per request.")

    normalized: List[_ComposeSegment] = []
    seen_ids: set[int] = set()
    for index, segment in enumerate(segments):
        segment_id = int(segment.id)
        if segment_id in seen_ids:
            raise ValueError(f"segments[{index}].id must be unique.")
        seen_ids.add(segment_id)
        normalized.append(
            _ComposeSegment(
                id=segment_id,
                prompt=_validate_prompt(segment.prompt, field_name=f"segments[{index}].prompt"),
                duration_seconds=_validate_duration_seconds(
                    segment.duration_seconds,
                    field_name=f"segments[{index}].duration_seconds",
                    default=2.0,
                ),
                seed=_validate_seed(segment.seed, field_name=f"segments[{index}].seed"),
            )
        )

    return normalized


def _normalize_compose_transitions(
    transitions: list[motion_pb2.CompositionTransition],
    segments: List[_ComposeSegment],
) -> dict[int, _ComposeTransition]:
    if len(transitions) > max(0, len(segments) - 1):
        raise ValueError("Compose cannot include more transitions than segment boundaries.")

    valid_after_segment_ids = {segment.id for segment in segments[:-1]}
    lookup: dict[int, _ComposeTransition] = {}
    for index, transition in enumerate(transitions):
        after_segment_id = int(transition.after_segment_id)
        if after_segment_id not in valid_after_segment_ids:
            raise ValueError(
                f"transitions[{index}].after_segment_id must reference an existing non-terminal segment id."
            )
        if after_segment_id in lookup:
            raise ValueError(f"transitions[{index}].after_segment_id must be unique.")

        lookup[after_segment_id] = _ComposeTransition(
            after_segment_id=after_segment_id,
            prompt=_normalize_optional_text(transition.prompt, field_name=f"transitions[{index}].prompt"),
            duration_seconds=_validate_transition_duration(
                transition.duration_seconds,
                field_name=f"transitions[{index}].duration_seconds",
            ),
        )

    return lookup


def _resolve_segment_seed(segment: _ComposeSegment, index: int, base_seed: int, use_random_seed: bool, rng) -> int:
    explicit_seed = segment.seed
    if explicit_seed != 0:
        return explicit_seed

    if use_random_seed:
        return rng.randint(0, 2_147_483_647)

    return base_seed + index


def _generate_segment_joints(generator, model: int, segment: _ComposeSegment, resolved_seed: int) -> np.ndarray:
    if not hasattr(generator, "generate_exact_joints"):
        raise RuntimeError(f"Model {_model_name(model)} does not expose exact joints for composition.")

    if model in (motion_pb2.MOMASK, motion_pb2.MDM):
        return generator.generate_exact_joints(
            prompt=segment.prompt,
            duration_seconds=segment.duration_seconds,
            seed=resolved_seed,
        )

    return generator.generate_exact_joints(prompt=segment.prompt, seed=resolved_seed)


def _stitch_segments(
    *,
    generator,
    segments: List[_ComposeSegment],
    segment_joints: List[np.ndarray],
    transition_lookup: dict[int, _ComposeTransition],
    fps: int,
    base_seed: int,
):
    if len(segment_joints) == 0:
        raise ValueError("No segment joints were generated for composition.")

    stitched = np.asarray(segment_joints[0], dtype=np.float32)
    transition_meta = []

    for index in range(1, len(segment_joints)):
        previous_segment = segments[index - 1]
        next_segment = segments[index]
        next_joints = np.asarray(segment_joints[index], dtype=np.float32)
        transition = transition_lookup.get(int(previous_segment.id))

        if transition is None or float(transition.duration_seconds or 0.0) <= 0.0:
            stitched = np.concatenate([stitched, next_joints], axis=0)
            transition_meta.append(
                {
                    "after_segment_id": int(previous_segment.id),
                    "mode": "hard_cut",
                    "frame_count": 0,
                }
            )
            continue

        raw_transition_frames = max(0, int(round(float(transition.duration_seconds) * fps)))
        blend_frames = _build_linear_transition(stitched[-1], next_joints[0], raw_transition_frames)
        transition_mode = "linear_blend"

        if hasattr(generator, "edit_joints") and raw_transition_frames >= 4:
            refined_frames = _refine_transition_with_edit(
                generator=generator,
                prompt=transition.prompt,
                fps=fps,
                base_seed=base_seed + 10_000 + index,
                left_anchor=stitched[-8:] if stitched.shape[0] >= 8 else stitched,
                fill_frames=blend_frames,
                right_anchor=next_joints[:8] if next_joints.shape[0] >= 8 else next_joints,
            )
            if refined_frames is not None:
                blend_frames = refined_frames
                transition_mode = "momask_edit"

        stitched = np.concatenate([stitched, blend_frames, next_joints], axis=0)
        transition_meta.append(
            {
                "after_segment_id": int(previous_segment.id),
                "next_segment_id": int(next_segment.id),
                "mode": transition_mode,
                "frame_count": int(blend_frames.shape[0]),
                "prompt": transition.prompt,
            }
        )

    return stitched.astype(np.float32), transition_meta


def _build_linear_transition(start_pose: np.ndarray, end_pose: np.ndarray, frame_count: int) -> np.ndarray:
    if frame_count <= 0:
        return np.zeros((0,) + start_pose.shape, dtype=np.float32)

    alphas = np.linspace(0.0, 1.0, frame_count + 2, dtype=np.float32)[1:-1]
    blended = []
    for alpha in alphas:
        blended.append((start_pose * (1.0 - alpha)) + (end_pose * alpha))
    return np.asarray(blended, dtype=np.float32)


def _generate_inbetween_bvh(generator, model: int, prompt: str, fps: int, fill_duration_seconds: float, seed: int, start_joints: np.ndarray, end_joints: np.ndarray):
    source_fps = max(1, int(fps or 20))
    left_count = min(8, int(start_joints.shape[0]))
    right_count = min(8, int(end_joints.shape[0]))
    if left_count <= 0 or right_count <= 0:
        raise RuntimeError("In-between generation requires at least one frame for both endpoints.")

    left_anchor = np.asarray(start_joints[-left_count:], dtype=np.float32)
    right_anchor = np.asarray(end_joints[:right_count], dtype=np.float32)
    requested_fill_frames = max(4, int(round(max(fill_duration_seconds, 0.1) * source_fps)))
    fill_frame_count = max(4, (requested_fill_frames // 4) * 4)
    fill_frames = _build_linear_transition(left_anchor[-1], right_anchor[0], fill_frame_count)

    if not prompt:
        joints = np.concatenate([left_anchor, fill_frames, right_anchor], axis=0)
        filename = f"{_model_name(model).lower()}_inbetween.bvh"
        data = generator.joints_to_bvh(joints, fps=source_fps, filename=filename)
        meta = json.dumps(
            {
                "model": _model_name(model),
                "pipeline": f"{_model_name(model).lower()}_linear_inbetween_bvh",
                "prompt": prompt,
                "seed": seed,
                "requested_fps": source_fps,
                "native_fps": source_fps,
                "native_frame_count": int(joints.shape[0]),
                "native_joint_count": int(joints.shape[1]),
                "fill_duration_seconds_request": float(fill_duration_seconds),
                "fill_frame_count": int(fill_frame_count),
                "start_anchor_frames": int(left_count),
                "end_anchor_frames": int(right_count),
                "source_start_frame_count": int(start_joints.shape[0]),
                "source_end_frame_count": int(end_joints.shape[0]),
                "conditioning": "linear",
            }
        )
        return data, filename, meta

    if hasattr(generator, "inbetween_bvh"):
        return generator.inbetween_bvh(
            prompt=prompt,
            fps=fps,
            fill_duration_seconds=fill_duration_seconds,
            seed=seed,
            start_joints=start_joints,
            end_joints=end_joints,
        )

    if not hasattr(generator, "edit_joints") or not hasattr(generator, "joints_to_bvh"):
        raise RuntimeError(f"Model {_model_name(model)} does not support in-between generation.")

    source = np.concatenate([left_anchor, fill_frames, right_anchor], axis=0)

    edited, _ = generator.edit_joints(
        prompt=prompt,
        seed=seed,
        source_joints=source,
        source_fps=source_fps,
        edit_ranges=[(left_count / float(source_fps), (left_count + fill_frame_count) / float(source_fps))],
    )
    if edited.shape[0] != source.shape[0]:
        raise RuntimeError(
            f"Model {_model_name(model)} returned {edited.shape[0]} frames for an in-between source of {source.shape[0]} frames."
        )

    filename = f"{_model_name(model).lower()}_inbetween.bvh"
    data = generator.joints_to_bvh(edited, fps=source_fps, filename=filename)
    meta = json.dumps(
        {
            "model": _model_name(model),
            "pipeline": f"{_model_name(model).lower()}_edit_inbetween_bvh",
            "prompt": prompt,
            "seed": seed,
            "requested_fps": source_fps,
            "native_fps": source_fps,
            "native_frame_count": int(edited.shape[0]),
            "native_joint_count": int(edited.shape[1]),
            "fill_duration_seconds_request": float(fill_duration_seconds),
            "fill_frame_count": int(fill_frame_count),
            "start_anchor_frames": int(left_count),
            "end_anchor_frames": int(right_count),
            "source_start_frame_count": int(start_joints.shape[0]),
            "source_end_frame_count": int(end_joints.shape[0]),
            "conditioning": "prompted" if prompt else "unconditional",
        }
    )
    return data, filename, meta


def _refine_transition_with_edit(generator, prompt: str, fps: int, base_seed: int, left_anchor: np.ndarray, fill_frames: np.ndarray, right_anchor: np.ndarray):
    if not prompt or fill_frames.shape[0] < 4:
        return None

    if left_anchor.shape[0] < 4 or right_anchor.shape[0] < 4:
        return None

    quantized_fill = max(4, (fill_frames.shape[0] // 4) * 4)
    if quantized_fill <= 0:
        return None

    left_count = min(8, left_anchor.shape[0])
    right_count = min(8, right_anchor.shape[0])
    quantized_fill_frames = np.asarray(fill_frames[:quantized_fill], dtype=np.float32)
    source = np.concatenate(
        [np.asarray(left_anchor[-left_count:], dtype=np.float32), quantized_fill_frames, np.asarray(right_anchor[:right_count], dtype=np.float32)],
        axis=0,
    )

    total_frames = source.shape[0]
    if total_frames % 4 != 0:
        return None

    edited, _ = generator.edit_joints(
        prompt=prompt,
        seed=base_seed,
        source_joints=source,
        source_fps=fps,
        edit_ranges=[(left_count / float(fps), (left_count + quantized_fill) / float(fps))],
    )
    if edited.shape[0] != source.shape[0]:
        return None

    return np.asarray(edited[left_count:left_count + quantized_fill], dtype=np.float32)


def serve(port: int = 50051):
    server = grpc.server(futures.ThreadPoolExecutor(max_workers=4))
    motion_pb2_grpc.add_MotionServiceServicer_to_server(MotionService(), server)
    try:
        server.add_insecure_port(f"[::]:{port}")
    except RuntimeError as ex:
        raise RuntimeError(
            f"Could not bind MotionGen backend to port {port}. Another backend instance is likely already running. "
            "Stop the existing process or set MOTIONGEN_BACKEND_PORT to a different value."
        ) from ex
    server.start()
    print(f"[MotionGen] gRPC server listening on 0.0.0.0:{port}")
    _preload_mdm_async()
    server.wait_for_termination()


def main() -> None:
    port_text = os.getenv("MOTIONGEN_BACKEND_PORT", "50051")
    try:
        serve(int(port_text))
    except ValueError:
        serve(50051)
    except RuntimeError as ex:
        print(f"[MotionGen] {ex}")
        raise SystemExit(1)


if __name__ == "__main__":
    main()
