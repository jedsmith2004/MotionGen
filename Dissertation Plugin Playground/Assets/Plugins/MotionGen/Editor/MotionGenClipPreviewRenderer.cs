#if UNITY_EDITOR
using System;
using System.Reflection;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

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
    private Transform _hips;
    private RenderTexture _buffer;
    private float _characterScale = 1f;

    public MotionGenClipPreviewRenderer()
    {
        _previewUtility = new PreviewRenderUtility();
        _previewUtility.camera.fieldOfView = 24f;
        _previewUtility.camera.allowHDR = false;
        _previewUtility.camera.allowMSAA = false;
        _previewUtility.ambientColor = new Color(0.12f, 0.12f, 0.12f, 0f);
        ConfigureLights();

        var source = EditorGUIUtility.Load("Avatar/DefaultAvatar.fbx") as GameObject;
        if (source == null)
            return;

        _previewObject = InstantiatePreviewObject(source);
        if (_previewObject == null)
            return;

        _previewUtility.AddSingleGO(_previewObject);

        _previewAnimator = _previewObject.GetComponent<Animator>();
        if (_previewAnimator == null)
            return;

        _previewAnimator.applyRootMotion = false;
        if (_previewAnimator.isHuman)
        {
            _hips = _previewAnimator.GetBoneTransform(HumanBodyBones.Hips);
            _characterScale = Mathf.Max(0.01f, _previewAnimator.humanScale);
        }
    }

    public RenderTexture Render(AnimationClip clip, float time, int width, int height)
    {
        if (_previewUtility == null || _previewObject == null || clip == null)
            return null;

        width = Mathf.Max(1, width);
        height = Mathf.Max(1, height);
        EnsureBuffer(width, height);

        var clipLength = Mathf.Max(clip.length, 0f);
        var sampleTime = clipLength > 0f ? Mathf.Repeat(time, clipLength) : 0f;
        clip.SampleAnimation(_previewObject, sampleTime);

        var focusPoint = GetFocusPoint();
        var cameraRotation = Quaternion.Euler(20f, -120f, 0f);
        var cameraPivot = focusPoint + new Vector3(0f, 0.75f * _characterScale, 0f);
        var cameraOffset = cameraRotation * (Vector3.forward * (-5.5f * _characterScale));

        _previewUtility.camera.transform.position = cameraPivot + cameraOffset;
        _previewUtility.camera.transform.rotation = cameraRotation;
        _previewUtility.camera.nearClipPlane = 0.25f * _characterScale;
        _previewUtility.camera.farClipPlane = 100f * _characterScale;

        var oldAmbientMode = RenderSettings.ambientMode;
        var oldAmbientLight = RenderSettings.ambientLight;
        var oldClearFlags = _previewUtility.camera.clearFlags;
        var oldBackground = _previewUtility.camera.backgroundColor;

        try
        {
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
        }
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
        {
            UnityEngine.Object.DestroyImmediate(_previewObject);
            _previewObject = null;
        }

        _previewAnimator = null;
        _hips = null;
    }

    private static GameObject InstantiatePreviewObject(GameObject source)
    {
        GameObject instance;
        if (InstantiateForAnimatorPreviewMethod != null)
            instance = InstantiateForAnimatorPreviewMethod.Invoke(null, new object[] { source }) as GameObject;
        else
            instance = UnityEngine.Object.Instantiate(source);

        if (instance == null)
            return null;

        InitInstantiatedPreviewRecursiveMethod?.Invoke(null, new object[] { instance });
        instance.hideFlags = HideFlags.HideAndDontSave;
        return instance;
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