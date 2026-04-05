#if UNITY_EDITOR
using System;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

public class ClipInspectorPanel
{
    private readonly MotionGenWindowV2 _window;
    private VisualElement _root;
    private Label _clipNameLabel;
    private Label _promptPreview;
    private VisualElement _badgesContainer;
    private Label _timeLabel;
    private Slider _timeSlider;
    private VisualElement _toolContent;
    private VisualElement _metadataContent;
    private Button _editTab;
    private Button _pathTab;
    private Button _postTab;

    private EditToolPanel _editToolPanel;
    private PathToolPanel _pathToolPanel;
    private PostProcessToolPanel _postToolPanel;

    private string _activeToolTab = "edit";
    private bool _suppressSlider;

    // Public accessor for scene overlay
    public PathToolPanel ActivePathToolPanel => _activeToolTab == "path" ? _pathToolPanel : null;

    public ClipInspectorPanel(MotionGenWindowV2 window)
    {
        _window = window;
        _editToolPanel = new EditToolPanel(window);
        _pathToolPanel = new PathToolPanel(window);
        _postToolPanel = new PostProcessToolPanel(window);
    }

    public void Bind(VisualElement container)
    {
        var tree = MotionGenWindowV2.LoadUxml("ClipInspectorPanel");
        if (tree != null)
            tree.CloneTree(container);

        _root = container;

        _clipNameLabel = _root.Q<Label>("inspector__clip-name");
        _promptPreview = _root.Q<Label>("inspector__prompt-preview");
        _badgesContainer = _root.Q("inspector__badges");
        _timeLabel = _root.Q<Label>("inspector__time-label");
        _timeSlider = _root.Q<Slider>("inspector__time-slider");
        _toolContent = _root.Q<ScrollView>("inspector__tool-content");
        _metadataContent = _root.Q("inspector__metadata-content");

        _editTab = _root.Q<Button>("tool-tab__edit");
        _pathTab = _root.Q<Button>("tool-tab__path");
        _postTab = _root.Q<Button>("tool-tab__post");

        // Apply button
        _root.Q<Button>("inspector__apply-btn")?.RegisterCallback<ClickEvent>(_ =>
        {
            var clip = MotionGenWindowV2.LoadPreferredClip(_window.GetSelectedHistoryItem());
            if (clip != null) _window.ApplyGeneratedClip(clip);
        });

        // Deselect button
        _root.Q<Button>("inspector__deselect-btn")?.RegisterCallback<ClickEvent>(_ => _window.ShowGenerationHub());

        // Playback
        _root.Q<Button>("inspector__play-btn")?.RegisterCallback<ClickEvent>(_ =>
        {
            var item = _window.GetSelectedHistoryItem();
            var clip = MotionGenWindowV2.LoadPreferredClip(item);
            if (clip != null)
            {
                if (_window.IsScenePreviewPlaying)
                    _window.PauseScenePreview();
                else
                    _window.PlayScenePreview(clip);
            }
        });

        _root.Q<Button>("inspector__stop-btn")?.RegisterCallback<ClickEvent>(_ => _window.StopScenePreview());

        // Time slider
        _timeSlider?.RegisterValueChangedCallback(evt =>
        {
            if (_suppressSlider) return;
            var item = _window.GetSelectedHistoryItem();
            var clip = MotionGenWindowV2.LoadPreferredClip(item);
            if (clip == null) return;
            var clipLength = MotionGenWindowV2.GetClipLength(clip);
            var time = evt.newValue * clipLength;
            _window.ScenePreviewTime = time;
            _window.SampleScenePreview(clip, time);
            UpdateTimeDisplay(time, clipLength);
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
            if (_clipNameLabel != null) _clipNameLabel.text = "No clip selected";
            return;
        }

        if (_clipNameLabel != null)
            _clipNameLabel.text = item.displayName ?? item.clipName ?? "clip";

        if (_promptPreview != null)
            _promptPreview.text = session?.prompt ?? "";

        PopulateBadges(item);
        PopulateMetadata(item);

        // Update clip length display without re-binding tool panels
        var clip = MotionGenWindowV2.LoadPreferredClip(item);
        if (clip != null)
        {
            var clipLength = MotionGenWindowV2.GetClipLength(clip);
            UpdatePreviewTime(0f, clipLength);
        }
    }

    private void PopulateBadges(MotionGenGenerationItem item)
    {
        if (_badgesContainer == null) return;
        _badgesContainer.Clear();

        var meta = MotionGenWindowV2.ParseMeta(item.metaJson);
        if (meta != null && !string.IsNullOrWhiteSpace(meta.model))
        {
            var badge = new Label(meta.model);
            badge.AddToClassList("mg-badge");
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

        if (MotionGenWindowV2.HasFreshProcessedClip(item))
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

        var meta = MotionGenWindowV2.ParseMeta(item.metaJson);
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
        _toolContent.Clear();

        switch (tab)
        {
            case "edit":
                _editToolPanel.Bind(_toolContent);
                break;
            case "path":
                _pathToolPanel.Bind(_toolContent);
                break;
            case "post":
                _postToolPanel.Bind(_toolContent);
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
        UpdateTimeDisplay(time, clipLength);

        if (_timeSlider != null && clipLength > 0)
        {
            _suppressSlider = true;
            _timeSlider.value = time / clipLength;
            _suppressSlider = false;
        }
    }

    private void UpdateTimeDisplay(float time, float clipLength)
    {
        if (_timeLabel != null)
            _timeLabel.text = $"{time:0.00}s / {clipLength:0.00}s";
    }
}
#endif
