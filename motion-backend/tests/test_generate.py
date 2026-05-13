from __future__ import annotations

from pathlib import Path
import sys

import grpc
import pytest

BACKEND_ROOT = Path(__file__).resolve().parent.parent
SERVER_ROOT = BACKEND_ROOT / "server"
if str(SERVER_ROOT) not in sys.path:
    sys.path.insert(0, str(SERVER_ROOT))

import motion_pb2
import motion_pb2_grpc


 def test_generate_smoke() -> None:
    channel = grpc.insecure_channel("localhost:50051")
    try:
        stub = motion_pb2_grpc.MotionServiceStub(channel)
        request = motion_pb2.GenerateRequest(
            prompt="a person walks forward",
            fps=20,
            duration_seconds=2.0,
            seed=42,
            format=motion_pb2.BVH,
            model=motion_pb2.T2M_GPT,
        )
        try:
            response = stub.Generate(request, timeout=120.0)
        except grpc.RpcError as ex:
            if ex.code() == grpc.StatusCode.UNAVAILABLE:
                pytest.skip("MotionGen backend is not running on localhost:50051")
            raise
    finally:
        channel.close()

    assert response.format == motion_pb2.BVH
    assert response.data
    assert response.filename.endswith(".bvh")
