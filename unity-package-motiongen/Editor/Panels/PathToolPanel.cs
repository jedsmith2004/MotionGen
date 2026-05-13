#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using MotionGen;
namespace MotionGen.Editor;


public class PathToolPanel
{
    private readonly MotionGenWindow _window;
    private VisualElement _root;
    private Toggle _showOverlay;
    private Toggle _lockY;
    private VisualElement _keysContainer;
    private Label _noKeysLabel;
    private Button _setKeyBtn;
    private Button _deleteKeyBtn;
    private Button _bakeBtn;
    private Label _statusLabel;

    // Path editing state
    private string _pathEditClipAssetPath;
    private List<MotionGenPathEditKey> _pathEditKeys = new List<MotionGenPathEditKey>();
    private List<Vector3> _generatedPathSamples = new List<Vector3>();
    private int _selectedPathKeyIndex = -1;
    private bool _lockPathEditY = true;
    private bool _showPathOverlay = true;
    private const int DefaultPathKeyCount = 4;
    private const int PathSampleCount = 40;

    public PathToolPanel(MotionGenWindow window)
    {
        _window = window;
    }

    // Public accessors for scene overlay
    public bool ShowPathOverlay => _showPathOverlay;
    public bool LockPathEditY => _lockPathEditY;
    public List<MotionGenPathEditKey> PathEditKeys => _pathEditKeys;
    public List<Vector3> GeneratedPathSamples => _generatedPathSamples;
    public int SelectedPathKeyIndex { get => _selectedPathKeyIndex; set => _selectedPathKeyIndex = value; }

    public void Bind(VisualElement container)
    {
        container.Clear();
        var tree = MotionGenWindow.LoadUxml("PathToolPanel");
        if (tree != null)
            tree.CloneTree(container);

        _root = container;

        _showOverlay = _root.Q<Toggle>("path__show-overlay");
        _lockY = _root.Q<Toggle>("path__lock-y");
        _keysContainer = _root.Q("path__keys-container");
        _noKeysLabel = _root.Q<Label>("path__no-keys");
        _setKeyBtn = _root.Q<Button>("path__set-key-btn");
        _deleteKeyBtn = _root.Q<Button>("path__delete-key-btn");
        _bakeBtn = _root.Q<Button>("path__bake-btn");
        _statusLabel = _root.Q<Label>("path__status");

        _showOverlay?.RegisterValueChangedCallback(evt => _showPathOverlay = evt.newValue);
        _lockY?.RegisterValueChangedCallback(evt =>
        {
            _lockPathEditY = evt.newValue;
            PersistPathEditState();
        });

        _root.Q<Button>("path__refresh-btn")?.RegisterCallback<ClickEvent>(_ => RefreshPath());
        _root.Q<Button>("path__auto-keys-btn")?.RegisterCallback<ClickEvent>(_ => AutoGenerateKeys());
        _root.Q<Button>("path__reset-btn")?.RegisterCallback<ClickEvent>(_ => AutoGenerateKeys());
        _root.Q<Button>("path__add-key-btn")?.RegisterCallback<ClickEvent>(_ => AddKeyAtCurrentTime());
        _setKeyBtn?.RegisterCallback<ClickEvent>(_ => SetSelectedKeyToCurrentRoot());
        _deleteKeyBtn?.RegisterCallback<ClickEvent>(_ => DeleteSelectedKey());
        _bakeBtn?.RegisterCallback<ClickEvent>(_ => BakeCorrections());
        _root.Q<Button>("path__open-anim-btn")?.RegisterCallback<ClickEvent>(_ =>
        {
            var item = _window.GetSelectedHistoryItem();
            var clip = MotionGenWindow.LoadSourceClip(item);
            if (clip != null) _window.OpenAnimationWindow(clip);
        });

        LoadPathEditSelection();
        RebuildKeyRows();
    }

    private void LoadPathEditSelection()
    {
        var item = _window.GetSelectedHistoryItem();
        if (item == null || string.IsNullOrWhiteSpace(item.clipAssetPath)) return;

        if (string.Equals(_pathEditClipAssetPath, item.clipAssetPath, StringComparison.Ordinal) && _generatedPathSamples.Count > 0)
            return;

        _pathEditClipAssetPath = item.clipAssetPath;
        _selectedPathKeyIndex = -1;

        var clip = MotionGenWindow.LoadSourceClip(item);
        if (clip == null) { _generatedPathSamples.Clear(); _pathEditKeys.Clear(); return; }

        RefreshPathSamples(clip);

        if (item.pathEditKeys != null && item.pathEditKeys.Count > 0)
        {
            _lockPathEditY = item.pathEditLockY;
            _pathEditKeys = item.pathEditKeys
                .Select(k => new MotionGenPathEditKey { id = k.id, time = k.time, position = k.position })
                .OrderBy(k => k.time).ToList();
            _selectedPathKeyIndex = _pathEditKeys.Count > 0 ? 0 : -1;
        }
        else
        {
            AutoGeneratePathKeysInternal(clip);
            PersistPathEditState();
        }

        if (_showOverlay != null) _showOverlay.value = _showPathOverlay;
        if (_lockY != null) _lockY.value = _lockPathEditY;
    }

    private void RefreshPath()
    {
        var item = _window.GetSelectedHistoryItem();
        var clip = MotionGenWindow.LoadSourceClip(item);
        if (clip == null) return;
        RefreshPathSamples(clip);
        RebuildKeyRows();
    }

    private void AutoGenerateKeys()
    {
        var item = _window.GetSelectedHistoryItem();
        var clip = MotionGenWindow.LoadSourceClip(item);
        if (clip == null) return;
        AutoGeneratePathKeysInternal(clip);
        PersistPathEditState();
        RebuildKeyRows();
        SceneView.RepaintAll();
    }

    private void AutoGeneratePathKeysInternal(AnimationClip clip)
    {
        _pathEditKeys.Clear();
        if (clip == null) return;

        var clipLength = MotionGenWindow.GetClipLength(clip);
        if (_generatedPathSamples.Count == 0)
            RefreshPathSamples(clip);

        for (var i = 0; i < DefaultPathKeyCount; i++)
        {
            var normalized = DefaultPathKeyCount <= 1 ? 0f : i / (float)(DefaultPathKeyCount - 1);
            var time = normalized * clipLength;
            _pathEditKeys.Add(new MotionGenPathEditKey
            {
                id = Guid.NewGuid().ToString("N"),
                time = time,
                position = SampleRootPositionAtTime(clip, time)
            });
        }

        SortPathKeys();
        _selectedPathKeyIndex = _pathEditKeys.Count > 0 ? 0 : -1;
    }

    private void AddKeyAtCurrentTime()
    {
        var item = _window.GetSelectedHistoryItem();
        var clip = MotionGenWindow.LoadSourceClip(item);
        if (clip == null) return;

        _pathEditKeys.Add(new MotionGenPathEditKey
        {
            id = Guid.NewGuid().ToString("N"),
            time = _window.ScenePreviewTime,
            position = _pathEditKeys.Count > 0
                ? EvaluateCorrectedRootPosition(clip, _window.ScenePreviewTime)
                : SampleRootPositionAtTime(clip, _window.ScenePreviewTime)
        });

        SortPathKeys();
        _selectedPathKeyIndex = FindClosestPathKeyIndex(_window.ScenePreviewTime);
        PersistPathEditState();
        RebuildKeyRows();
        SceneView.RepaintAll();
    }

    private void SetSelectedKeyToCurrentRoot()
    {
        if (_selectedPathKeyIndex < 0 || _selectedPathKeyIndex >= _pathEditKeys.Count || _window.SelectedAnimator == null)
            return;

        var pos = GetCurrentPreviewRootPosition();
        if (_lockPathEditY) pos.y = _pathEditKeys[_selectedPathKeyIndex].position.y;
        _pathEditKeys[_selectedPathKeyIndex].position = pos;
        PersistPathEditState();
        RebuildKeyRows();
        SceneView.RepaintAll();
    }

    private void DeleteSelectedKey()
    {
        if (_selectedPathKeyIndex < 0 || _selectedPathKeyIndex >= _pathEditKeys.Count) return;
        _pathEditKeys.RemoveAt(_selectedPathKeyIndex);
        _selectedPathKeyIndex = Mathf.Clamp(_selectedPathKeyIndex, 0, _pathEditKeys.Count - 1);
        PersistPathEditState();
        RebuildKeyRows();
        SceneView.RepaintAll();
    }

    private void BakeCorrections()
    {
        var item = _window.GetSelectedHistoryItem();
        var clip = MotionGenWindow.LoadSourceClip(item);
        if (clip == null || _window.SelectedAnimator == null || _pathEditKeys.Count == 0) return;

        BakePathEditsIntoClip(clip);
        SetStatus($"Baked corrected root path into {clip.name}.");
        _window.RequestPreviewRefresh();
    }

    private void RebuildKeyRows()
    {
        if (_keysContainer == null) return;
        _keysContainer.Clear();

        var hasKeys = _pathEditKeys.Count > 0;
        if (_noKeysLabel != null)
        {
            if (hasKeys) _noKeysLabel.AddToClassList("mg-hidden");
            else _noKeysLabel.RemoveFromClassList("mg-hidden");
        }
        if (_setKeyBtn != null) _setKeyBtn.SetEnabled(hasKeys && _selectedPathKeyIndex >= 0);
        if (_deleteKeyBtn != null) _deleteKeyBtn.SetEnabled(hasKeys && _selectedPathKeyIndex >= 0);
        if (_bakeBtn != null) _bakeBtn.SetEnabled(hasKeys);

        for (var i = 0; i < _pathEditKeys.Count; i++)
        {
            var index = i;
            var key = _pathEditKeys[i];
            var isSelected = i == _selectedPathKeyIndex;

            var row = new VisualElement();
            row.AddToClassList("mg-path-key");
            if (isSelected) row.AddToClassList("mg-path-key--selected");

            var selectBtn = new Button(() =>
            {
                _selectedPathKeyIndex = index;
                RebuildKeyRows();
                SceneView.RepaintAll();
            }) { text = $"Key {i + 1}" };
            selectBtn.style.width = 60;
            row.Add(selectBtn);

            var timeLabel = new Label($"{key.time:0.00}s");
            timeLabel.style.minWidth = 52;
            row.Add(timeLabel);

            var posLabel = new Label($"({key.position.x:0.00}, {key.position.y:0.00}, {key.position.z:0.00})");
            posLabel.style.flexGrow = 1;
            row.Add(posLabel);

            var focusBtn = new Button(() =>
            {
                _selectedPathKeyIndex = index;
                SceneView.lastActiveSceneView?.LookAt(key.position);
                RebuildKeyRows();
            }) { text = "Focus" };
            focusBtn.style.width = 55;
            row.Add(focusBtn);

            _keysContainer.Add(row);
        }
    }

    private void SetStatus(string msg)
    {
        if (_statusLabel == null) return;
        _statusLabel.text = msg;
        _statusLabel.RemoveFromClassList("mg-hidden");
    }

    private void PersistPathEditState()
    {
        var item = _window.GetSelectedHistoryItem();
        if (item == null || _window.History == null) return;

        item.pathEditLockY = _lockPathEditY;
        item.pathEditKeys = _pathEditKeys
            .Select(k => new MotionGenPathEditKey { id = k.id, time = k.time, position = k.position })
            .ToList();
        _window.History.Save();
    }

    private void SortPathKeys()
    {
        _pathEditKeys = _pathEditKeys.OrderBy(k => k.time).ToList();
    }

    private int FindClosestPathKeyIndex(float time)
    {
        if (_pathEditKeys.Count == 0) return -1;
        var best = 0;
        var bestDist = Mathf.Abs(_pathEditKeys[0].time - time);
        for (var i = 1; i < _pathEditKeys.Count; i++)
        {
            var d = Mathf.Abs(_pathEditKeys[i].time - time);
            if (d < bestDist) { bestDist = d; best = i; }
        }
        return best;
    }

    // Path sampling helpers

    private void RefreshPathSamples(AnimationClip clip)
    {
        _generatedPathSamples = CaptureRootPathSamples(clip, PathSampleCount);
    }

    private List<Vector3> CaptureRootPathSamples(AnimationClip clip, int sampleCount)
    {
        var points = new List<Vector3>();
        var animator = _window.SelectedAnimator;
        if (animator == null || clip == null) return points;

        var prevTime = _window.ScenePreviewTime;
        var wasPlaying = _window.IsScenePreviewPlaying;
        _window.PauseScenePreview();

        var clipLength = MotionGenWindow.GetClipLength(clip);
        for (var i = 0; i < sampleCount; i++)
        {
            var norm = sampleCount <= 1 ? 0f : i / (float)(sampleCount - 1);
            var t = clipLength * norm;
            _window.SampleScenePreview(clip, t);
            points.Add(GetCurrentPreviewRootPosition());
        }

        _window.SampleScenePreview(clip, prevTime);
        if (wasPlaying) _window.PlayScenePreview(clip);
        return points;
    }

    private Vector3 SampleRootPositionAtTime(AnimationClip clip, float time)
    {
        var animator = _window.SelectedAnimator;
        if (animator == null || clip == null) return Vector3.zero;

        var prevTime = _window.ScenePreviewTime;
        var wasPlaying = _window.IsScenePreviewPlaying;
        _window.PauseScenePreview();
        _window.SampleScenePreview(clip, time);
        var pos = GetCurrentPreviewRootPosition();
        _window.SampleScenePreview(clip, prevTime);
        if (wasPlaying) _window.PlayScenePreview(clip);
        return pos;
    }

    public Vector3 EvaluateCorrectedRootPosition(AnimationClip clip, float time)
    {
        if (_pathEditKeys == null || _pathEditKeys.Count == 0)
            return SampleRootPositionAtTime(clip, time);

        if (_pathEditKeys.Count == 1) return _pathEditKeys[0].position;

        var clampedTime = Mathf.Clamp(time, 0f, MotionGenWindow.GetClipLength(clip));
        if (clampedTime <= _pathEditKeys[0].time) return _pathEditKeys[0].position;

        for (var i = 1; i < _pathEditKeys.Count; i++)
        {
            if (clampedTime > _pathEditKeys[i].time) continue;
            var prev = _pathEditKeys[i - 1];
            var dt = Mathf.Max(0.0001f, _pathEditKeys[i].time - prev.time);
            var t = Mathf.Clamp01((clampedTime - prev.time) / dt);
            return Vector3.Lerp(prev.position, _pathEditKeys[i].position, t);
        }

        return _pathEditKeys[_pathEditKeys.Count - 1].position;
    }

    private Vector3 GetCurrentPreviewRootPosition()
    {
        var animator = _window.SelectedAnimator;
        if (animator == null) return Vector3.zero;

        var hips = animator.GetBoneTransform(HumanBodyBones.Hips);
        if (hips != null) return hips.position;
        if (animator.avatar != null && animator.avatar.isHuman) return animator.rootPosition;
        return animator.transform.position;
    }

    public void OnPathKeyMoved(int index, Vector3 newPosition)
    {
        if (index < 0 || index >= _pathEditKeys.Count) return;
        if (_lockPathEditY) newPosition.y = _pathEditKeys[index].position.y;
        _pathEditKeys[index].position = newPosition;
        PersistPathEditState();
    }

    // Bake path edits into clip curves

    private void BakePathEditsIntoClip(AnimationClip clip)
    {
        if (clip == null || _window.SelectedAnimator == null || _pathEditKeys.Count == 0) return;

        var rootX = GetAnimatorFloatCurve(clip, "RootT.x");
        var rootY = GetAnimatorFloatCurve(clip, "RootT.y");
        var rootZ = GetAnimatorFloatCurve(clip, "RootT.z");
        if (rootX == null || rootY == null || rootZ == null) return;

        var correctedX = new AnimationCurve();
        var correctedY = new AnimationCurve();
        var correctedZ = new AnimationCurve();
        var clipLength = MotionGenWindow.GetClipLength(clip);
        var sampleCount = Mathf.Max(2, Mathf.RoundToInt(clipLength * Mathf.Max(1f, clip.frameRate)) + 1);

        var prevTime = _window.ScenePreviewTime;
        var wasPlaying = _window.IsScenePreviewPlaying;
        _window.PauseScenePreview();

        for (var i = 0; i < sampleCount; i++)
        {
            var sampleTime = i == sampleCount - 1 ? clipLength : Mathf.Min(clipLength, i / Mathf.Max(1f, clip.frameRate));
            _window.SampleScenePreview(clip, sampleTime);
            var currentRef = GetCurrentPreviewRootPosition();
            var corrected = EvaluateCorrectedRootPosition(clip, sampleTime);
            var offset = corrected - currentRef;
            var curvePos = new Vector3(rootX.Evaluate(sampleTime), rootY.Evaluate(sampleTime), rootZ.Evaluate(sampleTime));
            var baked = curvePos + offset;
            correctedX.AddKey(new Keyframe(sampleTime, baked.x));
            correctedY.AddKey(new Keyframe(sampleTime, baked.y));
            correctedZ.AddKey(new Keyframe(sampleTime, baked.z));
        }

        SetAnimatorFloatCurve(clip, "RootT.x", correctedX);
        SetAnimatorFloatCurve(clip, "RootT.y", correctedY);
        SetAnimatorFloatCurve(clip, "RootT.z", correctedZ);
        EditorUtility.SetDirty(clip);
        AssetDatabase.SaveAssets();

        _window.SampleScenePreview(clip, prevTime);
        if (wasPlaying) _window.PlayScenePreview(clip);
    }

    private static AnimationCurve GetAnimatorFloatCurve(AnimationClip clip, string propertyName)
    {
        if (clip == null || string.IsNullOrWhiteSpace(propertyName)) return null;
        return AnimationUtility.GetEditorCurve(clip, EditorCurveBinding.FloatCurve(string.Empty, typeof(Animator), propertyName));
    }

    private static void SetAnimatorFloatCurve(AnimationClip clip, string propertyName, AnimationCurve curve)
    {
        if (clip == null || string.IsNullOrWhiteSpace(propertyName)) return;
        AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve(string.Empty, typeof(Animator), propertyName), curve);
    }
}
#endif
