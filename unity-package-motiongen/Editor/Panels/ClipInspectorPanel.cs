#if UNITY_EDITOR
using System;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using MotionGen;
namespace MotionGen.Editor;


public class ClipInspectorPanel
{
    private readonly MotionGenWindow _window;
    private VisualElement _root;
    private Image _thumbnailImage;
    private Label _clipNameLabel;
    private Label _promptPreview;
    private VisualElement _badgesContainer;
    private TextField _nameField;
    private Button _renameButton;
    private Button _saveCopyButton;
    private Button _deleteButton;
    private Label _managementStatusLabel;
    private Label _qualitySummaryLabel;
    private Label _qualityStatusLabel;
    private VisualElement _qualityContent;
    private Button _qualityReanalyseButton;
    private Label _timeLabel;
    private Slider _timeSlider;
    private ScrollView _toolContent;
    private VisualElement _metadataContent;
    private Button _editTab;
    private Button _pathTab;
    private Button _postTab;

    private EditToolPanel _editToolPanel;
    private PathToolPanel _pathToolPanel;
    private PostProcessToolPanel _postToolPanel;
    private MotionGenClipPreviewRenderer _thumbnailPreviewRenderer;

    private string _activeToolTab = "edit";
    private bool _suppressSlider;

    // Public accessor for scene overlay
    public PathToolPanel ActivePathToolPanel => _activeToolTab == "path" ? _pathToolPanel : null;

    public ClipInspectorPanel(MotionGenWindow window)
    {
        _window = window;
        _editToolPanel = new EditToolPanel(window);
        _pathToolPanel = new PathToolPanel(window);
        _postToolPanel = new PostProcessToolPanel(window);
    }

    public void Bind(VisualElement container)
    {
        var tree = MotionGenWindow.LoadUxml("ClipInspectorPanel");
        if (tree != null)
            tree.CloneTree(container);

        _root = container;

        _thumbnailImage = _root.Q<Image>("inspector__thumbnail");
        _clipNameLabel = _root.Q<Label>("inspector__clip-name");
        _promptPreview = _root.Q<Label>("inspector__prompt-preview");
        _badgesContainer = _root.Q("inspector__badges");
        _nameField = _root.Q<TextField>("inspector__name-field");
        _renameButton = _root.Q<Button>("inspector__rename-btn");
        _saveCopyButton = _root.Q<Button>("inspector__save-copy-btn");
        _deleteButton = _root.Q<Button>("inspector__delete-btn");
        _managementStatusLabel = _root.Q<Label>("inspector__manage-status");
        _qualitySummaryLabel = _root.Q<Label>("inspector__quality-summary");
        _qualityStatusLabel = _root.Q<Label>("inspector__quality-status");
        _qualityContent = _root.Q("inspector__quality-content");
        _qualityReanalyseButton = _root.Q<Button>("inspector__quality-reanalyse-btn");
        _timeLabel = _root.Q<Label>("inspector__time-label");
        _timeSlider = _root.Q<Slider>("inspector__time-slider");
        _toolContent = _root.Q<ScrollView>("inspector__tool-content");
        _metadataContent = _root.Q("inspector__metadata-content");

        if (_thumbnailImage != null)
        {
            _thumbnailImage.scaleMode = ScaleMode.ScaleToFit;
            _thumbnailImage.RegisterCallback<GeometryChangedEvent>(_ => RefreshEmbeddedPreview());
            _thumbnailImage.RegisterCallback<DetachFromPanelEvent>(_ => CleanupPreviewRenderer());
        }

        _editTab = _root.Q<Button>("tool-tab__edit");
        _pathTab = _root.Q<Button>("tool-tab__path");
        _postTab = _root.Q<Button>("tool-tab__post");

        // Apply button
        _root.Q<Button>("inspector__apply-btn")?.RegisterCallback<ClickEvent>(_ =>
        {
            var clip = MotionGenWindow.LoadPreferredClip(_window.GetSelectedHistoryItem());
            if (clip != null) _window.ApplyGeneratedClip(clip);
        });

        // Deselect button
        _root.Q<Button>("inspector__deselect-btn")?.RegisterCallback<ClickEvent>(_ => _window.ShowGenerationHub());

        _renameButton?.RegisterCallback<ClickEvent>(_ => RenameCurrentItem());
        _saveCopyButton?.RegisterCallback<ClickEvent>(_ => SaveCurrentItemCopy());
        _deleteButton?.RegisterCallback<ClickEvent>(_ => DeleteCurrentItem());

        _qualityReanalyseButton?.RegisterCallback<ClickEvent>(_ => ReanalyseCurrentSession());

        // Playback
        _root.Q<Button>("inspector__play-btn")?.RegisterCallback<ClickEvent>(_ =>
        {
            var item = _window.GetSelectedHistoryItem();
            var clip = MotionGenWindow.LoadPreferredClip(item);
            if (clip != null)
            {
                if (_window.IsScenePreviewPlaying)
                    _window.PauseScenePreview();
                else
                    _window.PlayScenePreview(clip);
            }
        });

        _root.Q<Button>("inspector__stop-btn")?.RegisterCallback<ClickEvent>(_ =>
        {
            _window.StopScenePreview();
            var clip = MotionGenWindow.LoadPreferredClip(_window.GetSelectedHistoryItem());
            var clipLength = clip != null ? MotionGenWindow.GetClipLength(clip) : 0f;
            UpdatePreviewTime(0f, clipLength);
        });

        // Time slider
        _timeSlider?.RegisterValueChangedCallback(evt =>
        {
            if (_suppressSlider) return;
            var item = _window.GetSelectedHistoryItem();
            var clip = MotionGenWindow.LoadPreferredClip(item);
            if (clip == null) return;
            var clipLength = MotionGenWindow.GetClipLength(clip);
            var time = evt.newValue * clipLength;
            _window.ScenePreviewTime = time;
            UpdatePreviewTime(time, clipLength);
            _window.SampleScenePreview(clip, time);
        });

        // Tool tabs
        _editTab?.RegisterCallback<ClickEvent>(_ => SwitchToolTab("edit"));
        _pathTab?.RegisterCallback<ClickEvent>(_ => SwitchToolTab("path"));
        _postTab?.RegisterCallback<ClickEvent>(_ => SwitchToolTab("post"));

        SwitchToolTab(_activeToolTab);
    }

    public void Refresh()
    {
        var item = _window.GetSelectedHistoryItem();
        var session = _window.GetSelectedSession();
        if (item == null)
        {
            ClearEmbeddedPreview();
            if (_clipNameLabel != null) _clipNameLabel.text = "No clip selected";
            if (_promptPreview != null) _promptPreview.text = string.Empty;
            _nameField?.SetValueWithoutNotify(string.Empty);
            _nameField?.SetEnabled(false);
            _renameButton?.SetEnabled(false);
            _saveCopyButton?.SetEnabled(false);
            _deleteButton?.SetEnabled(false);
            _badgesContainer?.Clear();
            _metadataContent?.Clear();
            SetManagementStatus(null, null);
            PopulateQuality(null, null);
            return;
        }

        if (_clipNameLabel != null)
            _clipNameLabel.text = item.displayName ?? item.clipName ?? "clip";

        _nameField?.SetValueWithoutNotify(item.displayName ?? item.clipName ?? "clip");
        _nameField?.SetEnabled(true);
        _renameButton?.SetEnabled(true);
        _saveCopyButton?.SetEnabled(!string.IsNullOrWhiteSpace(MotionGenWindow.GetPreferredClipAssetPath(item)));
        _deleteButton?.SetEnabled(true);

        if (_promptPreview != null)
            _promptPreview.text = session?.prompt ?? "";

        PopulateBadges(item);
        PopulateQuality(session, item);
        PopulateMetadata(item);

        // Update clip length display without re-binding tool panels
        var clip = MotionGenWindow.LoadPreferredClip(item);
        if (clip != null)
        {
            var clipLength = MotionGenWindow.GetClipLength(clip);
            var previewTime = Mathf.Clamp(_window.ScenePreviewTime, 0f, clipLength);
            UpdatePreviewTime(previewTime, clipLength);
        }
        else
        {
            ClearEmbeddedPreview();
        }
    }

    private void PopulateBadges(MotionGenGenerationItem item)
    {
        if (_badgesContainer == null) return;
        _badgesContainer.Clear();

        var meta = MotionGenWindow.ParseMeta(item.metaJson);
        if (meta != null && !string.IsNullOrWhiteSpace(meta.model))
        {
            var badge = new Label(meta.model);
            badge.AddToClassList("mg-badge");
            _badgesContainer.Add(badge);
        }

        var qualityBadgeText = MotionGenWindow.BuildQualityBadgeText(item.qualityReport);
        if (!string.IsNullOrWhiteSpace(qualityBadgeText))
        {
            var badge = new Label(qualityBadgeText);
            badge.AddToClassList("mg-badge");
            badge.AddToClassList("mg-badge--quality");
            badge.tooltip = MotionGenWindow.BuildQualityTooltip(item.qualityReport);
            _badgesContainer.Add(badge);
        }

        if (item.isCompositionResult)
        {
            var badge = new Label(item.compositionRole == "segment" ? "segment" : "composed");
            badge.AddToClassList("mg-badge");
            badge.AddToClassList("mg-badge--composed");
            _badgesContainer.Add(badge);
        }

        if (item.isEditResult)
        {
            var badge = new Label("edited");
            badge.AddToClassList("mg-badge");
            badge.AddToClassList("mg-badge--edited");
            _badgesContainer.Add(badge);
        }

        if (MotionGenWindow.HasFreshProcessedClip(item))
        {
            var badge = new Label("processed");
            badge.AddToClassList("mg-badge");
            badge.AddToClassList("mg-badge--processed");
            _badgesContainer.Add(badge);
        }
    }

    private void PopulateMetadata(MotionGenGenerationItem item)
    {
        if (_metadataContent == null) return;
        _metadataContent.Clear();

        var meta = MotionGenWindow.ParseMeta(item.metaJson);
        if (meta == null) return;

        AddMetaRow("Model", meta.model);
        AddMetaRow("Pipeline", meta.pipeline);
        AddMetaRow("Seed", meta.resolved_seed != 0 ? meta.resolved_seed.ToString() : meta.seed.ToString());
        AddMetaRow("FPS", $"{meta.requested_fps} (native: {meta.native_fps})");
        AddMetaRow("Frames", meta.native_frame_count.ToString());
        AddMetaRow("Joints", meta.native_joint_count.ToString());
        if (!string.IsNullOrWhiteSpace(meta.checkpoint_name))
            AddMetaRow("Checkpoint", meta.checkpoint_name);
        if (!string.IsNullOrWhiteSpace(meta.dataset_family))
            AddMetaRow("Dataset", meta.dataset_family);
        if (meta.guidance_param > 0)
            AddMetaRow("Guidance", meta.guidance_param.ToString("0.##"));
    }

    private void RenameCurrentItem()
    {
        var session = _window.GetSelectedSession();
        var item = _window.GetSelectedHistoryItem();
        if (item == null)
        {
            SetManagementStatus("Select an animation first.", "warning");
            return;
        }

        var succeeded = _window.TryRenameHistoryItem(session, item, _nameField?.value, out var message);
        if (!string.IsNullOrWhiteSpace(message))
        {
            SetManagementStatus(message, succeeded ? "success" : "warning");
            _window.Status = message;
        }

        if (succeeded)
        {
            _window.RefreshLibrary();
            Refresh();
        }
    }

    private void SaveCurrentItemCopy()
    {
        var item = _window.GetSelectedHistoryItem();
        var succeeded = _window.TrySaveHistoryItemCopy(item, out var message);
        if (!string.IsNullOrWhiteSpace(message))
        {
            SetManagementStatus(message, succeeded ? "success" : "warning");
            _window.Status = message;
        }
    }

    private void DeleteCurrentItem()
    {
        var session = _window.GetSelectedSession();
        var item = _window.GetSelectedHistoryItem();
        if (session == null || item == null)
        {
            SetManagementStatus("Select an animation first.", "warning");
            return;
        }

        var dependentCount = _window.CountDependentItems(session, item);
        var clipName = item.displayName ?? item.clipName ?? "clip";
        var dependencyWarning = dependentCount > 0
            ? $"\n\n{dependentCount} derived animation(s) reference this clip. They will remain in the library, but their source clip link will point to a deleted asset."
            : string.Empty;

        if (!EditorUtility.DisplayDialog(
                "Delete Animation",
                $"Delete '{clipName}' from the MotionGen library?{dependencyWarning}",
                "Delete",
                "Cancel"))
        {
            return;
        }

        var succeeded = _window.TryDeleteHistoryItem(session, item, out var message);
        if (!string.IsNullOrWhiteSpace(message))
        {
            _window.Status = message;
            if (!succeeded)
                SetManagementStatus(message, "error");
        }

        if (succeeded)
            _window.RefreshLibrary();
    }

    private void PopulateQuality(MotionGenGenerationSession session, MotionGenGenerationItem item)
    {
        if (_qualityContent == null)
            return;

        _qualityContent.Clear();

        if (_qualitySummaryLabel != null)
            _qualitySummaryLabel.text = string.Empty;

        var canRunAnalysis = session != null
            && _window.SelectedAnimator != null
            && _window.SelectedAnimator.isHuman
            && _window.CanAnalyseSession(session);
        _qualityReanalyseButton?.SetEnabled(canRunAnalysis);

        if (item == null)
        {
            SetQualityStatus("Select a clip to inspect quality ranking.", "info");
            return;
        }

        if (session == null)
        {
            SetQualityStatus("No session is selected for quality analysis.", "warning");
            return;
        }

        if (session.isCompositionSession)
        {
            if (_qualitySummaryLabel != null)
                _qualitySummaryLabel.text = "Unavailable for composition sessions";
            SetQualityStatus("Quality ranking is only available for generated or edited variant batches.", "info");
            return;
        }

        if (_window.SelectedAnimator == null || !_window.SelectedAnimator.isHuman)
        {
            if (_qualitySummaryLabel != null)
                _qualitySummaryLabel.text = "Animator required";
            SetQualityStatus("Select a humanoid Animator in the scene to analyse this session.", "warning");
            return;
        }

        var report = item.qualityReport;
        if (report == null || !report.analysed)
        {
            if (_qualitySummaryLabel != null)
                _qualitySummaryLabel.text = "Not analysed yet";
            SetQualityStatus("This batch has not been ranked yet. Click Reanalyse Quality to score all variants in the session.", "info");
            return;
        }

        var variantCount = session.items?.Count(candidate => candidate != null) ?? 0;
        if (_qualitySummaryLabel != null)
        {
            _qualitySummaryLabel.text = variantCount > 1
                ? $"Rank #{report.qualityRank} of {variantCount}  |  Composite {report.compositeScore:0.000}"
                : $"Composite {report.compositeScore:0.000}";
        }

        AddQualityValueRow("Prompt Intent", report.promptIntent.ToString());
        AddQualityValueRow("Composite Score", $"{report.compositeScore:0.000} (lower is better)");
        AddQualityValueRow("Sampled Frames", report.sampledFrameCount.ToString());
        AddQualityMetricBar("Foot Skating", $"{report.footSkatingDistance:0.000} m/s", report.normalizedFootSkatingDistance);
        AddQualityMetricBar("Motion Jerk", report.motionJerk.ToString("0.000"), report.normalizedMotionJerk);
        AddQualityMetricBar("Root Drift", $"{report.rootDrift:0.000} m", report.normalizedRootDrift);
        AddQualityMetricBar("Ground Penetration", $"{report.groundPenetration * 100f:0.0}%", report.normalizedGroundPenetration);
        SetQualityStatus("Bars are relative within the current session. Higher bars are better; lower raw values are better.", "info");
    }

    private void AddQualityValueRow(string label, string value)
    {
        if (_qualityContent == null || string.IsNullOrWhiteSpace(value))
            return;

        var row = new VisualElement();
        row.AddToClassList("mg-meta-row");

        var labelElement = new Label(label);
        labelElement.AddToClassList("mg-meta-row__label");
        row.Add(labelElement);

        var valueElement = new Label(value);
        valueElement.AddToClassList("mg-meta-row__value");
        row.Add(valueElement);

        _qualityContent.Add(row);
    }

    private void AddQualityMetricBar(string label, string valueText, float normalizedBadness)
    {
        if (_qualityContent == null)
            return;

        var container = new VisualElement();
        container.AddToClassList("mg-quality-metric");

        var header = new VisualElement();
        header.AddToClassList("mg-quality-metric__header");

        var labelElement = new Label(label);
        labelElement.AddToClassList("mg-quality-metric__label");
        header.Add(labelElement);

        var valueElement = new Label(valueText);
        valueElement.AddToClassList("mg-quality-metric__value");
        header.Add(valueElement);

        container.Add(header);

        var relativeQuality = (1f - Mathf.Clamp01(normalizedBadness)) * 100f;
        var progress = new ProgressBar
        {
            lowValue = 0f,
            highValue = 100f,
            value = relativeQuality,
            title = $"{relativeQuality:0}%"
        };
        progress.AddToClassList("mg-quality-metric__progress");
        container.Add(progress);

        _qualityContent.Add(container);
    }

    private void ReanalyseCurrentSession()
    {
        var session = _window.GetSelectedSession();
        if (session == null)
        {
            SetQualityStatus("No session is selected for quality analysis.", "warning");
            return;
        }

        SetQualityStatus("Analysing quality for this session...", "info");
        _window.Status = "Analysing quality...";

        try
        {
            var succeeded = _window.TryAnalyseSessionQuality(session, persistHistory: true, out var message);
            if (succeeded)
            {
                _window.ExpandAndSelectLatest(session);
                var selectedItem = _window.GetSelectedHistoryItem();
                if (selectedItem != null)
                    _window.ShowClipInspector(session.id, selectedItem.id);
                else
                    Refresh();
            }
            else
            {
                Refresh();
            }

            _window.RefreshLibrary();

            var statusType = succeeded
                ? "success"
                : (message?.IndexOf("failed", StringComparison.OrdinalIgnoreCase) >= 0 ? "error" : "warning");
            SetQualityStatus(message ?? "Quality analysis did not produce a result.", statusType);
            _window.Status = message ?? _window.Status;
        }
        catch (Exception ex)
        {
            Debug.LogError($"[MotionGen] V2 quality reanalysis failed: {ex}");
            SetQualityStatus($"Quality reanalysis failed: {ex.Message}", "error");
            _window.Status = "Quality reanalysis failed.";
        }
    }

    private void SetQualityStatus(string message, string type)
    {
        if (_qualityStatusLabel == null)
            return;

        if (string.IsNullOrWhiteSpace(message))
        {
            _qualityStatusLabel.text = string.Empty;
            _qualityStatusLabel.AddToClassList("mg-hidden");
            return;
        }

        _qualityStatusLabel.text = message;
        _qualityStatusLabel.RemoveFromClassList("mg-hidden");
        _qualityStatusLabel.RemoveFromClassList("mg-status--info");
        _qualityStatusLabel.RemoveFromClassList("mg-status--warning");
        _qualityStatusLabel.RemoveFromClassList("mg-status--error");
        _qualityStatusLabel.RemoveFromClassList("mg-status--success");
        _qualityStatusLabel.AddToClassList($"mg-status--{type}");
    }

    private void SetManagementStatus(string message, string type)
    {
        if (_managementStatusLabel == null)
            return;

        if (string.IsNullOrWhiteSpace(message) || string.IsNullOrWhiteSpace(type))
        {
            _managementStatusLabel.text = string.Empty;
            _managementStatusLabel.AddToClassList("mg-hidden");
            return;
        }

        _managementStatusLabel.text = message;
        _managementStatusLabel.RemoveFromClassList("mg-hidden");
        _managementStatusLabel.RemoveFromClassList("mg-status--info");
        _managementStatusLabel.RemoveFromClassList("mg-status--warning");
        _managementStatusLabel.RemoveFromClassList("mg-status--error");
        _managementStatusLabel.RemoveFromClassList("mg-status--success");
        _managementStatusLabel.AddToClassList($"mg-status--{type}");
    }

    private void AddMetaRow(string label, string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return;
        var row = new VisualElement();
        row.AddToClassList("mg-meta-row");
        var l = new Label(label);
        l.style.minWidth = 80;
        l.style.color = new Color(0.6f, 0.6f, 0.6f);
        row.Add(l);
        row.Add(new Label(value));
        _metadataContent.Add(row);
    }

    private void SwitchToolTab(string tab)
    {
        _activeToolTab = tab;

        SetTabActive(_editTab, tab == "edit");
        SetTabActive(_pathTab, tab == "path");
        SetTabActive(_postTab, tab == "post");

        if (_toolContent == null) return;

        // Clear and bind into the ScrollView's contentContainer so
        // Clear() actually removes previous tool content and scrolling works.
        var target = _toolContent.contentContainer;
        target.Clear();

        switch (tab)
        {
            case "edit":
                _editToolPanel.Bind(target);
                break;
            case "path":
                _pathToolPanel.Bind(target);
                break;
            case "post":
                _postToolPanel.Bind(target);
                break;
        }
    }

    private static void SetTabActive(Button tab, bool active)
    {
        if (tab == null) return;
        if (active)
            tab.AddToClassList("mg-tool-tab--active");
        else
            tab.RemoveFromClassList("mg-tool-tab--active");
    }

    public void UpdatePreviewTime(float time, float clipLength)
    {
        var safeClipLength = Mathf.Max(clipLength, 0f);
        var safeTime = safeClipLength > 0f ? Mathf.Clamp(time, 0f, safeClipLength) : 0f;

        UpdateTimeDisplay(safeTime, safeClipLength);

        if (_timeSlider != null)
        {
            _suppressSlider = true;
            _timeSlider.value = safeClipLength > 0f ? safeTime / safeClipLength : 0f;
            _suppressSlider = false;
        }

        RefreshEmbeddedPreview();
    }

    public void Cleanup()
    {
        CleanupPreviewRenderer();
    }

    private void UpdateTimeDisplay(float time, float clipLength)
    {
        if (_timeLabel != null)
            _timeLabel.text = $"{time:0.00}s / {clipLength:0.00}s";
    }

    private void RefreshEmbeddedPreview()
    {
        if (_thumbnailImage == null)
            return;

        var item = _window.GetSelectedHistoryItem();
        var clip = MotionGenWindow.LoadPreferredClip(item);
        if (clip == null)
        {
            ClearEmbeddedPreview();
            return;
        }

        var width = _thumbnailImage.resolvedStyle.width;
        var height = _thumbnailImage.resolvedStyle.height;
        if (float.IsNaN(width) || float.IsNaN(height) || width <= 0f || height <= 0f)
            return;

        _thumbnailPreviewRenderer ??= new MotionGenClipPreviewRenderer();
        var previewTexture = _window.RenderEmbeddedClipPreview(
            _thumbnailPreviewRenderer,
            clip,
            Mathf.RoundToInt(width),
            Mathf.RoundToInt(height));

        _thumbnailImage.image = previewTexture;
        _thumbnailImage.MarkDirtyRepaint();
    }

    private void ClearEmbeddedPreview()
    {
        if (_thumbnailImage != null)
            _thumbnailImage.image = null;
    }

    private void CleanupPreviewRenderer()
    {
        ClearEmbeddedPreview();
        _thumbnailPreviewRenderer?.Dispose();
        _thumbnailPreviewRenderer = null;
    }
}
#endif
