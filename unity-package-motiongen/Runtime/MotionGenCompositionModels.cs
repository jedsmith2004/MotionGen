#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using Motion;
using UnityEngine;
namespace MotionGen;


public enum MotionCompositionSegmentKind
{
    Locomotion,
    Interaction,
    Idle
}

[Serializable]
public class MotionAnchorSnapshot
{
    public string anchorName;
    public Vector3 worldPosition;
    public Vector3 approachDirection = Vector3.forward;

    public static MotionAnchorSnapshot FromAnchor(MotionAnchor anchor)
    {
        if (anchor == null)
            return null;

        return new MotionAnchorSnapshot
        {
            anchorName = (anchor.anchorName ?? string.Empty).Trim(),
            worldPosition = anchor.transform.position,
            approachDirection = anchor.GetApproachDirectionWorld()
        };
    }
}

[Serializable]
public class MotionCompositionSegment
{
    public int id;
    public MotionCompositionSegmentKind type = MotionCompositionSegmentKind.Locomotion;
    public MotionModel model = MotionModel.T2MGpt;
    public string prompt = string.Empty;
    public float durationHintSeconds = 2.0f;
    public string anchorStart;
    public string anchorEnd;
    public string anchorStay;

    public string GetPrimaryAnchorName()
    {
        if (!string.IsNullOrWhiteSpace(anchorEnd))
            return anchorEnd;
        if (!string.IsNullOrWhiteSpace(anchorStay))
            return anchorStay;
        return anchorStart;
    }

    public bool HasTwoAnchorConstraint()
    {
        return !string.IsNullOrWhiteSpace(anchorStart) && !string.IsNullOrWhiteSpace(anchorEnd);
    }
}

[Serializable]
public class MotionCompositionCreatedAnchor
{
    public string name;
    public Vector3 position;
    public Vector3 approachDirection = Vector3.forward;
}

[Serializable]
public class MotionCompositionTransition
{
    public int afterSegmentId;
    public string prompt = "transition";
    public float durationHintSeconds = 0.6f;
}

[Serializable]
public class MotionCompositionPlan
{
    public string sequenceSummary = string.Empty;
    public string styleContext = string.Empty;
    public List<MotionCompositionSegment> segments = new List<MotionCompositionSegment>();
    public List<MotionCompositionTransition> transitions = new List<MotionCompositionTransition>();
    public List<MotionCompositionCreatedAnchor> createdAnchors = new List<MotionCompositionCreatedAnchor>();
}

public sealed class MotionCompositionValidationResult
{
    public readonly List<string> errors = new List<string>();
    public readonly List<string> warnings = new List<string>();

    public bool IsValid => errors.Count == 0;
}

public static class MotionCompositionPlanUtility
{
    public static MotionCompositionPlan CreateDefault(string prompt = null, MotionModel defaultModel = MotionModel.T2MGpt)
    {
        var plan = new MotionCompositionPlan();
        plan.segments.Add(new MotionCompositionSegment
        {
            id = 0,
            type = MotionCompositionSegmentKind.Locomotion,
            model = defaultModel,
            prompt = string.IsNullOrWhiteSpace(prompt) ? "walk forward" : prompt.Trim(),
            durationHintSeconds = 2.0f,
        });
        return plan;
    }

    public static MotionCompositionPlan Clone(MotionCompositionPlan source)
    {
        if (source == null)
            return CreateDefault();

        var json = JsonUtility.ToJson(source);
        var clone = JsonUtility.FromJson<MotionCompositionPlan>(json);
        return clone ?? CreateDefault();
    }

    public static void EnsureIds(MotionCompositionPlan plan)
    {
        if (plan == null)
            return;

        plan.segments ??= new List<MotionCompositionSegment>();
        plan.transitions ??= new List<MotionCompositionTransition>();
        plan.createdAnchors ??= new List<MotionCompositionCreatedAnchor>();

        for (var index = 0; index < plan.segments.Count; index++)
        {
            var segment = plan.segments[index] ?? new MotionCompositionSegment();
            plan.segments[index] = segment;
            segment.id = index;
            segment.prompt ??= string.Empty;
            segment.durationHintSeconds = Mathf.Clamp(segment.durationHintSeconds <= 0f ? 2.0f : segment.durationHintSeconds, 0.25f, 8.0f);
            segment.anchorStart = NormalizeAnchorName(segment.anchorStart);
            segment.anchorEnd = NormalizeAnchorName(segment.anchorEnd);
            segment.anchorStay = NormalizeAnchorName(segment.anchorStay);
        }

        RebuildTransitions(plan);
    }

    public static void RebuildTransitions(MotionCompositionPlan plan)
    {
        if (plan == null)
            return;

        plan.transitions ??= new List<MotionCompositionTransition>();
        var transitionById = plan.transitions
            .Where(entry => entry != null)
            .GroupBy(entry => entry.afterSegmentId)
            .ToDictionary(group => group.Key, group => group.First());

        var rebuilt = new List<MotionCompositionTransition>();
        for (var index = 0; index < plan.segments.Count - 1; index++)
        {
            var afterSegmentId = plan.segments[index].id;
            if (!transitionById.TryGetValue(afterSegmentId, out var transition))
            {
                transition = new MotionCompositionTransition
                {
                    afterSegmentId = afterSegmentId,
                    prompt = "transition",
                    durationHintSeconds = 0.6f,
                };
            }

            transition.afterSegmentId = afterSegmentId;
            transition.prompt ??= "transition";
            transition.durationHintSeconds = Mathf.Clamp(transition.durationHintSeconds <= 0f ? 0.6f : transition.durationHintSeconds, 0.0f, 1.5f);
            rebuilt.Add(transition);
        }

        plan.transitions = rebuilt;
    }

    public static MotionCompositionTransition GetOrCreateTransition(MotionCompositionPlan plan, int afterSegmentId)
    {
        if (plan == null)
            return null;

        plan.transitions ??= new List<MotionCompositionTransition>();
        var existing = plan.transitions.FirstOrDefault(entry => entry != null && entry.afterSegmentId == afterSegmentId);
        if (existing != null)
            return existing;

        existing = new MotionCompositionTransition
        {
            afterSegmentId = afterSegmentId,
            prompt = "transition",
            durationHintSeconds = 0.6f,
        };
        plan.transitions.Add(existing);
        RebuildTransitions(plan);
        return plan.transitions.FirstOrDefault(entry => entry.afterSegmentId == afterSegmentId);
    }

    public static MotionCompositionValidationResult Validate(MotionCompositionPlan plan, IReadOnlyDictionary<string, MotionAnchorSnapshot> anchors)
    {
        var result = new MotionCompositionValidationResult();
        if (plan == null)
        {
            result.errors.Add("The composition plan is missing.");
            return result;
        }

        // Merge scene anchors with plan-created anchors for validation
        var mergedAnchors = anchors != null
            ? new Dictionary<string, MotionAnchorSnapshot>(anchors, StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, MotionAnchorSnapshot>(StringComparer.OrdinalIgnoreCase);

        if (plan.createdAnchors != null)
        {
            foreach (var created in plan.createdAnchors)
            {
                if (created == null || string.IsNullOrWhiteSpace(created.name))
                    continue;
                if (!mergedAnchors.ContainsKey(created.name.Trim()))
                {
                    mergedAnchors[created.name.Trim()] = new MotionAnchorSnapshot
                    {
                        anchorName = created.name.Trim(),
                        worldPosition = created.position,
                        approachDirection = created.approachDirection,
                    };
                }
            }
        }

        EnsureIds(plan);
        if (plan.segments.Count == 0)
        {
            result.errors.Add("Add at least one segment before generating a composition.");
            return result;
        }

        for (var index = 0; index < plan.segments.Count; index++)
        {
            var segment = plan.segments[index];
            if (segment == null)
            {
                result.errors.Add($"Segment {index + 1} is missing.");
                continue;
            }

            if (string.IsNullOrWhiteSpace(segment.prompt))
                result.errors.Add($"Segment {index + 1} needs a prompt.");

            if (segment.durationHintSeconds < 0.25f || segment.durationHintSeconds > 8.0f)
                result.errors.Add($"Segment {index + 1} duration must stay within 0.25s and 8.0s.");

            ValidateAnchorReference(result, mergedAnchors, segment.anchorStart, $"Segment {index + 1} start anchor");
            ValidateAnchorReference(result, mergedAnchors, segment.anchorEnd, $"Segment {index + 1} end anchor");
            ValidateAnchorReference(result, mergedAnchors, segment.anchorStay, $"Segment {index + 1} stay anchor");

            if (segment.type != MotionCompositionSegmentKind.Locomotion && segment.HasTwoAnchorConstraint())
                result.warnings.Add($"Segment {index + 1} uses start and end anchors on a non-locomotion segment.");

            if (segment.type == MotionCompositionSegmentKind.Locomotion
                && string.IsNullOrWhiteSpace(segment.anchorStart)
                && string.IsNullOrWhiteSpace(segment.anchorEnd)
                && string.IsNullOrWhiteSpace(segment.anchorStay)
                && index == 0)
            {
                result.warnings.Add("The first locomotion segment has no anchor, so composition will begin at the origin.");
            }
        }

        if (plan.segments.Count > 6)
            result.warnings.Add("Long compositions will take noticeably longer to generate and import.");

        return result;
    }

    private static void ValidateAnchorReference(MotionCompositionValidationResult result, IReadOnlyDictionary<string, MotionAnchorSnapshot> anchors, string anchorName, string label)
    {
        if (string.IsNullOrWhiteSpace(anchorName))
            return;

        if (anchors == null || !anchors.ContainsKey(anchorName))
            result.errors.Add($"{label} '{anchorName}' does not exist in the active scene.");
    }

    private static string NormalizeAnchorName(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        var normalized = value.Trim();
        return normalized.ToUpperInvariant() switch
        {
            "NONE" => null,
            "NULL" => null,
            "NIL" => null,
            "N/A" => null,
            "NA" => null,
            "UNSET" => null,
            "NO ANCHOR" => null,
            _ => normalized,
        };
    }
}
#endif