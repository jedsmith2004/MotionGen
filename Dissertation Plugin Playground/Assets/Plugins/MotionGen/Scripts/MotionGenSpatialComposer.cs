#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

public static class MotionGenSpatialComposer
{
    private sealed class SampledFrame
    {
        public float time;
        public Vector3 rootPosition;
        public Quaternion rootRotation;
        public float[] muscles;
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

            var transition = segmentIndex > 0
                ? plan.transitions.FirstOrDefault(entry => entry != null && entry.afterSegmentId == plan.segments[segmentIndex - 1].id)
                : null;
            var transitionFrames = transition != null
                ? Mathf.Max(0, Mathf.RoundToInt(Mathf.Max(0f, transition.durationHintSeconds) * sampleFps))
                : 0;

            AppendFrames(composedFrames, sampledFrames, sampleFps, transitionFrames);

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
}
#endif