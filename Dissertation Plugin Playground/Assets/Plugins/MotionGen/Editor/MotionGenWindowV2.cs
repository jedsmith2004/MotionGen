#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Grpc.Core;
using Motion;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using UnityEngine.UIElements;

public class MotionGenWindowV2 : EditorWindow
{
    private const string GeneratedRoot = "Assets/MotionGen/Generated";
    private const string PlaybackControllerAssetPath = GeneratedRoot + "/MotionGenPlayback.controller";
    private const string PlaybackStateName = "MotionGen";
    private const int DefaultPathKeyCount = 4;
    private const int PathSampleCount = 40;

    // ── Shared state ──
    private MotionGenEditorSettings _settings;
    private MotionGenGenerationHistory _history;
    private Animator _selectedAnimator;
    private bool _isGenerating;
    private string _status = "Idle";
    private string _selectedSessionId;
    private string _selectedGenerationItemId;
    private bool _isScenePreviewPlaying;
    private float _scenePreviewTime;
    private string _scenePreviewClipAssetPath;
    private double _lastPreviewUpdateTime;

    // ── Panel instances ──
    private LibraryPanel _libraryPanel;
    private GenerationPanel _generationPanel;
    private CompositionPanel _compositionPanel;
    private ClipInspectorPanel _clipInspectorPanel;
    private SettingsPanel _settingsPanel;
    private MotionGenSceneOverlay _sceneOverlay;

    // ── UI elements ──
    private VisualElement _root;
    private VisualElement _libraryContainer;
    private VisualElement _workspaceContainer;
    private VisualElement _settingsOverlay;
    private Label _toolbarStatus;
    private VisualElement _toolbarStatusDot;

    // ── Current workspace state ──
    public enum WorkspaceState { GenerationHub, ClipInspector }
    private WorkspaceState _workspaceState = WorkspaceState.GenerationHub;

    // ── Active path tool (forwarded for scene overlay) ──
    public PathToolPanel ActivePathToolPanel => _clipInspectorPanel?.ActivePathToolPanel;

    [MenuItem("Window/MotionGen v2")]
    public static void ShowWindow()
    {
        var window = GetWindow<MotionGenWindowV2>();
        window.titleContent = new GUIContent("MotionGen");
        window.minSize = new Vector2(700f, 450f);
        window.Show();
    }

    // ── Accessors for panels ──
    public MotionGenEditorSettings Settings => _settings;
    public MotionGenGenerationHistory History => _history;
    public Animator SelectedAnimator => _selectedAnimator;
    public bool IsGenerating { get => _isGenerating; set { _isGenerating = value; Repaint(); } }
    public string Status { get => _status; set { _status = value; UpdateStatusDisplay(); } }
    public string SelectedSessionId { get => _selectedSessionId; set => _selectedSessionId = value; }
    public string SelectedGenerationItemId { get => _selectedGenerationItemId; set => _selectedGenerationItemId = value; }
    public bool IsScenePreviewPlaying => _isScenePreviewPlaying;
    public float ScenePreviewTime { get => _scenePreviewTime; set => _scenePreviewTime = value; }

    private void CreateGUI()
    {
        _settings = MotionGenEditorSettings.GetOrCreate();
        _settings.EnsureDefaults();
        _history = MotionGenGenerationHistory.GetOrCreate();

        var uxmlPath = AssetDatabase.GUIDToAssetPath(FindUxmlGuid("MotionGenWindow"));
        if (string.IsNullOrEmpty(uxmlPath))
            uxmlPath = "Assets/Plugins/MotionGen/Editor/UXML/MotionGenWindow.uxml";

        var tree = AssetDatabase.LoadAssetAtPath<VisualTreeAsset>(uxmlPath);
        if (tree != null)
            tree.CloneTree(rootVisualElement);
        else
            rootVisualElement.Add(new Label("Failed to load MotionGenWindow.uxml"));

        _root = rootVisualElement;

        // Resolve references
        _libraryContainer = _root.Q("library-container");
        _workspaceContainer = _root.Q("workspace-container");
        _settingsOverlay = _root.Q("settings-overlay");
        _toolbarStatus = _root.Q<Label>("toolbar__status");
        _toolbarStatusDot = _root.Q("toolbar__status-dot");

        // Toolbar bindings
        _root.Q<Button>("toolbar__settings-btn")?.RegisterCallback<ClickEvent>(_ => ToggleSettings());

        // Animator ObjectField
        var animatorField = _root.Q<UnityEditor.UIElements.ObjectField>("toolbar__animator");
        if (animatorField != null)
        {
            animatorField.objectType = typeof(Animator);
            animatorField.RegisterValueChangedCallback(evt =>
            {
                var animator = evt.newValue as Animator;
                if (animator != null && animator.isHuman)
                    _selectedAnimator = animator;
                else if (evt.newValue == null)
                    { _selectedAnimator = null; StopScenePreview(); }
                else
                    { animatorField.SetValueWithoutNotify(_selectedAnimator); }
            });
        }

        // Initialize panels
        _libraryPanel = new LibraryPanel(this);
        _libraryPanel.Bind(_libraryContainer);

        _generationPanel = new GenerationPanel(this);
        _compositionPanel = new CompositionPanel(this);
        _clipInspectorPanel = new ClipInspectorPanel(this);
        _settingsPanel = new SettingsPanel(this);
        _sceneOverlay = new MotionGenSceneOverlay(this);

        // Start in generation hub state
        ShowGenerationHub();

        // Hook Unity callbacks
        EditorApplication.update += OnEditorUpdate;
        SceneView.duringSceneGui += _sceneOverlay.OnSceneGUI;
        Selection.selectionChanged += OnSelectionChanged;
        OnSelectionChanged();

        // Check backend connection on startup
        _ = CheckBackendConnectionAsync();
    }

    private void OnDisable()
    {
        StopScenePreview();
        EditorApplication.update -= OnEditorUpdate;
        if (_sceneOverlay != null)
            SceneView.duringSceneGui -= _sceneOverlay.OnSceneGUI;
        Selection.selectionChanged -= OnSelectionChanged;
    }

    // ── Workspace state navigation ──

    public void ShowGenerationHub()
    {
        _workspaceState = WorkspaceState.GenerationHub;
        _workspaceContainer?.Clear();
        _generationPanel.Bind(_workspaceContainer);
    }

    public void ShowClipInspector(string sessionId, string itemId)
    {
        _selectedSessionId = sessionId;
        _selectedGenerationItemId = itemId;
        _workspaceState = WorkspaceState.ClipInspector;
        _workspaceContainer?.Clear();
        _clipInspectorPanel.Bind(_workspaceContainer);
        _clipInspectorPanel.Refresh();
    }

    public void ShowCompositionPanel()
    {
        _workspaceContainer?.Clear();
        _compositionPanel.Bind(_workspaceContainer);
    }

    public void BindCompositionInline(VisualElement container)
    {
        _compositionPanel.Bind(container);
    }

    public void RefreshLibrary()
    {
        _libraryPanel?.Refresh();
    }

    private void ToggleSettings()
    {
        if (_settingsOverlay == null) return;

        if (_settingsOverlay.ClassListContains("mg-hidden"))
        {
            _settingsPanel.Bind(_settingsOverlay);
            _settingsOverlay.RemoveFromClassList("mg-hidden");
        }
        else
        {
            _settingsOverlay.AddToClassList("mg-hidden");
        }
    }

    public void HideSettings()
    {
        _settingsOverlay?.AddToClassList("mg-hidden");
    }

    // ── Selection tracking ──

    private void OnSelectionChanged()
    {
        _selectedAnimator = null;

        var selectedObject = Selection.activeGameObject;
        if (selectedObject != null)
        {
            var animator = selectedObject.GetComponent<Animator>();
            if (animator != null && animator.isHuman)
                _selectedAnimator = animator;
        }

        // Update toolbar ObjectField
        var animatorField = _root?.Q<UnityEditor.UIElements.ObjectField>("toolbar__animator");
        if (animatorField != null)
            animatorField.SetValueWithoutNotify(_selectedAnimator);

        if (_selectedAnimator == null)
            StopScenePreview();
    }

    // ── Scene preview ──

    public void PlayScenePreview(AnimationClip clip)
    {
        if (_selectedAnimator == null || clip == null) return;
        _isScenePreviewPlaying = true;
        _lastPreviewUpdateTime = EditorApplication.timeSinceStartup;
        RequestPreviewRefresh();
    }

    public void PauseScenePreview()
    {
        _isScenePreviewPlaying = false;
    }

    public void StopScenePreview(bool resetTime = true)
    {
        _isScenePreviewPlaying = false;
        if (resetTime)
            _scenePreviewTime = 0f;

        if (AnimationMode.InAnimationMode())
            AnimationMode.StopAnimationMode();

        SceneView.RepaintAll();
    }

    public void SampleScenePreview(AnimationClip clip, float time, bool applyPathEdits = false)
    {
        if (_selectedAnimator == null || clip == null) return;

        if (!AnimationMode.InAnimationMode())
            AnimationMode.StartAnimationMode();

        var clampedTime = Mathf.Clamp(time, 0f, GetClipLength(clip));
        AnimationMode.BeginSampling();
        AnimationMode.SampleAnimationClip(_selectedAnimator.gameObject, clip, clampedTime);
        AnimationMode.EndSampling();
        SceneView.RepaintAll();
    }

    public void RequestPreviewRefresh()
    {
        Repaint();
    }

    private void OnEditorUpdate()
    {
        if (!_isScenePreviewPlaying) return;

        var item = GetSelectedHistoryItem();
        var clip = LoadPreferredClip(item);
        if (_selectedAnimator == null || clip == null)
        {
            StopScenePreview();
            return;
        }

        var now = EditorApplication.timeSinceStartup;
        var delta = Mathf.Max(0f, (float)(now - _lastPreviewUpdateTime));
        _lastPreviewUpdateTime = now;

        var clipLength = GetClipLength(clip);
        _scenePreviewTime = clipLength <= 0f ? 0f : Mathf.Repeat(_scenePreviewTime + delta, clipLength);
        SampleScenePreview(clip, _scenePreviewTime);
        SceneView.RepaintAll();

        _clipInspectorPanel?.UpdatePreviewTime(_scenePreviewTime, clipLength);
    }

    // ── Status display ──

    private void UpdateStatusDisplay()
    {
        if (_toolbarStatus != null)
            _toolbarStatus.text = _status ?? "Idle";
    }

    public void SetBackendStatus(bool? connected)
    {
        if (_toolbarStatusDot == null) return;

        _toolbarStatusDot.RemoveFromClassList("mg-status-dot--connected");
        _toolbarStatusDot.RemoveFromClassList("mg-status-dot--disconnected");
        _toolbarStatusDot.RemoveFromClassList("mg-status-dot--unknown");

        _toolbarStatusDot.AddToClassList(connected switch
        {
            true => "mg-status-dot--connected",
            false => "mg-status-dot--disconnected",
            null => "mg-status-dot--unknown"
        });

        _libraryPanel?.UpdateConnectionStatus(connected);
    }

    private async Task CheckBackendConnectionAsync()
    {
        try
        {
            var result = await MotionGenLocalBackendManager.PingBackendAsync(_settings);
            SetBackendStatus(result.ok);
        }
        catch
        {
            SetBackendStatus(false);
        }
    }

    // ── Data access helpers (reused by panels) ──

    public MotionGenGenerationItem GetSelectedHistoryItem()
    {
        if (_history == null) return null;
        return _history.sessions
            .Where(s => s != null && s.id == _selectedSessionId)
            .SelectMany(s => s.items)
            .FirstOrDefault(i => i != null && i.id == _selectedGenerationItemId);
    }

    public MotionGenGenerationSession GetSelectedSession()
    {
        return _history?.sessions?.FirstOrDefault(s => s != null && s.id == _selectedSessionId);
    }

    public static AnimationClip LoadSourceClip(MotionGenGenerationItem item)
    {
        if (item == null || string.IsNullOrWhiteSpace(item.clipAssetPath)) return null;
        return AssetDatabase.LoadAssetAtPath<AnimationClip>(item.clipAssetPath);
    }

    public static AnimationClip LoadReferenceClip(MotionGenGenerationItem item)
    {
        if (item == null || string.IsNullOrWhiteSpace(item.referenceClipAssetPath)) return null;
        return AssetDatabase.LoadAssetAtPath<AnimationClip>(item.referenceClipAssetPath);
    }

    public static AnimationClip LoadProcessedClip(MotionGenGenerationItem item)
    {
        if (item == null || string.IsNullOrWhiteSpace(item.processedClipAssetPath)) return null;
        return AssetDatabase.LoadAssetAtPath<AnimationClip>(item.processedClipAssetPath);
    }

    public static AnimationClip LoadPreferredClip(MotionGenGenerationItem item)
    {
        return HasFreshProcessedClip(item) ? LoadProcessedClip(item) : LoadSourceClip(item);
    }

    public static bool HasFreshProcessedClip(MotionGenGenerationItem item)
    {
        if (item == null || !item.postProcessingEnabled || string.IsNullOrWhiteSpace(item.processedClipAssetPath))
            return false;
        if (LoadProcessedClip(item) == null) return false;
        return item.postProcessedSourceLastWriteTicks != 0L
            && item.postProcessedSourceLastWriteTicks == GetClipAssetLastWriteTicks(item.clipAssetPath);
    }

    public static float GetClipLength(AnimationClip clip)
    {
        return clip == null ? 0f : Mathf.Max(0.01f, clip.length);
    }

    public static long GetClipAssetLastWriteTicks(string clipAssetPath)
    {
        if (string.IsNullOrWhiteSpace(clipAssetPath)) return 0L;
        var fullPath = Path.GetFullPath(clipAssetPath);
        return File.Exists(fullPath) ? File.GetLastWriteTimeUtc(fullPath).Ticks : 0L;
    }

    // ── Playback controller ──

    public void ApplyGeneratedClip(AnimationClip clip)
    {
        if (_selectedAnimator == null || clip == null) return;
        PrepareAnimatorForPlayback();

        var controller = GetOrCreatePlaybackController();
        if (controller == null) return;

        var stateMachine = controller.layers[0].stateMachine;
        var state = stateMachine.states.FirstOrDefault(e => e.state != null && e.state.name == PlaybackStateName).state;
        if (state == null) state = stateMachine.AddState(PlaybackStateName);

        state.motion = clip;
        stateMachine.defaultState = state;
        _selectedAnimator.runtimeAnimatorController = controller;
        EditorUtility.SetDirty(controller);
        AssetDatabase.SaveAssets();

        _selectedAnimator.Rebind();
        _selectedAnimator.Update(0f);
        _selectedAnimator.Play(PlaybackStateName, 0, 0f);
        _selectedAnimator.Update(0f);
    }

    private void PrepareAnimatorForPlayback()
    {
        if (_selectedAnimator == null) return;
        _selectedAnimator.enabled = true;
        _selectedAnimator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
        _selectedAnimator.applyRootMotion = true;
    }

    private static AnimatorController GetOrCreatePlaybackController()
    {
        EnsureFolders();
        var controller = AssetDatabase.LoadAssetAtPath<AnimatorController>(PlaybackControllerAssetPath);
        if (controller != null) return controller;
        return AnimatorController.CreateAnimatorControllerAtPath(PlaybackControllerAssetPath);
    }

    // ── File / asset utilities ──

    public static void EnsureFolders()
    {
        if (!AssetDatabase.IsValidFolder("Assets/MotionGen"))
            AssetDatabase.CreateFolder("Assets", "MotionGen");
        if (!AssetDatabase.IsValidFolder(GeneratedRoot))
            AssetDatabase.CreateFolder("Assets/MotionGen", "Generated");
    }

    public string ResolveGenerationName()
    {
        var trimmedName = (_settings.generationName ?? string.Empty).Trim();
        if (!string.IsNullOrWhiteSpace(trimmedName))
            return SanitizeFileName(trimmedName);

        var prefix = string.IsNullOrWhiteSpace(_settings.defaultGenerationNamePrefix)
            ? "motiongen"
            : SanitizeFileName(_settings.defaultGenerationNamePrefix.Trim());
        return $"{prefix}_{DateTime.Now:yyyyMMdd_HHmmss}";
    }

    public string ResolveExportDirectory()
    {
        _settings.EnsureDefaults();
        return Path.GetFullPath(_settings.defaultExportDirectory);
    }

    public static string NormalizeMirrorRootAssetPath(string assetPath)
    {
        var normalized = string.IsNullOrWhiteSpace(assetPath)
            ? "Assets/MotionGen/Generated/Mirrored"
            : assetPath.Replace("\\", "/").TrimEnd('/');

        if (!normalized.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase))
            normalized = "Assets/MotionGen/Generated/Mirrored";

        return normalized;
    }

    public static string EnsureAssetFolder(string assetPath)
    {
        EnsureFolders();
        var normalized = NormalizeMirrorRootAssetPath(assetPath);
        var parts = normalized.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 || !string.Equals(parts[0], "Assets", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Invalid asset path: {assetPath}");

        var currentPath = "Assets";
        for (var index = 1; index < parts.Length; index++)
        {
            var nextPath = $"{currentPath}/{parts[index]}";
            if (!AssetDatabase.IsValidFolder(nextPath))
                AssetDatabase.CreateFolder(currentPath, parts[index]);
            currentPath = nextPath;
        }

        return currentPath;
    }

    public static string GetUniqueExternalFilePath(string fullPath)
    {
        if (!File.Exists(fullPath)) return fullPath;
        var directory = Path.GetDirectoryName(fullPath) ?? string.Empty;
        var name = Path.GetFileNameWithoutExtension(fullPath);
        var extension = Path.GetExtension(fullPath);

        for (var index = 1; index < 10_000; index++)
        {
            var candidate = Path.Combine(directory, $"{name}_{index:00}{extension}");
            if (!File.Exists(candidate)) return candidate;
        }
        throw new IOException($"Unable to create unique file path for {fullPath}");
    }

    public static string SanitizeFileName(string value)
    {
        var invalidChars = Path.GetInvalidFileNameChars();
        var sanitizedChars = value.Select(ch => invalidChars.Contains(ch) ? '_' : ch).ToArray();
        var sanitized = new string(sanitizedChars).Trim();
        return string.IsNullOrWhiteSpace(sanitized) ? "motiongen" : sanitized;
    }

    public static string BuildVersionBaseName(string generationName, int index)
    {
        return $"{SanitizeFileName(generationName)}_v{index + 1:000}";
    }

    public void ExpandAndSelectLatest(MotionGenGenerationSession session)
    {
        if (session?.items == null || session.items.Count == 0) return;
        _selectedSessionId = session.id;
        _selectedGenerationItemId = session.items[0].id;
    }

    public static string TryFormatTimestamp(string createdAtUtc)
    {
        if (DateTime.TryParse(createdAtUtc, out var timestamp))
            return timestamp.ToLocalTime().ToString("g");
        return createdAtUtc;
    }

    public void InspectClip(AnimationClip clip)
    {
        if (clip == null) return;
        Selection.activeObject = clip;
        EditorGUIUtility.PingObject(clip);
    }

    public void OpenAnimationWindow(AnimationClip clip)
    {
        var animationWindowType = Type.GetType("UnityEditor.AnimationWindow,UnityEditor");
        if (animationWindowType == null) return;
        if (_selectedAnimator != null) Selection.activeGameObject = _selectedAnimator.gameObject;
        else if (clip != null) Selection.activeObject = clip;
        EditorWindow.GetWindow(animationWindowType);
    }

    public static void RevealExport(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        if (File.Exists(path) || Directory.Exists(path)) { EditorUtility.RevealInFinder(path); return; }
        var parentDirectory = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(parentDirectory) && Directory.Exists(parentDirectory))
            EditorUtility.RevealInFinder(parentDirectory);
    }

    // ── Meta parsing ──

    [Serializable]
    public class MotionReplyMeta
    {
        public string model;
        public string pipeline;
        public string prompt;
        public string translated_prompt;
        public int seed;
        public int requested_fps;
        public int native_fps;
        public int native_frame_count;
        public int native_joint_count;
        public float duration_seconds_request;
        public int batch_index;
        public int batch_count;
        public int resolved_seed;
        public string seed_mode;
        public string checkpoint;
        public string checkpoint_name;
        public string dataset_family;
        public float guidance_param;
        public string respacing;
        public int rollout_primitives;
        public bool use_predicted_joints;
        public bool fix_floor;
        public string runtime;
        public string environment_identifier;
    }

    public static MotionReplyMeta ParseMeta(string metaJson)
    {
        if (string.IsNullOrWhiteSpace(metaJson)) return null;
        try { return JsonUtility.FromJson<MotionReplyMeta>(metaJson); }
        catch { return null; }
    }

    public static string GetMotionModelDisplayName(MotionModel model)
    {
        return model switch
        {
            MotionModel.T2MGpt => "T2M-GPT",
            MotionModel.Momask => "MoMask",
            MotionModel.Mdm => "MDM",
            _ => model.ToString(),
        };
    }

    // ── UXML helpers ──

    private static string FindUxmlGuid(string filename)
    {
        var guids = AssetDatabase.FindAssets($"{filename} t:VisualTreeAsset");
        return guids.Length > 0 ? guids[0] : null;
    }

    public static VisualTreeAsset LoadUxml(string filename)
    {
        var guid = FindUxmlGuid(filename);
        if (!string.IsNullOrEmpty(guid))
        {
            var path = AssetDatabase.GUIDToAssetPath(guid);
            return AssetDatabase.LoadAssetAtPath<VisualTreeAsset>(path);
        }
        // Fallback direct path
        return AssetDatabase.LoadAssetAtPath<VisualTreeAsset>($"Assets/Plugins/MotionGen/Editor/UXML/{filename}.uxml");
    }

    public void SetStatusMessage(string message, string type = null)
    {
        Status = message;
    }
}
#endif
