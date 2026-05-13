#if UNITY_EDITOR
using System.Collections.Generic;
using Motion;
using UnityEditor;
using UnityEngine;
using MotionGen;
namespace MotionGen.Editor;


public static class MotionGenPoseSampler
{
    private static readonly HumanBodyBones[] RequiredBones =
    {
        HumanBodyBones.Hips, HumanBodyBones.LeftUpperLeg, HumanBodyBones.RightUpperLeg,
        HumanBodyBones.Spine, HumanBodyBones.LeftLowerLeg, HumanBodyBones.RightLowerLeg,
        HumanBodyBones.Chest, HumanBodyBones.LeftFoot, HumanBodyBones.RightFoot,
        HumanBodyBones.UpperChest, HumanBodyBones.LeftToes, HumanBodyBones.RightToes,
        HumanBodyBones.Neck, HumanBodyBones.LeftShoulder, HumanBodyBones.RightShoulder,
        HumanBodyBones.Head, HumanBodyBones.LeftUpperArm, HumanBodyBones.RightUpperArm,
        HumanBodyBones.LeftLowerArm, HumanBodyBones.RightLowerArm,
        HumanBodyBones.LeftHand, HumanBodyBones.RightHand,
    };

    public static bool TrySampleClipSequence(AnimationClip clip, int sampleFps, Animator animator,
        out MotionJointSequence sequence, out string error)
    {
        sequence = null;
        error = null;

        if (clip == null)
        {
            error = "A source clip is required to sample pose data.";
            return false;
        }

        var fps = Mathf.Max(1, sampleFps);
        var frameCount = Mathf.Max(4, Mathf.CeilToInt(MotionGenWindow.GetClipLength(clip) * fps) + 1);
        var sampleTimes = new List<float>(frameCount);
        for (var frame = 0; frame < frameCount; frame++)
            sampleTimes.Add(Mathf.Min(MotionGenWindow.GetClipLength(clip), frame / (float)fps));

        return TrySampleAtTimes(clip, animator, fps, sampleTimes, out sequence, out error);
    }

    public static bool TrySamplePoseAtTime(AnimationClip clip, Animator animator, float time, int fps,
        out MotionJointSequence sequence, out string error)
    {
        sequence = null;
        error = null;

        if (clip == null)
        {
            error = "A source clip is required to sample pose data.";
            return false;
        }

        return TrySampleAtTimes(
            clip,
            animator,
            Mathf.Max(1, fps),
            new List<float> { Mathf.Clamp(time, 0f, MotionGenWindow.GetClipLength(clip)) },
            out sequence,
            out error);
    }

    public static bool TrySampleEndpointWindow(AnimationClip clip, Animator animator, int sampleFrameCount, int fps, bool useTail,
        out MotionJointSequence sequence, out string error)
    {
        sequence = null;
        error = null;

        if (clip == null)
        {
            error = "A source clip is required to sample pose data.";
            return false;
        }

        var resolvedFps = Mathf.Max(1, fps);
        var resolvedFrameCount = Mathf.Max(1, sampleFrameCount);
        var clipLength = MotionGenWindow.GetClipLength(clip);
        var frameDuration = 1f / resolvedFps;
        var windowDuration = Mathf.Max(0f, (resolvedFrameCount - 1) * frameDuration);
        var firstSampleTime = useTail
            ? Mathf.Max(0f, clipLength - windowDuration)
            : 0f;

        var sampleTimes = new List<float>(resolvedFrameCount);
        for (var frame = 0; frame < resolvedFrameCount; frame++)
            sampleTimes.Add(Mathf.Min(clipLength, firstSampleTime + (frame * frameDuration)));

        return TrySampleAtTimes(clip, animator, resolvedFps, sampleTimes, out sequence, out error);
    }

    private static bool TrySampleAtTimes(AnimationClip clip, Animator animator, int fps, IReadOnlyList<float> sampleTimes,
        out MotionJointSequence sequence, out string error)
    {
        sequence = null;
        error = null;

        if (animator == null || !animator.isHuman)
        {
            error = "A selected humanoid Animator is required to sample source joints.";
            return false;
        }

        if (sampleTimes == null || sampleTimes.Count == 0)
        {
            error = "At least one sample time is required.";
            return false;
        }

        var joints = ResolveJointTransforms(animator, out error);
        if (joints == null)
            return false;

        var positions = new List<float>(sampleTimes.Count * joints.Length * 3);
        var animatedObject = animator.gameObject;
        AnimationMode.StartAnimationMode();
        try
        {
            for (var sampleIndex = 0; sampleIndex < sampleTimes.Count; sampleIndex++)
            {
                AnimationMode.SampleAnimationClip(animatedObject, clip, sampleTimes[sampleIndex]);
                foreach (var joint in joints)
                {
                    if (joint == null)
                    {
                        error = "Missing humanoid transform while sampling pose data.";
                        return false;
                    }

                    var position = joint.position;
                    positions.Add(position.x);
                    positions.Add(position.y);
                    positions.Add(position.z);
                }
            }
        }
        finally
        {
            AnimationMode.StopAnimationMode();
            animator.Rebind();
            animator.Update(0f);
        }

        sequence = new MotionJointSequence
        {
            Fps = fps,
            FrameCount = sampleTimes.Count,
            JointCount = joints.Length,
        };
        sequence.JointPositions.Add(positions);
        return true;
    }

    private static Transform[] ResolveJointTransforms(Animator animator, out string error)
    {
        error = null;
        var transforms = new Transform[RequiredBones.Length];
        for (var index = 0; index < RequiredBones.Length; index++)
        {
            var bone = RequiredBones[index];
            var transform = animator.GetBoneTransform(bone);
            if (transform == null && bone == HumanBodyBones.UpperChest)
                transform = animator.GetBoneTransform(HumanBodyBones.Chest);

            if (transform == null)
            {
                error = $"Selected humanoid is missing bone mapping for {bone}.";
                return null;
            }

            transforms[index] = transform;
        }

        return transforms;
    }
}
#endif