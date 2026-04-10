#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

public static class MotionGenPostProcessor
{
    private sealed class SampleFrame
    {
        public float time;
        public float[] muscles;
        public Vector3 rootCurvePosition;
        public Quaternion rootCurveRotation;
        public Vector3 sampledRootWorldPosition;
        public Quaternion sampledRootWorldRotation;
        public readonly Dictionary<MotionGenContactLimb, Vector3> effectors = new Dictionary<MotionGenContactLimb, Vector3>();
    }

    private sealed class ResolvedContact
    {
        public MotionGenContactWindow window;
        public int startFrameIndex;
        public int endFrameIndex;
        public Vector3 worldAnchorPosition;
    }

    private sealed class StrideWaypoint
    {
        public int frameIndex;
        public Vector3 rootXZOffset;
        public ResolvedContact contact;
    }

    private static readonly MotionGenContactLimb[] AllLimbs =
    {
        MotionGenContactLimb.LeftFoot,
        MotionGenContactLimb.RightFoot,
        MotionGenContactLimb.LeftHand,
        MotionGenContactLimb.RightHand
    };

    private static readonly MotionGenContactLimb[] FootLimbs =
    {
        MotionGenContactLimb.LeftFoot,
        MotionGenContactLimb.RightFoot
    };

    public static bool TryDetectContactWindows(
        AnimationClip clip,
        Animator sourceAnimator,
        MotionGenPostProcessSettings settings,
        out List<MotionGenContactWindow> contactWindows,
        out string error)
    {
        contactWindows = new List<MotionGenContactWindow>();
        error = null;

        if (!TrySampleFrames(clip, sourceAnimator, out var frames, out error))
            return false;

        settings = settings?.Clone() ?? new MotionGenPostProcessSettings();
        settings.EnsureDefaults();

        foreach (var limb in AllLimbs)
        {
            if (!IsLimbEligible(limb, settings))
                continue;

            contactWindows.AddRange(DetectContactsForLimb(frames, limb, settings));
        }

        contactWindows = contactWindows
            .OrderBy(window => window.startTime)
            .ThenBy(window => window.limb)
            .ToList();
        AssignDetectedAnchors(frames, contactWindows);
        return true;
    }

    public static bool TryApplyPostProcessing(
        AnimationClip sourceClip,
        string sourceClipAssetPath,
        Animator sourceAnimator,
        MotionGenPostProcessSettings settings,
        List<MotionGenContactWindow> reviewedContactWindows,
        string referenceClipAssetPath,
        string processedClipAssetPath,
        out MotionGenPostProcessResult result,
        out string error)
    {
        result = null;
        error = null;

        if (sourceClip == null || sourceAnimator == null)
        {
            error = "A source clip and selected humanoid animator are required.";
            return false;
        }

        if (string.IsNullOrWhiteSpace(sourceClipAssetPath))
        {
            error = "The selected source clip does not have a valid asset path.";
            return false;
        }

        settings = settings?.Clone() ?? new MotionGenPostProcessSettings();
        settings.EnsureDefaults();

        var sourceTicks = GetAssetLastWriteTicks(sourceClipAssetPath);
        referenceClipAssetPath = EnsureDerivedClipAssetPath(sourceClipAssetPath, referenceClipAssetPath, "_reference");
        processedClipAssetPath = EnsureDerivedClipAssetPath(sourceClipAssetPath, processedClipAssetPath, "_post");

        if (!EnsureReferenceClip(sourceClipAssetPath, referenceClipAssetPath, sourceTicks, out error))
            return false;

        if (!CopyClipAsset(referenceClipAssetPath, processedClipAssetPath, overwrite: true, out error))
            return false;

        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();

        var workingClip = AssetDatabase.LoadAssetAtPath<AnimationClip>(processedClipAssetPath);
        if (workingClip == null)
        {
            error = $"Unable to load processed clip at {processedClipAssetPath}.";
            return false;
        }

        if (!TrySampleFrames(workingClip, sourceAnimator, out var frames, out error))
            return false;

        if (frames.Count == 0)
        {
            error = "The selected clip did not produce any sample frames.";
            return false;
        }

        var smoothedRootPositions = frames.Select(frame => frame.rootCurvePosition).ToArray();
        if (settings.enableRootSmoothing)
            smoothedRootPositions = SmoothVectors(smoothedRootPositions, settings.rootSmoothingWindow, settings.rootSmoothingBlend, settings.useGaussianSmoothing);

        var smoothedMuscles = frames.Select(frame => (float[])frame.muscles.Clone()).ToArray();
        if (settings.enableMotionSmoothing)
            smoothedMuscles = SmoothMuscles(smoothedMuscles, settings.motionSmoothingWindow, settings.motionSmoothingBlend, settings.useGaussianSmoothing);

        var contactWindows = CloneContactWindows(reviewedContactWindows);
        if (settings.enableContactLocking && (contactWindows == null || contactWindows.Count == 0))
        {
            if (!TryDetectContactWindows(workingClip, sourceAnimator, settings, out contactWindows, out error))
                return false;
        }

        if (!TryResolveSupportContacts(
                workingClip,
                sourceAnimator,
                frames,
                smoothedRootPositions,
                smoothedMuscles,
                settings,
                contactWindows,
                out var finalRootPositions,
                out var finalRootRotations,
                out var finalMuscles,
                out error))
        {
            return false;
        }

        WriteHumanoidCurves(workingClip, frames, finalRootPositions, finalRootRotations, finalMuscles);

        EditorUtility.SetDirty(workingClip);
        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();

        result = new MotionGenPostProcessResult
        {
            sourceClipAssetPath = sourceClipAssetPath,
            referenceClipAssetPath = referenceClipAssetPath,
            processedClipAssetPath = processedClipAssetPath,
            sourceLastWriteTicks = sourceTicks,
            settings = settings.Clone(),
            contactWindows = CloneContactWindows(contactWindows)
        };
        return true;
    }

    private static List<MotionGenContactWindow> DetectContactsForLimb(
        List<SampleFrame> frames,
        MotionGenContactLimb limb,
        MotionGenPostProcessSettings settings)
    {
        var result = new List<MotionGenContactWindow>();
        if (frames.Count == 0)
            return result;

        var positions = frames.Select(frame => frame.effectors.TryGetValue(limb, out var position) ? position : Vector3.zero).ToArray();
        var deltaTime = GetDeltaTime(frames);
        var minFrameCount = Mathf.Max(2, Mathf.CeilToInt(settings.contactMinDuration / Mathf.Max(0.0001f, deltaTime)));
        var mergeGapFrameCount = Mathf.Max(1, Mathf.RoundToInt(minFrameCount * 0.5f));
        var horizontalSpeeds = CalculateHorizontalSpeeds(positions, deltaTime);
        var verticalSpeeds = CalculateVerticalSpeeds(positions, deltaTime);
        var localMinHeights = CalculateLocalMinimumHeights(positions, Mathf.Clamp(minFrameCount, 2, 8));
        var heightOverLocalMin = positions
            .Select((position, index) => Mathf.Max(0f, position.y - localMinHeights[index]))
            .ToArray();

        var adaptiveVelocityThreshold = Mathf.Max(settings.contactVelocityThreshold, CalculatePercentile(horizontalSpeeds, 0.4f) * 1.35f);
        var adaptiveVerticalThreshold = Mathf.Max(settings.contactVelocityThreshold, CalculatePercentile(verticalSpeeds, 0.45f) * 1.35f);
        var adaptiveHeightThreshold = Mathf.Max(settings.contactHeightThreshold, CalculatePercentile(heightOverLocalMin, 0.35f) * 1.5f);

        var startIndex = -1;
        var gapCount = 0;

        for (var index = 0; index < frames.Count; index++)
        {
            var isCandidate = horizontalSpeeds[index] <= adaptiveVelocityThreshold
                && verticalSpeeds[index] <= adaptiveVerticalThreshold
                && heightOverLocalMin[index] <= adaptiveHeightThreshold;

            if (isCandidate)
            {
                if (startIndex < 0)
                    startIndex = index;
                gapCount = 0;
            }
            else if (startIndex >= 0)
            {
                gapCount++;
                if (gapCount > mergeGapFrameCount)
                {
                    AddContactRange(result, frames, limb, positions, startIndex, index - gapCount, minFrameCount);
                    startIndex = -1;
                    gapCount = 0;
                }
            }
        }

        if (startIndex >= 0)
            AddContactRange(result, frames, limb, positions, startIndex, frames.Count - 1 - gapCount, minFrameCount);

        return result;
    }

    private static void AddContactRange(
        List<MotionGenContactWindow> windows,
        List<SampleFrame> frames,
        MotionGenContactLimb limb,
        Vector3[] positions,
        int startIndex,
        int endIndex,
        int minFrameCount)
    {
        if (endIndex - startIndex + 1 < minFrameCount)
            return;

        var anchorIndex = FindStableAnchorFrameIndex(positions, startIndex, endIndex);
        var anchorFrame = frames[Mathf.Clamp(anchorIndex, 0, frames.Count - 1)];
        var anchorPosition = positions[Mathf.Clamp(anchorIndex, 0, positions.Length - 1)];

        windows.Add(new MotionGenContactWindow
        {
            id = Guid.NewGuid().ToString("N"),
            limb = limb,
            startTime = frames[startIndex].time,
            endTime = frames[endIndex].time,
            enabled = true,
            autoDetected = true,
            anchorPosition = anchorPosition,
            anchorIsRootRelative = true,
            anchorLocalPosition = ToRootRelativePoint(anchorFrame, anchorPosition)
        });
    }

    private static bool TryResolveSupportContacts(
        AnimationClip clip,
        Animator sourceAnimator,
        List<SampleFrame> frames,
        Vector3[] rootPositions,
        float[][] muscles,
        MotionGenPostProcessSettings settings,
        List<MotionGenContactWindow> contactWindows,
        out Vector3[] finalRootPositions,
        out Quaternion[] finalRootRotations,
        out float[][] finalMuscles,
        out string error)
    {
        error = null;
        finalRootPositions = rootPositions
            .Select(position => position)
            .ToArray();
        finalRootRotations = frames.Select(frame => frame.rootCurveRotation).ToArray();
        finalMuscles = muscles.Select(values => (float[])values.Clone()).ToArray();

        if (!settings.enableContactLocking || contactWindows == null || contactWindows.Count == 0)
            return true;

        var resolvedContacts = BuildResolvedContacts(frames, contactWindows);
        if (resolvedContacts.Count == 0)
            return true;

        // ── Phase 1: Stride-constrained root XZ warping ──────────────
        // Only foot contacts drive root trajectory correction;
        // hand contacts are handled by IK alone.
        var footContacts = resolvedContacts
            .Where(contact => contact.window.limb == MotionGenContactLimb.LeftFoot
                || contact.window.limb == MotionGenContactLimb.RightFoot)
            .ToList();

        if (footContacts.Count > 0)
        {
            var waypoints = BuildStrideWaypoints(frames, footContacts);
            if (waypoints.Count > 0)
                finalRootPositions = WarpRootToStrides(finalRootPositions, waypoints, frames.Count);
        }

        // ── Phase 1b: Re-resolve anchors using warped root positions ───
        // The original anchor resolution used the un-warped root. Now that
        // the root has been shifted in XZ, root-relative anchors need
        // recalculating so the IK targets match the warped skeleton.
        foreach (var contact in resolvedContacts)
        {
            if (contact.window == null || !contact.window.anchorIsRootRelative)
                continue;

            var startFrame = frames[contact.startFrameIndex];
            var rootDelta = finalRootPositions[contact.startFrameIndex] - startFrame.rootCurvePosition;
            var warpedRootWorldPos = startFrame.sampledRootWorldPosition + rootDelta;
            contact.worldAnchorPosition = warpedRootWorldPos
                + (startFrame.sampledRootWorldRotation * contact.window.anchorLocalPosition);
        }

        // ── Phase 2: Pose skeleton, correct root Y, IK solve ─────────
        if (!TryCreateClone(sourceAnimator, out var cloneRoot, out var cloneAnimator, out error))
            return false;

        HumanPoseHandler handler = null;
        var usedAnimationMode = false;
        try
        {
            if (!AnimationMode.InAnimationMode())
            {
                AnimationMode.StartAnimationMode();
                usedAnimationMode = true;
            }

            handler = new HumanPoseHandler(cloneAnimator.avatar, cloneAnimator.transform);
            var pose = new HumanPose();
            var transitionBlendDuration = Mathf.Clamp(settings.contactMinDuration * 0.5f, 0.04f, 0.12f);

            // Measure limb lengths from one reference pose.
            AnimationMode.BeginSampling();
            AnimationMode.SampleAnimationClip(cloneRoot, clip, frames[0].time);
            AnimationMode.EndSampling();

            var limbLengths = new Dictionary<MotionGenContactLimb, float>();
            foreach (var limb in AllLimbs)
                limbLengths[limb] = EstimateLimbLength(cloneAnimator, limb);

            // Pre-compute maximum allowed root Y drop.
            var maxLegLength = 0f;
            foreach (var fl in FootLimbs)
                if (limbLengths.TryGetValue(fl, out var ll))
                    maxLegLength = Mathf.Max(maxLegLength, ll);
            var maxRootYDrop = maxLegLength * settings.maxRootYDropFraction;

            // First pass: compute raw per-frame root Y drops needed,
            // then spread them over a wider window for smoother results.
            var rawRootYDrops = new float[frames.Count];

            for (var index = 0; index < frames.Count; index++)
            {
                AnimationMode.BeginSampling();
                AnimationMode.SampleAnimationClip(cloneRoot, clip, frames[index].time);
                AnimationMode.EndSampling();

                handler.GetHumanPose(ref pose);
                var muscleCount = Mathf.Min(pose.muscles.Length, finalMuscles[index].Length);
                Array.Copy(finalMuscles[index], pose.muscles, muscleCount);
                handler.SetHumanPose(ref pose);

                var targetRootPosition = finalRootPositions[index];
                var rootDelta = targetRootPosition - frames[index].rootCurvePosition;
                cloneRoot.transform.position = frames[index].sampledRootWorldPosition + rootDelta;

                var activeContacts = resolvedContacts
                    .Where(contact => contact.window != null
                        && contact.window.enabled
                        && index >= contact.startFrameIndex
                        && index <= contact.endFrameIndex)
                    .ToList();

                // Calculate root Y drop needed for this frame.
                if (activeContacts.Count > 0)
                {
                    var frameMaxYDrop = 0f;
                    foreach (var contact in activeContacts)
                    {
                        if (contact.window.limb != MotionGenContactLimb.LeftFoot
                            && contact.window.limb != MotionGenContactLimb.RightFoot)
                            continue;

                        var twoBoneChain = GetTwoBoneChain(cloneAnimator, contact.window.limb);
                        if (twoBoneChain == null || twoBoneChain.Length < 3)
                            continue;

                        var hipJoint = twoBoneChain[0];
                        var legLength = limbLengths.TryGetValue(contact.window.limb, out var ll) ? ll : 0.85f;
                        var maxReach = legLength * 0.98f;
                        var hipToAnchor = Vector3.Distance(hipJoint.position, contact.worldAnchorPosition);

                        if (hipToAnchor <= maxReach)
                            continue;

                        var hipAboveAnchor = hipJoint.position.y - contact.worldAnchorPosition.y;
                        if (hipAboveAnchor <= 0f)
                            continue;

                        var horizontalDist = new Vector2(
                            hipJoint.position.x - contact.worldAnchorPosition.x,
                            hipJoint.position.z - contact.worldAnchorPosition.z).magnitude;
                        var verticalReach = Mathf.Sqrt(Mathf.Max(0f, maxReach * maxReach - horizontalDist * horizontalDist));
                        var excessY = hipAboveAnchor - verticalReach;
                        if (excessY > 0f)
                            frameMaxYDrop = Mathf.Max(frameMaxYDrop, excessY);
                    }

                    rawRootYDrops[index] = Mathf.Min(frameMaxYDrop, maxRootYDrop);
                }
            }

            // Spread root Y drops across a wider window for natural hip movement.
            var spreadWindow = Mathf.Max(2, Mathf.RoundToInt(frames.Count * 0.04f));
            var spreadDrops = SmoothFloats(rawRootYDrops, spreadWindow, 0.7f, settings.useGaussianSmoothing);

            // Second pass: apply root Y drops, solve IK, orient feet, capture muscles.
            for (var index = 0; index < frames.Count; index++)
            {
                AnimationMode.BeginSampling();
                AnimationMode.SampleAnimationClip(cloneRoot, clip, frames[index].time);
                AnimationMode.EndSampling();

                handler.GetHumanPose(ref pose);
                var muscleCount = Mathf.Min(pose.muscles.Length, finalMuscles[index].Length);
                Array.Copy(finalMuscles[index], pose.muscles, muscleCount);
                handler.SetHumanPose(ref pose);

                var targetRootPosition = finalRootPositions[index];

                // Apply spread root Y correction.
                if (spreadDrops[index] > 0.001f)
                {
                    var contactWeight = 0f;
                    var activeForDrop = resolvedContacts
                        .Where(c => c.window != null && c.window.enabled
                            && index >= c.startFrameIndex && index <= c.endFrameIndex)
                        .ToList();
                    foreach (var contact in activeForDrop)
                        contactWeight = Mathf.Max(contactWeight,
                            CalculateContactBlendWeight(contact.window, frames[index].time, transitionBlendDuration));

                    targetRootPosition.y -= spreadDrops[index] * contactWeight;
                    finalRootPositions[index] = targetRootPosition;
                }

                var rootDelta = targetRootPosition - frames[index].rootCurvePosition;
                cloneRoot.transform.position = frames[index].sampledRootWorldPosition + rootDelta;

                var activeContacts = resolvedContacts
                    .Where(contact => contact.window != null
                        && contact.window.enabled
                        && index >= contact.startFrameIndex
                        && index <= contact.endFrameIndex)
                    .ToList();

                // IK solve per contact.
                if (activeContacts.Count > 0)
                {
                    // Pre-compute per-contact data that must remain stable across iterations.
                    var contactData = new Dictionary<ResolvedContact, (Transform[] twoBoneChain, Vector3 ankleTarget, Vector3 poleTarget, float contactWeight, float legLength)>();
                    foreach (var contact in activeContacts)
                    {
                        var contactWeight = CalculateContactBlendWeight(
                            contact.window, frames[index].time, transitionBlendDuration);
                        var legLength = limbLengths.TryGetValue(contact.window.limb, out var l) ? l : 0.85f;
                        var isFoot = contact.window.limb == MotionGenContactLimb.LeftFoot
                            || contact.window.limb == MotionGenContactLimb.RightFoot;

                        if (isFoot)
                        {
                            var twoBoneChain = GetTwoBoneChain(cloneAnimator, contact.window.limb);
                            if (twoBoneChain != null && twoBoneChain.Length == 3)
                            {
                                // Compute ankle target from toe anchor: offset by the current ankle-to-toe vector.
                                // The anchor is where the toe should be; the IK solver targets the ankle.
                                var ankle = twoBoneChain[2];
                                var toe = GetLimbEffector(cloneAnimator, contact.window.limb);
                                var ankleToToeOffset = (toe != null && toe != ankle)
                                    ? toe.position - ankle.position
                                    : Vector3.zero;
                                var ankleTarget = contact.worldAnchorPosition - ankleToToeOffset;

                                // Compute pole vector ONCE from the pre-IK pose so it stays stable.
                                var kneePos = twoBoneChain[1].position;
                                var hipPos = twoBoneChain[0].position;
                                var anklePos = twoBoneChain[2].position;
                                var limbAxis = (anklePos - hipPos).normalized;
                                var kneeDir = (kneePos - hipPos) - Vector3.Dot(kneePos - hipPos, limbAxis) * limbAxis;
                                if (kneeDir.sqrMagnitude < 0.0001f)
                                    kneeDir = cloneAnimator.transform.forward;
                                var poleTarget = hipPos + limbAxis * 0.5f + kneeDir.normalized * 0.5f;

                                contactData[contact] = (twoBoneChain, ankleTarget, poleTarget, contactWeight, legLength);
                            }
                        }
                        else
                        {
                            contactData[contact] = (null, Vector3.zero, Vector3.zero, contactWeight, legLength);
                        }
                    }

                    for (var iteration = 0; iteration < settings.ikIterations; iteration++)
                    {
                        foreach (var contact in activeContacts)
                        {
                            if (!contactData.TryGetValue(contact, out var data))
                                continue;

                            var isFoot = contact.window.limb == MotionGenContactLimb.LeftFoot
                                || contact.window.limb == MotionGenContactLimb.RightFoot;

                            if (isFoot)
                            {
                                // Two-bone IK for legs: hip→knee→ankle.
                                // Target is the ankle position, NOT the toe anchor directly.
                                if (data.twoBoneChain != null && data.twoBoneChain.Length == 3)
                                {
                                    SolveTwoBoneIK(data.twoBoneChain[0], data.twoBoneChain[1], data.twoBoneChain[2],
                                        data.ankleTarget, data.poleTarget, data.contactWeight);
                                }
                            }
                            else
                            {
                                // CCD IK for arms.
                                SolveLimbCCD(cloneAnimator, contact.window.limb,
                                    contact.worldAnchorPosition, data.contactWeight, data.legLength);
                            }
                        }
                    }

                    // Orient feet AFTER all IK iterations are complete (not inside the loop).
                    foreach (var contact in activeContacts)
                    {
                        var isFoot = contact.window.limb == MotionGenContactLimb.LeftFoot
                            || contact.window.limb == MotionGenContactLimb.RightFoot;
                        if (!isFoot || !contactData.TryGetValue(contact, out var data))
                            continue;

                        OrientFootForContact(cloneAnimator, contact.window.limb,
                            contact.worldAnchorPosition, settings.groundPlaneY, data.contactWeight);
                    }

                    // Ground plane clamping for foot contacts within this frame.
                    foreach (var contact in activeContacts)
                    {
                        var isFoot = contact.window.limb == MotionGenContactLimb.LeftFoot
                            || contact.window.limb == MotionGenContactLimb.RightFoot;
                        if (!isFoot)
                            continue;

                        var toe = GetLimbEffector(cloneAnimator, contact.window.limb);
                        if (toe == null)
                            continue;

                        var toeY = toe.position.y;
                        if (toeY < settings.groundPlaneY)
                        {
                            var penetration = settings.groundPlaneY - toeY;
                            targetRootPosition.y += penetration;
                            finalRootPositions[index] = targetRootPosition;
                            rootDelta = targetRootPosition - frames[index].rootCurvePosition;
                            cloneRoot.transform.position = frames[index].sampledRootWorldPosition + rootDelta;
                        }
                    }
                }

                // Capture the solved muscles.
                handler.GetHumanPose(ref pose);
                finalMuscles[index] = (float[])pose.muscles.Clone();
            }

            // ── Phase 3: Selective root Y smoothing ──────────────────
            // Smooth root Y but preserve IK-corrected values during contacts.
            var rootYValues = finalRootPositions.Select(position => position.y).ToArray();
            var smoothedY = SmoothRootYSelective(rootYValues, 2, 0.35f, resolvedContacts, settings.useGaussianSmoothing);
            for (var i = 0; i < finalRootPositions.Length; i++)
                finalRootPositions[i] = new Vector3(finalRootPositions[i].x, smoothedY[i], finalRootPositions[i].z);

            // ── Phase 4: Ground penetration enforcement ──────────────
            // Final safety pass: for any frame where a foot bone is below
            // the ground plane, raise the root Y to compensate.
            if (settings.enableGroundEnforcement)
            {
                // Re-sample with corrected root to check foot positions.
                for (var index = 0; index < frames.Count; index++)
                {
                    AnimationMode.BeginSampling();
                    AnimationMode.SampleAnimationClip(cloneRoot, clip, frames[index].time);
                    AnimationMode.EndSampling();

                    handler.GetHumanPose(ref pose);
                    var muscleCount = Mathf.Min(pose.muscles.Length, finalMuscles[index].Length);
                    Array.Copy(finalMuscles[index], pose.muscles, muscleCount);
                    handler.SetHumanPose(ref pose);

                    var rootDelta = finalRootPositions[index] - frames[index].rootCurvePosition;
                    cloneRoot.transform.position = frames[index].sampledRootWorldPosition + rootDelta;

                    var worstPenetration = 0f;
                    foreach (var fl in FootLimbs)
                    {
                        var toe = GetLimbEffector(cloneAnimator, fl);
                        if (toe == null)
                            continue;
                        var pen = settings.groundPlaneY - toe.position.y;
                        if (pen > worstPenetration)
                            worstPenetration = pen;

                        var ankle = GetFootAnkleBone(cloneAnimator, fl);
                        if (ankle != null)
                        {
                            pen = settings.groundPlaneY - ankle.position.y;
                            if (pen > worstPenetration)
                                worstPenetration = pen;
                        }
                    }

                    if (worstPenetration > 0.001f)
                    {
                        finalRootPositions[index] = new Vector3(
                            finalRootPositions[index].x,
                            finalRootPositions[index].y + worstPenetration,
                            finalRootPositions[index].z);
                    }
                }
            }

            return true;
        }
        catch (Exception ex)
        {
            error = $"Post-processing solve failed: {ex.Message}";
            return false;
        }
        finally
        {
            handler?.Dispose();
            if (usedAnimationMode && AnimationMode.InAnimationMode())
                AnimationMode.StopAnimationMode();
            if (cloneRoot != null)
                UnityEngine.Object.DestroyImmediate(cloneRoot);
        }
    }

    /// <summary>
    /// Analytical two-bone IK for leg chains (hip→knee→ankle). Computes exact
    /// rotations for hip and knee joints given a target ankle position and a
    /// pole vector (knee-forward direction from the original pose).
    /// </summary>
    private static void SolveTwoBoneIK(
        Transform upperLeg,
        Transform lowerLeg,
        Transform foot,
        Vector3 target,
        Vector3 poleTarget,
        float weight)
    {
        if (upperLeg == null || lowerLeg == null || foot == null)
            return;

        var clampedWeight = Mathf.Clamp01(weight);
        if (clampedWeight <= 0.0001f)
            return;

        var a = upperLeg.position;
        var b = lowerLeg.position;
        var c = foot.position;

        var lab = Vector3.Distance(a, b);
        var lcb = Vector3.Distance(b, c);
        var totalLength = lab + lcb;
        if (totalLength < 0.001f)
            return;

        var weightedTarget = Vector3.Lerp(c, target, clampedWeight);
        var lat = Mathf.Min(Vector3.Distance(a, weightedTarget), totalLength * 0.9999f);
        if (lat < 0.001f)
            return;

        // Solve triangle a-b-c for the knee (b) angle using the law of cosines.
        // angle at b (the knee joint):
        var cosAngleB = Mathf.Clamp((lab * lab + lcb * lcb - lat * lat) / (2f * lab * lcb), -1f, 1f);
        var angleB = Mathf.Acos(cosAngleB);

        // angle at a (the hip joint):
        var cosAngleA = Mathf.Clamp((lat * lat + lab * lab - lcb * lcb) / (2f * lat * lab), -1f, 1f);
        var angleA = Mathf.Acos(cosAngleA);

        // Current angles from the existing pose.
        var currentAC = (c - a).normalized;
        var currentAB = (b - a).normalized;
        var currentBA = (a - b).normalized;
        var currentBC = (c - b).normalized;

        var currentAngleA = Mathf.Acos(Mathf.Clamp(Vector3.Dot(currentAC, currentAB), -1f, 1f));
        var currentAngleB = Mathf.Acos(Mathf.Clamp(Vector3.Dot(currentBA, currentBC), -1f, 1f));

        // Compute rotation axes and delta angles.
        // Knee rotation (around the knee's local bend axis).
        var kneeAxis = Vector3.Cross(currentBA, currentBC);
        if (kneeAxis.sqrMagnitude < 0.00001f)
        {
            // Limb is nearly straight — use the character's right axis as a stable fallback
            // (knees bend around the lateral axis).
            kneeAxis = Vector3.Cross(currentAC, Vector3.forward);
            if (kneeAxis.sqrMagnitude < 0.00001f)
                kneeAxis = Vector3.Cross(currentAC, Vector3.up);
        }
        kneeAxis.Normalize();

        var kneeDelta = angleB - currentAngleB;
        lowerLeg.rotation = Quaternion.AngleAxis(kneeDelta * Mathf.Rad2Deg * clampedWeight, kneeAxis) * lowerLeg.rotation;

        // Recalculate foot position after knee adjustment.
        var newC = foot.position;
        var newAC = (newC - a).normalized;
        var desiredAC = (weightedTarget - a).normalized;

        // Hip rotation: swing from current foot direction to target direction.
        if (Vector3.Cross(newAC, desiredAC).sqrMagnitude > 0.00001f || Vector3.Dot(newAC, desiredAC) < 0.999f)
        {
            var hipSwing = Quaternion.FromToRotation(newAC, desiredAC);
            hipSwing = Quaternion.Slerp(Quaternion.identity, hipSwing, clampedWeight);
            upperLeg.rotation = hipSwing * upperLeg.rotation;
        }

        // Pole vector correction: twist the hip so the knee points toward the pole target.
        var finalC = foot.position;
        var finalB = lowerLeg.position;
        var limbDir = (finalC - a).normalized;
        var currentPoleDir = (finalB - a) - Vector3.Dot(finalB - a, limbDir) * limbDir;
        var desiredPoleDir = (poleTarget - a) - Vector3.Dot(poleTarget - a, limbDir) * limbDir;

        if (currentPoleDir.sqrMagnitude > 0.00001f && desiredPoleDir.sqrMagnitude > 0.00001f)
        {
            var poleTwist = Quaternion.FromToRotation(currentPoleDir.normalized, desiredPoleDir.normalized);
            poleTwist = Quaternion.Slerp(Quaternion.identity, poleTwist, clampedWeight * 0.6f);
            upperLeg.rotation = poleTwist * upperLeg.rotation;
        }
    }

    /// <summary>
    /// Gently orients the foot bone so the sole aligns with the ground plane
    /// during contact. Uses the character's forward direction as a stable
    /// reference rather than the ankle→anchor vector (which can be degenerate).
    /// </summary>
    private static void OrientFootForContact(
        Animator animator,
        MotionGenContactLimb limb,
        Vector3 anchorPosition,
        float groundY,
        float weight)
    {
        var ankle = GetFootAnkleBone(animator, limb);
        if (ankle == null)
            return;

        var clampedWeight = Mathf.Clamp01(weight);
        if (clampedWeight <= 0.0001f)
            return;

        // Use the character's forward direction as a stable foot-forward reference.
        // Deriving forward from ankle→anchor is unreliable when they're nearly coincident.
        var charForward = animator.transform.forward;
        charForward.y = 0f;
        if (charForward.sqrMagnitude < 0.0001f)
            charForward = Vector3.forward;
        charForward.Normalize();

        // Ground-aligned rotation: foot forward on the XZ plane, up = world up.
        var desiredRotation = Quaternion.LookRotation(charForward, Vector3.up);

        // Blend gently — 0.4 weight factor to avoid overriding the IK solution.
        // The foot doesn't need to be perfectly flat; a slight tilt is natural.
        ankle.rotation = Quaternion.Slerp(ankle.rotation, desiredRotation, clampedWeight * 0.4f);
    }

    /// <summary>
    /// CCD IK for arm chains (shoulder→upper arm→forearm→hand).
    /// Multi-pass backward iteration with dampened rotations.
    /// </summary>
    private static void SolveLimbCCD(Animator animator, MotionGenContactLimb limb, Vector3 target, float weight, float limbLength = 0f)
    {
        var chain = GetLimbChain(animator, limb);
        var effector = GetLimbEffector(animator, limb);
        if (chain == null || chain.Length < 2 || effector == null || chain.Any(transform => transform == null))
            return;

        var clampedWeight = Mathf.Clamp01(weight);
        if (clampedWeight <= 0.0001f)
            return;

        var chainRoot = chain[0];
        if (limbLength > 0.001f)
        {
            var maxReach = limbLength * 0.995f;
            var toTarget = target - chainRoot.position;
            if (toTarget.magnitude > maxReach)
                target = chainRoot.position + toTarget.normalized * maxReach;
        }

        for (var pass = 0; pass < 6; pass++)
        {
            var weightedTarget = Vector3.Lerp(effector.position, target, clampedWeight);

            for (var jointIndex = chain.Length - 2; jointIndex >= 0; jointIndex--)
            {
                var joint = chain[jointIndex];
                var toEffector = effector.position - joint.position;
                var toTarget = weightedTarget - joint.position;
                if (toEffector.sqrMagnitude <= 0.000001f || toTarget.sqrMagnitude <= 0.000001f)
                    continue;

                var deltaRotation = Quaternion.FromToRotation(toEffector, toTarget);
                joint.rotation = Quaternion.Slerp(Quaternion.identity, deltaRotation, 0.85f) * joint.rotation;
            }
        }
    }

    private static Transform[] GetLimbChain(Animator animator, MotionGenContactLimb limb)
    {
        return limb switch
        {
            MotionGenContactLimb.LeftFoot => CompactTransforms(
                animator.GetBoneTransform(HumanBodyBones.LeftUpperLeg),
                animator.GetBoneTransform(HumanBodyBones.LeftLowerLeg),
                animator.GetBoneTransform(HumanBodyBones.LeftFoot),
                animator.GetBoneTransform(HumanBodyBones.LeftToes)),
            MotionGenContactLimb.RightFoot => CompactTransforms(
                animator.GetBoneTransform(HumanBodyBones.RightUpperLeg),
                animator.GetBoneTransform(HumanBodyBones.RightLowerLeg),
                animator.GetBoneTransform(HumanBodyBones.RightFoot),
                animator.GetBoneTransform(HumanBodyBones.RightToes)),
            MotionGenContactLimb.LeftHand => CompactTransforms(
                animator.GetBoneTransform(HumanBodyBones.LeftShoulder),
                animator.GetBoneTransform(HumanBodyBones.LeftUpperArm),
                animator.GetBoneTransform(HumanBodyBones.LeftLowerArm),
                animator.GetBoneTransform(HumanBodyBones.LeftHand)),
            MotionGenContactLimb.RightHand => CompactTransforms(
                animator.GetBoneTransform(HumanBodyBones.RightShoulder),
                animator.GetBoneTransform(HumanBodyBones.RightUpperArm),
                animator.GetBoneTransform(HumanBodyBones.RightLowerArm),
                animator.GetBoneTransform(HumanBodyBones.RightHand)),
            _ => null
        };
    }

    /// <summary>
    /// Returns the two-bone IK chain for a foot limb: [upperLeg, lowerLeg, foot(ankle)].
    /// This excludes the toe so the analytical two-bone solver targets the ankle joint.
    /// </summary>
    private static Transform[] GetTwoBoneChain(Animator animator, MotionGenContactLimb limb)
    {
        return limb switch
        {
            MotionGenContactLimb.LeftFoot => CompactTransforms(
                animator.GetBoneTransform(HumanBodyBones.LeftUpperLeg),
                animator.GetBoneTransform(HumanBodyBones.LeftLowerLeg),
                animator.GetBoneTransform(HumanBodyBones.LeftFoot)),
            MotionGenContactLimb.RightFoot => CompactTransforms(
                animator.GetBoneTransform(HumanBodyBones.RightUpperLeg),
                animator.GetBoneTransform(HumanBodyBones.RightLowerLeg),
                animator.GetBoneTransform(HumanBodyBones.RightFoot)),
            _ => null
        };
    }

    private static Transform[] CompactTransforms(params Transform[] transforms)
    {
        return transforms
            .Where(transform => transform != null)
            .Distinct()
            .ToArray();
    }

    private static bool TrySampleFrames(AnimationClip clip, Animator sourceAnimator, out List<SampleFrame> frames, out string error)
    {
        frames = new List<SampleFrame>();
        error = null;

        if (clip == null || sourceAnimator == null)
        {
            error = "A clip and selected humanoid animator are required for sampling.";
            return false;
        }

        if (!TryCreateClone(sourceAnimator, out var cloneRoot, out var cloneAnimator, out error))
            return false;

        var times = BuildSampleTimes(clip);
        HumanPoseHandler handler = null;
        var pose = new HumanPose();
        var usedAnimationMode = false;

        try
        {
            if (!AnimationMode.InAnimationMode())
            {
                AnimationMode.StartAnimationMode();
                usedAnimationMode = true;
            }

            handler = new HumanPoseHandler(cloneAnimator.avatar, cloneAnimator.transform);
            for (var index = 0; index < times.Count; index++)
            {
                AnimationMode.BeginSampling();
                AnimationMode.SampleAnimationClip(cloneRoot, clip, times[index]);
                AnimationMode.EndSampling();

                handler.GetHumanPose(ref pose);

                var frame = new SampleFrame
                {
                    time = times[index],
                    muscles = (float[])pose.muscles.Clone(),
                    rootCurvePosition = ReadRootCurvePosition(clip, times[index]),
                    rootCurveRotation = ReadRootCurveRotation(clip, times[index]),
                    sampledRootWorldPosition = cloneRoot.transform.position,
                    sampledRootWorldRotation = cloneRoot.transform.rotation
                };

                foreach (var limb in AllLimbs)
                {
                    var effector = GetLimbEffector(cloneAnimator, limb);
                    if (effector != null)
                        frame.effectors[limb] = effector.position;
                }

                frames.Add(frame);
            }

            return true;
        }
        catch (Exception ex)
        {
            error = $"Frame sampling failed: {ex.Message}";
            return false;
        }
        finally
        {
            handler?.Dispose();
            if (usedAnimationMode && AnimationMode.InAnimationMode())
                AnimationMode.StopAnimationMode();
            if (cloneRoot != null)
                UnityEngine.Object.DestroyImmediate(cloneRoot);
        }
    }

    private static Transform GetLimbEffector(Animator animator, MotionGenContactLimb limb)
    {
        return limb switch
        {
            // Use toe bones for feet — these are the actual ground-contact points.
            MotionGenContactLimb.LeftFoot => animator.GetBoneTransform(HumanBodyBones.LeftToes)
                ?? animator.GetBoneTransform(HumanBodyBones.LeftFoot),
            MotionGenContactLimb.RightFoot => animator.GetBoneTransform(HumanBodyBones.RightToes)
                ?? animator.GetBoneTransform(HumanBodyBones.RightFoot),
            MotionGenContactLimb.LeftHand => animator.GetBoneTransform(HumanBodyBones.LeftHand),
            MotionGenContactLimb.RightHand => animator.GetBoneTransform(HumanBodyBones.RightHand),
            _ => null
        };
    }

    /// <summary>
    /// Returns the ankle bone for foot limbs — used as the IK target for
    /// two-bone IK (hip→knee→ankle), after which the foot is oriented to
    /// plant the toe at the contact anchor.
    /// </summary>
    private static Transform GetFootAnkleBone(Animator animator, MotionGenContactLimb limb)
    {
        return limb switch
        {
            MotionGenContactLimb.LeftFoot => animator.GetBoneTransform(HumanBodyBones.LeftFoot),
            MotionGenContactLimb.RightFoot => animator.GetBoneTransform(HumanBodyBones.RightFoot),
            _ => null
        };
    }

    private static bool TryGetLimbEffectorPosition(Animator animator, MotionGenContactLimb limb, out Vector3 position)
    {
        var effector = GetLimbEffector(animator, limb);
        if (effector == null)
        {
            position = Vector3.zero;
            return false;
        }

        position = effector.position;
        return true;
    }

    private static int FindClosestFrameIndex(List<SampleFrame> frames, float time)
    {
        if (frames == null || frames.Count == 0)
            return -1;

        var bestIndex = 0;
        var bestDistance = Mathf.Abs(frames[0].time - time);
        for (var index = 1; index < frames.Count; index++)
        {
            var distance = Mathf.Abs(frames[index].time - time);
            if (distance >= bestDistance)
                continue;

            bestDistance = distance;
            bestIndex = index;
        }

        return bestIndex;
    }

    private static bool TryCreateClone(Animator sourceAnimator, out GameObject cloneRoot, out Animator cloneAnimator, out string error)
    {
        cloneRoot = null;
        cloneAnimator = null;
        error = null;

        if (sourceAnimator == null || sourceAnimator.avatar == null || !sourceAnimator.isHuman)
        {
            error = "Select a valid humanoid animator before using post-processing.";
            return false;
        }

        cloneRoot = UnityEngine.Object.Instantiate(sourceAnimator.gameObject);
        cloneRoot.hideFlags = HideFlags.HideAndDontSave;
        cloneRoot.name = $"{sourceAnimator.gameObject.name}_MotionGenPostTemp";
        cloneAnimator = cloneRoot.GetComponent<Animator>();
        if (cloneAnimator == null || cloneAnimator.avatar == null || !cloneAnimator.isHuman)
        {
            if (cloneRoot != null)
                UnityEngine.Object.DestroyImmediate(cloneRoot);
            error = "The selected animator could not be cloned as a humanoid rig.";
            return false;
        }

        cloneAnimator.enabled = true;
        cloneAnimator.applyRootMotion = false;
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

    private static Vector3[] SmoothVectors(Vector3[] values, int window, float blend, bool useGaussian = true)
    {
        var smoothed = new Vector3[values.Length];
        var weights = useGaussian ? BuildGaussianWeights(window) : null;

        for (var index = 0; index < values.Length; index++)
        {
            var average = Vector3.zero;
            var totalWeight = 0f;
            for (var offset = -window; offset <= window; offset++)
            {
                var sampleIndex = Mathf.Clamp(index + offset, 0, values.Length - 1);
                var w = useGaussian ? weights[offset + window] : 1f;
                average += values[sampleIndex] * w;
                totalWeight += w;
            }

            average /= Mathf.Max(0.0001f, totalWeight);
            smoothed[index] = Vector3.Lerp(values[index], average, blend);
        }

        if (smoothed.Length > 0)
        {
            smoothed[0] = values[0];
            smoothed[smoothed.Length - 1] = values[values.Length - 1];
        }

        return smoothed;
    }

    private static float[] CalculateHorizontalSpeeds(Vector3[] positions, float deltaTime)
    {
        var speeds = new float[positions.Length];
        for (var index = 0; index < positions.Length; index++)
        {
            var previous = positions[Mathf.Max(0, index - 1)];
            var next = positions[Mathf.Min(positions.Length - 1, index + 1)];
            var previousXZ = new Vector2(previous.x, previous.z);
            var nextXZ = new Vector2(next.x, next.z);
            var divisor = Mathf.Max(0.0001f, deltaTime * (index == 0 || index == positions.Length - 1 ? 1f : 2f));
            speeds[index] = Vector2.Distance(previousXZ, nextXZ) / divisor;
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
        var localMins = new float[positions.Length];
        for (var index = 0; index < positions.Length; index++)
        {
            var minHeight = float.PositiveInfinity;
            for (var offset = -windowRadius; offset <= windowRadius; offset++)
            {
                var sampleIndex = Mathf.Clamp(index + offset, 0, positions.Length - 1);
                minHeight = Mathf.Min(minHeight, positions[sampleIndex].y);
            }

            localMins[index] = float.IsPositiveInfinity(minHeight) ? positions[index].y : minHeight;
        }

        return localMins;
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

        var t = rawIndex - lowerIndex;
        return Mathf.Lerp(ordered[lowerIndex], ordered[upperIndex], t);
    }

    private static float[][] SmoothMuscles(float[][] values, int window, float blend, bool useGaussian = true)
    {
        var smoothed = values.Select(frame => (float[])frame.Clone()).ToArray();
        if (values.Length == 0)
            return smoothed;

        var weights = useGaussian ? BuildGaussianWeights(window) : null;

        for (var muscle = 0; muscle < HumanTrait.MuscleCount; muscle++)
        {
            for (var frameIndex = 0; frameIndex < values.Length; frameIndex++)
            {
                var average = 0f;
                var totalWeight = 0f;
                for (var offset = -window; offset <= window; offset++)
                {
                    var sampleIndex = Mathf.Clamp(frameIndex + offset, 0, values.Length - 1);
                    var w = useGaussian ? weights[offset + window] : 1f;
                    average += values[sampleIndex][muscle] * w;
                    totalWeight += w;
                }

                average /= Mathf.Max(0.0001f, totalWeight);
                smoothed[frameIndex][muscle] = Mathf.Lerp(values[frameIndex][muscle], average, blend);
            }
        }

        return smoothed;
    }

    private static void WriteHumanoidCurves(
        AnimationClip clip,
        List<SampleFrame> frames,
        Vector3[] rootPositions,
        Quaternion[] rootRotations,
        float[][] muscles)
    {
        for (var muscle = 0; muscle < HumanTrait.MuscleCount; muscle++)
        {
            var curve = new AnimationCurve();
            for (var frame = 0; frame < frames.Count; frame++)
                curve.AddKey(new Keyframe(frames[frame].time, muscles[frame][muscle]));

            SetCurve(clip, HumanTrait.MuscleName[muscle], curve);
        }

        SetCurve(clip, "RootT.x", BuildCurve(frames, rootPositions.Select(value => value.x).ToArray()));
        SetCurve(clip, "RootT.y", BuildCurve(frames, rootPositions.Select(value => value.y).ToArray()));
        SetCurve(clip, "RootT.z", BuildCurve(frames, rootPositions.Select(value => value.z).ToArray()));
        SetCurve(clip, "RootQ.x", BuildCurve(frames, rootRotations.Select(value => value.x).ToArray()));
        SetCurve(clip, "RootQ.y", BuildCurve(frames, rootRotations.Select(value => value.y).ToArray()));
        SetCurve(clip, "RootQ.z", BuildCurve(frames, rootRotations.Select(value => value.z).ToArray()));
        SetCurve(clip, "RootQ.w", BuildCurve(frames, rootRotations.Select(value => value.w).ToArray()));
        clip.EnsureQuaternionContinuity();
    }

    private static AnimationCurve BuildCurve(List<SampleFrame> frames, float[] values)
    {
        var curve = new AnimationCurve();
        for (var frame = 0; frame < frames.Count; frame++)
            curve.AddKey(new Keyframe(frames[frame].time, values[frame]));
        return curve;
    }

    private static void SetCurve(AnimationClip clip, string propertyName, AnimationCurve curve)
    {
        AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve(string.Empty, typeof(Animator), propertyName), curve);
    }

    private static float EvaluateAnimatorFloatCurve(AnimationClip clip, string propertyName, float time)
    {
        var curve = AnimationUtility.GetEditorCurve(clip, EditorCurveBinding.FloatCurve(string.Empty, typeof(Animator), propertyName));
        return curve != null ? curve.Evaluate(time) : 0f;
    }

    private static Vector3 ReadRootCurvePosition(AnimationClip clip, float time)
    {
        return new Vector3(
            EvaluateAnimatorFloatCurve(clip, "RootT.x", time),
            EvaluateAnimatorFloatCurve(clip, "RootT.y", time),
            EvaluateAnimatorFloatCurve(clip, "RootT.z", time));
    }

    private static Quaternion ReadRootCurveRotation(AnimationClip clip, float time)
    {
        var rotation = new Quaternion(
            EvaluateAnimatorFloatCurve(clip, "RootQ.x", time),
            EvaluateAnimatorFloatCurve(clip, "RootQ.y", time),
            EvaluateAnimatorFloatCurve(clip, "RootQ.z", time),
            EvaluateAnimatorFloatCurve(clip, "RootQ.w", time));

        var magnitudeSquared = rotation.x * rotation.x
            + rotation.y * rotation.y
            + rotation.z * rotation.z
            + rotation.w * rotation.w;
        if (magnitudeSquared <= 0.000001f)
            return Quaternion.identity;

        return Quaternion.Normalize(rotation);
    }

    private static bool IsLimbEligible(MotionGenContactLimb limb, MotionGenPostProcessSettings settings)
    {
        return limb switch
        {
            MotionGenContactLimb.LeftFoot => settings.contactLockFeet,
            MotionGenContactLimb.RightFoot => settings.contactLockFeet,
            MotionGenContactLimb.LeftHand => settings.contactLockHands,
            MotionGenContactLimb.RightHand => settings.contactLockHands,
            _ => false
        };
    }

    private static float GetDeltaTime(List<SampleFrame> frames)
    {
        if (frames.Count < 2)
            return 1f / 30f;
        return Mathf.Max(0.0001f, frames[1].time - frames[0].time);
    }

    private static string EnsureDerivedClipAssetPath(string sourceClipAssetPath, string existingPath, string suffix)
    {
        if (!string.IsNullOrWhiteSpace(existingPath))
            return existingPath.Replace("\\", "/");

        var directory = Path.GetDirectoryName(sourceClipAssetPath)?.Replace("\\", "/") ?? "Assets";
        var fileName = Path.GetFileNameWithoutExtension(sourceClipAssetPath);
        return $"{directory}/{fileName}{suffix}.anim";
    }

    private static bool EnsureReferenceClip(string sourceClipAssetPath, string referenceClipAssetPath, long sourceTicks, out string error)
    {
        error = null;
        var sourceClip = AssetDatabase.LoadAssetAtPath<AnimationClip>(sourceClipAssetPath);
        if (sourceClip == null)
        {
            error = $"Unable to load source clip at {sourceClipAssetPath}.";
            return false;
        }

        var needsRefresh = AssetDatabase.LoadAssetAtPath<AnimationClip>(referenceClipAssetPath) == null;
        if (!needsRefresh)
        {
            var referenceTicks = GetAssetLastWriteTicks(referenceClipAssetPath);
            needsRefresh = referenceTicks < sourceTicks;
        }

        if (!needsRefresh)
            return true;

        return CopyClipAsset(sourceClipAssetPath, referenceClipAssetPath, overwrite: true, out error);
    }

    private static bool CopyClipAsset(string sourcePath, string targetPath, bool overwrite, out string error)
    {
        error = null;
        var sourceClip = AssetDatabase.LoadAssetAtPath<AnimationClip>(sourcePath);
        if (sourceClip == null)
        {
            error = $"Unable to load clip at {sourcePath}.";
            return false;
        }

        var existing = AssetDatabase.LoadAssetAtPath<AnimationClip>(targetPath);
        var clone = UnityEngine.Object.Instantiate(sourceClip);
        clone.name = Path.GetFileNameWithoutExtension(targetPath);

        if (existing != null)
        {
            if (!overwrite)
                return true;

            EditorUtility.CopySerialized(clone, existing);
            UnityEngine.Object.DestroyImmediate(clone);
            EditorUtility.SetDirty(existing);
            return true;
        }

        var directory = Path.GetDirectoryName(targetPath)?.Replace("\\", "/");
        if (!string.IsNullOrWhiteSpace(directory))
            EnsureAssetFolder(directory);

        AssetDatabase.CreateAsset(clone, targetPath);
        return true;
    }

    private static void EnsureAssetFolder(string assetFolder)
    {
        var normalized = assetFolder.Replace("\\", "/").TrimEnd('/');
        var parts = normalized.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 || !string.Equals(parts[0], "Assets", StringComparison.OrdinalIgnoreCase))
            return;

        var current = "Assets";
        for (var index = 1; index < parts.Length; index++)
        {
            var next = $"{current}/{parts[index]}";
            if (!AssetDatabase.IsValidFolder(next))
                AssetDatabase.CreateFolder(current, parts[index]);
            current = next;
        }
    }

    private static long GetAssetLastWriteTicks(string assetPath)
    {
        var fullPath = Path.GetFullPath(assetPath);
        return File.Exists(fullPath) ? File.GetLastWriteTimeUtc(fullPath).Ticks : 0L;
    }

    private static List<MotionGenContactWindow> CloneContactWindows(List<MotionGenContactWindow> contactWindows)
    {
        return contactWindows == null
            ? new List<MotionGenContactWindow>()
            : contactWindows
                .Where(window => window != null)
                .Select(window => new MotionGenContactWindow
                {
                    id = string.IsNullOrWhiteSpace(window.id) ? Guid.NewGuid().ToString("N") : window.id,
                    limb = window.limb,
                    startTime = window.startTime,
                    endTime = window.endTime,
                    enabled = window.enabled,
                    autoDetected = window.autoDetected,
                    anchorPosition = window.anchorPosition,
                    anchorIsRootRelative = window.anchorIsRootRelative,
                    anchorLocalPosition = window.anchorLocalPosition
                })
                .ToList();
    }

    private static void AssignDetectedAnchors(List<SampleFrame> frames, List<MotionGenContactWindow> contactWindows)
    {
        if (frames == null || frames.Count == 0 || contactWindows == null || contactWindows.Count == 0)
            return;

        foreach (var window in contactWindows.Where(window => window != null))
        {
            var startIndex = FindClosestFrameIndex(frames, window.startTime);
            if (startIndex < 0 || startIndex >= frames.Count)
                continue;

            var startFrame = frames[startIndex];
            var worldAnchor = window.anchorPosition;
            if (worldAnchor == Vector3.zero && startFrame.effectors.TryGetValue(window.limb, out var sampledAnchor))
                worldAnchor = sampledAnchor;

            window.anchorPosition = worldAnchor;
            window.anchorIsRootRelative = true;
            window.anchorLocalPosition = ToRootRelativePoint(startFrame, worldAnchor);
        }
    }

    private static List<ResolvedContact> BuildResolvedContacts(List<SampleFrame> frames, List<MotionGenContactWindow> contactWindows)
    {
        var resolved = new List<ResolvedContact>();
        if (frames == null || frames.Count == 0 || contactWindows == null || contactWindows.Count == 0)
            return resolved;

        foreach (var window in contactWindows.Where(window => window != null && window.enabled))
        {
            var startIndex = FindClosestFrameIndex(frames, window.startTime);
            var endIndex = FindClosestFrameIndex(frames, window.endTime);
            if (startIndex < 0 || endIndex < startIndex)
                continue;

            var startFrame = frames[startIndex];
            var worldAnchor = ResolveWorldAnchor(window, startFrame);
            resolved.Add(new ResolvedContact
            {
                window = window,
                startFrameIndex = startIndex,
                endFrameIndex = endIndex,
                worldAnchorPosition = worldAnchor
            });
        }

        return resolved;
    }

    private static Vector3 EvaluateEffectorPositionAtTime(List<SampleFrame> frames, MotionGenContactLimb limb, float time)
    {
        if (frames == null || frames.Count == 0)
            return Vector3.zero;

        if (time <= frames[0].time)
            return GetEffectorPosition(frames[0], limb);

        for (var index = 1; index < frames.Count; index++)
        {
            if (time > frames[index].time)
                continue;

            var previous = frames[index - 1];
            var next = frames[index];
            var duration = Mathf.Max(0.0001f, next.time - previous.time);
            var t = Mathf.Clamp01((time - previous.time) / duration);
            return Vector3.Lerp(GetEffectorPosition(previous, limb), GetEffectorPosition(next, limb), t);
        }

        return GetEffectorPosition(frames[frames.Count - 1], limb);
    }

    private static Vector3 GetEffectorPosition(SampleFrame frame, MotionGenContactLimb limb)
    {
        return frame != null && frame.effectors.TryGetValue(limb, out var position) ? position : Vector3.zero;
    }

    private static int FindStableAnchorFrameIndex(Vector3[] positions, int startIndex, int endIndex)
    {
        var clampedStart = Mathf.Max(0, startIndex);
        var clampedEnd = Mathf.Max(clampedStart, endIndex);
        var bestIndex = clampedStart;
        var bestScore = float.PositiveInfinity;

        for (var index = clampedStart; index <= clampedEnd; index++)
        {
            var previous = positions[Mathf.Max(clampedStart, index - 1)];
            var current = positions[index];
            var next = positions[Mathf.Min(clampedEnd, index + 1)];
            var velocityScore = (current - previous).sqrMagnitude + (next - current).sqrMagnitude;
            var stabilityScore = velocityScore + current.y * 0.05f;
            if (stabilityScore >= bestScore)
                continue;

            bestScore = stabilityScore;
            bestIndex = index;
        }

        return bestIndex;
    }

    private static Vector3 ToRootRelativePoint(SampleFrame frame, Vector3 worldPoint)
    {
        if (frame == null)
            return worldPoint;

        return Quaternion.Inverse(frame.sampledRootWorldRotation) * (worldPoint - frame.sampledRootWorldPosition);
    }

    private static Vector3 ResolveWorldAnchor(MotionGenContactWindow window, SampleFrame startFrame)
    {
        if (window == null)
            return Vector3.zero;

        if (!window.anchorIsRootRelative)
            return window.anchorPosition;

        if (startFrame == null)
            return window.anchorPosition;

        return startFrame.sampledRootWorldPosition + (startFrame.sampledRootWorldRotation * window.anchorLocalPosition);
    }

    /// <summary>
    /// Builds stride waypoints from resolved foot contacts. Each waypoint
    /// represents the mid-stance frame of a contact window together with the
    /// XZ offset the root must be shifted by so the foot naturally lands on
    /// the anchor without IK having to bridge a large gap.
    /// </summary>
    private static List<StrideWaypoint> BuildStrideWaypoints(
        List<SampleFrame> frames,
        List<ResolvedContact> footContacts)
    {
        var waypoints = new List<StrideWaypoint>();

        foreach (var contact in footContacts)
        {
            if (contact.window == null || !contact.window.enabled)
                continue;

            // Mid-stance: the middle frame of the contact window gives the
            // most representative snapshot of the intended foot placement.
            var midIndex = (contact.startFrameIndex + contact.endFrameIndex) / 2;
            midIndex = Mathf.Clamp(midIndex, 0, frames.Count - 1);

            var midFrame = frames[midIndex];
            if (!midFrame.effectors.TryGetValue(contact.window.limb, out var originalFootPos))
                continue;

            // The XZ error between where the foot currently is and where the
            // anchor says it should be. Shifting the root by this amount in
            // XZ shifts the foot by approximately the same amount (valid for
            // flat ground-plane locomotion). IK cleans up the residual.
            var xzOffset = new Vector3(
                contact.worldAnchorPosition.x - originalFootPos.x,
                0f,
                contact.worldAnchorPosition.z - originalFootPos.z);

            waypoints.Add(new StrideWaypoint
            {
                frameIndex = midIndex,
                rootXZOffset = xzOffset,
                contact = contact
            });
        }

        waypoints.Sort((a, b) => a.frameIndex.CompareTo(b.frameIndex));
        return waypoints;
    }

    /// <summary>
    /// Warps the root XZ trajectory by interpolating stride-waypoint offsets
    /// across the clip. Between waypoints the offset is linearly blended;
    /// before the first and after the last it fades to zero.
    /// </summary>
    private static Vector3[] WarpRootToStrides(
        Vector3[] rootPositions,
        List<StrideWaypoint> waypoints,
        int frameCount)
    {
        if (frameCount == 0 || waypoints.Count == 0)
            return rootPositions;

        var warped = new Vector3[frameCount];
        Array.Copy(rootPositions, warped, frameCount);

        var offsets = new Vector3[frameCount];

        if (waypoints.Count == 1)
        {
            var wp = waypoints[0];
            var halfWindow = Mathf.Max(1, (wp.contact.endFrameIndex - wp.contact.startFrameIndex) / 2);
            var fadeFrames = Mathf.Max(1, halfWindow * 3);

            for (var i = 0; i < frameCount; i++)
            {
                float weight;
                if (i >= wp.contact.startFrameIndex && i <= wp.contact.endFrameIndex)
                {
                    weight = 1f;
                }
                else
                {
                    var outsideDist = i < wp.contact.startFrameIndex
                        ? wp.contact.startFrameIndex - i
                        : i - wp.contact.endFrameIndex;
                    weight = Mathf.Clamp01(1f - (float)outsideDist / fadeFrames);
                }

                offsets[i] = wp.rootXZOffset * weight;
            }
        }
        else
        {
            for (var i = 0; i < frameCount; i++)
            {
                if (i <= waypoints[0].frameIndex)
                {
                    // Before first waypoint: fade in from zero.
                    var dist = waypoints[0].frameIndex - i;
                    var fadeRange = Mathf.Max(1, waypoints[0].frameIndex);
                    var weight = Mathf.Clamp01(1f - (float)dist / fadeRange);
                    offsets[i] = waypoints[0].rootXZOffset * weight;
                }
                else if (i >= waypoints[waypoints.Count - 1].frameIndex)
                {
                    // After last waypoint: fade out to zero.
                    var lastWp = waypoints[waypoints.Count - 1];
                    var dist = i - lastWp.frameIndex;
                    var remaining = Mathf.Max(1, frameCount - 1 - lastWp.frameIndex);
                    var weight = Mathf.Clamp01(1f - (float)dist / remaining);
                    offsets[i] = lastWp.rootXZOffset * weight;
                }
                else
                {
                    // Between waypoints: linearly interpolate offsets.
                    for (var w = 0; w < waypoints.Count - 1; w++)
                    {
                        if (i < waypoints[w].frameIndex || i > waypoints[w + 1].frameIndex)
                            continue;

                        var span = Mathf.Max(1, waypoints[w + 1].frameIndex - waypoints[w].frameIndex);
                        var t = (float)(i - waypoints[w].frameIndex) / span;
                        offsets[i] = Vector3.Lerp(waypoints[w].rootXZOffset, waypoints[w + 1].rootXZOffset, t);
                        break;
                    }
                }
            }
        }

        // Smooth the offset curve to avoid sharp transitions at waypoint boundaries.
        offsets = SmoothVectors(offsets, 3, 0.5f);

        for (var i = 0; i < frameCount; i++)
        {
            warped[i] = new Vector3(
                warped[i].x + offsets[i].x,
                warped[i].y,
                warped[i].z + offsets[i].z);
        }

        return warped;
    }

    /// <summary>
    /// Sums the bone-to-bone distances along a limb chain to estimate the
    /// maximum straight-line reach (hip→knee→ankle or shoulder→elbow→wrist).
    /// </summary>
    private static float EstimateLimbLength(Animator animator, MotionGenContactLimb limb)
    {
        var chain = GetLimbChain(animator, limb);
        if (chain == null || chain.Length < 2)
            return 0f;

        var totalLength = 0f;
        for (var i = 0; i < chain.Length - 1; i++)
            totalLength += Vector3.Distance(chain[i].position, chain[i + 1].position);

        return totalLength;
    }

    private static float[] SmoothFloats(float[] values, int window, float blend, bool useGaussian = true)
    {
        var smoothed = new float[values.Length];
        var weights = useGaussian ? BuildGaussianWeights(window) : null;

        for (var index = 0; index < values.Length; index++)
        {
            var average = 0f;
            var totalWeight = 0f;
            for (var offset = -window; offset <= window; offset++)
            {
                var sampleIndex = Mathf.Clamp(index + offset, 0, values.Length - 1);
                var w = useGaussian ? weights[offset + window] : 1f;
                average += values[sampleIndex] * w;
                totalWeight += w;
            }

            average /= Mathf.Max(0.0001f, totalWeight);
            smoothed[index] = Mathf.Lerp(values[index], average, blend);
        }

        if (smoothed.Length > 0)
        {
            smoothed[0] = values[0];
            smoothed[smoothed.Length - 1] = values[values.Length - 1];
        }

        return smoothed;
    }

    private static float[] BuildGaussianWeights(int window)
    {
        var size = 2 * window + 1;
        var weights = new float[size];
        var sigma = Mathf.Max(0.5f, window / 2f);
        for (var i = 0; i < size; i++)
        {
            var x = i - window;
            weights[i] = Mathf.Exp(-0.5f * (x * x) / (sigma * sigma));
        }
        return weights;
    }

    /// <summary>
    /// Smooths root Y values but masks out frames that are inside active
    /// contact windows so the deliberate root Y corrections from IK
    /// reachability are preserved.
    /// </summary>
    private static float[] SmoothRootYSelective(
        float[] rootYValues,
        int window,
        float blend,
        List<ResolvedContact> resolvedContacts,
        bool useGaussian)
    {
        var smoothed = SmoothFloats(rootYValues, window, blend, useGaussian);

        if (resolvedContacts == null || resolvedContacts.Count == 0)
            return smoothed;

        // Build a per-frame mask: 1.0 = fully inside contact, 0.0 = free.
        var contactMask = new float[rootYValues.Length];
        foreach (var contact in resolvedContacts)
        {
            if (contact.window == null || !contact.window.enabled)
                continue;
            if (contact.window.limb != MotionGenContactLimb.LeftFoot
                && contact.window.limb != MotionGenContactLimb.RightFoot)
                continue;

            for (var i = contact.startFrameIndex; i <= contact.endFrameIndex && i < contactMask.Length; i++)
                contactMask[i] = 1f;
        }

        // Blend: inside contacts keep the original (IK-corrected) value.
        for (var i = 0; i < rootYValues.Length; i++)
            smoothed[i] = Mathf.Lerp(smoothed[i], rootYValues[i], contactMask[i]);

        return smoothed;
    }

    private static float CalculateContactBlendWeight(MotionGenContactWindow window, float time, float transitionBlendDuration)
    {
        if (window == null || !window.enabled)
            return 0f;

        var duration = Mathf.Max(0.0001f, window.endTime - window.startTime);
        var blendDuration = Mathf.Min(duration * 0.5f, Mathf.Max(0.0001f, transitionBlendDuration));
        if (blendDuration <= 0.0001f)
            return time >= window.startTime && time <= window.endTime ? 1f : 0f;

        var enterWeight = Mathf.Clamp01((time - window.startTime) / blendDuration);
        var exitWeight = Mathf.Clamp01((window.endTime - time) / blendDuration);
        return Mathf.SmoothStep(0f, 1f, Mathf.Min(enterWeight, exitWeight));
    }
}
#endif
