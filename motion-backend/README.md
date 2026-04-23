# Motion Backend

This backend exposes the MotionGen gRPC service used by the Unity editor.

Supported generation models:

- `T2M_GPT`
- `MOMASK`
- `MDM`

Supported workflows:

- BVH generation via `Generate` and `GenerateBatch`
- Text-guided BVH editing via `Edit` and `EditBatch` on `MOMASK`
- In-betweening via `Inbetween` and `InbetweenBatch` on `MDM`
- Multi-segment composition via `Compose` (segment generation plus stitched backend preview)

The shared protobuf contract lives in `protos/motion.proto` and the Python server entrypoint is `server/app.py`.

## Notes

- The active MotionGen pipeline accepts only `BVH` output.
- `Ping` reports backend version plus CUDA availability.
- `Generate` and `GenerateBatch` route to `T2M_GPT`, `MOMASK`, or `MDM`.
- `Edit` and `EditBatch` require a 22-joint source motion payload and currently target `MOMASK`.
- `Inbetween` and `InbetweenBatch` currently target `MDM` and require a 22-joint source payload plus one or more edit windows.
- `Compose` returns the generated segment BVHs plus a stitched backend BVH preview assembled from the same segment joints.
- `server/mdm_bvh.py` contains the MDM generation and in-between implementation.
