#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Reflection;
using Motion;
using NUnit.Framework;
using MotionGen;
namespace MotionGen.Editor;


public class MotionGenLLMDecomposerTests
{
    private const BindingFlags StaticNonPublic = BindingFlags.Static | BindingFlags.NonPublic;

    private static MethodInfo GetMethod(string name)
    {
        return typeof(MotionGenLLMDecomposer).GetMethod(name, StaticNonPublic);
    }

    private static string InvokeBuildModelGuidanceText(IReadOnlyList<MotionModel> availableModels)
    {
        return (string)GetMethod("BuildModelGuidanceText").Invoke(null, new object[] { availableModels });
    }

    private static MotionModel InvokeConstrainToAvailableModels(
        MotionModel candidate,
        string bucketName,
        MotionModel defaultModel,
        IReadOnlyList<MotionModel> availableModels)
    {
        var bucketType = typeof(MotionGenLLMDecomposer).GetNestedType("MotionPlannerRoutingBucket", BindingFlags.NonPublic);
        var bucket = Enum.Parse(bucketType, bucketName);
        return (MotionModel)GetMethod("ConstrainToAvailableModels").Invoke(
            null,
            new object[] { candidate, bucket, defaultModel, availableModels });
    }

    private static string InvokeClassifyRoutingBucket(MotionCompositionSegmentKind segmentType, string prompt)
    {
        return GetMethod("ClassifyRoutingBucket").Invoke(null, new object[] { segmentType, prompt }).ToString();
    }

    [Test]
    public void BuildModelGuidanceText_UsesAvailableTierOrderPerFamily()
    {
        var guidance = InvokeBuildModelGuidanceText(new List<MotionModel> { MotionModel.Momask, MotionModel.T2MGpt });

        StringAssert.Contains("Routine locomotion and other simple travel beats: use the first installed model in this order: MOMASK -> T2M_GPT.", guidance);
        StringAssert.Contains("High-amplitude athletic or acrobatic motion: use the first installed model in this order: T2M_GPT -> MOMASK.", guidance);
        StringAssert.DoesNotContain("MDM", guidance);
    }

    [Test]
    public void ConstrainToAvailableModels_UsesBucketSpecificFallbackOrder()
    {
        var simpleFallback = InvokeConstrainToAvailableModels(
            MotionModel.Mdm,
            "RoutineLocomotion",
            MotionModel.T2MGpt,
            new List<MotionModel> { MotionModel.Momask, MotionModel.T2MGpt });
        var athleticFallback = InvokeConstrainToAvailableModels(
            MotionModel.Mdm,
            "HighAmplitudeAthletic",
            MotionModel.Momask,
            new List<MotionModel> { MotionModel.Momask, MotionModel.T2MGpt });

        Assert.AreEqual(MotionModel.Momask, simpleFallback);
        Assert.AreEqual(MotionModel.T2MGpt, athleticFallback);
    }

    [Test]
    public void ClassifyRoutingBucket_DistinguishesRoutineAndAthleticPrompts()
    {
        var routineBucket = InvokeClassifyRoutingBucket(MotionCompositionSegmentKind.Locomotion, "a person walks forward");
        var athleticBucket = InvokeClassifyRoutingBucket(MotionCompositionSegmentKind.Interaction, "a person does a forward roll");

        Assert.AreEqual("RoutineLocomotion", routineBucket);
        Assert.AreEqual("HighAmplitudeAthletic", athleticBucket);
    }
}
#endif