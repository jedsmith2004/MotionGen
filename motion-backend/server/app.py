import json
import os
import random
import threading
from concurrent import futures
from typing import List, Tuple

import grpc
import numpy as np
import torch
from dotenv import load_dotenv

import motion_pb2
import motion_pb2_grpc
from mdm_bvh import MDMBvhGenerator
from momask_bvh import MoMaskBvhGenerator
from t2mgpt_exact_bvh import T2MGPTExactBvhGenerator

load_dotenv(os.path.join(os.path.dirname(__file__), "..", ".env"))

_GENERATORS = {
    motion_pb2.T2M_GPT: T2MGPTExactBvhGenerator(),
    motion_pb2.MOMASK: MoMaskBvhGenerator(),
    motion_pb2.MDM: MDMBvhGenerator(),
}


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
            version="0.1.0",
            cuda_available=cuda_available,
            device_name=device_name,
        )

    def Generate(self, request, context):
        generator = _resolve_generator(request.model)
        if generator is None:
            context.set_code(grpc.StatusCode.INVALID_ARGUMENT)
            context.set_details(f"Unsupported motion model: {_model_name(request.model)}.")
            return motion_pb2.GenerateReply()

        if request.format not in (motion_pb2.BVH, 0):
            context.set_code(grpc.StatusCode.INVALID_ARGUMENT)
            context.set_details("Only BVH output is supported by the active MotionGen pipeline.")
            return motion_pb2.GenerateReply()

        try:
            data, filename, meta = generator.generate_bvh(
                prompt=request.prompt,
                fps=request.fps or 20,
                duration_seconds=request.duration_seconds or 2.0,
                seed=request.seed,
            )
            return motion_pb2.GenerateReply(
                format=motion_pb2.BVH,
                data=data,
                meta=meta,
                filename=filename,
            )
        except (RuntimeError, ModuleNotFoundError, ImportError) as ex:
            context.set_code(grpc.StatusCode.FAILED_PRECONDITION)
            context.set_details(str(ex))
            return motion_pb2.GenerateReply()
        except Exception as ex:
            context.set_code(grpc.StatusCode.INTERNAL)
            context.set_details(str(ex))
            return motion_pb2.GenerateReply()

    def GenerateBatch(self, request, context):
        generator = _resolve_generator(request.model)
        if generator is None:
            context.set_code(grpc.StatusCode.INVALID_ARGUMENT)
            context.set_details(f"Unsupported motion model: {_model_name(request.model)}.")
            return motion_pb2.BatchGenerateReply()

        if request.format not in (motion_pb2.BVH, 0):
            context.set_code(grpc.StatusCode.INVALID_ARGUMENT)
            context.set_details("Only BVH output is supported by the active MotionGen pipeline.")
            return motion_pb2.BatchGenerateReply()

        count = max(1, int(request.count or 1))
        use_random_seed = request.use_random_seed
        base_seed = int(request.seed)
        rng = random.SystemRandom()
        items = []

        try:
            for index in range(count):
                resolved_seed = rng.randint(0, 2_147_483_647) if use_random_seed else base_seed + index
                data, filename, meta = generator.generate_bvh(
                    prompt=request.prompt,
                    fps=request.fps or 20,
                    duration_seconds=request.duration_seconds or 2.0,
                    seed=resolved_seed,
                )

                meta_dict = _try_parse_meta(meta)
                meta_dict["batch_index"] = index
                meta_dict["batch_count"] = count
                meta_dict["resolved_seed"] = resolved_seed
                meta_dict["seed_mode"] = "random" if use_random_seed else "incrementing"

                items.append(
                    motion_pb2.GenerateReply(
                        format=motion_pb2.BVH,
                        data=data,
                        meta=json.dumps(meta_dict),
                        filename=_build_batch_filename(filename, index, resolved_seed),
                    )
                )

            return motion_pb2.BatchGenerateReply(items=items)
        except (RuntimeError, ModuleNotFoundError, ImportError) as ex:
            context.set_code(grpc.StatusCode.FAILED_PRECONDITION)
            context.set_details(str(ex))
            return motion_pb2.BatchGenerateReply()
        except Exception as ex:
            context.set_code(grpc.StatusCode.INTERNAL)
            context.set_details(str(ex))
            return motion_pb2.BatchGenerateReply()

    def Edit(self, request, context):
        generator = _resolve_generator(request.model)
        if generator is None:
            context.set_code(grpc.StatusCode.INVALID_ARGUMENT)
            context.set_details(f"Unsupported motion model: {_model_name(request.model)}.")
            return motion_pb2.EditReply()

        if not hasattr(generator, "edit_bvh"):
            context.set_code(grpc.StatusCode.INVALID_ARGUMENT)
            context.set_details(f"Model {_model_name(request.model)} does not support text-guided editing.")
            return motion_pb2.EditReply()

        if request.format not in (motion_pb2.BVH, 0):
            context.set_code(grpc.StatusCode.INVALID_ARGUMENT)
            context.set_details("Only BVH output is supported by the active MotionGen pipeline.")
            return motion_pb2.EditReply()

        try:
            source_joints, source_fps = _parse_joint_sequence(request.source_motion)
            edit_ranges = _normalize_edit_ranges(request.edit_ranges)
            data, filename, meta = generator.edit_bvh(
                prompt=request.prompt,
                fps=request.fps or source_fps or 20,
                seed=int(request.seed),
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
        except ValueError as ex:
            context.set_code(grpc.StatusCode.INVALID_ARGUMENT)
            context.set_details(str(ex))
            return motion_pb2.EditReply()
        except (RuntimeError, ModuleNotFoundError, ImportError) as ex:
            context.set_code(grpc.StatusCode.FAILED_PRECONDITION)
            context.set_details(str(ex))
            return motion_pb2.EditReply()
        except Exception as ex:
            context.set_code(grpc.StatusCode.INTERNAL)
            context.set_details(str(ex))
            return motion_pb2.EditReply()

    def EditBatch(self, request, context):
        generator = _resolve_generator(request.model)
        if generator is None:
            context.set_code(grpc.StatusCode.INVALID_ARGUMENT)
            context.set_details(f"Unsupported motion model: {_model_name(request.model)}.")
            return motion_pb2.BatchEditReply()

        if not hasattr(generator, "edit_bvh"):
            context.set_code(grpc.StatusCode.INVALID_ARGUMENT)
            context.set_details(f"Model {_model_name(request.model)} does not support text-guided editing.")
            return motion_pb2.BatchEditReply()

        if request.format not in (motion_pb2.BVH, 0):
            context.set_code(grpc.StatusCode.INVALID_ARGUMENT)
            context.set_details("Only BVH output is supported by the active MotionGen pipeline.")
            return motion_pb2.BatchEditReply()

        count = max(1, int(request.count or 1))
        use_random_seed = request.use_random_seed
        base_seed = int(request.seed)
        rng = random.SystemRandom()
        items = []

        try:
            source_joints, source_fps = _parse_joint_sequence(request.source_motion)
            edit_ranges = _normalize_edit_ranges(request.edit_ranges)

            for index in range(count):
                resolved_seed = rng.randint(0, 2_147_483_647) if use_random_seed else base_seed + index
                data, filename, meta = generator.edit_bvh(
                    prompt=request.prompt,
                    fps=request.fps or source_fps or 20,
                    seed=resolved_seed,
                    source_joints=source_joints,
                    source_fps=source_fps,
                    edit_ranges=edit_ranges,
                )

                meta_dict = _try_parse_meta(meta)
                meta_dict["batch_index"] = index
                meta_dict["batch_count"] = count
                meta_dict["resolved_seed"] = resolved_seed
                meta_dict["seed_mode"] = "random" if use_random_seed else "incrementing"

                items.append(
                    motion_pb2.GenerateReply(
                        format=motion_pb2.BVH,
                        data=data,
                        meta=json.dumps(meta_dict),
                        filename=_build_batch_filename(filename, index, resolved_seed),
                    )
                )

            return motion_pb2.BatchEditReply(items=items)
        except ValueError as ex:
            context.set_code(grpc.StatusCode.INVALID_ARGUMENT)
            context.set_details(str(ex))
            return motion_pb2.BatchEditReply()
        except (RuntimeError, ModuleNotFoundError, ImportError) as ex:
            context.set_code(grpc.StatusCode.FAILED_PRECONDITION)
            context.set_details(str(ex))
            return motion_pb2.BatchEditReply()
        except Exception as ex:
            context.set_code(grpc.StatusCode.INTERNAL)
            context.set_details(str(ex))
            return motion_pb2.BatchEditReply()

    def Compose(self, request, context):
        generator = _resolve_generator(request.model)
        if generator is None:
            context.set_code(grpc.StatusCode.INVALID_ARGUMENT)
            context.set_details(f"Unsupported motion model: {_model_name(request.model)}.")
            return motion_pb2.ComposeReply()

        if request.format not in (motion_pb2.BVH, 0):
            context.set_code(grpc.StatusCode.INVALID_ARGUMENT)
            context.set_details("Only BVH output is supported by the active MotionGen pipeline.")
            return motion_pb2.ComposeReply()

        if not hasattr(generator, "joints_to_bvh"):
            context.set_code(grpc.StatusCode.FAILED_PRECONDITION)
            context.set_details(f"Model {_model_name(request.model)} cannot export composed joints to BVH.")
            return motion_pb2.ComposeReply()

        segments = list(request.segments)
        if len(segments) == 0:
            context.set_code(grpc.StatusCode.INVALID_ARGUMENT)
            context.set_details("Compose requires at least one segment.")
            return motion_pb2.ComposeReply()

        fps = max(1, int(request.fps or 20))
        use_random_seed = request.use_random_seed
        base_seed = int(request.seed)
        rng = random.SystemRandom()

        try:
            segment_joints = []
            segment_replies = []
            resolved_seeds = []
            transition_lookup = {int(entry.after_segment_id): entry for entry in request.transitions}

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
                        "duration_seconds_request": float(segment.duration_seconds or 0.0),
                        "composition_role": "segment",
                        "composition_segment_id": int(segment.id),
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
                        "transition_count": len(request.transitions),
                        "fps": fps,
                    }
                ),
            )
        except ValueError as ex:
            context.set_code(grpc.StatusCode.INVALID_ARGUMENT)
            context.set_details(str(ex))
            return motion_pb2.ComposeReply()
        except (RuntimeError, ModuleNotFoundError, ImportError) as ex:
            context.set_code(grpc.StatusCode.FAILED_PRECONDITION)
            context.set_details(str(ex))
            return motion_pb2.ComposeReply()
        except Exception as ex:
            context.set_code(grpc.StatusCode.INTERNAL)
            context.set_details(str(ex))
            return motion_pb2.ComposeReply()


def _build_batch_filename(filename: str, index: int, seed: int) -> str:
    stem, ext = os.path.splitext(filename or "generated.bvh")
    safe_ext = ext or ".bvh"
    safe_stem = stem or "generated"
    return f"{safe_stem}_v{index + 1:03d}_s{seed}{safe_ext}"


def _try_parse_meta(meta: str) -> dict:
    if not meta:
        return {}

    try:
        parsed = json.loads(meta)
    except json.JSONDecodeError:
        return {"raw_meta": meta}

    return parsed if isinstance(parsed, dict) else {"raw_meta": meta}


def _resolve_generator(model: int):
    if model in _GENERATORS:
        return _GENERATORS[model]

    if model == 0:
        return _GENERATORS[motion_pb2.T2M_GPT]

    return None


def _model_name(model: int) -> str:
    try:
        return motion_pb2.MotionModel.Name(model)
    except ValueError:
        return str(model)


def _parse_joint_sequence(source_motion: motion_pb2.MotionJointSequence):
    import numpy as np

    if source_motion is None:
        raise ValueError("source_motion is required for editing.")

    frame_count = int(source_motion.frame_count)
    joint_count = int(source_motion.joint_count)
    source_fps = max(1, int(source_motion.fps or 20))

    if frame_count < 4:
        raise ValueError("source_motion.frame_count must be at least 4.")
    if joint_count != 22:
        raise ValueError("source_motion.joint_count must be 22 for MoMask editing.")

    expected_values = frame_count * joint_count * 3
    values = list(source_motion.joint_positions)
    if len(values) != expected_values:
        raise ValueError(
            f"source_motion.joint_positions length mismatch: expected {expected_values}, got {len(values)}."
        )

    joints = np.asarray(values, dtype=np.float32).reshape(frame_count, joint_count, 3)
    return joints, source_fps


def _normalize_edit_ranges(edit_ranges: List[motion_pb2.EditRange]) -> List[Tuple[float, float]]:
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


def _resolve_segment_seed(segment: motion_pb2.CompositionSegment, index: int, base_seed: int, use_random_seed: bool, rng) -> int:
    explicit_seed = int(segment.seed)
    if explicit_seed != 0:
        return explicit_seed

    if use_random_seed:
        return rng.randint(0, 2_147_483_647)

    return base_seed + index


def _generate_segment_joints(generator, model: int, segment: motion_pb2.CompositionSegment, resolved_seed: int) -> np.ndarray:
    prompt = (segment.prompt or "").strip()
    if not prompt:
        raise ValueError("Composition segments must include a prompt.")

    if not hasattr(generator, "generate_exact_joints"):
        raise RuntimeError(f"Model {_model_name(model)} does not expose exact joints for composition.")

    if model in (motion_pb2.MOMASK, motion_pb2.MDM):
        return generator.generate_exact_joints(
            prompt=prompt,
            duration_seconds=float(segment.duration_seconds or 0.0),
            seed=resolved_seed,
        )

    return generator.generate_exact_joints(prompt=prompt, seed=resolved_seed)


def _stitch_segments(
    *,
    generator,
    segments: List[motion_pb2.CompositionSegment],
    segment_joints: List[np.ndarray],
    transition_lookup: dict,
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

    edited = generator.edit_joints(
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


if __name__ == "__main__":
    port_text = os.getenv("MOTIONGEN_BACKEND_PORT", "50051")
    try:
        serve(int(port_text))
    except ValueError:
        serve(50051)
    except RuntimeError as ex:
        print(f"[MotionGen] {ex}")
        raise SystemExit(1)
