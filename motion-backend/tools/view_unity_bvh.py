import argparse
import random
import sys
from pathlib import Path

import numpy as np

BACKEND = Path(__file__).resolve().parents[1]
UNITY_GENERATED_DIR = BACKEND.parent / "Dissertation Plugin Playground" / "Assets" / "MotionGen" / "Generated"
MOMASK_DIR = BACKEND / "models" / "MoMask"

if str(MOMASK_DIR) not in sys.path:
    sys.path.insert(0, str(MOMASK_DIR))

import visualization.Animation as Animation  # type: ignore[reportMissingImports]
import visualization.BVH_mod as BVH  # type: ignore[reportMissingImports]

DEFAULT_FPS_LABEL_Y = 0.93
DEFAULT_TITLE_Y = 0.985
DEFAULT_TIGHT_LAYOUT_TOP = 0.9


def resolve_bvh_path(explicit_path: str | None) -> Path:
    if explicit_path:
        path = Path(explicit_path).resolve()
        if not path.is_file():
            raise FileNotFoundError(f"BVH file not found: {path}")
        return path

    candidates = sorted(UNITY_GENERATED_DIR.rglob("*.bvh"))
    if not candidates:
        raise FileNotFoundError(f"No BVH files found under {UNITY_GENERATED_DIR}")

    return random.choice(candidates)


def load_motion(bvh_path: Path) -> tuple[object, np.ndarray, float]:
    animation = BVH.load(str(bvh_path), need_quater=True)
    joints = Animation.positions_global(animation).astype(np.float32)
    fps = 1.0 / animation.frametime if animation.frametime else 0.0
    return animation, joints, fps


def compute_window(joints: np.ndarray) -> float:
    per_frame_spread = np.array(
        [frame.max(axis=0) - frame.min(axis=0) for frame in joints],
        dtype=np.float32,
    )
    return max(float(per_frame_spread.max() * 0.75), 1.5)


def run_viewer(bvh_path: Path, fps_label_y: float, *, dry_run: bool) -> None:
    animation, joints, fps = load_motion(bvh_path)
    parents = animation.parents
    n_frames = joints.shape[0]

    print(f"Viewing: {bvh_path}")
    print(f"Frames: {n_frames}, joints: {joints.shape[1]}, fps: {fps:.2f}")

    if dry_run:
        return

    import matplotlib

    matplotlib.use("TkAgg")
    import matplotlib.pyplot as plt
    from matplotlib.animation import FuncAnimation
    from mpl_toolkits.mplot3d import Axes3D  # noqa: F401

    window = compute_window(joints)
    interval_ms = 1000.0 / max(fps, 1.0)

    fig = plt.figure(figsize=(10, 8))
    ax = fig.add_subplot(111, projection="3d")
    title = fig.suptitle("", y=DEFAULT_TITLE_Y, fontsize=11)
    fps_label = fig.text(
        0.02,
        fps_label_y,
        f"FPS: {fps:.2f}",
        fontsize=10,
        fontweight="bold",
        color="dimgray",
    )

    def update(frame_idx: int) -> None:
        ax.cla()

        frame = joints[frame_idx]
        root = frame[0]
        ymin = min(0.0, float(frame[:, 1].min() - 0.25))
        ymax = float(frame[:, 1].max() + 0.25)

        ax.set_xlim(root[0] - window, root[0] + window)
        ax.set_ylim(root[2] - window, root[2] + window)
        ax.set_zlim(ymin, ymax)
        ax.set_xlabel("X")
        ax.set_ylabel("Z")
        ax.set_zlabel("Y (up)")
        ax.view_init(elev=20, azim=-60)

        title.set_text(f"{bvh_path.name}\nFrame {frame_idx + 1}/{n_frames}")
        fps_label.set_text(f"FPS: {fps:.2f}")

        ax.scatter(frame[:, 0], frame[:, 2], frame[:, 1], c="royalblue", s=25, depthshade=True)

        for joint_idx in range(1, len(parents)):
            parent_idx = int(parents[joint_idx])
            if parent_idx < 0:
                continue

            ax.plot(
                [frame[parent_idx, 0], frame[joint_idx, 0]],
                [frame[parent_idx, 2], frame[joint_idx, 2]],
                [frame[parent_idx, 1], frame[joint_idx, 1]],
                c="black",
                linewidth=2,
            )

    ani = FuncAnimation(fig, update, frames=n_frames, interval=interval_ms, repeat=True)
    fig.tight_layout(rect=(0.0, 0.0, 1.0, DEFAULT_TIGHT_LAYOUT_TOP))
    plt.show()

    # Keep the animation alive until the window closes.
    if ani is None:
        raise RuntimeError("Viewer animation failed to initialize")


def main() -> None:
    parser = argparse.ArgumentParser(description="View a BVH from Unity's generated MotionGen folder or an explicit path.")
    parser.add_argument("--bvh", help="Path to a specific BVH file. If omitted, a random Unity-generated BVH is used.")
    parser.add_argument(
        "--fps-label-y",
        type=float,
        default=DEFAULT_FPS_LABEL_Y,
        help="Figure-relative y position for the FPS label. Lower values move it further down.",
    )
    parser.add_argument("--dry-run", action="store_true", help="Load the BVH and print metadata without opening the viewer.")
    args = parser.parse_args()

    bvh_path = resolve_bvh_path(args.bvh)
    run_viewer(bvh_path, args.fps_label_y, dry_run=args.dry_run)


if __name__ == "__main__":
    main()