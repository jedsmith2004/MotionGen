# Proto Generation

This folder contains the helper assets used to regenerate MotionGen protobuf stubs.

## Python stubs

Run from `motion-backend/`:

```powershell
python -m grpc_tools.protoc \
  -I protos \
  --python_out=server \
  --grpc_python_out=server \
  protos/motion.proto
```

This refreshes `server/motion_pb2.py` and `server/motion_pb2_grpc.py`.

## C# stubs

The `ProtoGen/` project is the local helper used to regenerate Unity-facing C# stubs. Run it from `motion-backend/proto-gen/` or open the project in your preferred .NET tooling.

If you regenerate either side, commit the updated generated files together with any matching `protos/motion.proto` changes.
