#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using MotionGen;
namespace MotionGen.Editor;


[Serializable]
public enum MotionQualityPromptIntent
{
    Unknown,
    Locomotion,
    Stationary
}

[Serializable]
public class MotionQualitySettings
{
    public bool enableAutoAnalysis = true;
    public float contactHeightThreshold = 0.05f;
    public float groundPenetrationEpsilon = -0.01f;
    public float weightSkating = 0.35f;
    public float weightJerk = 0.25f;
    public float weightDrift = 0.25f;
    public float weightPenetration = 0.15f;

    public void EnsureDefaults()
    {
        contactHeightThreshold = Mathf.Clamp(contactHeightThreshold, 0.005f, 0.25f);
        groundPenetrationEpsilon = Mathf.Clamp(groundPenetrationEpsilon, -0.2f, 0f);
        weightSkating = Mathf.Max(0f, weightSkating);
        weightJerk = Mathf.Max(0f, weightJerk);
        weightDrift = Mathf.Max(0f, weightDrift);
        weightPenetration = Mathf.Max(0f, weightPenetration);

        var totalWeight = weightSkating + weightJerk + weightDrift + weightPenetration;
        if (totalWeight <= 0.0001f)
        {
            weightSkating = 0.35f;
            weightJerk = 0.25f;
            weightDrift = 0.25f;
            weightPenetration = 0.15f;
            return;
        }

        weightSkating /= totalWeight;
        weightJerk /= totalWeight;
        weightDrift /= totalWeight;
        weightPenetration /= totalWeight;
    }

    public MotionQualitySettings Clone()
    {
        return new MotionQualitySettings
        {
            enableAutoAnalysis = enableAutoAnalysis,
            contactHeightThreshold = contactHeightThreshold,
            groundPenetrationEpsilon = groundPenetrationEpsilon,
            weightSkating = weightSkating,
            weightJerk = weightJerk,
            weightDrift = weightDrift,
            weightPenetration = weightPenetration,
        };
    }
}

[Serializable]
public class MotionQualityReport
{
    public bool analysed;
    public string analysedAtUtc;
    public MotionQualityPromptIntent promptIntent;
    public int sampledFrameCount;
    public float footSkatingDistance;
    public float motionJerk;
    public float rootDrift;
    public float groundPenetration;
    public float normalizedFootSkatingDistance;
    public float normalizedMotionJerk;
    public float normalizedRootDrift;
    public float normalizedGroundPenetration;
    public float compositeScore;
    public int qualityRank;
}

public static class MotionGenQualityAnalyser
{
    private const float BaseContactVelocityThreshold = 0.04f;

    private sealed class SampleFrame
    {
        public float time;
        public Vector3 rootPosition;
        public readonly Dictionary<string, Vector3> effectors = new Dictionary<string, Vector3>();
        public Vector3[] joints;
    }

    private sealed class EffectorDefinition
    {
        public EffectorDefinition(string id, HumanBodyBones primaryBone, HumanBodyBones fallbackBone)
        {
            Id = id;
            PrimaryBone = primaryBone;
            FallbackBone = fallbackBone;
        }

        public string Id { get; }
        public HumanBodyBones PrimaryBone { get; }
        public HumanBodyBones FallbackBone { get; }
    }

    private static readonly HumanBodyBones[] JointBones =
    {
        HumanBodyBones.Hips,
        HumanBodyBones.LeftUpperLeg,
        HumanBodyBones.RightUpperLeg,
        HumanBodyBones.Spine,
        HumanBodyBones.LeftLowerLeg,
        HumanBodyBones.RightLowerLeg,
        HumanBodyBones.Chest,
        HumanBodyBones.LeftFoot,
        HumanBodyBones.RightFoot,
        HumanBodyBones.UpperChest,
        HumanBodyBones.LeftToes,
        HumanBodyBones.RightToes,
        HumanBodyBones.Neck,
        HumanBodyBones.LeftShoulder,
        HumanBodyBones.RightShoulder,
        HumanBodyBones.Head,
        HumanBodyBones.LeftUpperArm,
        HumanBodyBones.RightUpperArm,
        HumanBodyBones.LeftLowerArm,
        HumanBodyBones.RightLowerArm,
        HumanBodyBones.LeftHand,
        HumanBodyBones.RightHand,
    };

    private static readonly EffectorDefinition[] FootEffectors =
    {
        new EffectorDefinition("LeftFoot", HumanBodyBones.LeftFoot, HumanBodyBones.LastBone),
        new EffectorDefinition("RightFoot", HumanBodyBones.RightFoot, HumanBodyBones.LastBone),
        new EffectorDefinition("LeftToes", HumanBodyBones.LeftToes, HumanBodyBones.LeftFoot),
        new EffectorDefinition("RightToes", HumanBodyBones.RightToes, HumanBodyBones.RightFoot),
    };

    private static readonly EffectorDefinition[] PenetrationEffectors =
    {
        new EffectorDefinition("LeftFoot", HumanBodyBones.LeftFoot, HumanBodyBones.LastBone),
        new EffectorDefinition("RightFoot", HumanBodyBones.RightFoot, HumanBodyBones.LastBone),
        new EffectorDefinition("LeftToes", HumanBodyBones.LeftToes, HumanBodyBones.LeftFoot),
        new EffectorDefinition("RightToes", HumanBodyBones.RightToes, HumanBodyBones.RightFoot),
        new EffectorDefinition("LeftHand", HumanBodyBones.LeftHand, HumanBodyBones.LastBone),
        new EffectorDefinition("RightHand", HumanBodyBones.RightHand, HumanBodyBones.LastBone),
    };

    private static readonly string[] LocomotionKeywords =
    {
        "walk", "run", "jog", "step", "stride", "crawl", "sneak", "march", "jump", "hop", "dash", "move", "climb", "descend", "pace", "lunge"
    };

    private static readonly string[] StationaryKeywords =
    {
        "wave", "idle", "stand", "sit", "pose", "gesture", "look", "point", "salute", "clap", "reach", "nod", "bow", "kneel"
    };

    public static bool TryAnalyse(
        AnimationClip clip,
        Animator sourceAnimator,
        MotionQualitySettings settings,
        string prompt,
        out MotionQualityReport report,
        out string error)
    {
        report = null;
        error = null;

        settings = settings?.Clone() ?? new MotionQualitySettings();
        settings.EnsureDefaults();

        if (!TrySampleFrames(clip, sourceAnimator, out var frames, out error))
            return false;

        if (frames.Count == 0)
        {
            error = "Quality analysis produced no sample frames.";
            return false;
        }

        var deltaTime = GetDeltaTime(frames);
        var promptIntent = ClassifyPromptIntent(prompt, frames);

        report = new MotionQualityReport
        {
            analysed = true,
            analysedAtUtc = DateTime.UtcNow.ToString("O"),
            promptIntent = promptIntent,
            sampledFrameCount = frames.Count,
            footSkatingDistance = CalculateFootSkatingDistance(frames, settings, deltaTime),
            motionJerk = CalculateAverageJerk(frames, deltaTime),
            rootDrift = CalculateRootDrift(frames, promptIntent),
            groundPenetration = CalculateGroundPenetration(frames, settings),
        };

        return true;
    }

    public static void ApplyCompositeScores(IList<MotionQualityReport> reports, MotionQualitySettings settings)
    {
        if (reports == null || reports.Count == 0)
            return;

        settings = settings?.Clone() ?? new MotionQualitySettings();
        settings.EnsureDefaults();

        var validReports = reports
            .Where(report => report != null && report.analysed)
            .ToList();

        if (validReports.Count == 0)
            return;

        ApplyNormalizedMetric(validReports, report => report.footSkatingDistance, (report, value) => report.normalizedFootSkatingDistance = value);
        ApplyNormalizedMetric(validReports, report => report.motionJerk, (report, value) => report.normalizedMotionJerk = value);
        ApplyNormalizedMetric(validReports, report => report.rootDrift, (report, value) => report.normalizedRootDrift = value);
        ApplyNormalizedMetric(validReports, report => report.groundPenetration, (report, value) => report.normalizedGroundPenetration = value);

        foreach (var report in validReports)
        {
            report.compositeScore =
                (settings.weightSkating * report.normalizedFootSkatingDistance)
                + (settings.weightJerk * report.normalizedMotionJerk)
                + (settings.weightDrift * report.normalizedRootDrift)
                + (settings.weightPenetration * report.normalizedGroundPenetration);
        }

        var ordered = validReports
            .OrderBy(report => report.compositeScore)
            .ThenBy(report => report.footSkatingDistance)
            .ThenBy(report => report.motionJerk)
            .ThenBy(report => report.rootDrift)
            .ThenBy(report => report.groundPenetration)
            .ToList();

        for (var index = 0; index < ordered.Count; index++)
            ordered[index].qualityRank = index + 1;
    }

    private static MotionQualityPromptIntent ClassifyPromptIntent(string prompt, IList<SampleFrame> frames = null)
    {
        var normalizedPrompt = (prompt ?? string.Empty).Trim().ToLowerInvariant();
        var locomotionHits = LocomotionKeywords.Count(keyword => normalizedPrompt.Contains(keyword));
        var stationaryHits = StationaryKeywords.Count(keyword => normalizedPrompt.Contains(keyword));

        if (locomotionHits > stationaryHits && locomotionHits > 0)
            return MotionQualityPromptIntent.Locomotion;

        if (stationaryHits > locomotionHits && stationaryHits > 0)
            return MotionQualityPromptIntent.Stationary;

        if (frames != null && frames.Count > 1)
        {
            var totalDistance = 0f;
            for (var index = 1; index < frames.Count; index++)
            {
                totalDistance += Vector2.Distance(
                    new Vector2(frames[index - 1].rootPosition.x, frames[index - 1].rootPosition.z),
                    new Vector2(frames[index].rootPosition.x, frames[index].rootPosition.z));
            }

            return totalDistance >= 0.75f ? MotionQualityPromptIntent.Locomotion : MotionQualityPromptIntent.Stationary;
        }

        return MotionQualityPromptIntent.Unknown;
    }

    private static float CalculateFootSkatingDistance(List<SampleFrame> frames, MotionQualitySettings settings, float deltaTime)
    {
        var duration = Mathf.Max(deltaTime, frames[frames.Count - 1].time - frames[0].time);
        if (duration <= 0.0001f)
            return 0f;

        var totalSkatingDistance = 0f;
        foreach (var effector in FootEffectors)
        {
            var positions = ExtractEffectorPositions(frames, effector.Id);
            if (positions == null)
                continue;

            var contactMask = DetectContactMask(positions, settings.contactHeightThreshold, deltaTime);
            for (var index = 1; index < positions.Length; index++)
            {
                if (!contactMask[index] || !contactMask[index - 1])
                    continue;

                var previous = new Vector2(positions[index - 1].x, positions[index - 1].z);
                var current = new Vector2(positions[index].x, positions[index].z);
                totalSkatingDistance += Vector2.Distance(previous, current);
            }
        }

        return totalSkatingDistance / duration;
    }

    private static float CalculateAverageJerk(List<SampleFrame> frames, float deltaTime)
    {
        if (frames.Count < 4)
            return 0f;

        var totalJerkMagnitude = 0f;
        var sampleCount = 0;

        for (var jointIndex = 0; jointIndex < frames[0].joints.Length; jointIndex++)
        {
            for (var frameIndex = 3; frameIndex < frames.Count; frameIndex++)
            {
                var velocity0 = (frames[frameIndex - 2].joints[jointIndex] - frames[frameIndex - 3].joints[jointIndex]) / deltaTime;
                var velocity1 = (frames[frameIndex - 1].joints[jointIndex] - frames[frameIndex - 2].joints[jointIndex]) / deltaTime;
                var velocity2 = (frames[frameIndex].joints[jointIndex] - frames[frameIndex - 1].joints[jointIndex]) / deltaTime;

                var acceleration0 = (velocity1 - velocity0) / deltaTime;
                var acceleration1 = (velocity2 - velocity1) / deltaTime;
                var jerk = (acceleration1 - acceleration0) / deltaTime;

                totalJerkMagnitude += jerk.magnitude;
                sampleCount++;
            }
        }

        return sampleCount == 0 ? 0f : totalJerkMagnitude / sampleCount;
    }

    private static float CalculateRootDrift(List<SampleFrame> frames, MotionQualityPromptIntent promptIntent)
    {
        if (frames.Count < 2)
            return 0f;

        if (promptIntent == MotionQualityPromptIntent.Stationary)
        {
            var pathLength = 0f;
            for (var index = 1; index < frames.Count; index++)
            {
                pathLength += Vector2.Distance(
                    new Vector2(frames[index - 1].rootPosition.x, frames[index - 1].rootPosition.z),
                    new Vector2(frames[index].rootPosition.x, frames[index].rootPosition.z));
            }

            return pathLength;
        }

        var points = frames
            .Select(frame => new Vector2(frame.rootPosition.x, frame.rootPosition.z))
            .ToArray();

        var mean = Vector2.zero;
        foreach (var point in points)
            mean += point;
        mean /= points.Length;

        var covarianceXX = 0f;
        var covarianceXZ = 0f;
        var covarianceZZ = 0f;
        foreach (var point in points)
        {
            var centered = point - mean;
            covarianceXX += centered.x * centered.x;
            covarianceXZ += centered.x * centered.y;
            covarianceZZ += centered.y * centered.y;
        }

        covarianceXX /= points.Length;
        covarianceXZ /= points.Length;
        covarianceZZ /= points.Length;

        var angle = 0.5f * Mathf.Atan2(2f * covarianceXZ, covarianceXX - covarianceZZ);
        var direction = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));

        if (direction.sqrMagnitude <= 0.0001f)
        {
            direction = points[points.Length - 1] - points[0];
            if (direction.sqrMagnitude <= 0.0001f)
                direction = Vector2.right;
            direction.Normalize();
        }

        var squaredDistance = 0f;
        foreach (var point in points)
        {
            var centered = point - mean;
            var perpendicularDistance = Mathf.Abs((centered.x * direction.y) - (centered.y * direction.x));
            squaredDistance += perpendicularDistance * perpendicularDistance;
        }

        return Mathf.Sqrt(squaredDistance / points.Length);
    }

    private static float CalculateGroundPenetration(List<SampleFrame> frames, MotionQualitySettings settings)
    {
        if (frames.Count == 0)
            return 0f;

        var penetratingFrameCount = 0;
        foreach (var frame in frames)
        {
            var isPenetrating = PenetrationEffectors.Any(effector =>
                frame.effectors.TryGetValue(effector.Id, out var position)
                && position.y < settings.groundPenetrationEpsilon);

            if (isPenetrating)
                penetratingFrameCount++;
        }

        return penetratingFrameCount / (float)frames.Count;
    }

    private static bool TrySampleFrames(AnimationClip clip, Animator sourceAnimator, out List<SampleFrame> frames, out string error)
    {
        frames = new List<SampleFrame>();
        error = null;

        if (clip == null || sourceAnimator == null)
        {
            error = "A clip and selected humanoid Animator are required for quality analysis.";
            return false;
        }

        if (!TryCreateClone(sourceAnimator, out var cloneRoot, out var cloneAnimator, out error))
            return false;

        var jointTransforms = ResolveJointTransforms(cloneAnimator, out error);
        if (jointTransforms == null)
        {
            UnityEngine.Object.DestroyImmediate(cloneRoot);
            return false;
        }

        var effectorTransforms = ResolveEffectorTransforms(cloneAnimator);
        var times = BuildSampleTimes(clip);
        var usedAnimationMode = false;
        var rootCurveX = GetAnimatorFloatCurve(clip, "RootT.x");
        var rootCurveY = GetAnimatorFloatCurve(clip, "RootT.y");
        var rootCurveZ = GetAnimatorFloatCurve(clip, "RootT.z");

        try
        {
            if (!AnimationMode.InAnimationMode())
            {
                AnimationMode.StartAnimationMode();
                usedAnimationMode = true;
            }

            Vector3? firstSampledRootPosition = null;
            for (var index = 0; index < times.Count; index++)
            {
                AnimationMode.BeginSampling();
                AnimationMode.SampleAnimationClip(cloneRoot, clip, times[index]);
                AnimationMode.EndSampling();

                if (!firstSampledRootPosition.HasValue)
                    firstSampledRootPosition = cloneRoot.transform.position;

                var frame = new SampleFrame
                {
                    time = times[index],
                    rootPosition = ReadRootCurvePosition(rootCurveX, rootCurveY, rootCurveZ, times[index], cloneRoot.transform.position - firstSampledRootPosition.Value),
                    joints = new Vector3[jointTransforms.Length],
                };

                for (var jointIndex = 0; jointIndex < jointTransforms.Length; jointIndex++)
                    frame.joints[jointIndex] = jointTransforms[jointIndex].position;

                foreach (var effector in effectorTransforms)
                    frame.effectors[effector.Key] = effector.Value.position;

                frames.Add(frame);
            }

            return true;
        }
        catch (Exception ex)
        {
            error = $"Quality analysis sampling failed: {ex.Message}";
            return false;
        }
        finally
        {
            if (usedAnimationMode && AnimationMode.InAnimationMode())
                AnimationMode.StopAnimationMode();
            if (cloneRoot != null)
                UnityEngine.Object.DestroyImmediate(cloneRoot);
        }
    }

    private static Transform[] ResolveJointTransforms(Animator animator, out string error)
    {
        error = null;
        var transforms = new List<Transform>(JointBones.Length);

        for (var index = 0; index < JointBones.Length; index++)
        {
            var bone = JointBones[index];
            var transform = ResolveJointTransform(animator, bone);

            if (transform == null)
            {
                if (IsCriticalJointBone(bone))
                {
                    error = $"Selected humanoid is missing required bone mapping for {bone}.";
                    return null;
                }

                continue;
            }

            if (!transforms.Contains(transform))
                transforms.Add(transform);
        }

        if (transforms.Count < 8)
        {
            error = "Selected humanoid does not expose enough mapped bones for quality analysis.";
            return null;
        }

        return transforms.ToArray();
    }

    private static Transform ResolveJointTransform(Animator animator, HumanBodyBones bone)
    {
        var transform = animator.GetBoneTransform(bone);
        if (transform != null)
            return transform;

        return bone switch
        {
            HumanBodyBones.UpperChest => animator.GetBoneTransform(HumanBodyBones.Chest),
            HumanBodyBones.Chest => animator.GetBoneTransform(HumanBodyBones.Spine),
            HumanBodyBones.Neck => animator.GetBoneTransform(HumanBodyBones.Head),
            HumanBodyBones.LeftToes => animator.GetBoneTransform(HumanBodyBones.LeftFoot),
            HumanBodyBones.RightToes => animator.GetBoneTransform(HumanBodyBones.RightFoot),
            HumanBodyBones.LeftShoulder => animator.GetBoneTransform(HumanBodyBones.LeftUpperArm),
            HumanBodyBones.RightShoulder => animator.GetBoneTransform(HumanBodyBones.RightUpperArm),
            HumanBodyBones.LeftHand => animator.GetBoneTransform(HumanBodyBones.LeftLowerArm),
            HumanBodyBones.RightHand => animator.GetBoneTransform(HumanBodyBones.RightLowerArm),
            _ => null,
        };
    }

    private static bool IsCriticalJointBone(HumanBodyBones bone)
    {
        switch (bone)
        {
            case HumanBodyBones.Hips:
            case HumanBodyBones.LeftUpperLeg:
            case HumanBodyBones.RightUpperLeg:
            case HumanBodyBones.LeftLowerLeg:
            case HumanBodyBones.RightLowerLeg:
            case HumanBodyBones.LeftFoot:
            case HumanBodyBones.RightFoot:
            case HumanBodyBones.Spine:
            case HumanBodyBones.Head:
            case HumanBodyBones.LeftUpperArm:
            case HumanBodyBones.RightUpperArm:
            case HumanBodyBones.LeftLowerArm:
            case HumanBodyBones.RightLowerArm:
                return true;
            default:
                return false;
        }
    }

    private static Dictionary<string, Transform> ResolveEffectorTransforms(Animator animator)
    {
        var result = new Dictionary<string, Transform>();
        var usedTransforms = new HashSet<Transform>();

        foreach (var effector in PenetrationEffectors)
        {
            var transform = animator.GetBoneTransform(effector.PrimaryBone);
            if (transform == null && effector.FallbackBone != HumanBodyBones.LastBone)
                transform = animator.GetBoneTransform(effector.FallbackBone);

            if (transform == null || usedTransforms.Contains(transform))
                continue;

            usedTransforms.Add(transform);
            result[effector.Id] = transform;
        }

        return result;
    }

    private static bool TryCreateClone(Animator sourceAnimator, out GameObject cloneRoot, out Animator cloneAnimator, out string error)
    {
        cloneRoot = null;
        cloneAnimator = null;
        error = null;

        if (sourceAnimator == null || sourceAnimator.avatar == null || !sourceAnimator.isHuman)
        {
            error = "Select a valid humanoid Animator before using quality ranking.";
            return false;
        }

        cloneRoot = UnityEngine.Object.Instantiate(sourceAnimator.gameObject);
        cloneRoot.hideFlags = HideFlags.HideAndDontSave;
        cloneRoot.name = $"{sourceAnimator.gameObject.name}_MotionGenQualityTemp";
        cloneRoot.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
        cloneAnimator = cloneRoot.GetComponent<Animator>();
        if (cloneAnimator == null || cloneAnimator.avatar == null || !cloneAnimator.isHuman)
        {
            if (cloneRoot != null)
                UnityEngine.Object.DestroyImmediate(cloneRoot);
            error = "The selected Animator could not be cloned as a humanoid rig.";
            return false;
        }

        cloneAnimator.enabled = true;
        cloneAnimator.applyRootMotion = false;
        cloneAnimator.Rebind();
        cloneAnimator.Update(0f);
        return true;
    }

    private static List<float> BuildSampleTimes(AnimationClip clip)
    {
        var result = new List<float>();
        if (clip == null)
            return result;

        var frameRate = Mathf.Max(1f, clip.frameRate);
        var clipLength = Mathf.Max(0.01f, clip.length);
        var sampleCount = Mathf.Max(2, Mathf.RoundToInt(clipLength * frameRate) + 1);

        for (var index = 0; index < sampleCount; index++)
        {
            var time = index == sampleCount - 1
                ? clipLength
                : Mathf.Min(clipLength, index / frameRate);
            result.Add(time);
        }

        return result;
    }

    private static AnimationCurve GetAnimatorFloatCurve(AnimationClip clip, string propertyName)
    {
        if (clip == null || string.IsNullOrWhiteSpace(propertyName))
            return null;

        return AnimationUtility.GetEditorCurve(clip, EditorCurveBinding.FloatCurve(string.Empty, typeof(Animator), propertyName));
    }

    private static Vector3 ReadRootCurvePosition(AnimationCurve rootX, AnimationCurve rootY, AnimationCurve rootZ, float time, Vector3 fallback)
    {
        if (rootX == null && rootY == null && rootZ == null)
            return fallback;

        return new Vector3(
            rootX != null ? rootX.Evaluate(time) : fallback.x,
            rootY != null ? rootY.Evaluate(time) : fallback.y,
            rootZ != null ? rootZ.Evaluate(time) : fallback.z);
    }

    private static Vector3[] ExtractEffectorPositions(List<SampleFrame> frames, string effectorId)
    {
        if (frames == null || frames.Count == 0)
            return null;

        var positions = new Vector3[frames.Count];
        for (var index = 0; index < frames.Count; index++)
        {
            if (!frames[index].effectors.TryGetValue(effectorId, out positions[index]))
                return null;
        }

        return positions;
    }

    private static bool[] DetectContactMask(Vector3[] positions, float contactHeightThreshold, float deltaTime)
    {
        var heightsOverLocalMinimum = CalculateHeightOverLocalMinimum(positions);
        var horizontalSpeeds = CalculateHorizontalSpeeds(positions, deltaTime);
        var verticalSpeeds = CalculateVerticalSpeeds(positions, deltaTime);

        var adaptiveHorizontalThreshold = Mathf.Max(BaseContactVelocityThreshold, CalculatePercentile(horizontalSpeeds, 0.4f) * 1.35f);
        var adaptiveVerticalThreshold = Mathf.Max(BaseContactVelocityThreshold, CalculatePercentile(verticalSpeeds, 0.45f) * 1.35f);
        var adaptiveHeightThreshold = Mathf.Max(contactHeightThreshold, CalculatePercentile(heightsOverLocalMinimum, 0.35f) * 1.5f);

        var contactMask = new bool[positions.Length];
        for (var index = 0; index < positions.Length; index++)
        {
            contactMask[index] = horizontalSpeeds[index] <= adaptiveHorizontalThreshold
                && verticalSpeeds[index] <= adaptiveVerticalThreshold
                && heightsOverLocalMinimum[index] <= adaptiveHeightThreshold;
        }

        return contactMask;
    }

    private static float[] CalculateHeightOverLocalMinimum(Vector3[] positions)
    {
        var localMinimums = CalculateLocalMinimumHeights(positions, 6);
        var heightOverLocalMinimum = new float[positions.Length];
        for (var index = 0; index < positions.Length; index++)
            heightOverLocalMinimum[index] = Mathf.Max(0f, positions[index].y - localMinimums[index]);

        return heightOverLocalMinimum;
    }

    private static float[] CalculateHorizontalSpeeds(Vector3[] positions, float deltaTime)
    {
        var speeds = new float[positions.Length];
        for (var index = 0; index < positions.Length; index++)
        {
            var previous = positions[Mathf.Max(0, index - 1)];
            var next = positions[Mathf.Min(positions.Length - 1, index + 1)];
            var divisor = Mathf.Max(0.0001f, deltaTime * (index == 0 || index == positions.Length - 1 ? 1f : 2f));
            speeds[index] = Vector2.Distance(new Vector2(previous.x, previous.z), new Vector2(next.x, next.z)) / divisor;
        }

        return speeds;
    }

    private static float[] CalculateVerticalSpeeds(Vector3[] positions, float deltaTime)
    {
        var speeds = new float[positions.Length];
        for (var index = 0; index < positions.Length; index++)
        {
            var previous = positions[Mathf.Max(0, index - 1)].y;
            var next = positions[Mathf.Min(positions.Length - 1, index + 1)].y;
            var divisor = Mathf.Max(0.0001f, deltaTime * (index == 0 || index == positions.Length - 1 ? 1f : 2f));
            speeds[index] = Mathf.Abs(next - previous) / divisor;
        }

        return speeds;
    }

    private static float[] CalculateLocalMinimumHeights(Vector3[] positions, int windowRadius)
    {
        var localMinimums = new float[positions.Length];
        for (var index = 0; index < positions.Length; index++)
        {
            var minimumHeight = float.PositiveInfinity;
            for (var offset = -windowRadius; offset <= windowRadius; offset++)
            {
                var sampleIndex = Mathf.Clamp(index + offset, 0, positions.Length - 1);
                minimumHeight = Mathf.Min(minimumHeight, positions[sampleIndex].y);
            }

            localMinimums[index] = float.IsPositiveInfinity(minimumHeight) ? positions[index].y : minimumHeight;
        }

        return localMinimums;
    }

    private static float CalculatePercentile(float[] values, float percentile)
    {
        if (values == null || values.Length == 0)
            return 0f;

        var ordered = values.OrderBy(value => value).ToArray();
        var rawIndex = Mathf.Clamp01(percentile) * (ordered.Length - 1);
        var lowerIndex = Mathf.FloorToInt(rawIndex);
        var upperIndex = Mathf.CeilToInt(rawIndex);
        if (lowerIndex == upperIndex)
            return ordered[lowerIndex];

        var blend = rawIndex - lowerIndex;
        return Mathf.Lerp(ordered[lowerIndex], ordered[upperIndex], blend);
    }

    private static float GetDeltaTime(List<SampleFrame> frames)
    {
        if (frames == null || frames.Count < 2)
            return 1f / 30f;

        return Mathf.Max(0.0001f, frames[1].time - frames[0].time);
    }

    private static void ApplyNormalizedMetric(
        IList<MotionQualityReport> reports,
        Func<MotionQualityReport, float> getter,
        Action<MotionQualityReport, float> setter)
    {
        var minimum = reports.Min(getter);
        var maximum = reports.Max(getter);

        if (Mathf.Abs(maximum - minimum) <= 0.0001f)
        {
            foreach (var report in reports)
                setter(report, 0f);
            return;
        }

        foreach (var report in reports)
            setter(report, Mathf.InverseLerp(minimum, maximum, getter(report)));
    }
}
#endif