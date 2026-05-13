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


 def _ping(timeout_seconds: float = 5.0):
    channel = grpc.insecure_channel("localhost:50051")
    try:
        stub = motion_pb2_grpc.MotionServiceStub(channel)
        return stub.Ping(motion_pb2.Empty(), timeout=timeout_seconds)
    finally:
        channel.close()


 def test_ping_smoke() -> None:
    try:
        response = _ping()
    except grpc.RpcError as ex:
        if ex.code() == grpc.StatusCode.UNAVAILABLE:
            pytest.skip("MotionGen backend is not running on localhost:50051")
        raise

    assert response.version
    assert isinstance(response.cuda_available, bool)
    assert response.device_name
