"""Utility helpers for the motion-edit pipeline."""

from typing import List, Tuple

import numpy as np


def compute_edit_window(
    total_frames: int,
    max_frames: int,
    edit_ranges: List[Tuple[float, float]],
    fps: int,
) -> Tuple[int, int]:
    """Return the frame window ``[start, end)`` that covers all *edit_ranges*
    with symmetric padding, capped to *max_frames*.

    If the source motion already fits within *max_frames*, the full range is
    returned unchanged.
    """
    if total_frames <= max_frames:
        return 0, total_frames

    # Find the frame extent of all edit ranges.
    min_frame = total_frames
    max_frame = 0
    for start_sec, end_sec in edit_ranges:
        s = int(np.floor(max(0.0, float(start_sec)) * fps))
        e = int(np.ceil(max(0.0, float(end_sec)) * fps))
        min_frame = min(min_frame, s)
        max_frame = max(max_frame, e)

    min_frame = max(0, min(total_frames - 1, min_frame))
    max_frame = max(min_frame + 1, min(total_frames, max_frame))

    edit_span = max_frame - min_frame
    if edit_span >= max_frames:
        # Edit ranges themselves exceed max_frames – centre and truncate.
        centre = (min_frame + max_frame) // 2
        start = max(0, centre - max_frames // 2)
        end = min(total_frames, start + max_frames)
        start = max(0, end - max_frames)
        return start, end

    # Distribute remaining budget as padding around the edit ranges.
    padding = max_frames - edit_span
    pad_before = padding // 2
    pad_after = padding - pad_before

    start = min_frame - pad_before
    end = max_frame + pad_after

    # Clamp to valid range and preserve window size.
    if start < 0:
        end = min(total_frames, end - start)
        start = 0
    if end > total_frames:
        start = max(0, start - (end - total_frames))
        end = total_frames

    return start, min(total_frames, start + max_frames)
