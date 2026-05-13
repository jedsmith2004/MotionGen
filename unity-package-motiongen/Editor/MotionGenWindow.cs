#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Grpc.Core;
using Motion;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using UnityEngine.UIElements;
using MotionGen;
namespace MotionGen.Editor;


public class MotionGenWindow : EditorWindow
{
    private const string GeneratedRoot = "Assets/MotionGen/Generated";
    private const string PlaybackControllerAssetPath = GeneratedRoot + "/MotionGenPlayback.controller";
    private const string PlaybackStateName = "MotionGen";
    private const string PackageRoot = "Packages/com.jedsmith.motiongen";
    private const int DefaultPathKeyCount = 4;
    private const int PathSampleCount = 40;
    private const int MaxGeneratedSessionFolderNameLength = 64;
    private const int MaxGeneratedAssetBaseNameLength = 64;
    private const int GeneratedNameHashLength = 8;

    // Shared state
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
    private Animator _scenePreviewAnimator;
    private RuntimeAnimatorController _scenePreviewAnimatorController;
    private AnimatorCullingMode _scenePreviewAnimatorCullingMode;
    private bool _scenePreviewAnimatorApplyRootMotion;
    private bool _scenePreviewAnimatorWasEnabled;
    private bool _scenePreviewAnimatorStateCaptured;
    private HumanPoseHandler _scenePreviewPoseHandler;
    private HumanPose _scenePreviewPose;
    private AnimationCurve[] _scenePreviewMuscleCurves;
    private int _scenePreviewMuscleCurveClipId;

    // In-between endpoint tracking
    private string _inbetweenStartSessionId;
    private string _inbetweenStartItemId;
    private string _inbetweenStartClipAssetPath;
    private string _inbetweenStartDisplayName;
    private string _inbetweenEndSessionId;
    private string _inbetweenEndItemId;
    private string _inbetweenEndClipAssetPath;
    private string _inbetweenEndDisplayName;

    public const string InbetweenDragPayloadKey = "MotionGen.InbetweenDragPayload";

    public sealed class InbetweenDragPayload
    {
        public string sessionId;
        public string itemId;
    }

    // Panel instances
    private LibraryPanel _libraryPanel;
    private GenerationPanel _generationPanel;
    private CompositionPanel _compositionPanel;
    private ClipInspectorPanel _clipInspectorPanel;
    private SettingsPanel _settingsPanel;
    private MotionGenSceneOverlay _sceneOverlay;

    // UI elements
    private VisualElement _root;
    private VisualElement _libraryContainer;
    private VisualElement _workspaceContainer;
    private VisualElement _settingsOverlay;
    private Label _toolbarStatus;
    private Label _toolbarPlannerBadge;
    private VisualElement _toolbarStatusDot;
    private bool _isRefreshingPlannerBadge;
    private double _nextPlannerBadgeRefreshTime;

    // Current workspace state
    public enum WorkspaceState { GenerationHub, ClipInspector }
    private WorkspaceState _workspaceState = WorkspaceState.GenerationHub;

    // Active path tool (forwarded for scene overlay)
    public PathToolPanel ActivePathToolPanel => _clipInspectorPanel?.ActivePathToolPanel;

    [MenuItem("Window/MotionGen")]
    public static void ShowWindow()
    {
        var window = GetWindow<MotionGenWindow>();
        window.titleContent = new GUIContent("MotionGen");
        window.minSize = new Vector2(700f, 450f);
        window.Show();
    }

    // Accessors for panels
    public MotionGenEditorSettings Settings => _settings;
    public MotionGenGenerationHistory History => _history;
    public Animator SelectedAnimator => _selectedAnimator;
    public bool IsGenerating { get => _isGenerating; set { _isGenerating = value; Repaint(); } }
    public string Status { get => _status; set { _status = value; UpdateStatusDisplay(); } }
    public string SelectedSessionId { get => _selectedSessionId; set => _selectedSessionId = value; }
    public string SelectedGenerationItemId { get => _selectedGenerationItemId; set => _selectedGenerationItemId = value; }
    public bool IsScenePreviewPlaying => _isScenePreviewPlaying;
    public float ScenePreviewTime { get => _scenePreviewTime; set => _scenePreviewTime = value; }

    // Installed model tracking
    private HashSet<MotionModel> _installedModels = new HashSet<MotionModel>();
    public event Action InstalledModelsChanged;
    public IReadOnlyCollection<MotionModel> InstalledModels => _installedModels;

    public bool IsModelInstalled(MotionModel model) => _installedModels.Contains(model);

    public void UpdateInstalledModels(MotionGenModelStatusSnapshot snapshot)
    {
        _installedModels.Clear();
        if (snapshot?.models != null)
        {
            foreach (var m in snapshot.models)
            {
                if (string.Equals(m.status, "installed", StringComparison.OrdinalIgnoreCase)
                    && TryParseMotionModelId(m.id, out var parsed))
                    _installedModels.Add(parsed);
            }
        }
        InstalledModelsChanged?.Invoke();
    }

    public static bool TryParseMotionModelId(string value, out MotionModel model)
    {
        var normalized = Regex.Replace(value ?? string.Empty, @"[^A-Za-z0-9]+", string.Empty)
            .Trim().ToLowerInvariant();
        switch (normalized)
        {
            case "t2mgpt": case "t2m": model = MotionModel.T2MGpt; return true;
            case "momask": case "mask": model = MotionModel.Momask; return true;
            case "mdm": model = MotionModel.Mdm; return true;
            default: model = MotionModel.T2MGpt; return false;
        }
    }

    private void CreateGUI()
    {
        _settings = MotionGenEditorSettings.GetOrCreate();
        _settings.EnsureDefaults();
        _history = MotionGenGenerationHistory.GetOrCreate();

        var uxmlPath = AssetDatabase.GUIDToAssetPath(FindUxmlGuid("MotionGenWindow"));
        if (string.IsNullOrEmpty(uxmlPath))
            uxmlPath = $"{PackageRoot}/Editor/UXML/MotionGenWindow.uxml";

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
        _toolbarPlannerBadge = _root.Q<Label>("toolbar__planner-badge");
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
                var previousAnimator = _selectedAnimator;
                var animator = evt.newValue as Animator;
                if (animator != null && animator.isHuman)
                    _selectedAnimator = animator;
                else if (evt.newValue == null)
                    { _selectedAnimator = null; StopScenePreview(); }
                else
                    { animatorField.SetValueWithoutNotify(_selectedAnimator); }

                if (_scenePreviewAnimatorStateCaptured && previousAnimator != _selectedAnimator)
                    RestoreScenePreviewAnimatorState();

                RefreshAnimatorDependentPanels();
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
        RefreshPlannerBadge();
        EditorApplication.delayCall += () =>
        {
            MotionGenLocalLlmManager.RequestBackgroundPreload(_settings);
            RefreshPlannerBadge();
        };
    }

    private void OnDisable()
    {
        _clipInspectorPanel?.Cleanup();
        StopScenePreview();
        EditorApplication.update -= OnEditorUpdate;
        if (_sceneOverlay != null)
            SceneView.duringSceneGui -= _sceneOverlay.OnSceneGUI;
        Selection.selectionChanged -= OnSelectionChanged;
    }

    // Workspace state navigation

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

    public void AutoDecomposeAndGenerate(string prompt)
    {
        _settings.compositionPrompt = prompt;
        _settings.Save();
        _compositionPanel.AutoDecomposeLocal();
    }

    public async Task AutoDecomposeAndGenerateAsync(string prompt)
    {
        _settings.compositionPrompt = prompt;
        _settings.Save();
        await _compositionPanel.DecomposeAndGenerateAsync(prompt);
    }

    public void RefreshLibrary()
    {
        _libraryPanel?.Refresh();
    }

    public bool TryCreateInbetweenConcatenationSession(
        MotionGenGenerationSession transitionSession,
        bool preserveTransitionSourceReference,
        out MotionGenGenerationSession session,
        out string error)
    {
        session = null;
        error = null;

        if (_libraryPanel == null)
        {
            error = "The library tools are unavailable.";
            return false;
        }

        return _libraryPanel.TryCreateConcatenatedInbetweenSession(
            transitionSession,
            transitionSession?.items,
            preserveTransitionSourceReference,
            out session,
            out error);
    }

    public void DeleteTransientSessionAssets(MotionGenGenerationSession session)
    {
        if (session == null)
            return;

        var deletedAnyAssets = false;

        foreach (var item in session.items ?? Enumerable.Empty<MotionGenGenerationItem>())
        {
            if (item == null)
                continue;

            if (!TryDeleteItemAssets(item, out var error))
            {
                if (!string.IsNullOrWhiteSpace(error))
                    Debug.LogWarning($"[MotionGen] Unable to clean up transient in-between asset '{item.displayName}': {error}");
                continue;
            }

            deletedAnyAssets = true;
        }

        if (!string.IsNullOrWhiteSpace(session.mirrorDirectoryAssetPath))
        {
            if (!TryDeleteAssetPath(session.mirrorDirectoryAssetPath, out var folderError))
            {
                if (!string.IsNullOrWhiteSpace(folderError))
                    Debug.LogWarning($"[MotionGen] Unable to clean up transient in-between folder '{session.mirrorDirectoryAssetPath}': {folderError}");
            }
            else
            {
                deletedAnyAssets = true;
            }
        }

        if (deletedAnyAssets)
        {
            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
        }
    }

    public int CountDependentItems(MotionGenGenerationSession session, MotionGenGenerationItem item)
    {
        if (_history == null || item == null)
            return 0;

        return _history.sessions
            .Where(candidateSession => candidateSession != null)
            .SelectMany(candidateSession => candidateSession.items ?? Enumerable.Empty<MotionGenGenerationItem>())
            .Count(candidateItem => candidateItem != null
                && candidateItem.id != item.id
                && (((candidateItem.sourceItemId ?? string.Empty) == item.id
                        && (session == null
                            || string.IsNullOrWhiteSpace(candidateItem.sourceSessionId)
                            || string.Equals(candidateItem.sourceSessionId, session.id, StringComparison.OrdinalIgnoreCase)))
                    || ((candidateItem.inbetweenStartItemId ?? string.Empty) == item.id
                        && (session == null
                            || string.IsNullOrWhiteSpace(candidateItem.inbetweenStartSessionId)
                            || string.Equals(candidateItem.inbetweenStartSessionId, session.id, StringComparison.OrdinalIgnoreCase)))
                    || ((candidateItem.inbetweenEndItemId ?? string.Empty) == item.id
                        && (session == null
                            || string.IsNullOrWhiteSpace(candidateItem.inbetweenEndSessionId)
                            || string.Equals(candidateItem.inbetweenEndSessionId, session.id, StringComparison.OrdinalIgnoreCase)))
                    || PathEquals(candidateItem.sourceClipAssetPath, item.clipAssetPath)
                    || PathEquals(candidateItem.inbetweenStartClipAssetPath, item.clipAssetPath)
                    || PathEquals(candidateItem.inbetweenEndClipAssetPath, item.clipAssetPath)
                    || PathEquals(candidateItem.referenceSourceClipAssetPath, item.clipAssetPath)));
    }

    public bool TryRenameHistoryItem(MotionGenGenerationSession session, MotionGenGenerationItem item, string requestedName, out string message)
    {
        message = null;

        if (_history == null || session == null || item == null)
        {
            message = "Select an animation first.";
            return false;
        }

        var renamedBaseName = SanitizeFileName(requestedName ?? string.Empty);
        if (string.IsNullOrWhiteSpace(renamedBaseName))
        {
            message = "Enter a valid animation name.";
            return false;
        }

        var originalClipAssetPath = NormalizeAssetPath(item.clipAssetPath);

        if (!TryValidateExternalRename(item.externalBvhPath, renamedBaseName, out var error)
            || !TryValidateAssetRename(item.mirroredBvhAssetPath, renamedBaseName, out error)
            || !TryValidateAssetRename(item.clipAssetPath, renamedBaseName, out error)
            || !TryValidateAssetRename(item.referenceClipAssetPath, renamedBaseName + "_reference", out error)
            || !TryValidateAssetRename(item.processedClipAssetPath, renamedBaseName + "_post", out error))
        {
            message = error;
            return false;
        }

        if (!TryRenameExternalFile(item.externalBvhPath, renamedBaseName, out var externalBvhPath, out error)
            || !TryRenameAssetPath(item.mirroredBvhAssetPath, renamedBaseName, out var mirroredBvhAssetPath, out error)
            || !TryRenameAssetPath(item.clipAssetPath, renamedBaseName, out var clipAssetPath, out error)
            || !TryRenameAssetPath(item.referenceClipAssetPath, renamedBaseName + "_reference", out var referenceClipAssetPath, out error)
            || !TryRenameAssetPath(item.processedClipAssetPath, renamedBaseName + "_post", out var processedClipAssetPath, out error))
        {
            message = error;
            return false;
        }

        item.displayName = renamedBaseName;
        item.clipName = renamedBaseName;
        item.externalBvhPath = externalBvhPath;
        item.mirroredBvhAssetPath = mirroredBvhAssetPath;
        item.clipAssetPath = clipAssetPath;
        item.referenceClipAssetPath = referenceClipAssetPath;
        item.processedClipAssetPath = processedClipAssetPath;

        if (PathEquals(item.referenceSourceClipAssetPath, originalClipAssetPath))
            item.referenceSourceClipAssetPath = clipAssetPath;

        UpdateReferencedSourcePaths(originalClipAssetPath, clipAssetPath);

        if (session.items != null && session.items.Count == 1)
            session.generationName = renamedBaseName;

        _history.Save();
        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();
        message = $"Renamed animation to {renamedBaseName}.";
        return true;
    }

    public bool TrySaveHistoryItemCopy(MotionGenGenerationItem item, out string message)
    {
        message = null;

        if (item == null)
        {
            message = "Select an animation first.";
            return false;
        }

        var sourceAssetPath = GetPreferredClipAssetPath(item);
        if (string.IsNullOrWhiteSpace(sourceAssetPath))
        {
            message = "No animation clip is available to save.";
            return false;
        }

        var sourceClip = AssetDatabase.LoadAssetAtPath<AnimationClip>(sourceAssetPath);
        if (sourceClip == null)
        {
            message = $"Unable to load the clip at {sourceAssetPath}.";
            return false;
        }

        var defaultName = SanitizeFileName(item.displayName ?? item.clipName ?? "motiongen");
        if (HasFreshProcessedClip(item))
            defaultName += "_post";

        var targetAssetPath = EditorUtility.SaveFilePanelInProject(
            "Save Animation Copy",
            defaultName,
            "anim",
            "Choose where to save the animation clip copy.");

        if (string.IsNullOrWhiteSpace(targetAssetPath))
            return false;

        if (PathEquals(sourceAssetPath, targetAssetPath))
        {
            message = "That animation is already stored at the selected path.";
            return false;
        }

        var existingClip = AssetDatabase.LoadAssetAtPath<AnimationClip>(targetAssetPath);
        if (existingClip != null)
        {
            EditorUtility.CopySerialized(sourceClip, existingClip);
            existingClip.name = Path.GetFileNameWithoutExtension(targetAssetPath);
            EditorUtility.SetDirty(existingClip);
        }
        else
        {
            var clipCopy = UnityEngine.Object.Instantiate(sourceClip);
            clipCopy.name = Path.GetFileNameWithoutExtension(targetAssetPath);
            AssetDatabase.CreateAsset(clipCopy, targetAssetPath);
        }

        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();

        var savedClip = AssetDatabase.LoadAssetAtPath<AnimationClip>(targetAssetPath);
        RevealAssetInProjectWindow(savedClip);

        message = $"Saved animation copy to {targetAssetPath}.";
        return true;
    }

    public bool TryDeleteHistoryItem(MotionGenGenerationSession session, MotionGenGenerationItem item, out string message)
    {
        message = null;

        if (_history == null || session == null || item == null)
        {
            message = "Select an animation first.";
            return false;
        }

        var wasSelected = string.Equals(_selectedSessionId, session.id, StringComparison.OrdinalIgnoreCase)
            && string.Equals(_selectedGenerationItemId, item.id, StringComparison.OrdinalIgnoreCase);
        if (wasSelected)
            StopScenePreview();

        if (!TryDeleteItemAssets(item, out var error))
        {
            message = error;
            return false;
        }

        session.items?.RemoveAll(candidate => candidate != null && candidate.id == item.id);
        if (session.items == null || session.items.Count == 0)
        {
            _history.sessions.RemoveAll(candidate => candidate != null && candidate.id == session.id);
            TryDeleteAssetPath(session.mirrorDirectoryAssetPath, out _);
        }
        else
        {
            TryDeleteEmptyFolder(session.mirrorDirectoryAssetPath);
        }

        _history.Save();
        RestoreSelectionAfterRemoval(session.id, item.id);
        message = $"Deleted animation {item.displayName ?? item.clipName ?? "clip"}.";
        return true;
    }

    public bool TryDeleteSession(MotionGenGenerationSession session, out string message)
    {
        message = null;

        if (_history == null || session == null)
        {
            message = "Select a batch first.";
            return false;
        }

        var wasSelected = string.Equals(_selectedSessionId, session.id, StringComparison.OrdinalIgnoreCase);
        if (wasSelected)
            StopScenePreview();

        foreach (var item in session.items?.Where(candidate => candidate != null).ToList() ?? new List<MotionGenGenerationItem>())
        {
            if (!TryDeleteItemAssets(item, out var error))
            {
                message = error;
                return false;
            }
        }

        TryDeleteAssetPath(session.mirrorDirectoryAssetPath, out _);
        _history.sessions.RemoveAll(candidate => candidate != null && candidate.id == session.id);
        _history.Save();
        RestoreSelectionAfterRemoval(session.id, null);
        message = $"Deleted batch {session.generationName ?? "session"}.";
        return true;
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

    public void ShowSettingsAndInstall(MotionModel model)
    {
        if (_settingsOverlay == null) return;
        _settingsPanel.Bind(_settingsOverlay);
        _settingsOverlay.RemoveFromClassList("mg-hidden");
    }

    // Selection tracking

    private void OnSelectionChanged()
    {
        var selectedObject = Selection.activeGameObject;
        if (selectedObject != null)
        {
            _selectedAnimator = ResolveSelectedAnimator(selectedObject);
        }
        else if (_selectedAnimator != null && _selectedAnimator.gameObject == null)
        {
            _selectedAnimator = null;
        }

        if (_scenePreviewAnimatorStateCaptured && _scenePreviewAnimator != _selectedAnimator)
            RestoreScenePreviewAnimatorState();

        // Update toolbar ObjectField
        var animatorField = _root?.Q<UnityEditor.UIElements.ObjectField>("toolbar__animator");
        if (animatorField != null)
            animatorField.SetValueWithoutNotify(_selectedAnimator);

        if (_selectedAnimator == null)
            StopScenePreview();

        RefreshAnimatorDependentPanels();
    }

    private void RefreshAnimatorDependentPanels()
    {
        _libraryPanel?.Refresh();
        if (_workspaceState == WorkspaceState.ClipInspector)
            _clipInspectorPanel?.Refresh();
    }

    // Scene preview

    public void PlayScenePreview(AnimationClip clip)
    {
        if (_selectedAnimator == null || clip == null) return;
        PrepareAnimatorForScenePreview();
        _isScenePreviewPlaying = true;
        _scenePreviewClipAssetPath = AssetDatabase.GetAssetPath(clip);
        _lastPreviewUpdateTime = EditorApplication.timeSinceStartup;
        SampleScenePreview(clip, _scenePreviewTime);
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

        _scenePreviewClipAssetPath = null;

        if (AnimationMode.InAnimationMode())
            AnimationMode.StopAnimationMode();

        RestoreScenePreviewAnimatorState();

        SceneView.RepaintAll();
    }

    public void SampleScenePreview(AnimationClip clip, float time, bool applyPathEdits = false)
    {
        if (_selectedAnimator == null || clip == null) return;

        PrepareAnimatorForScenePreview();
        _scenePreviewClipAssetPath = AssetDatabase.GetAssetPath(clip);

        if (!AnimationMode.InAnimationMode())
            AnimationMode.StartAnimationMode();

        var clampedTime = Mathf.Clamp(time, 0f, GetClipLength(clip));
        AnimationMode.BeginSampling();
        AnimationMode.SampleAnimationClip(_scenePreviewAnimator.gameObject, clip, clampedTime);
        AnimationMode.EndSampling();
        ApplySceneHumanoidPose(clip, clampedTime);
        SceneView.RepaintAll();
    }

    public RenderTexture RenderEmbeddedClipPreview(MotionGenClipPreviewRenderer renderer, AnimationClip clip, int width, int height)
    {
        if (renderer == null || clip == null)
            return null;

        var shouldRestoreScenePreview = _scenePreviewAnimatorStateCaptured
            && _scenePreviewAnimator != null
            && AnimationMode.InAnimationMode();

        if (shouldRestoreScenePreview)
            AnimationMode.StopAnimationMode();

        var texture = renderer.Render(clip, _scenePreviewTime, width, height);

        if (shouldRestoreScenePreview)
        {
            var scenePreviewClip = ResolveScenePreviewClip(clip);
            if (scenePreviewClip != null)
                SampleScenePreview(scenePreviewClip, _scenePreviewTime);
        }

        return texture;
    }

    public void RequestPreviewRefresh()
    {
        Repaint();
    }

    private void OnEditorUpdate()
    {
        if (EditorApplication.timeSinceStartup >= _nextPlannerBadgeRefreshTime)
            RefreshPlannerBadge();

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
        _clipInspectorPanel?.UpdatePreviewTime(_scenePreviewTime, clipLength);
        SampleScenePreview(clip, _scenePreviewTime);
        SceneView.RepaintAll();
    }

    private void PrepareAnimatorForScenePreview()
    {
        if (_selectedAnimator == null)
            return;

        if (_scenePreviewAnimatorStateCaptured && _scenePreviewAnimator != _selectedAnimator)
            RestoreScenePreviewAnimatorState();

        if (_scenePreviewAnimatorStateCaptured)
            return;

        _scenePreviewAnimator = _selectedAnimator;
        _scenePreviewAnimatorController = _scenePreviewAnimator.runtimeAnimatorController;
        _scenePreviewAnimatorCullingMode = _scenePreviewAnimator.cullingMode;
        _scenePreviewAnimatorApplyRootMotion = _scenePreviewAnimator.applyRootMotion;
        _scenePreviewAnimatorWasEnabled = _scenePreviewAnimator.enabled;
        _scenePreviewAnimatorStateCaptured = true;

        _scenePreviewAnimator.runtimeAnimatorController = null;
        _scenePreviewAnimator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
        _scenePreviewAnimator.applyRootMotion = false;
        _scenePreviewAnimator.enabled = true;
        _scenePreviewAnimator.Rebind();
        _scenePreviewAnimator.Update(0f);
        _scenePreviewPoseHandler = _scenePreviewAnimator.avatar != null && _scenePreviewAnimator.isHuman
            ? new HumanPoseHandler(_scenePreviewAnimator.avatar, _scenePreviewAnimator.transform)
            : null;
        _scenePreviewPose = new HumanPose();
        _scenePreviewMuscleCurves = null;
        _scenePreviewMuscleCurveClipId = 0;
    }

    private void RestoreScenePreviewAnimatorState()
    {
        if (!_scenePreviewAnimatorStateCaptured)
            return;

        if (_scenePreviewAnimator != null)
        {
            _scenePreviewAnimator.runtimeAnimatorController = _scenePreviewAnimatorController;
            _scenePreviewAnimator.cullingMode = _scenePreviewAnimatorCullingMode;
            _scenePreviewAnimator.applyRootMotion = _scenePreviewAnimatorApplyRootMotion;
            _scenePreviewAnimator.enabled = _scenePreviewAnimatorWasEnabled;

            if (_scenePreviewAnimatorWasEnabled)
            {
                _scenePreviewAnimator.Rebind();
                _scenePreviewAnimator.Update(0f);
            }
        }

        _scenePreviewAnimator = null;
        _scenePreviewAnimatorController = null;
        _scenePreviewPoseHandler = null;
        _scenePreviewPose = new HumanPose();
        _scenePreviewMuscleCurves = null;
        _scenePreviewMuscleCurveClipId = 0;
        _scenePreviewAnimatorApplyRootMotion = false;
        _scenePreviewAnimatorWasEnabled = false;
        _scenePreviewAnimatorStateCaptured = false;
    }

    private void ApplySceneHumanoidPose(AnimationClip clip, float sampleTime)
    {
        if (clip == null
            || !clip.isHumanMotion
            || _scenePreviewAnimator == null
            || !_scenePreviewAnimator.isHuman
            || _scenePreviewPoseHandler == null)
        {
            return;
        }

        EnsureScenePreviewMuscleCurves(clip);
        _scenePreviewPoseHandler.GetHumanPose(ref _scenePreviewPose);

        if (_scenePreviewPose.muscles == null || _scenePreviewPose.muscles.Length != HumanTrait.MuscleCount)
            _scenePreviewPose.muscles = new float[HumanTrait.MuscleCount];

        for (var muscleIndex = 0; muscleIndex < HumanTrait.MuscleCount; muscleIndex++)
        {
            var curve = _scenePreviewMuscleCurves[muscleIndex];
            if (curve != null)
                _scenePreviewPose.muscles[muscleIndex] = curve.Evaluate(sampleTime);
        }

        _scenePreviewPoseHandler.SetHumanPose(ref _scenePreviewPose);
    }

    private void EnsureScenePreviewMuscleCurves(AnimationClip clip)
    {
        var clipId = clip != null ? clip.GetHashCode() : 0;
        if (_scenePreviewMuscleCurves != null && _scenePreviewMuscleCurveClipId == clipId)
            return;

        _scenePreviewMuscleCurves = new AnimationCurve[HumanTrait.MuscleCount];
        _scenePreviewMuscleCurveClipId = clipId;

        if (clip == null)
            return;

        for (var muscleIndex = 0; muscleIndex < HumanTrait.MuscleCount; muscleIndex++)
            _scenePreviewMuscleCurves[muscleIndex] = GetAnimatorFloatCurve(clip, HumanTrait.MuscleName[muscleIndex]);
    }

    private static AnimationCurve GetAnimatorFloatCurve(AnimationClip clip, string propertyName)
    {
        if (clip == null || string.IsNullOrWhiteSpace(propertyName))
            return null;

        return AnimationUtility.GetEditorCurve(clip, EditorCurveBinding.FloatCurve(string.Empty, typeof(Animator), propertyName));
    }

    private static Animator ResolveSelectedAnimator(GameObject selectedObject)
    {
        if (selectedObject == null)
            return null;

        var animator = selectedObject.GetComponent<Animator>();
        if (IsValidSelectedAnimator(animator))
            return animator;

        animator = selectedObject.GetComponentInParent<Animator>();
        if (IsValidSelectedAnimator(animator))
            return animator;

        animator = selectedObject.GetComponentInChildren<Animator>();
        return IsValidSelectedAnimator(animator) ? animator : null;
    }

    private static bool IsValidSelectedAnimator(Animator animator)
    {
        return animator != null && animator.avatar != null && animator.isHuman;
    }

    private AnimationClip ResolveScenePreviewClip(AnimationClip fallbackClip)
    {
        if (!string.IsNullOrWhiteSpace(_scenePreviewClipAssetPath))
        {
            var previewClip = AssetDatabase.LoadAssetAtPath<AnimationClip>(_scenePreviewClipAssetPath);
            if (previewClip != null)
                return previewClip;
        }

        return fallbackClip;
    }

    // Status display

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

    private void RefreshPlannerBadge()
    {
        _nextPlannerBadgeRefreshTime = EditorApplication.timeSinceStartup + 2.0d;
        if (_isRefreshingPlannerBadge)
            return;

        _ = RefreshPlannerBadgeAsync();
    }

    private async Task RefreshPlannerBadgeAsync()
    {
        _isRefreshingPlannerBadge = true;

        try
        {
            var state = await QueryPlannerBadgeStateAsync();
            ApplyPlannerBadge(state.text, state.tooltip, state.className);
        }
        finally
        {
            _isRefreshingPlannerBadge = false;
        }
    }

    private async Task<(string text, string tooltip, string className)> QueryPlannerBadgeStateAsync()
    {
        if (_settings == null || !_settings.localLlmEnabled)
            return ("Planner Off", "Local planner is disabled in Settings.", "mg-toolbar__planner-badge--disabled");

        if (!MotionGenLocalLlmManager.IsLocalPlannerRuntimeInstalled(_settings))
            return ("Planner Missing", "Install the Gemma local planner runtime from Settings.", "mg-toolbar__planner-badge--error");

        var quickPing = await MotionGenLocalLlmManager.PingLocalPlannerAsync(_settings, 1.0);
        if (quickPing.ok && MotionGenLocalLlmManager.IsBackgroundPreloadInProgress)
        {
            var warmingDetail = FirstNonEmpty(
                MotionGenLocalLlmManager.BackgroundPreloadStatus,
                quickPing.message,
                "Local planner is loading the first chat in the background...");
            return ("Planner Warming", warmingDetail, "mg-toolbar__planner-badge--loading");
        }

        if (quickPing.ok && MotionGenLocalLlmManager.HasCompletedChatWarmup)
            return ("Planner Warm", FirstNonEmpty(MotionGenLocalLlmManager.BackgroundPreloadStatus, quickPing.message), "mg-toolbar__planner-badge--ready");

        if (quickPing.ok)
            return ("Planner Ready", quickPing.message, "mg-toolbar__planner-badge--ready");

        if (MotionGenLocalLlmManager.IsBackgroundPreloadInProgress)
        {
            var loadingDetail = FirstNonEmpty(
                MotionGenLocalLlmManager.BackgroundPreloadStatus,
                quickPing.message,
                MotionGenLocalLlmManager.LastPlannerLogLine,
                "Preloading local planner in the background...");
            return ("Planner Loading", loadingDetail, "mg-toolbar__planner-badge--loading");
        }

        if (MotionGenLocalLlmManager.IsPlannerProcessRunning || LooksLikeLoadingMessage(quickPing.message))
            return ("Planner Loading", quickPing.message, "mg-toolbar__planner-badge--loading");

        if (_settings.localLlmAutoStart)
            return ("Planner Standby", "Auto-start is enabled. MotionGen will preload the planner when the window opens or settings change.", "mg-toolbar__planner-badge--disabled");

        return ("Planner Manual", "Auto-start is disabled. Start the local planner from Settings before decomposing.", "mg-toolbar__planner-badge--disabled");
    }

    private void ApplyPlannerBadge(string text, string tooltip, string className)
    {
        if (_toolbarPlannerBadge == null)
            return;

        _toolbarPlannerBadge.text = string.IsNullOrWhiteSpace(text) ? "Planner" : text;
        _toolbarPlannerBadge.tooltip = string.IsNullOrWhiteSpace(tooltip) ? _toolbarPlannerBadge.text : tooltip;
        _toolbarPlannerBadge.RemoveFromClassList("mg-toolbar__planner-badge--ready");
        _toolbarPlannerBadge.RemoveFromClassList("mg-toolbar__planner-badge--loading");
        _toolbarPlannerBadge.RemoveFromClassList("mg-toolbar__planner-badge--disabled");
        _toolbarPlannerBadge.RemoveFromClassList("mg-toolbar__planner-badge--error");
        _toolbarPlannerBadge.AddToClassList(string.IsNullOrWhiteSpace(className)
            ? "mg-toolbar__planner-badge--disabled"
            : className);
    }

    private static bool LooksLikeLoadingMessage(string message)
    {
        if (string.IsNullOrWhiteSpace(message))
            return false;

        return message.IndexOf("loading", StringComparison.OrdinalIgnoreCase) >= 0
            || message.IndexOf("starting", StringComparison.OrdinalIgnoreCase) >= 0
            || message.IndexOf("warming", StringComparison.OrdinalIgnoreCase) >= 0;
    }

    private static string FirstNonEmpty(params string[] values)
    {
        if (values == null)
            return string.Empty;

        foreach (var value in values)
        {
            if (!string.IsNullOrWhiteSpace(value))
                return value;
        }

        return string.Empty;
    }

    // Data access helpers (reused by panels)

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

    public MotionGenGenerationItem FindHistoryItem(string sessionId, string itemId)
    {
        if (_history == null || string.IsNullOrWhiteSpace(itemId))
            return null;

        return _history.sessions
            .Where(session => session != null
                && (string.IsNullOrWhiteSpace(sessionId)
                    || string.Equals(session.id, sessionId, StringComparison.OrdinalIgnoreCase)))
            .SelectMany(session => session.items ?? Enumerable.Empty<MotionGenGenerationItem>())
            .FirstOrDefault(item => item != null && string.Equals(item.id, itemId, StringComparison.OrdinalIgnoreCase));
    }

    // In-between endpoint management

    public MotionGenGenerationItem ResolveInbetweenStartItem(out MotionGenGenerationSession session)
    {
        ResolveInbetweenStartClip(out session, out var item, out _);
        return item;
    }

    public MotionGenGenerationItem ResolveInbetweenEndItem(out MotionGenGenerationSession session)
    {
        ResolveInbetweenEndClip(out session, out var item, out _);
        return item;
    }

    public AnimationClip ResolveInbetweenStartClip(out MotionGenGenerationSession session, out MotionGenGenerationItem item, out string displayName)
    {
        return ResolveInbetweenEndpoint(assignStart: true, out session, out item, out displayName);
    }

    public AnimationClip ResolveInbetweenEndClip(out MotionGenGenerationSession session, out MotionGenGenerationItem item, out string displayName)
    {
        return ResolveInbetweenEndpoint(assignStart: false, out session, out item, out displayName);
    }

    public bool IsInbetweenStartClip(MotionGenGenerationSession session, MotionGenGenerationItem item)
    {
        var clipAssetPath = GetPreferredClipAssetPath(item) ?? item?.clipAssetPath;
        return MatchesInbetweenEndpoint(session, item, clipAssetPath, assignStart: true);
    }

    public bool IsInbetweenEndClip(MotionGenGenerationSession session, MotionGenGenerationItem item)
    {
        var clipAssetPath = GetPreferredClipAssetPath(item) ?? item?.clipAssetPath;
        return MatchesInbetweenEndpoint(session, item, clipAssetPath, assignStart: false);
    }

    public void AssignInbetweenEndpoint(MotionGenGenerationSession session, MotionGenGenerationItem item, bool assignStart)
    {
        if (session == null || item == null)
            return;

        var clip = LoadPreferredClip(item);
        if (clip == null)
        {
            Status = "Clip not found; cannot assign as an in-between endpoint.";
            return;
        }

        var clipAssetPath = GetPreferredClipAssetPath(item) ?? AssetDatabase.GetAssetPath(clip);
        if (MatchesInbetweenEndpoint(session, item, clipAssetPath, assignStart: !assignStart))
        {
            Status = $"That clip is already the {(assignStart ? "end" : "start")} endpoint.";
            return;
        }

        var displayName = item.displayName ?? item.clipName ?? clip.name;
        SetInbetweenEndpoint(assignStart, session.id, item.id, clipAssetPath, displayName);

        Status = $"Assigned {displayName} as the {(assignStart ? "start" : "end")} endpoint.";
        RefreshLibrary();
        _generationPanel?.SwitchToInbetweenMode();
        _generationPanel?.RefreshInbetweenState();
    }

    public void AssignInbetweenEndpoint(AnimationClip clip, bool assignStart)
    {
        if (clip == null)
            return;

        var clipAssetPath = AssetDatabase.GetAssetPath(clip);
        if (string.IsNullOrWhiteSpace(clipAssetPath))
        {
            Status = "Only AnimationClip assets from the Unity project can be used as in-between endpoints.";
            return;
        }

        if (MatchesInbetweenEndpoint(null, null, clipAssetPath, assignStart: !assignStart))
        {
            Status = $"That clip is already the {(assignStart ? "end" : "start")} endpoint.";
            return;
        }

        SetInbetweenEndpoint(assignStart, null, null, clipAssetPath, clip.name);
        Status = $"Assigned {clip.name} as the {(assignStart ? "start" : "end")} endpoint.";
        RefreshLibrary();
        _generationPanel?.SwitchToInbetweenMode();
        _generationPanel?.RefreshInbetweenState();
    }

    public void ClearInbetweenEndpoints()
    {
        ClearInbetweenEndpoint(assignStart: true, refreshUi: false);
        ClearInbetweenEndpoint(assignStart: false, refreshUi: false);
        RefreshLibrary();
        _generationPanel?.RefreshInbetweenState();
    }

    private AnimationClip ResolveInbetweenEndpoint(bool assignStart, out MotionGenGenerationSession session, out MotionGenGenerationItem item, out string displayName)
    {
        session = null;
        item = null;
        displayName = null;

        var sessionId = assignStart ? _inbetweenStartSessionId : _inbetweenEndSessionId;
        var itemId = assignStart ? _inbetweenStartItemId : _inbetweenEndItemId;
        var clipAssetPath = assignStart ? _inbetweenStartClipAssetPath : _inbetweenEndClipAssetPath;
        var storedDisplayName = assignStart ? _inbetweenStartDisplayName : _inbetweenEndDisplayName;

        if (!string.IsNullOrWhiteSpace(itemId))
        {
            item = TryResolveTrackedEndpoint(sessionId, itemId, out session);
            if (item != null)
            {
                var resolvedClip = LoadPreferredClip(item);
                var resolvedClipAssetPath = GetPreferredClipAssetPath(item) ?? clipAssetPath;
                displayName = item.displayName ?? item.clipName ?? resolvedClip?.name ?? storedDisplayName ?? "clip";
                SetInbetweenEndpoint(assignStart, session?.id, item.id, resolvedClipAssetPath, displayName);
                return resolvedClip;
            }

            if (string.IsNullOrWhiteSpace(clipAssetPath))
            {
                ClearInbetweenEndpoint(assignStart, refreshUi: false);
                return null;
            }

            SetInbetweenEndpoint(assignStart, null, null, clipAssetPath, storedDisplayName);
        }

        if (string.IsNullOrWhiteSpace(clipAssetPath))
            return null;

        var clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(clipAssetPath);
        if (clip == null)
        {
            ClearInbetweenEndpoint(assignStart, refreshUi: false);
            return null;
        }

        displayName = string.IsNullOrWhiteSpace(storedDisplayName) ? clip.name : storedDisplayName;
        SetInbetweenEndpoint(assignStart, null, null, clipAssetPath, displayName);
        return clip;
    }

    private MotionGenGenerationItem TryResolveTrackedEndpoint(string sessionId, string itemId, out MotionGenGenerationSession session)
    {
        session = null;
        if (_history == null || string.IsNullOrEmpty(itemId))
            return null;

        session = _history.sessions?.FirstOrDefault(s =>
            s != null && string.Equals(s.id, sessionId, StringComparison.OrdinalIgnoreCase));
        if (session == null)
            return null;

        return session.items?.FirstOrDefault(i =>
            i != null && string.Equals(i.id, itemId, StringComparison.OrdinalIgnoreCase));
    }

    private void SetInbetweenEndpoint(bool assignStart, string sessionId, string itemId, string clipAssetPath, string displayName)
    {
        if (assignStart)
        {
            _inbetweenStartSessionId = sessionId;
            _inbetweenStartItemId = itemId;
            _inbetweenStartClipAssetPath = clipAssetPath;
            _inbetweenStartDisplayName = displayName;
            return;
        }

        _inbetweenEndSessionId = sessionId;
        _inbetweenEndItemId = itemId;
        _inbetweenEndClipAssetPath = clipAssetPath;
        _inbetweenEndDisplayName = displayName;
    }

    private void ClearInbetweenEndpoint(bool assignStart, bool refreshUi)
    {
        SetInbetweenEndpoint(assignStart, null, null, null, null);

        if (!refreshUi)
            return;

        RefreshLibrary();
        _generationPanel?.RefreshInbetweenState();
    }

    private bool MatchesInbetweenEndpoint(MotionGenGenerationSession session, MotionGenGenerationItem item, string clipAssetPath, bool assignStart)
    {
        var trackedSessionId = assignStart ? _inbetweenStartSessionId : _inbetweenEndSessionId;
        var trackedItemId = assignStart ? _inbetweenStartItemId : _inbetweenEndItemId;
        var trackedClipAssetPath = assignStart ? _inbetweenStartClipAssetPath : _inbetweenEndClipAssetPath;

        if (!string.IsNullOrWhiteSpace(trackedItemId)
            && string.Equals(item?.id, trackedItemId, StringComparison.OrdinalIgnoreCase)
            && string.Equals(session?.id, trackedSessionId, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return PathEquals(trackedClipAssetPath, clipAssetPath);
    }

    public bool CanAnalyseSession(MotionGenGenerationSession session)
    {
        return session != null
            && !session.isCompositionSession
            && session.items != null
            && session.items.Any(item => item != null && LoadPreferredClip(item) != null);
    }

    public bool TryAutoAnalyseSessionQuality(MotionGenGenerationSession session, bool persistHistory, out string message)
    {
        message = null;

        var qualitySettings = _settings?.qualitySettings;
        if (qualitySettings == null || !qualitySettings.enableAutoAnalysis || session == null || session.isCompositionSession)
            return false;

        if (_selectedAnimator == null || !_selectedAnimator.isHuman)
        {
            message = "Quality ranking skipped because no humanoid Animator is selected.";
            return false;
        }

        if (!TryAnalyseSessionQuality(session, persistHistory, out message))
            return false;

        message = session.items != null && session.items.Count > 1
            ? $"Auto-ranked {session.items.Count} variants."
            : message;
        return true;
    }

    public bool TryAnalyseSessionQuality(MotionGenGenerationSession session, bool persistHistory, out string message)
    {
        message = null;

        if (session == null)
        {
            message = "No session is selected for quality analysis.";
            return false;
        }

        if (session.isCompositionSession)
        {
            message = "Quality ranking is only available for generated or edited variant batches.";
            return false;
        }

        if (_selectedAnimator == null || !_selectedAnimator.isHuman)
        {
            message = "Quality analysis requires a selected humanoid Animator in the scene.";
            return false;
        }

        var qualitySettings = _settings?.qualitySettings?.Clone() ?? new MotionQualitySettings();
        qualitySettings.EnsureDefaults();

        var analysableItems = session.items
            .Where(item => item != null && LoadPreferredClip(item) != null)
            .ToList();

        if (analysableItems.Count == 0)
        {
            message = "The selected session does not contain any analysable clips.";
            return false;
        }

        foreach (var item in analysableItems)
        {
            var clip = LoadPreferredClip(item);
            var prompt = !string.IsNullOrWhiteSpace(item.editPrompt) ? item.editPrompt : session.prompt;
            if (!MotionGenQualityAnalyser.TryAnalyse(clip, _selectedAnimator, qualitySettings, prompt, out var report, out var error))
            {
                message = error ?? $"Quality analysis failed for {item.displayName}.";
                return false;
            }

            item.qualityReport = report;
        }

        MotionGenQualityAnalyser.ApplyCompositeScores(analysableItems.Select(item => item.qualityReport).ToList(), qualitySettings);

        if (analysableItems.Count > 1)
        {
            var rankLookup = analysableItems
                .Where(item => item.qualityReport != null)
                .ToDictionary(item => item.id, item => item.qualityReport.qualityRank);

            session.items = session.items
                .OrderBy(item => item != null && rankLookup.TryGetValue(item.id, out var rank) ? rank : int.MaxValue)
                .ThenBy(item => item?.displayName)
                .ToList();
        }

        if (persistHistory)
            _history?.Save();

        message = analysableItems.Count > 1
            ? $"Analysed {analysableItems.Count} variants and updated their ranking."
            : $"Analysed {analysableItems.Count} variant.";
        return true;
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

    public static string GetPreferredClipAssetPath(MotionGenGenerationItem item)
    {
        if (item == null)
            return null;

        return HasFreshProcessedClip(item)
            ? NormalizeAssetPath(item.processedClipAssetPath)
            : NormalizeAssetPath(item.clipAssetPath);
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

    // Playback controller

    public void ApplyGeneratedClip(AnimationClip clip)
    {
        if (_selectedAnimator == null || clip == null) return;
        StopScenePreview(resetTime: false);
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

    // File / asset utilities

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

    public static string BuildSessionFolderName(string generationName, string sessionId)
    {
        return BuildSuffixedFileSystemName(
            generationName,
            "_" + SanitizeFileName(sessionId),
            MaxGeneratedSessionFolderNameLength);
    }

    public static string BuildFileSystemBaseName(string generationName)
    {
        return ShortenFileSystemName(generationName, MaxGeneratedAssetBaseNameLength);
    }

    public static string BuildVersionBaseName(string generationName, int index)
    {
        return BuildSuffixedFileSystemName(
            generationName,
            $"_v{index + 1:000}",
            MaxGeneratedAssetBaseNameLength);
    }

    public static string BuildSegmentBaseName(string generationName, int index)
    {
        return BuildSuffixedFileSystemName(
            generationName,
            $"_seg{index + 1:00}",
            MaxGeneratedAssetBaseNameLength);
    }

    public static string BuildComposedBaseName(string generationName)
    {
        return BuildSuffixedFileSystemName(
            generationName,
            "_composed",
            MaxGeneratedAssetBaseNameLength);
    }

    private static string BuildSuffixedFileSystemName(string value, string suffix, int maxLength)
    {
        var safeSuffix = SanitizeFileName(suffix);
        var maxBaseLength = Math.Max(1, maxLength - safeSuffix.Length);
        return ShortenFileSystemName(value, maxBaseLength) + safeSuffix;
    }

    private static string ShortenFileSystemName(string value, int maxLength)
    {
        var sanitized = SanitizeFileName(value);
        if (sanitized.Length <= maxLength)
            return sanitized;

        var hashSuffix = "_" + ComputeGeneratedNameHash(sanitized);
        var prefixLength = Math.Max(1, maxLength - hashSuffix.Length);
        return sanitized.Substring(0, prefixLength) + hashSuffix;
    }

    private static string ComputeGeneratedNameHash(string value)
    {
        using var md5 = MD5.Create();
        var hashBytes = md5.ComputeHash(Encoding.UTF8.GetBytes(value));
        var hash = BitConverter.ToString(hashBytes).Replace("-", string.Empty).ToLowerInvariant();
        return hash.Substring(0, GeneratedNameHashLength);
    }

    private void UpdateReferencedSourcePaths(string oldClipAssetPath, string newClipAssetPath)
    {
        if (_history == null || string.IsNullOrWhiteSpace(oldClipAssetPath) || PathEquals(oldClipAssetPath, newClipAssetPath))
            return;

        foreach (var session in _history.sessions.Where(candidate => candidate != null))
        {
            foreach (var item in (session.items ?? new List<MotionGenGenerationItem>()).Where(candidate => candidate != null))
            {
                if (PathEquals(item.sourceClipAssetPath, oldClipAssetPath))
                    item.sourceClipAssetPath = newClipAssetPath;

                if (PathEquals(item.inbetweenStartClipAssetPath, oldClipAssetPath))
                    item.inbetweenStartClipAssetPath = newClipAssetPath;

                if (PathEquals(item.inbetweenEndClipAssetPath, oldClipAssetPath))
                    item.inbetweenEndClipAssetPath = newClipAssetPath;

                if (PathEquals(item.referenceSourceClipAssetPath, oldClipAssetPath))
                    item.referenceSourceClipAssetPath = newClipAssetPath;
            }
        }
    }

    private void RestoreSelectionAfterRemoval(string removedSessionId, string removedItemId)
    {
        var removedSelection = string.Equals(_selectedSessionId, removedSessionId, StringComparison.OrdinalIgnoreCase)
            && (string.IsNullOrWhiteSpace(removedItemId)
                || string.Equals(_selectedGenerationItemId, removedItemId, StringComparison.OrdinalIgnoreCase));

        if (!removedSelection)
            return;

        var fallbackSession = _history?.sessions?.FirstOrDefault(candidate => candidate != null && candidate.items != null && candidate.items.Count > 0);
        if (fallbackSession != null)
        {
            _selectedSessionId = fallbackSession.id;
            _selectedGenerationItemId = fallbackSession.items[0].id;

            if (_workspaceState == WorkspaceState.ClipInspector)
                ShowClipInspector(fallbackSession.id, fallbackSession.items[0].id);

            return;
        }

        _selectedSessionId = null;
        _selectedGenerationItemId = null;
        ShowGenerationHub();
    }

    private static bool TryDeleteItemAssets(MotionGenGenerationItem item, out string error)
    {
        error = null;

        var assetPaths = new[]
        {
            item?.processedClipAssetPath,
            item?.referenceClipAssetPath,
            item?.clipAssetPath,
            item?.mirroredBvhAssetPath,
        }
            .Select(NormalizeAssetPath)
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        foreach (var assetPath in assetPaths)
        {
            if (!TryDeleteAssetPath(assetPath, out error))
                return false;
        }

        return TryDeleteExternalFile(item?.externalBvhPath, out error);
    }

    private static bool TryDeleteAssetPath(string assetPath, out string error)
    {
        error = null;
        var normalizedPath = NormalizeAssetPath(assetPath);
        if (string.IsNullOrWhiteSpace(normalizedPath))
            return true;

        if (AssetDatabase.LoadMainAssetAtPath(normalizedPath) == null && !AssetDatabase.IsValidFolder(normalizedPath))
            return true;

        if (!AssetDatabase.DeleteAsset(normalizedPath))
        {
            error = $"Unable to delete asset at {normalizedPath}.";
            return false;
        }

        return true;
    }

    private static bool TryDeleteExternalFile(string path, out string error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(path))
            return true;

        var fullPath = Path.GetFullPath(path);
        if (!File.Exists(fullPath))
            return true;

        try
        {
            File.Delete(fullPath);
            return true;
        }
        catch (Exception ex)
        {
            error = $"Unable to delete file at {fullPath}: {ex.Message}";
            return false;
        }
    }

    private static void TryDeleteEmptyFolder(string assetFolderPath)
    {
        var normalizedPath = NormalizeAssetPath(assetFolderPath);
        if (string.IsNullOrWhiteSpace(normalizedPath) || !AssetDatabase.IsValidFolder(normalizedPath))
            return;

        var fullPath = Path.GetFullPath(normalizedPath);
        if (Directory.Exists(fullPath) && !Directory.EnumerateFileSystemEntries(fullPath).Any())
            AssetDatabase.DeleteAsset(normalizedPath);
    }

    private static bool TryValidateAssetRename(string assetPath, string newFileName, out string error)
    {
        error = null;
        var normalizedPath = NormalizeAssetPath(assetPath);
        if (string.IsNullOrWhiteSpace(normalizedPath) || AssetDatabase.LoadMainAssetAtPath(normalizedPath) == null)
            return true;

        var targetPath = BuildSiblingAssetPath(normalizedPath, newFileName);
        if (PathEquals(normalizedPath, targetPath))
            return true;

        if (AssetDatabase.LoadMainAssetAtPath(targetPath) != null)
        {
            error = $"An asset named {Path.GetFileName(targetPath)} already exists.";
            return false;
        }

        return true;
    }

    private static bool TryRenameAssetPath(string assetPath, string newFileName, out string renamedPath, out string error)
    {
        error = null;
        renamedPath = NormalizeAssetPath(assetPath);
        if (string.IsNullOrWhiteSpace(renamedPath) || AssetDatabase.LoadMainAssetAtPath(renamedPath) == null)
            return true;

        var targetPath = BuildSiblingAssetPath(renamedPath, newFileName);
        if (PathEquals(renamedPath, targetPath))
        {
            renamedPath = targetPath;
            return true;
        }

        var renameError = AssetDatabase.RenameAsset(renamedPath, newFileName);
        if (!string.IsNullOrWhiteSpace(renameError))
        {
            error = renameError;
            return false;
        }

        renamedPath = targetPath;
        return true;
    }

    private static bool TryValidateExternalRename(string path, string newFileName, out string error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(path))
            return true;

        var fullPath = Path.GetFullPath(path);
        if (!File.Exists(fullPath))
            return true;

        var targetPath = BuildSiblingFilePath(fullPath, newFileName);
        if (PathEquals(fullPath, targetPath))
            return true;

        if (File.Exists(targetPath))
        {
            error = $"A file named {Path.GetFileName(targetPath)} already exists.";
            return false;
        }

        return true;
    }

    private static bool TryRenameExternalFile(string path, string newFileName, out string renamedPath, out string error)
    {
        error = null;
        renamedPath = path;
        if (string.IsNullOrWhiteSpace(path))
            return true;

        var fullPath = Path.GetFullPath(path);
        if (!File.Exists(fullPath))
        {
            renamedPath = fullPath;
            return true;
        }

        var targetPath = BuildSiblingFilePath(fullPath, newFileName);
        if (PathEquals(fullPath, targetPath))
        {
            renamedPath = targetPath;
            return true;
        }

        try
        {
            File.Move(fullPath, targetPath);
            renamedPath = targetPath;
            return true;
        }
        catch (Exception ex)
        {
            error = $"Unable to rename file {Path.GetFileName(fullPath)}: {ex.Message}";
            return false;
        }
    }

    private static string NormalizeAssetPath(string assetPath)
    {
        return string.IsNullOrWhiteSpace(assetPath)
            ? assetPath
            : assetPath.Replace("\\", "/");
    }

    private static string BuildSiblingAssetPath(string assetPath, string newFileName)
    {
        var normalizedPath = NormalizeAssetPath(assetPath);
        var directory = Path.GetDirectoryName(normalizedPath)?.Replace("\\", "/") ?? "Assets";
        return $"{directory}/{newFileName}{Path.GetExtension(normalizedPath)}";
    }

    private static string BuildSiblingFilePath(string fullPath, string newFileName)
    {
        var directory = Path.GetDirectoryName(fullPath) ?? string.Empty;
        return Path.Combine(directory, newFileName + Path.GetExtension(fullPath));
    }

    private static bool PathEquals(string left, string right)
    {
        if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right))
            return false;

        return string.Equals(
            NormalizeAssetPath(left),
            NormalizeAssetPath(right),
            StringComparison.OrdinalIgnoreCase);
    }

    public void ExpandAndSelectLatest(MotionGenGenerationSession session)
    {
        if (session?.items == null || session.items.Count == 0) return;
        _libraryPanel?.ExpandSession(session.id);
        _selectedSessionId = session.id;
        _selectedGenerationItemId = session.items[0].id;
    }

    public static string TryFormatTimestamp(string createdAtUtc)
    {
        if (DateTime.TryParse(createdAtUtc, out var timestamp))
            return timestamp.ToLocalTime().ToString("g");
        return createdAtUtc;
    }

    public static void RevealAssetInProjectWindow(UnityEngine.Object asset)
    {
        if (asset == null) return;

        EditorUtility.FocusProjectWindow();
        Selection.activeObject = asset;
        ProjectWindowUtil.ShowCreatedAsset(asset);
        EditorGUIUtility.PingObject(asset);
    }

    public void InspectClip(AnimationClip clip)
    {
        RevealAssetInProjectWindow(clip);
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

    // Meta parsing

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
        public float window_start_seconds;
        public float fill_duration_seconds;
        public int fill_frame_count;
        public int start_anchor_frames;
        public int end_anchor_frames;
        public int source_start_frame_count;
        public int source_end_frame_count;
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

    public static string BuildQualityBadgeText(MotionQualityReport report)
    {
        return report != null && report.analysed && report.qualityRank > 0
            ? $"#{report.qualityRank}"
            : string.Empty;
    }

    public static string BuildQualityTooltip(MotionQualityReport report)
    {
        if (report == null || !report.analysed)
            return string.Empty;

        return string.Join(
            "\n",
            $"Rank: #{report.qualityRank}",
            $"Composite: {report.compositeScore:0.000} (lower is better)",
            $"Foot skating: {report.footSkatingDistance:0.000} m/s",
            $"Motion jerk: {report.motionJerk:0.000}",
            $"Root drift: {report.rootDrift:0.000} m",
            $"Ground penetration: {report.groundPenetration * 100f:0.0}%",
            $"Intent: {report.promptIntent}");
    }

    public static string CombineStatusMessage(string baseMessage, string detail)
    {
        return string.IsNullOrWhiteSpace(detail)
            ? baseMessage
            : $"{baseMessage} {detail}";
    }

    // UXML helpers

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
        return AssetDatabase.LoadAssetAtPath<VisualTreeAsset>($"{PackageRoot}/Editor/UXML/{filename}.uxml");
    }

    public void SetStatusMessage(string message, string type = null)
    {
        Status = message;
    }
}
#endif
