#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using MotionGen;
namespace MotionGen.Editor;


public static class MotionGenSpatialComposer
{
    private const float GapThreshold = 0.15f;
    private const int InbetweenSeamBlendFrames = 6;

    private sealed class SampledFrame
    {
        public float time;
        public Vector3 rootPosition;
        public Quaternion rootRotation;
        public float[] muscles;
    }

    public sealed class SegmentPlacement
    {
        public int segmentId;
        public Vector3 startPosition;
        public Quaternion startRotation;
        public Vector3 endPosition;
        public Quaternion endRotation;
    }

    public static bool TryConcatenateClipAsset(
        IReadOnlyList<AnimationClip> clips,
        IReadOnlyList<int> trimStartFrames,
        IReadOnlyList<int> trimEndFrames,
        string clipAssetPath,
        int fps,
        out AnimationClip clip,
        out string error)
    {
        clip = null;
        error = null;

        if (clips == null || clips.Count == 0)
        {
            error = "At least one clip is required for concatenation.";
            return false;
        }

        if (trimStartFrames == null || trimStartFrames.Count != clips.Count
            || trimEndFrames == null || trimEndFrames.Count != clips.Count)
        {
            error = "Trim settings must be supplied for each concatenated clip.";
            return false;
        }

        var sampleFps = Mathf.Max(1, fps);
        var composedFrames = new List<SampledFrame>();
        var hasPreviousPose = false;
        var previousEndPosition = Vector3.zero;
        var previousEndRotation = Quaternion.identity;

        for (var clipIndex = 0; clipIndex < clips.Count; clipIndex++)
        {
            var sourceClip = clips[clipIndex];
            if (sourceClip == null)
            {
                error = $"Clip {clipIndex + 1} is missing for concatenation.";
                return false;
            }

            var sampledFrames = SampleClip(sourceClip, sampleFps);
            var trimmedFrames = TrimFrames(sampledFrames, trimStartFrames[clipIndex], trimEndFrames[clipIndex]);
            if (trimmedFrames.Count == 0)
            {
                error = $"Clip {clipIndex + 1} does not contain any frames after trimming.";
                return false;
            }

            if (hasPreviousPose)
                AlignFrames(trimmedFrames, previousEndPosition, previousEndRotation);

            AppendFrames(composedFrames, trimmedFrames, sampleFps, 0);

            var lastFrame = trimmedFrames[trimmedFrames.Count - 1];
            previousEndPosition = lastFrame.rootPosition;
            previousEndRotation = lastFrame.rootRotation;
            hasPreviousPose = true;
        }

        if (composedFrames.Count == 0)
        {
            error = "Concatenation did not produce any output frames.";
            return false;
        }

        var composedClip = BuildClip(composedFrames, sampleFps);
        clip = SaveOrReplaceClip(composedClip, clipAssetPath);
        if (clip == null)
        {
            error = $"Failed to save the concatenated clip asset at {clipAssetPath}.";
            return false;
        }

        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();
        return true;
    }

    public static bool TryConcatenateAnchoredInbetweenClipAsset(
        AnimationClip startClip,
        AnimationClip transitionClip,
        AnimationClip endClip,
        int trimTransitionStartFrames,
        int trimTransitionEndFrames,
        string clipAssetPath,
        int fps,
        out AnimationClip clip,
        out string error)
    {
        clip = null;
        error = null;

        if (startClip == null || transitionClip == null || endClip == null)
        {
            error = "Start, transition, and end clips are required for in-between concatenation.";
            return false;
        }

        var sampleFps = Mathf.Max(1, fps);
        var startFrames = SampleClip(startClip, sampleFps);
        var transitionFrames = TrimFrames(SampleClip(transitionClip, sampleFps), trimTransitionStartFrames, trimTransitionEndFrames);
        var endFrames = SampleClip(endClip, sampleFps);

        if (startFrames.Count == 0 || transitionFrames.Count == 0 || endFrames.Count == 0)
        {
            error = "In-between concatenation requires non-empty start, transition, and end clips.";
            return false;
        }

        var startEndFrame = startFrames[startFrames.Count - 1];
        var endStartFrame = endFrames[0];
        AlignFrames(transitionFrames, startEndFrame.rootPosition, startEndFrame.rootRotation);
        WarpFramesToFixedEndpoint(transitionFrames, endStartFrame.rootPosition, endStartFrame.rootRotation);

        var composedFrames = new List<SampledFrame>();
        AppendFrames(composedFrames, startFrames, sampleFps, 0);
        AppendFramesWithCrossfade(composedFrames, transitionFrames, sampleFps, InbetweenSeamBlendFrames);
        AppendFramesWithCrossfade(composedFrames, endFrames, sampleFps, InbetweenSeamBlendFrames);

        var composedClip = BuildClip(composedFrames, sampleFps);
        clip = SaveOrReplaceClip(composedClip, clipAssetPath);
        if (clip == null)
        {
            error = $"Failed to save the concatenated clip asset at {clipAssetPath}.";
            return false;
        }

        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();
        return true;
    }

    public static bool TryConcatenateInterpolatedInbetweenClipAsset(
        AnimationClip startClip,
        AnimationClip endClip,
        float fillDurationSeconds,
        string clipAssetPath,
        int fps,
        out AnimationClip clip,
        out string error)
    {
        clip = null;
        error = null;

        if (startClip == null || endClip == null)
        {
            error = "Start and end clips are required for interpolated in-between concatenation.";
            return false;
        }

        var sampleFps = Mathf.Max(1, fps);
        var startFrames = SampleClip(startClip, sampleFps);
        var endFrames = SampleClip(endClip, sampleFps);
        if (startFrames.Count == 0 || endFrames.Count == 0)
        {
            error = "Interpolated in-between concatenation requires non-empty start and end clips.";
            return false;
        }

        var bridgeFrameCount = Mathf.Max(2, Mathf.RoundToInt(Mathf.Max(0.1f, fillDurationSeconds) * sampleFps));
        var bridgeFrames = BuildInterpolatedBridgeFrames(startFrames[startFrames.Count - 1], endFrames[0], bridgeFrameCount);

        var composedFrames = new List<SampledFrame>();
        AppendFrames(composedFrames, startFrames, sampleFps, 0);
        AppendFramesWithCrossfade(composedFrames, bridgeFrames, sampleFps, InbetweenSeamBlendFrames);
        AppendFramesWithCrossfade(composedFrames, endFrames, sampleFps, InbetweenSeamBlendFrames);

        var composedClip = BuildClip(composedFrames, sampleFps);
        clip = SaveOrReplaceClip(composedClip, clipAssetPath);
        if (clip == null)
        {
            error = $"Failed to save the interpolated in-between clip asset at {clipAssetPath}.";
            return false;
        }

        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();
        return true;
    }

    public static bool TryComposeClipAsset(
        MotionCompositionPlan plan,
        IReadOnlyDictionary<int, AnimationClip> segmentClips,
        IReadOnlyDictionary<string, MotionAnchorSnapshot> anchors,
        Animator sourceAnimator,
        string clipAssetPath,
        int fps,
        out AnimationClip clip,
        out string error)
    {
        return TryComposeClipAsset(plan, segmentClips, null, anchors, sourceAnimator, clipAssetPath, fps, out clip, out error);
    }

    public static bool TryComposeClipAsset(
        MotionCompositionPlan plan,
        IReadOnlyDictionary<int, AnimationClip> segmentClips,
        IReadOnlyDictionary<int, AnimationClip> transitionClips,
        IReadOnlyDictionary<string, MotionAnchorSnapshot> anchors,
        Animator sourceAnimator,
        string clipAssetPath,
        int fps,
        out AnimationClip clip,
        out string error)
    {
        clip = null;
        error = null;

        if (plan == null)
        {
            error = "The composition plan is missing.";
            return false;
        }

        if (segmentClips == null || segmentClips.Count == 0)
        {
            error = "No generated segment clips were supplied for spatial composition.";
            return false;
        }

        MotionCompositionPlanUtility.EnsureIds(plan);
        var validation = MotionCompositionPlanUtility.Validate(plan, anchors);
        if (!validation.IsValid)
        {
            error = string.Join("\n", validation.errors);
            return false;
        }

        var sampleFps = Mathf.Max(1, fps);
        var composedFrames = new List<SampledFrame>();
        var hasPreviousPose = false;
        var previousEndPosition = Vector3.zero;
        var previousEndRotation = Quaternion.identity;

        for (var segmentIndex = 0; segmentIndex < plan.segments.Count; segmentIndex++)
        {
            var segment = plan.segments[segmentIndex];
            if (!segmentClips.TryGetValue(segment.id, out var segmentClip) || segmentClip == null)
            {
                error = $"Segment {segmentIndex + 1} is missing its imported clip.";
                return false;
            }

            var sampledFrames = SampleClip(segmentClip, sampleFps);
            if (sampledFrames.Count == 0)
            {
                error = $"Segment {segmentIndex + 1} could not be sampled.";
                return false;
            }

            ApplySpatialPlacement(
                segment,
                segmentClip,
                sampledFrames,
                anchors,
                sourceAnimator,
                sampleFps,
                hasPreviousPose,
                previousEndPosition,
                previousEndRotation);

            if (segmentIndex > 0 && hasPreviousPose)
            {
                var segmentStartPos = sampledFrames[0].rootPosition;
                var planarGap = new Vector2(
                    segmentStartPos.x - previousEndPosition.x,
                    segmentStartPos.z - previousEndPosition.z).magnitude;

                var prevSegId = plan.segments[segmentIndex - 1].id;
                var transition = plan.transitions.FirstOrDefault(
                    entry => entry != null && entry.afterSegmentId == prevSegId);

                if (planarGap > GapThreshold)
                {
                    if (transitionClips != null
                        && transitionClips.TryGetValue(prevSegId, out var transClip)
                        && transClip != null)
                    {
                        var transFrames = SampleClip(transClip, sampleFps);
                        if (transFrames.Count > 0)
                        {
                            PlaceTransitionFrames(
                                transFrames,
                                previousEndPosition,
                                previousEndRotation,
                                segmentStartPos,
                                sampledFrames[0].rootRotation);
                            AppendFrames(composedFrames, transFrames, sampleFps, 0);
                        }
                    }
                    else
                    {
                        var transDuration = transition?.durationHintSeconds ?? 0.6f;
                        var transFrameCount = Mathf.Max(2, Mathf.RoundToInt(Mathf.Max(0.25f, transDuration) * sampleFps));
                        var aposeFrames = BuildAPoseTransitionFrames(
                            previousEndPosition,
                            previousEndRotation,
                            segmentStartPos,
                            sampledFrames[0].rootRotation,
                            transFrameCount);
                        AppendFrames(composedFrames, aposeFrames, sampleFps, 0);
                    }

                    AppendFrames(composedFrames, sampledFrames, sampleFps, 0);
                }
                else
                {
                    var transitionFrameCount = transition != null
                        ? Mathf.Max(0, Mathf.RoundToInt(Mathf.Max(0f, transition.durationHintSeconds) * sampleFps))
                        : 0;
                    AppendFrames(composedFrames, sampledFrames, sampleFps, transitionFrameCount);
                }
            }
            else
            {
                AppendFrames(composedFrames, sampledFrames, sampleFps, 0);
            }

            var finalFrame = sampledFrames[sampledFrames.Count - 1];
            previousEndPosition = finalFrame.rootPosition;
            previousEndRotation = finalFrame.rootRotation;
            hasPreviousPose = true;
        }

        if (composedFrames.Count == 0)
        {
            error = "Composition did not produce any output frames.";
            return false;
        }

        var composedClip = BuildClip(composedFrames, sampleFps);
        clip = SaveOrReplaceClip(composedClip, clipAssetPath);
        if (clip == null)
        {
            error = $"Failed to save the composed clip asset at {clipAssetPath}.";
            return false;
        }

        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();
        return true;
    }

    private static List<SampledFrame> SampleClip(AnimationClip clip, int fps)
    {
        var frameCount = Mathf.Max(2, Mathf.RoundToInt(Mathf.Max(0.01f, clip.length) * fps) + 1);
        var rootX = GetCurve(clip, "RootT.x");
        var rootY = GetCurve(clip, "RootT.y");
        var rootZ = GetCurve(clip, "RootT.z");
        var rootQx = GetCurve(clip, "RootQ.x");
        var rootQy = GetCurve(clip, "RootQ.y");
        var rootQz = GetCurve(clip, "RootQ.z");
        var rootQw = GetCurve(clip, "RootQ.w");
        var muscleCurves = new AnimationCurve[HumanTrait.MuscleCount];
        for (var muscle = 0; muscle < HumanTrait.MuscleCount; muscle++)
            muscleCurves[muscle] = GetCurve(clip, HumanTrait.MuscleName[muscle]);

        var frames = new List<SampledFrame>(frameCount);
        for (var frameIndex = 0; frameIndex < frameCount; frameIndex++)
        {
            var time = Mathf.Min(clip.length, frameIndex / (float)fps);
            var muscles = new float[HumanTrait.MuscleCount];
            for (var muscle = 0; muscle < HumanTrait.MuscleCount; muscle++)
                muscles[muscle] = EvaluateCurve(muscleCurves[muscle], time);

            var rotation = new Quaternion(
                EvaluateCurve(rootQx, time),
                EvaluateCurve(rootQy, time),
                EvaluateCurve(rootQz, time),
                EvaluateCurve(rootQw, time));

            frames.Add(new SampledFrame
            {
                time = time,
                rootPosition = new Vector3(
                    EvaluateCurve(rootX, time),
                    EvaluateCurve(rootY, time),
                    EvaluateCurve(rootZ, time)),
                rootRotation = NormalizeQuaternion(rotation),
                muscles = muscles,
            });
        }

        return frames;
    }

    private static void ApplySpatialPlacement(
        MotionCompositionSegment segment,
        AnimationClip sourceClip,
        List<SampledFrame> frames,
        IReadOnlyDictionary<string, MotionAnchorSnapshot> anchors,
        Animator sourceAnimator,
        int fps,
        bool hasPreviousPose,
        Vector3 previousEndPosition,
        Quaternion previousEndRotation)
    {
        var firstFrame = frames[0];
        var lastFrame = frames[frames.Count - 1];
        var localStartPosition = firstFrame.rootPosition;
        var localStartRotation = firstFrame.rootRotation;
        var localStartHeading = ExtractPlanarRotation(localStartRotation);
        var localEndPosition = lastFrame.rootPosition;
        var localEndRotation = lastFrame.rootRotation;
        var localEndHeading = ExtractPlanarRotation(localEndRotation);

        var hasStartAnchor = TryGetAnchor(anchors, segment.anchorStart, out var startAnchor);
        var hasEndAnchor = TryGetAnchor(anchors, segment.anchorEnd, out var endAnchor);
        var hasStayAnchor = TryGetAnchor(anchors, segment.anchorStay, out var stayAnchor);

        Quaternion rotationOffset;
        Vector3 translationOffset;

        if (hasStayAnchor)
        {
            rotationOffset = LookRotationSafe(stayAnchor.approachDirection, localStartHeading) * Quaternion.Inverse(localStartHeading);
            translationOffset = stayAnchor.worldPosition - (rotationOffset * localStartPosition);
        }
        else if (hasStartAnchor && hasEndAnchor)
        {
            var heading = endAnchor.worldPosition - startAnchor.worldPosition;
            heading.y = 0f;
            if (heading.sqrMagnitude <= 0.0001f)
                heading = startAnchor.approachDirection;

            rotationOffset = LookRotationSafe(heading, localStartHeading) * Quaternion.Inverse(localStartHeading);
            translationOffset = startAnchor.worldPosition - (rotationOffset * localStartPosition);
        }
        else if (hasStartAnchor)
        {
            rotationOffset = LookRotationSafe(startAnchor.approachDirection, localStartHeading) * Quaternion.Inverse(localStartHeading);
            translationOffset = startAnchor.worldPosition - (rotationOffset * localStartPosition);
        }
        else if (hasEndAnchor)
        {
            rotationOffset = LookRotationSafe(endAnchor.approachDirection, localEndHeading) * Quaternion.Inverse(localEndHeading);
            translationOffset = endAnchor.worldPosition - (rotationOffset * localEndPosition);
        }
        else if (hasPreviousPose)
        {
            var previousHeading = ExtractPlanarRotation(previousEndRotation);
            rotationOffset = previousHeading * Quaternion.Inverse(localStartHeading);
            translationOffset = previousEndPosition - (rotationOffset * localStartPosition);
        }
        else
        {
            rotationOffset = Quaternion.identity;
            translationOffset = -localStartPosition;
        }

        for (var frameIndex = 0; frameIndex < frames.Count; frameIndex++)
        {
            var frame = frames[frameIndex];
            frame.rootPosition = translationOffset + (rotationOffset * frame.rootPosition);
            frame.rootRotation = NormalizeQuaternion(rotationOffset * frame.rootRotation);
        }

        if (hasStartAnchor && hasEndAnchor)
            ApplyTwoAnchorWarp(segment, sourceClip, sourceAnimator, fps, frames, startAnchor, endAnchor);
    }

    private static void ApplyTwoAnchorWarp(
        MotionCompositionSegment segment,
        AnimationClip sourceClip,
        Animator sourceAnimator,
        int fps,
        List<SampledFrame> frames,
        MotionAnchorSnapshot startAnchor,
        MotionAnchorSnapshot endAnchor)
    {
        if (frames.Count < 2)
            return;

        var startPosition = frames[0].rootPosition;
        var endPosition = frames[frames.Count - 1].rootPosition;
        var naturalDistance = new Vector2(endPosition.x - startPosition.x, endPosition.z - startPosition.z).magnitude;
        var requiredDistance = new Vector2(endAnchor.worldPosition.x - startAnchor.worldPosition.x, endAnchor.worldPosition.z - startAnchor.worldPosition.z).magnitude;
        var warpRatio = naturalDistance > 0.0001f ? requiredDistance / naturalDistance : 1f;

        var delta = endAnchor.worldPosition - endPosition;
        delta.y = 0f;
        if (delta.sqrMagnitude <= 0.000001f)
            return;

        var swingMask = BuildSwingMask(sourceClip, sourceAnimator, fps, frames.Count);
        if (swingMask == null || swingMask.All(value => !value))
        {
            DistributeWarpAcrossAllFrames(frames, delta);
            return;
        }

        if (warpRatio < 0.7f || warpRatio > 1.3f)
            DistributeWarpAcrossAllFrames(frames, delta);
        else
            DistributeWarpAcrossSwingFrames(frames, swingMask, delta);
    }

    private static bool[] BuildSwingMask(AnimationClip clip, Animator sourceAnimator, int fps, int frameCount)
    {
        if (clip == null || sourceAnimator == null || !sourceAnimator.isHuman)
            return null;

        var settings = new MotionGenPostProcessSettings();
        settings.EnsureDefaults();
        if (!MotionGenPostProcessor.TryDetectContactWindows(clip, sourceAnimator, settings, out var windows, out _))
            return null;

        var swingMask = Enumerable.Repeat(true, frameCount).ToArray();
        var hasFootContacts = false;
        foreach (var window in windows)
        {
            if (window == null || !window.enabled)
                continue;

            if (window.limb != MotionGenContactLimb.LeftFoot && window.limb != MotionGenContactLimb.RightFoot)
                continue;

            hasFootContacts = true;
            var startIndex = Mathf.Clamp(Mathf.RoundToInt(window.startTime * fps), 0, frameCount - 1);
            var endIndex = Mathf.Clamp(Mathf.CeilToInt(window.endTime * fps), startIndex, frameCount - 1);
            for (var index = startIndex; index <= endIndex; index++)
                swingMask[index] = false;
        }

        return hasFootContacts ? swingMask : null;
    }

    private static void DistributeWarpAcrossAllFrames(List<SampledFrame> frames, Vector3 delta)
    {
        for (var index = 0; index < frames.Count; index++)
        {
            var alpha = index / (float)Mathf.Max(1, frames.Count - 1);
            frames[index].rootPosition += delta * alpha;
        }
    }

    private static void DistributeWarpAcrossSwingFrames(List<SampledFrame> frames, IReadOnlyList<bool> swingMask, Vector3 delta)
    {
        var swingCount = swingMask.Count(value => value);
        if (swingCount <= 0)
        {
            DistributeWarpAcrossAllFrames(frames, delta);
            return;
        }

        var increment = delta / swingCount;
        var accumulated = Vector3.zero;
        for (var index = 0; index < frames.Count; index++)
        {
            if (swingMask[index])
                accumulated += increment;
            frames[index].rootPosition += accumulated;
        }
    }

    private static List<SampledFrame> TrimFrames(List<SampledFrame> frames, int trimStartFrames, int trimEndFrames)
    {
        if (frames == null || frames.Count == 0)
            return new List<SampledFrame>();

        var startIndex = Mathf.Clamp(trimStartFrames, 0, Mathf.Max(0, frames.Count - 1));
        var endExclusive = Mathf.Clamp(frames.Count - Mathf.Max(0, trimEndFrames), startIndex + 1, frames.Count);
        var trimmed = new List<SampledFrame>(Mathf.Max(0, endExclusive - startIndex));
        for (var index = startIndex; index < endExclusive; index++)
            trimmed.Add(CloneFrame(frames[index], 0f));

        return trimmed;
    }

    private static void AlignFrames(List<SampledFrame> frames, Vector3 targetStartPosition, Quaternion targetStartRotation)
    {
        if (frames == null || frames.Count == 0)
            return;

        var firstFrame = frames[0];
        var localHeading = ExtractPlanarRotation(firstFrame.rootRotation);
        var targetHeading = ExtractPlanarRotation(targetStartRotation);
        var rotationOffset = targetHeading * Quaternion.Inverse(localHeading);
        var translationOffset = targetStartPosition - (rotationOffset * firstFrame.rootPosition);

        for (var index = 0; index < frames.Count; index++)
        {
            var frame = frames[index];
            frame.rootPosition = translationOffset + (rotationOffset * frame.rootPosition);
            frame.rootRotation = NormalizeQuaternion(rotationOffset * frame.rootRotation);
        }
    }

    private static void WarpFramesToFixedEndpoint(List<SampledFrame> frames, Vector3 targetEndPosition, Quaternion targetEndRotation)
    {
        if (frames == null || frames.Count == 0)
            return;

        if (frames.Count == 1)
        {
            var onlyFrame = frames[0];
            onlyFrame.rootPosition = targetEndPosition;
            onlyFrame.rootRotation = NormalizeQuaternion(targetEndRotation);
            return;
        }

        var endFrame = frames[frames.Count - 1];
        var positionDelta = targetEndPosition - endFrame.rootPosition;

        var currentHeading = ExtractPlanarRotation(endFrame.rootRotation);
        var targetHeading = ExtractPlanarRotation(targetEndRotation);
        var rotationDelta = targetHeading * Quaternion.Inverse(currentHeading);

        for (var index = 0; index < frames.Count; index++)
        {
            var alpha = index / (float)Mathf.Max(1, frames.Count - 1);
            var incrementalRotation = Quaternion.Slerp(Quaternion.identity, rotationDelta, alpha);
            var frame = frames[index];
            frame.rootPosition += positionDelta * alpha;
            frame.rootRotation = NormalizeQuaternion(incrementalRotation * frame.rootRotation);
        }
    }

    private static void AppendFrames(List<SampledFrame> target, List<SampledFrame> segmentFrames, int fps, int transitionFrames)
    {
        var frameDuration = 1f / fps;
        if (target.Count == 0)
        {
            for (var index = 0; index < segmentFrames.Count; index++)
                target.Add(CloneFrame(segmentFrames[index], index * frameDuration));
            return;
        }

        var currentTime = target[target.Count - 1].time;
        if (transitionFrames > 0)
        {
            var previousFrame = target[target.Count - 1];
            var nextFirstFrame = segmentFrames[0];
            for (var index = 1; index <= transitionFrames; index++)
            {
                var alpha = index / (float)(transitionFrames + 1);
                currentTime += frameDuration;
                target.Add(BlendFrame(previousFrame, nextFirstFrame, alpha, currentTime));
            }
        }

        for (var index = 0; index < segmentFrames.Count; index++)
        {
            currentTime += frameDuration;
            target.Add(CloneFrame(segmentFrames[index], currentTime));
        }
    }

    private static void AppendFramesWithCrossfade(List<SampledFrame> target, List<SampledFrame> segmentFrames, int fps, int overlapFrames)
    {
        if (segmentFrames == null || segmentFrames.Count == 0)
            return;

        if (target == null || target.Count == 0 || overlapFrames <= 0)
        {
            AppendFrames(target, segmentFrames, fps, 0);
            return;
        }

        var overlap = Mathf.Min(overlapFrames, target.Count, segmentFrames.Count);
        if (overlap <= 0)
        {
            AppendFrames(target, segmentFrames, fps, 0);
            return;
        }

        var preservedCount = Mathf.Max(0, target.Count - overlap);
        var frameDuration = 1f / fps;
        var rebuilt = new List<SampledFrame>(preservedCount + overlap + Mathf.Max(0, segmentFrames.Count - overlap));

        for (var index = 0; index < preservedCount; index++)
            rebuilt.Add(target[index]);

        var currentTime = rebuilt.Count > 0 ? rebuilt[rebuilt.Count - 1].time : -frameDuration;
        for (var index = 0; index < overlap; index++)
        {
            var alpha = overlap == 1 ? 0.5f : index / (float)(overlap - 1);
            currentTime += frameDuration;
            rebuilt.Add(BlendFrame(target[preservedCount + index], segmentFrames[index], alpha, currentTime));
        }

        for (var index = overlap; index < segmentFrames.Count; index++)
        {
            currentTime += frameDuration;
            rebuilt.Add(CloneFrame(segmentFrames[index], currentTime));
        }

        target.Clear();
        target.AddRange(rebuilt);
    }

    private static SampledFrame CloneFrame(SampledFrame source, float time)
    {
        return new SampledFrame
        {
            time = time,
            rootPosition = source.rootPosition,
            rootRotation = source.rootRotation,
            muscles = (float[])source.muscles.Clone(),
        };
    }

    private static SampledFrame BlendFrame(SampledFrame fromFrame, SampledFrame toFrame, float alpha, float time)
    {
        var blendedMuscles = new float[HumanTrait.MuscleCount];
        for (var muscle = 0; muscle < HumanTrait.MuscleCount; muscle++)
            blendedMuscles[muscle] = Mathf.Lerp(fromFrame.muscles[muscle], toFrame.muscles[muscle], alpha);

        return new SampledFrame
        {
            time = time,
            rootPosition = Vector3.Lerp(fromFrame.rootPosition, toFrame.rootPosition, alpha),
            rootRotation = Quaternion.Slerp(fromFrame.rootRotation, toFrame.rootRotation, alpha),
            muscles = blendedMuscles,
        };
    }

    private static List<SampledFrame> BuildInterpolatedBridgeFrames(SampledFrame startFrame, SampledFrame endFrame, int frameCount)
    {
        var bridgeFrames = new List<SampledFrame>(Mathf.Max(0, frameCount));
        for (var index = 0; index < frameCount; index++)
        {
            var alpha = (index + 1f) / (frameCount + 1f);
            bridgeFrames.Add(BlendFrame(startFrame, endFrame, alpha, 0f));
        }

        return bridgeFrames;
    }

    private static AnimationClip BuildClip(List<SampledFrame> frames, int fps)
    {
        var clip = new AnimationClip
        {
            frameRate = fps,
            legacy = false,
        };

        for (var muscle = 0; muscle < HumanTrait.MuscleCount; muscle++)
        {
            var curve = new AnimationCurve();
            for (var frameIndex = 0; frameIndex < frames.Count; frameIndex++)
                curve.AddKey(new Keyframe(frames[frameIndex].time, frames[frameIndex].muscles[muscle]));
            SetCurve(clip, HumanTrait.MuscleName[muscle], curve);
        }

        SetCurve(clip, "RootT.x", BuildCurve(frames, frame => frame.rootPosition.x));
        SetCurve(clip, "RootT.y", BuildCurve(frames, frame => frame.rootPosition.y));
        SetCurve(clip, "RootT.z", BuildCurve(frames, frame => frame.rootPosition.z));
        SetCurve(clip, "RootQ.x", BuildCurve(frames, frame => frame.rootRotation.x));
        SetCurve(clip, "RootQ.y", BuildCurve(frames, frame => frame.rootRotation.y));
        SetCurve(clip, "RootQ.z", BuildCurve(frames, frame => frame.rootRotation.z));
        SetCurve(clip, "RootQ.w", BuildCurve(frames, frame => frame.rootRotation.w));
        clip.EnsureQuaternionContinuity();
        return clip;
    }

    private static AnimationCurve BuildCurve(List<SampledFrame> frames, Func<SampledFrame, float> selector)
    {
        var curve = new AnimationCurve();
        for (var frameIndex = 0; frameIndex < frames.Count; frameIndex++)
            curve.AddKey(new Keyframe(frames[frameIndex].time, selector(frames[frameIndex])));
        return curve;
    }

    private static AnimationClip SaveOrReplaceClip(AnimationClip clip, string assetPath)
    {
        var existing = AssetDatabase.LoadAssetAtPath<AnimationClip>(assetPath);
        if (existing != null)
        {
            EditorUtility.CopySerialized(clip, existing);
            UnityEngine.Object.DestroyImmediate(clip);
            EditorUtility.SetDirty(existing);
            return existing;
        }

        AssetDatabase.CreateAsset(clip, assetPath);
        return AssetDatabase.LoadAssetAtPath<AnimationClip>(assetPath);
    }

    private static bool TryGetAnchor(IReadOnlyDictionary<string, MotionAnchorSnapshot> anchors, string anchorName, out MotionAnchorSnapshot anchor)
    {
        anchor = null;
        if (string.IsNullOrWhiteSpace(anchorName) || anchors == null)
            return false;

        return anchors.TryGetValue(anchorName.Trim(), out anchor) && anchor != null;
    }

    private static Quaternion LookRotationSafe(Vector3 direction, Quaternion fallback)
    {
        var resolvedDirection = direction;
        resolvedDirection.y = 0f;
        if (resolvedDirection.sqrMagnitude <= 0.0001f)
            return fallback;
        return Quaternion.LookRotation(resolvedDirection.normalized, Vector3.up);
    }

    private static Quaternion ExtractPlanarRotation(Quaternion rotation)
    {
        var forward = Vector3.ProjectOnPlane(rotation * Vector3.forward, Vector3.up);
        if (forward.sqrMagnitude <= 0.0001f)
        {
            var right = Vector3.ProjectOnPlane(rotation * Vector3.right, Vector3.up);
            forward = right.sqrMagnitude > 0.0001f
                ? Vector3.Cross(Vector3.up, right.normalized)
                : Vector3.forward;
        }

        return Quaternion.LookRotation(forward.normalized, Vector3.up);
    }

    private static AnimationCurve GetCurve(AnimationClip clip, string propertyName)
    {
        return AnimationUtility.GetEditorCurve(clip, EditorCurveBinding.FloatCurve(string.Empty, typeof(Animator), propertyName));
    }

    private static float EvaluateCurve(AnimationCurve curve, float time)
    {
        return curve != null ? curve.Evaluate(time) : 0f;
    }

    private static Quaternion NormalizeQuaternion(Quaternion rotation)
    {
        var magnitude = Mathf.Sqrt(rotation.x * rotation.x + rotation.y * rotation.y + rotation.z * rotation.z + rotation.w * rotation.w);
        if (magnitude <= 0.000001f)
            return Quaternion.identity;
        return new Quaternion(rotation.x / magnitude, rotation.y / magnitude, rotation.z / magnitude, rotation.w / magnitude);
    }

    private static void SetCurve(AnimationClip clip, string propertyName, AnimationCurve curve)
    {
        AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve(string.Empty, typeof(Animator), propertyName), curve);
    }

    private static void PlaceTransitionFrames(
        List<SampledFrame> frames,
        Vector3 fromPosition,
        Quaternion fromRotation,
        Vector3 toPosition,
        Quaternion toRotation)
    {
        if (frames.Count < 2)
            return;

        var firstFrame = frames[0];
        var localStartHeading = ExtractPlanarRotation(firstFrame.rootRotation);

        var desiredHeading = toPosition - fromPosition;
        desiredHeading.y = 0f;

        Quaternion rotationOffset;
        if (desiredHeading.sqrMagnitude > 0.0001f)
            rotationOffset = Quaternion.LookRotation(desiredHeading.normalized, Vector3.up) * Quaternion.Inverse(localStartHeading);
        else
            rotationOffset = ExtractPlanarRotation(fromRotation) * Quaternion.Inverse(localStartHeading);

        var translationOffset = fromPosition - (rotationOffset * firstFrame.rootPosition);

        for (var index = 0; index < frames.Count; index++)
        {
            frames[index].rootPosition = translationOffset + (rotationOffset * frames[index].rootPosition);
            frames[index].rootRotation = NormalizeQuaternion(rotationOffset * frames[index].rootRotation);
        }

        var placedEnd = frames[frames.Count - 1].rootPosition;
        var delta = toPosition - placedEnd;
        delta.y = 0f;
        if (delta.sqrMagnitude > 0.000001f)
            DistributeWarpAcrossAllFrames(frames, delta);
    }

    private static List<SampledFrame> BuildAPoseTransitionFrames(
        Vector3 fromPosition,
        Quaternion fromRotation,
        Vector3 toPosition,
        Quaternion toRotation,
        int frameCount)
    {
        var frames = new List<SampledFrame>(frameCount);
        var neutralMuscles = new float[HumanTrait.MuscleCount];

        for (var index = 0; index < frameCount; index++)
        {
            var alpha = frameCount > 1 ? index / (float)(frameCount - 1) : 1f;
            frames.Add(new SampledFrame
            {
                time = 0f,
                rootPosition = Vector3.Lerp(fromPosition, toPosition, alpha),
                rootRotation = Quaternion.Slerp(fromRotation, toRotation, alpha),
                muscles = (float[])neutralMuscles.Clone(),
            });
        }

        return frames;
    }

    public static List<SegmentPlacement> ComputeSegmentPlacements(
        MotionCompositionPlan plan,
        IReadOnlyDictionary<int, AnimationClip> segmentClips,
        IReadOnlyDictionary<string, MotionAnchorSnapshot> anchors,
        Animator sourceAnimator,
        int fps)
    {
        if (plan?.segments == null)
            return new List<SegmentPlacement>();

        MotionCompositionPlanUtility.EnsureIds(plan);
        var sampleFps = Mathf.Max(1, fps);
        var placements = new List<SegmentPlacement>();
        var hasPreviousPose = false;
        var previousEndPosition = Vector3.zero;
        var previousEndRotation = Quaternion.identity;

        for (var segmentIndex = 0; segmentIndex < plan.segments.Count; segmentIndex++)
        {
            var segment = plan.segments[segmentIndex];
            if (!segmentClips.TryGetValue(segment.id, out var segmentClip) || segmentClip == null)
                continue;

            var sampledFrames = SampleClip(segmentClip, sampleFps);
            if (sampledFrames.Count == 0)
                continue;

            ApplySpatialPlacement(
                segment, segmentClip, sampledFrames, anchors, sourceAnimator, sampleFps,
                hasPreviousPose, previousEndPosition, previousEndRotation);

            var firstFrame = sampledFrames[0];
            var lastFrame = sampledFrames[sampledFrames.Count - 1];
            placements.Add(new SegmentPlacement
            {
                segmentId = segment.id,
                startPosition = firstFrame.rootPosition,
                startRotation = firstFrame.rootRotation,
                endPosition = lastFrame.rootPosition,
                endRotation = lastFrame.rootRotation,
            });

            previousEndPosition = lastFrame.rootPosition;
            previousEndRotation = lastFrame.rootRotation;
            hasPreviousPose = true;
        }

        return placements;
    }
}
#endif