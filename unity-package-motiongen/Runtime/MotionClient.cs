using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Grpc.Core;
using Motion;
namespace MotionGen;


public class MotionClient : IDisposable
{
    private readonly Channel _channel;
    private readonly MotionService.MotionServiceClient _client;

    public MotionClient(string host = "127.0.0.1", int port = 50051)
    {
        _channel = new Channel(host, port, ChannelCredentials.Insecure);
        _client = new MotionService.MotionServiceClient(_channel);
    }

    public async Task<GenerateReply> GenerateAsync(string prompt, int fps, float durationSeconds, int seed, MotionModel model)
    {
        var req = new GenerateRequest
        {
            Prompt = prompt,
            Fps = fps,
            DurationSeconds = durationSeconds,
            Seed = seed,
            Format = MotionFormat.Bvh,
            Model = model
        };

        return await _client.GenerateAsync(req);
    }

    public async Task<BatchGenerateReply> GenerateBatchAsync(string prompt, int fps, float durationSeconds, int count, bool useRandomSeed, int seed, MotionModel model)
    {
        var req = new BatchGenerateRequest
        {
            Prompt = prompt,
            Fps = fps,
            DurationSeconds = durationSeconds,
            Count = count,
            UseRandomSeed = useRandomSeed,
            Seed = seed,
            Format = MotionFormat.Bvh,
            Model = model
        };

        return await _client.GenerateBatchAsync(req);
    }

    public async Task<PingResponse> PingAsync()
    {
        return await _client.PingAsync(new Empty());
    }

    public async Task<EditReply> EditAsync(
        string prompt,
        int fps,
        int seed,
        MotionModel model,
        MotionJointSequence sourceMotion,
        IEnumerable<EditRange> editRanges)
    {
        var req = new EditRequest
        {
            Prompt = prompt,
            Fps = fps,
            Seed = seed,
            Format = MotionFormat.Bvh,
            Model = model,
            SourceMotion = sourceMotion
        };

        if (editRanges != null)
            req.EditRanges.Add(editRanges);

        return await _client.EditAsync(req);
    }

    public async Task<BatchEditReply> EditBatchAsync(
        string prompt,
        int fps,
        int count,
        bool useRandomSeed,
        int seed,
        MotionModel model,
        MotionJointSequence sourceMotion,
        IEnumerable<EditRange> editRanges)
    {
        var req = new BatchEditRequest
        {
            Prompt = prompt,
            Fps = fps,
            Count = count,
            UseRandomSeed = useRandomSeed,
            Seed = seed,
            Format = MotionFormat.Bvh,
            Model = model,
            SourceMotion = sourceMotion
        };

        if (editRanges != null)
            req.EditRanges.Add(editRanges);

        return await _client.EditBatchAsync(req);
    }

    public async Task<BatchInbetweenReply> InbetweenBatchAsync(
        string prompt,
        int fps,
        float fillDuration,
        int count,
        bool useRandomSeed,
        int seed,
        MotionModel model,
        MotionJointSequence startPose,
        MotionJointSequence endPose)
    {
        var req = new BatchInbetweenRequest
        {
            Prompt = prompt,
            Fps = fps,
            FillDurationSeconds = fillDuration,
            Count = count,
            UseRandomSeed = useRandomSeed,
            Seed = seed,
            Format = MotionFormat.Bvh,
            Model = model,
            StartPose = startPose,
            EndPose = endPose,
        };

        return await _client.InbetweenBatchAsync(req);
    }

    public void Dispose()
    {
        _channel?.ShutdownAsync().Wait();
    }
}