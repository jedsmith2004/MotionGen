#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using MotionGen;
namespace MotionGen.Editor;


public class PostProcessToolPanel
{
    private readonly MotionGenWindow _window;
    private VisualElement _root;

    // Settings controls
    private Toggle _enabledToggle;
    private Toggle _rootSmoothEnable;
    private SliderInt _rootWindow;
    private Slider _rootBlend;
    private Toggle _motionSmoothEnable;
    private SliderInt _motionWindow;
    private Slider _motionBlend;
    private Toggle _gaussianSmoothing;
    private Toggle _contactEnable;
    private Toggle _contactFeet;
    private Toggle _contactHands;
    private Slider _velocityThreshold;
    private Slider _heightThreshold;
    private Slider _minDuration;
    private SliderInt _ikIterations;
    private Toggle _groundEnable;
    private Slider _groundPlaneY;
    private Slider _maxRootDrop;

    // Contact review
    private VisualElement _contactsContainer;
    private Label _noContactsLabel;
    private Label _statusLabel;
    private Label _activeLabel;

    public PostProcessToolPanel(MotionGenWindow window)
    {
        _window = window;
    }

    public void Bind(VisualElement container)
    {
        var tree = MotionGenWindow.LoadUxml("PostProcessToolPanel");
        if (tree != null)
            tree.CloneTree(container);

        _root = container;

        // Clip variant fields
        var item = _window.GetSelectedHistoryItem();

        var sourceField = _root.Q<UnityEditor.UIElements.ObjectField>("post__source-clip");
        var refField = _root.Q<UnityEditor.UIElements.ObjectField>("post__reference-clip");
        var procField = _root.Q<UnityEditor.UIElements.ObjectField>("post__processed-clip");
        _activeLabel = _root.Q<Label>("post__active-label");

        if (sourceField != null)
        {
            sourceField.objectType = typeof(AnimationClip);
            sourceField.value = MotionGenWindow.LoadSourceClip(item);
            sourceField.SetEnabled(false);
        }
        if (refField != null)
        {
            refField.objectType = typeof(AnimationClip);
            refField.value = MotionGenWindow.LoadReferenceClip(item);
            refField.SetEnabled(false);
        }
        if (procField != null)
        {
            procField.objectType = typeof(AnimationClip);
            procField.value = MotionGenWindow.LoadProcessedClip(item);
            procField.SetEnabled(false);
        }

        UpdateActiveLabel(item);

        // Settings toggles + sliders
        _enabledToggle = _root.Q<Toggle>("post__enabled");
        _rootSmoothEnable = _root.Q<Toggle>("post__root-smooth-enable");
        _rootWindow = _root.Q<SliderInt>("post__root-window");
        _rootBlend = _root.Q<Slider>("post__root-blend");
        _motionSmoothEnable = _root.Q<Toggle>("post__motion-smooth-enable");
        _motionWindow = _root.Q<SliderInt>("post__motion-window");
        _motionBlend = _root.Q<Slider>("post__motion-blend");
        _gaussianSmoothing = _root.Q<Toggle>("post__gaussian-smoothing");
        _contactEnable = _root.Q<Toggle>("post__contact-enable");
        _contactFeet = _root.Q<Toggle>("post__contact-feet");
        _contactHands = _root.Q<Toggle>("post__contact-hands");
        _velocityThreshold = _root.Q<Slider>("post__velocity-threshold");
        _heightThreshold = _root.Q<Slider>("post__height-threshold");
        _minDuration = _root.Q<Slider>("post__min-duration");
        _ikIterations = _root.Q<SliderInt>("post__ik-iterations");
        _groundEnable = _root.Q<Toggle>("post__ground-enable");
        _groundPlaneY = _root.Q<Slider>("post__ground-plane-y");
        _maxRootDrop = _root.Q<Slider>("post__max-root-drop");

        _contactsContainer = _root.Q("post__contacts-container");
        _noContactsLabel = _root.Q<Label>("post__no-contacts");
        _statusLabel = _root.Q<Label>("post__status");

        // Load existing settings from item
        LoadSettingsFromItem(item);

        // Register change callbacks
        RegisterSettingsCallbacks(item);

        // Buttons
        _root.Q<Button>("post__detect-btn")?.RegisterCallback<ClickEvent>(_ => DetectContacts());
        _root.Q<Button>("post__clear-contacts-btn")?.RegisterCallback<ClickEvent>(_ => ClearContacts());
        _root.Q<Button>("post__apply-btn")?.RegisterCallback<ClickEvent>(_ => ApplyPostProcessing());

        RebuildContactRows(item);
    }

    private void LoadSettingsFromItem(MotionGenGenerationItem item)
    {
        if (item == null) return;

        item.postProcessSettings ??= new MotionGenPostProcessSettings();
        item.postProcessSettings.EnsureDefaults();
        var s = item.postProcessSettings;

        SetToggle(_enabledToggle, item.postProcessingEnabled);
        SetToggle(_rootSmoothEnable, s.enableRootSmoothing);
        SetSliderInt(_rootWindow, s.rootSmoothingWindow);
        SetSlider(_rootBlend, s.rootSmoothingBlend);
        SetToggle(_motionSmoothEnable, s.enableMotionSmoothing);
        SetSliderInt(_motionWindow, s.motionSmoothingWindow);
        SetSlider(_motionBlend, s.motionSmoothingBlend);
        SetToggle(_gaussianSmoothing, s.useGaussianSmoothing);
        SetToggle(_contactEnable, s.enableContactLocking);
        SetToggle(_contactFeet, s.contactLockFeet);
        SetToggle(_contactHands, s.contactLockHands);
        SetSlider(_velocityThreshold, s.contactVelocityThreshold);
        SetSlider(_heightThreshold, s.contactHeightThreshold);
        SetSlider(_minDuration, s.contactMinDuration);
        SetSliderInt(_ikIterations, s.ikIterations);
        SetToggle(_groundEnable, s.enableGroundEnforcement);
        SetSlider(_groundPlaneY, s.groundPlaneY);
        SetSlider(_maxRootDrop, s.maxRootYDropFraction);
    }

    private void RegisterSettingsCallbacks(MotionGenGenerationItem item)
    {
        if (item == null) return;

        _enabledToggle?.RegisterValueChangedCallback(evt =>
        {
            item.postProcessingEnabled = evt.newValue;
            PersistState(item);
        });

        Action saveAction = () =>
        {
            SaveSettingsToItem(item);
            PersistState(item);
        };

        _rootSmoothEnable?.RegisterValueChangedCallback(_ => saveAction());
        _rootWindow?.RegisterValueChangedCallback(_ => saveAction());
        _rootBlend?.RegisterValueChangedCallback(_ => saveAction());
        _motionSmoothEnable?.RegisterValueChangedCallback(_ => saveAction());
        _motionWindow?.RegisterValueChangedCallback(_ => saveAction());
        _motionBlend?.RegisterValueChangedCallback(_ => saveAction());
        _gaussianSmoothing?.RegisterValueChangedCallback(_ => saveAction());
        _contactEnable?.RegisterValueChangedCallback(_ => saveAction());
        _contactFeet?.RegisterValueChangedCallback(_ => saveAction());
        _contactHands?.RegisterValueChangedCallback(_ => saveAction());
        _velocityThreshold?.RegisterValueChangedCallback(_ => saveAction());
        _heightThreshold?.RegisterValueChangedCallback(_ => saveAction());
        _minDuration?.RegisterValueChangedCallback(_ => saveAction());
        _ikIterations?.RegisterValueChangedCallback(_ => saveAction());
        _groundEnable?.RegisterValueChangedCallback(_ => saveAction());
        _groundPlaneY?.RegisterValueChangedCallback(_ => saveAction());
        _maxRootDrop?.RegisterValueChangedCallback(_ => saveAction());
    }

    private void SaveSettingsToItem(MotionGenGenerationItem item)
    {
        if (item == null) return;
        item.postProcessSettings ??= new MotionGenPostProcessSettings();
        var s = item.postProcessSettings;

        s.enableRootSmoothing = _rootSmoothEnable?.value ?? s.enableRootSmoothing;
        s.rootSmoothingWindow = _rootWindow?.value ?? s.rootSmoothingWindow;
        s.rootSmoothingBlend = _rootBlend?.value ?? s.rootSmoothingBlend;
        s.enableMotionSmoothing = _motionSmoothEnable?.value ?? s.enableMotionSmoothing;
        s.motionSmoothingWindow = _motionWindow?.value ?? s.motionSmoothingWindow;
        s.motionSmoothingBlend = _motionBlend?.value ?? s.motionSmoothingBlend;
        s.useGaussianSmoothing = _gaussianSmoothing?.value ?? s.useGaussianSmoothing;
        s.enableContactLocking = _contactEnable?.value ?? s.enableContactLocking;
        s.contactLockFeet = _contactFeet?.value ?? s.contactLockFeet;
        s.contactLockHands = _contactHands?.value ?? s.contactLockHands;
        s.contactVelocityThreshold = _velocityThreshold?.value ?? s.contactVelocityThreshold;
        s.contactHeightThreshold = _heightThreshold?.value ?? s.contactHeightThreshold;
        s.contactMinDuration = _minDuration?.value ?? s.contactMinDuration;
        s.ikIterations = _ikIterations?.value ?? s.ikIterations;
        s.enableGroundEnforcement = _groundEnable?.value ?? s.enableGroundEnforcement;
        s.groundPlaneY = _groundPlaneY?.value ?? s.groundPlaneY;
        s.maxRootYDropFraction = _maxRootDrop?.value ?? s.maxRootYDropFraction;
        s.EnsureDefaults();
    }

    private void DetectContacts()
    {
        var item = _window.GetSelectedHistoryItem();
        var sourceClip = MotionGenWindow.LoadSourceClip(item);
        var animator = _window.SelectedAnimator;
        if (item == null || sourceClip == null || animator == null)
        {
            SetStatus("Select a humanoid Animator and a clip first.", "warning");
            return;
        }

        item.postProcessSettings ??= new MotionGenPostProcessSettings();
        item.postProcessSettings.EnsureDefaults();
        item.reviewedContactWindows ??= new List<MotionGenContactWindow>();

        if (!MotionGenPostProcessor.TryDetectContactWindows(sourceClip, animator, item.postProcessSettings,
                out var contactWindows, out var error))
        {
            SetStatus(error ?? "Contact detection failed.", "error");
            return;
        }

        item.reviewedContactWindows = contactWindows;
        PersistState(item);
        RebuildContactRows(item);
        SetStatus(contactWindows.Count > 0
            ? $"Detected {contactWindows.Count} contact windows."
            : "No contact windows detected. Try adjusting thresholds.");
    }

    private void ClearContacts()
    {
        var item = _window.GetSelectedHistoryItem();
        if (item == null) return;
        item.reviewedContactWindows?.Clear();
        PersistState(item);
        RebuildContactRows(item);
    }

    private void ApplyPostProcessing()
    {
        var item = _window.GetSelectedHistoryItem();
        var sourceClip = MotionGenWindow.LoadSourceClip(item);
        var animator = _window.SelectedAnimator;
        if (item == null || sourceClip == null || animator == null)
        {
            SetStatus("Select a humanoid Animator and enable post-processing.", "warning");
            return;
        }

        item.postProcessSettings ??= new MotionGenPostProcessSettings();
        item.postProcessSettings.EnsureDefaults();
        item.reviewedContactWindows ??= new List<MotionGenContactWindow>();

        if (!MotionGenPostProcessor.TryApplyPostProcessing(sourceClip, item.clipAssetPath, animator,
                item.postProcessSettings, item.reviewedContactWindows,
                item.referenceClipAssetPath, item.processedClipAssetPath,
                out var result, out var error))
        {
            SetStatus(error ?? "Post-processing failed.", "error");
            _window.Status = "Post-processing failed.";
            return;
        }

        item.referenceClipAssetPath = result.referenceClipAssetPath;
        item.referenceSourceClipAssetPath = result.sourceClipAssetPath;
        item.referenceSourceLastWriteTicks = result.sourceLastWriteTicks;
        item.processedClipAssetPath = result.processedClipAssetPath;
        item.postProcessedSourceLastWriteTicks = result.sourceLastWriteTicks;
        item.postProcessedAtUtc = DateTime.UtcNow.ToString("O");
        item.postProcessSettings = result.settings ?? item.postProcessSettings;
        item.reviewedContactWindows = result.contactWindows ?? item.reviewedContactWindows;
        PersistState(item);

        var processedClip = MotionGenWindow.LoadProcessedClip(item);
        if (processedClip != null)
        {
            _window.ApplyGeneratedClip(processedClip);
            SetStatus($"Applied processed clip {processedClip.name}.");
            _window.Status = $"Applied processed clip {processedClip.name}.";
        }
        else
        {
            SetStatus("Post-processing completed but clip could not be loaded.", "warning");
        }

        UpdateActiveLabel(item);
        _window.RequestPreviewRefresh();
    }

    private void RebuildContactRows(MotionGenGenerationItem item)
    {
        if (_contactsContainer == null) return;
        _contactsContainer.Clear();

        var hasContacts = item?.reviewedContactWindows != null && item.reviewedContactWindows.Count > 0;
        if (_noContactsLabel != null)
        {
            if (hasContacts) _noContactsLabel.AddToClassList("mg-hidden");
            else _noContactsLabel.RemoveFromClassList("mg-hidden");
        }

        if (!hasContacts) return;

        for (var i = 0; i < item.reviewedContactWindows.Count; i++)
        {
            var index = i;
            var window = item.reviewedContactWindows[i];
            if (window == null) continue;

            var row = new VisualElement();
            row.AddToClassList("mg-contact-row");

            var toggle = new Toggle($"{window.limb} ({window.startTime:0.00}s - {window.endTime:0.00}s)") { value = window.enabled };
            toggle.RegisterValueChangedCallback(evt =>
            {
                window.enabled = evt.newValue;
                PersistState(item);
            });
            row.Add(toggle);

            var removeBtn = new Button(() =>
            {
                item.reviewedContactWindows.RemoveAt(index);
                PersistState(item);
                RebuildContactRows(item);
            }) { text = "Remove" };
            removeBtn.AddToClassList("mg-btn-small");
            row.Add(removeBtn);

            _contactsContainer.Add(row);
        }
    }

    private void UpdateActiveLabel(MotionGenGenerationItem item)
    {
        if (_activeLabel == null) return;
        _activeLabel.text = MotionGenWindow.HasFreshProcessedClip(item) ? "Active: Processed" : "Active: Source";
    }

    private void PersistState(MotionGenGenerationItem item)
    {
        if (item == null || _window.History == null) return;
        item.postProcessSettings?.EnsureDefaults();
        item.reviewedContactWindows = (item.reviewedContactWindows ?? new List<MotionGenContactWindow>())
            .Where(w => w != null)
            .OrderBy(w => w.startTime)
            .ThenBy(w => w.limb)
            .ToList();
        _window.History.Save();
    }

    private void SetStatus(string msg, string type = "info")
    {
        if (_statusLabel == null) return;
        _statusLabel.text = msg;
        _statusLabel.RemoveFromClassList("mg-hidden");
    }

    // Helpers
    private static void SetToggle(Toggle t, bool v) { if (t != null) t.value = v; }
    private static void SetSlider(Slider s, float v) { if (s != null) s.value = v; }
    private static void SetSliderInt(SliderInt s, int v) { if (s != null) s.value = v; }
}
#endif
