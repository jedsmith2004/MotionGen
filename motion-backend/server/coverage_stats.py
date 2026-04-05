from __future__ import annotations

from typing import Dict, Optional, Tuple


COVERAGE: Dict[str, Dict[str, Tuple[float, float]]] = {
    "MOMASK": {},
    "T2M_GPT": {},
}


def get_coverage(model_name: str, motion_name: str) -> Optional[Tuple[float, float]]:
    model_entry = COVERAGE.get((model_name or "").upper())
    if not model_entry:
        return None
    return model_entry.get((motion_name or "").lower())