#if UNITY_EDITOR
using System;
using System.Reflection;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using MotionGen;
namespace MotionGen.Editor;


public sealed class MotionGenClipPreviewRenderer : IDisposable
{
    private static readonly MethodInfo InstantiateForAnimatorPreviewMethod = typeof(EditorUtility).GetMethod(
        "InstantiateForAnimatorPreview",
        BindingFlags.Static | BindingFlags.NonPublic);

    private static readonly MethodInfo InitInstantiatedPreviewRecursiveMethod = typeof(EditorUtility).GetMethod(
        "InitInstantiatedPreviewRecursive",
        BindingFlags.Static | BindingFlags.NonPublic);

    private PreviewRenderUtility _previewUtility;
    private GameObject _previewObject;
    private Animator _previewAnimator;
    private HumanPoseHandler _previewPoseHandler;
    private HumanPose _previewPose;
    private Transform _hips;
    private RenderTexture _buffer;
    private float _characterScale = 1f;
    private Animator _previewSourceAnimator;
    private AnimationCurve[] _previewMuscleCurves;
    private int _previewMuscleCurveClipId;

    public MotionGenClipPreviewRenderer()
    {
        CreatePreviewUtility();
    }

    public RenderTexture Render(AnimationClip clip, float time, int width, int height, Animator sourceAnimator = null)
    {
        if (!EnsurePreviewObject(sourceAnimator) || clip == null)
            return null;

        width = Mathf.Max(1, width);
        height = Mathf.Max(1, height);
        EnsureBuffer(width, height);

        var clipLength = Mathf.Max(clip.length, 0f);
        var sampleTime = clipLength > 0f ? Mathf.Repeat(time, clipLength) : 0f;
        var startedAnimationMode = false;
        if (!AnimationMode.InAnimationMode())
        {
            AnimationMode.StartAnimationMode();
            startedAnimationMode = true;
        }

        var oldAmbientMode = RenderSettings.ambientMode;
        var oldAmbientLight = RenderSettings.ambientLight;
        var oldClearFlags = _previewUtility.camera.clearFlags;
        var oldBackground = _previewUtility.camera.backgroundColor;

        try
        {
            AnimationMode.BeginSampling();
            AnimationMode.SampleAnimationClip(_previewAnimator.gameObject, clip, sampleTime);
            AnimationMode.EndSampling();
            ApplyHumanoidPose(clip, sampleTime);

            var focusPoint = GetFocusPoint();
            var cameraRotation = Quaternion.Euler(20f, -120f, 0f);
            var cameraPivot = focusPoint + new Vector3(0f, 0.75f * _characterScale, 0f);
            var cameraOffset = cameraRotation * (Vector3.forward * (-5.5f * _characterScale));

            _previewUtility.camera.transform.position = cameraPivot + cameraOffset;
            _previewUtility.camera.transform.rotation = cameraRotation;
            _previewUtility.camera.nearClipPlane = 0.25f * _characterScale;
            _previewUtility.camera.farClipPlane = 100f * _characterScale;

            ConfigureLights();
            RenderSettings.ambientMode = AmbientMode.Flat;
            RenderSettings.ambientLight = new Color(0.16f, 0.16f, 0.16f, 1f);
            _previewUtility.camera.clearFlags = CameraClearFlags.SolidColor;
            _previewUtility.camera.backgroundColor = Color.clear;

            var rendered = RenderPreviewTexture(width, height);
            if (rendered == null)
                return null;

            var previous = RenderTexture.active;
            Graphics.Blit(rendered, _buffer);
            Graphics.SetRenderTarget(previous);
            return _buffer;
        }
        finally
        {
            RenderSettings.ambientMode = oldAmbientMode;
            RenderSettings.ambientLight = oldAmbientLight;
            _previewUtility.camera.clearFlags = oldClearFlags;
            _previewUtility.camera.backgroundColor = oldBackground;

            if (startedAnimationMode && AnimationMode.InAnimationMode())
                AnimationMode.StopAnimationMode();
        }
    }

    private void CreatePreviewUtility()
    {
        _previewUtility = new PreviewRenderUtility();
        _previewUtility.camera.fieldOfView = 24f;
        _previewUtility.camera.allowHDR = false;
        _previewUtility.camera.allowMSAA = false;
        _previewUtility.ambientColor = new Color(0.12f, 0.12f, 0.12f, 0f);
        ConfigureLights();
    }

    private bool EnsurePreviewObject(Animator sourceAnimator)
    {
        if (_previewUtility == null)
            CreatePreviewUtility();

        var requestedAnimator = IsValidHumanoidAnimator(sourceAnimator) ? sourceAnimator : null;
        if (_previewObject != null && _previewAnimator != null && _previewSourceAnimator == requestedAnimator)
            return true;

        RebuildPreviewObject(requestedAnimator);
        return _previewObject != null && _previewAnimator != null;
    }

    private void RebuildPreviewObject(Animator sourceAnimator)
    {
        ReleaseBuffer();

        if (_previewUtility != null)
        {
            _previewUtility.Cleanup();
            _previewUtility = null;
        }

        DestroyPreviewObject();
        CreatePreviewUtility();

        var previewSource = sourceAnimator != null
            ? sourceAnimator.gameObject
            : EditorGUIUtility.Load("Avatar/DefaultAvatar.fbx") as GameObject;
        if (previewSource == null)
            return;

        _previewObject = InstantiatePreviewObject(previewSource, sourceAnimator == null);
        if (_previewObject == null)
            return;

        _previewObject.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
        ApplyHideFlagsRecursive(_previewObject.transform);
        _previewUtility.AddSingleGO(_previewObject);

        _previewAnimator = _previewObject.GetComponent<Animator>();
        if (_previewAnimator == null || _previewAnimator.avatar == null || !_previewAnimator.isHuman)
        {
            DestroyPreviewObject();
            return;
        }

        _previewAnimator.enabled = true;
        _previewAnimator.applyRootMotion = false;
        _previewAnimator.Rebind();
        _previewAnimator.Update(0f);
        _previewPoseHandler = new HumanPoseHandler(_previewAnimator.avatar, _previewAnimator.transform);
        _previewPose = new HumanPose();
        _hips = _previewAnimator.GetBoneTransform(HumanBodyBones.Hips);
        _characterScale = Mathf.Max(0.01f, _previewAnimator.humanScale);
        _previewSourceAnimator = sourceAnimator;
    }

    public void Dispose()
    {
        ReleaseBuffer();

        if (_previewUtility != null)
        {
            _previewUtility.Cleanup();
            _previewUtility = null;
        }

        if (_previewObject != null)
            DestroyPreviewObject();
    }

    private void DestroyPreviewObject()
    {
        if (_previewObject != null)
            UnityEngine.Object.DestroyImmediate(_previewObject);

        _previewObject = null;
        _previewAnimator = null;
        _previewPoseHandler = null;
        _previewPose = new HumanPose();
        _previewMuscleCurves = null;
        _previewMuscleCurveClipId = 0;
        _previewSourceAnimator = null;
        _hips = null;
        _characterScale = 1f;
    }

    private static GameObject InstantiatePreviewObject(GameObject source, bool usePreviewInstantiation)
    {
        GameObject instance;
        if (usePreviewInstantiation && InstantiateForAnimatorPreviewMethod != null)
            instance = InstantiateForAnimatorPreviewMethod.Invoke(null, new object[] { source }) as GameObject;
        else
            instance = UnityEngine.Object.Instantiate(source);

        if (instance == null)
            return null;

        if (usePreviewInstantiation)
            InitInstantiatedPreviewRecursiveMethod?.Invoke(null, new object[] { instance });

        ApplyHideFlagsRecursive(instance.transform);
        return instance;
    }

    private static void ApplyHideFlagsRecursive(Transform root)
    {
        if (root == null)
            return;

        root.gameObject.hideFlags = HideFlags.HideAndDontSave;
        for (var childIndex = 0; childIndex < root.childCount; childIndex++)
            ApplyHideFlagsRecursive(root.GetChild(childIndex));
    }

    private static bool IsValidHumanoidAnimator(Animator animator)
    {
        return animator != null && animator.avatar != null && animator.isHuman;
    }

    private void ApplyHumanoidPose(AnimationClip clip, float sampleTime)
    {
        if (clip == null
            || !clip.isHumanMotion
            || _previewAnimator == null
            || !_previewAnimator.isHuman
            || _previewPoseHandler == null)
            return;

        EnsurePreviewMuscleCurves(clip);
        _previewPoseHandler.GetHumanPose(ref _previewPose);

        if (_previewPose.muscles == null || _previewPose.muscles.Length != HumanTrait.MuscleCount)
            _previewPose.muscles = new float[HumanTrait.MuscleCount];

        for (var muscleIndex = 0; muscleIndex < HumanTrait.MuscleCount; muscleIndex++)
        {
            var curve = _previewMuscleCurves[muscleIndex];
            if (curve != null)
                _previewPose.muscles[muscleIndex] = curve.Evaluate(sampleTime);
        }

        _previewPoseHandler.SetHumanPose(ref _previewPose);
    }

    private void EnsurePreviewMuscleCurves(AnimationClip clip)
    {
        var clipId = clip != null ? clip.GetHashCode() : 0;
        if (_previewMuscleCurves != null && _previewMuscleCurveClipId == clipId)
            return;

        _previewMuscleCurves = new AnimationCurve[HumanTrait.MuscleCount];
        _previewMuscleCurveClipId = clipId;

        if (clip == null)
            return;

        for (var muscleIndex = 0; muscleIndex < HumanTrait.MuscleCount; muscleIndex++)
            _previewMuscleCurves[muscleIndex] = GetAnimatorFloatCurve(clip, HumanTrait.MuscleName[muscleIndex]);
    }

    private static AnimationCurve GetAnimatorFloatCurve(AnimationClip clip, string propertyName)
    {
        if (clip == null || string.IsNullOrWhiteSpace(propertyName))
            return null;

        return AnimationUtility.GetEditorCurve(clip, EditorCurveBinding.FloatCurve(string.Empty, typeof(Animator), propertyName));
    }

    private void EnsureBuffer(int width, int height)
    {
        if (_buffer != null && _buffer.width == width && _buffer.height == height)
            return;

        ReleaseBuffer();
        _buffer = RenderTexture.GetTemporary(width, height, 0, RenderTextureFormat.ARGB32);
        _buffer.hideFlags = HideFlags.HideAndDontSave;
    }

    private void ReleaseBuffer()
    {
        if (_buffer == null)
            return;

        RenderTexture.ReleaseTemporary(_buffer);
        _buffer = null;
    }

    private Texture RenderPreviewTexture(int width, int height)
    {
        var previewRect = new Rect(0f, 0f, width, height);
        _previewUtility.BeginPreview(previewRect, GUIStyle.none);
        _previewUtility.Render(false);
        return _previewUtility.EndPreview();
    }

    private Vector3 GetFocusPoint()
    {
        var focusPoint = _previewObject != null ? _previewObject.transform.position : Vector3.zero;

        if (_hips != null && !ContainsNaN(_hips.position))
            focusPoint = _hips.position;
        else if (_previewAnimator != null && !ContainsNaN(_previewAnimator.bodyPosition))
            focusPoint = _previewAnimator.bodyPosition;

        focusPoint.y = 0f;
        return focusPoint;
    }

    private void ConfigureLights()
    {
        if (_previewUtility == null)
            return;

        _previewUtility.lights[0].intensity = 1.35f;
        _previewUtility.lights[0].transform.rotation = Quaternion.Euler(40f, 40f, 0f);
        _previewUtility.lights[1].intensity = 1.1f;
        _previewUtility.lights[1].transform.rotation = Quaternion.Euler(340f, 218f, 177f);
    }

    private static bool ContainsNaN(Vector3 value)
    {
        return float.IsNaN(value.x) || float.IsNaN(value.y) || float.IsNaN(value.z);
    }
}
#endif