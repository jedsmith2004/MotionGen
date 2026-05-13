#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Grpc.Core;
using Motion;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using MotionGen;
namespace MotionGen.Editor;


public class CompositionPanel
{
    private readonly MotionGenWindow _window;
    private VisualElement _root;
    private TextField _promptField;
    private TextField _sequenceSummary;
    private TextField _styleContext;
    private VisualElement _timelineStrip;
    private VisualElement _anchorsContainer;
    private Label _noAnchorsLabel;
    private VisualElement _segmentsContainer;
    private VisualElement _validationContainer;
    private Button _generateBtn;
    private Label _statusLabel;
    private Label _llmHint;

    private MotionCompositionPlan _composePlan;
    private MotionGenModelStatusSnapshot _modelStatus;
    private bool _isRefreshingModelStatus;
    private bool _hasAttemptedModelStatusRefresh;

    public CompositionPanel(MotionGenWindow window)
    {
        _window = window;
    }

    public void Bind(VisualElement container)
    {
        var tree = MotionGenWindow.LoadUxml("CompositionPanel");
        if (tree != null)
            tree.CloneTree(container);

        _root = container;

        _promptField = _root.Q<TextField>("compose__prompt");
        _sequenceSummary = _root.Q<TextField>("compose__sequence-summary");
        _styleContext = _root.Q<TextField>("compose__style-context");
        _timelineStrip = _root.Q("compose__timeline");
        _anchorsContainer = _root.Q("compose__anchors-container");
        _noAnchorsLabel = _root.Q<Label>("compose__no-anchors");
        _segmentsContainer = _root.Q("compose__segments-container");
        _validationContainer = _root.Q("compose__validation");
        _generateBtn = _root.Q<Button>("compose__generate-btn");
        _statusLabel = _root.Q<Label>("compose__status");
        _llmHint = _root.Q<Label>("compose__llm-hint");

        // Load compose prompt from settings
        if (_promptField != null)
            _promptField.value = _window.Settings.compositionPrompt ?? "";

        EnsureComposeState();

        // Wire buttons
        _root.Q<Button>("compose__decompose-btn")?.RegisterCallback<ClickEvent>(evt => { var __ = DecomposeAsync(); });
        _root.Q<Button>("compose__add-segment-btn")?.RegisterCallback<ClickEvent>(evt => AddSegment());
        _root.Q<Button>("compose__clear-btn")?.RegisterCallback<ClickEvent>(evt => ResetPlan());
        _generateBtn?.RegisterCallback<ClickEvent>(evt => { var __ = GenerateCompositionAsync(); });

        RefreshLlmHint();

        Refresh();
    }

    public void Refresh()
    {
        if (_root == null) return;
        EnsureComposeState();

        var anchors = DiscoverAnchors();
        PopulateAnchors(anchors);
        RebuildSegments(anchors);
        RebuildTimeline();
        RebuildValidation(anchors);
        RefreshLlmHint();

        if (_sequenceSummary != null) _sequenceSummary.value = _composePlan.sequenceSummary ?? "";
        if (_styleContext != null) _styleContext.value = _composePlan.styleContext ?? "";
    }

    private void EnsureComposeState()
    {
        if (_composePlan == null || _composePlan.segments == null || _composePlan.segments.Count == 0)
            _composePlan = MotionCompositionPlanUtility.CreateDefault(_window.Settings.compositionPrompt, _window.Settings.model);
        MotionCompositionPlanUtility.EnsureIds(_composePlan);

        if (!_hasAttemptedModelStatusRefresh && !_isRefreshingModelStatus)
        {
            _hasAttemptedModelStatusRefresh = true;
            _ = RefreshModelStatusAsync();
        }
    }

    private void AddSegment()
    {
        MotionCompositionPlanUtility.EnsureIds(_composePlan);
        _composePlan.segments.Add(new MotionCompositionSegment
        {
            id = _composePlan.segments.Count,
            type = MotionCompositionSegmentKind.Locomotion,
            model = _window.Settings.model,
            prompt = "walk forward",
            durationHintSeconds = 2.0f,
        });
        MotionCompositionPlanUtility.EnsureIds(_composePlan);
        Refresh();
    }

    private void ResetPlan()
    {
        _composePlan = MotionCompositionPlanUtility.CreateDefault(_window.Settings.compositionPrompt, _window.Settings.model);
        MotionCompositionPlanUtility.EnsureIds(_composePlan);
        Refresh();
    }

    public void AutoDecomposeLocal()
    {
        var prompt = _promptField?.value ?? _window.Settings.compositionPrompt ?? "";
        _window.Settings.compositionPrompt = prompt;
        _window.Settings.Save();

        // Simple heuristic: split by common delimiters into segments
        var delimiters = new[] { " then ", " and then ", ", then ", ". ", " followed by ", " -> ", " - " };
        var parts = new List<string> { prompt };
        foreach (var delim in delimiters)
        {
            var newParts = new List<string>();
            foreach (var part in parts)
            {
                var splits = part.Split(new[] { delim }, StringSplitOptions.RemoveEmptyEntries);
                newParts.AddRange(splits);
            }
            if (newParts.Count > parts.Count) { parts = newParts; break; }
        }

        if (parts.Count <= 1 && !string.IsNullOrWhiteSpace(prompt))
            parts = new List<string> { prompt };

        _composePlan = new MotionCompositionPlan { segments = new List<MotionCompositionSegment>(), transitions = new List<MotionCompositionTransition>() };
        foreach (var part in parts)
        {
            var trimmed = part.Trim().TrimEnd('.');
            if (string.IsNullOrWhiteSpace(trimmed)) continue;
            _composePlan.segments.Add(new MotionCompositionSegment
            {
                type = MotionCompositionSegmentKind.Locomotion,
                model = _window.Settings.model,
                prompt = trimmed,
                durationHintSeconds = 2.0f,
            });
        }

        if (_composePlan.segments.Count == 0)
            _composePlan = MotionCompositionPlanUtility.CreateDefault(prompt, _window.Settings.model);

        MotionCompositionPlanUtility.EnsureIds(_composePlan);
        SetStatus($"Auto-decomposed into {_composePlan.segments.Count} segment(s).", "success");
        Refresh();
    }

    public async Task DecomposeAndGenerateAsync(string prompt)
    {
        var settings = _window.Settings;
        settings.compositionPrompt = prompt;
        settings.EnsureDefaults();
        settings.Save();

        var anchors = DiscoverAnchors();
        var useLocalPlanner = settings.localLlmEnabled;

        if (useLocalPlanner)
        {
            var plannerReady = await EnsurePlannerReadyAsync(settings);
            if (!plannerReady.ok)
                throw new InvalidOperationException(plannerReady.message ?? "Local planner is unavailable.");
        }

        await RefreshModelStatusAsync();

        // Decompose: prefer LLM, fall back to local heuristic
        MotionCompositionPlan plan = null;
        if (!string.IsNullOrWhiteSpace(settings.llmEndpoint))
        {
            _window.Status = useLocalPlanner ? "Decomposing with local planner..." : "Decomposing with LLM...";
            try
            {
                var result = await MotionGenLLMDecomposer.TryDecomposeAsync(
                    prompt,
                    anchors,
                    settings,
                    BuildPlannerModelStatusSnapshot(),
                    message => UpdatePlannerProgress(message));
                if (result.ok && result.plan?.segments != null && result.plan.segments.Count > 0)
                    plan = result.plan;
                else if (useLocalPlanner)
                    throw new InvalidOperationException(result.error ?? "Local planner decomposition failed.");
                else
                    Debug.LogWarning($"[MotionGen] LLM decomposition failed ({result.error}), using local heuristic.");
            }
            catch (Exception ex)
            {
                if (useLocalPlanner)
                    throw new InvalidOperationException($"Local planner decomposition failed: {ex.Message}", ex);

                Debug.LogWarning($"[MotionGen] LLM decomposition failed: {ex.Message}, using local heuristic.");
            }
        }
        else if (useLocalPlanner)
        {
            throw new InvalidOperationException("Local planner mode is enabled, but no local planner endpoint is configured.");
        }

        if (plan == null)
        {
            AutoDecomposeLocal();
            plan = _composePlan;
        }

        _composePlan = plan;
        MotionCompositionPlanUtility.EnsureIds(_composePlan);
        MaterializeLlmAnchors(_composePlan);
        anchors = DiscoverAnchors();

        // Validate
        var validation = MotionCompositionPlanUtility.Validate(_composePlan, anchors);
        if (!validation.IsValid)
            throw new InvalidOperationException(validation.errors.FirstOrDefault() ?? "Plan is invalid.");

        if (!GenerationPanel.TryResolveSeed(settings.seedText, out var useRandomSeed, out var baseSeed))
            throw new InvalidOperationException("Seed must be blank or a valid integer.");

        var generationName = _window.ResolveGenerationName();
        var exportDirectory = _window.ResolveExportDirectory();
        var mirrorRootAssetPath = MotionGenWindow.NormalizeMirrorRootAssetPath(settings.defaultMirrorRootAssetPath);

        settings.EnsureDefaults();
        settings.Save();

        // Generate all segments
        var segmentReplies = new List<(MotionCompositionSegment segment, GenerateReply reply)>();
        var seedGen = new System.Random();
        using var client = new MotionClient(settings.serverHost, settings.serverPort);

        for (var i = 0; i < _composePlan.segments.Count; i++)
        {
            var segment = _composePlan.segments[i];
            var resolvedSeed = useRandomSeed ? seedGen.Next(0, int.MaxValue) : baseSeed + i;
            _window.Status = $"Generating segment {i + 1}/{_composePlan.segments.Count}...";

            var reply = await client.GenerateAsync(
                segment.prompt ?? string.Empty, settings.fps, segment.durationHintSeconds, resolvedSeed, segment.model);

            if (reply?.Data == null || reply.Data.Length == 0)
                throw new InvalidOperationException($"Backend returned no data for segment {i + 1}.");

            segmentReplies.Add((segment, reply));
        }

        // Save session with composed result
        var session = SaveCompositionSession(generationName, exportDirectory, mirrorRootAssetPath,
            segmentReplies, MotionCompositionPlanUtility.Clone(_composePlan), anchors, useRandomSeed, baseSeed);

        _window.History.AddSession(session);
        _window.ExpandAndSelectLatest(session);
        _window.RefreshLibrary();
        _window.ShowClipInspector(session.id, session.items[0].id);

        _window.Status = $"Generated composition with {_composePlan.segments.Count} segment(s).";
    }

    private void PopulateAnchors(IReadOnlyDictionary<string, MotionAnchorSnapshot> anchors)
    {
        if (_anchorsContainer == null) return;
        _anchorsContainer.Clear();

        if (anchors.Count == 0)
        {
            _noAnchorsLabel?.RemoveFromClassList("mg-hidden");
            return;
        }

        _noAnchorsLabel?.AddToClassList("mg-hidden");
        foreach (var entry in anchors.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
        {
            var snap = entry.Value;
            var row = new VisualElement();
            row.AddToClassList("mg-anchor-chip");
            row.Add(new Label($"{entry.Key}  pos=({snap.worldPosition.x:0.##}, {snap.worldPosition.y:0.##}, {snap.worldPosition.z:0.##})"));
            _anchorsContainer.Add(row);
        }
    }

    private void RebuildSegments(IReadOnlyDictionary<string, MotionAnchorSnapshot> anchors)
    {
        if (_segmentsContainer == null) return;
        _segmentsContainer.Clear();

        var anchorOptions = BuildAnchorOptions(anchors);

        for (var i = 0; i < _composePlan.segments.Count; i++)
        {
            var index = i;
            var segment = _composePlan.segments[i];
            if (segment == null) continue;

            var card = new VisualElement();
            card.AddToClassList("mg-section");
            card.style.marginBottom = 4;

            // Header row
            var header = new VisualElement();
            header.AddToClassList("mg-row");

            header.Add(new Label($"Segment {i + 1}") { style = { unityFontStyleAndWeight = FontStyle.Bold, flexGrow = 1 } });

            var typeField = new EnumField(segment.type);
            typeField.RegisterValueChangedCallback(evt =>
            {
                segment.type = (MotionCompositionSegmentKind)evt.newValue;
                Refresh();
            });
            header.Add(typeField);

            if (i > 0)
            {
                var upBtn = new Button(() => { MoveSegment(index, -1); Refresh(); }) { text = "↑" };
                upBtn.style.width = 28;
                header.Add(upBtn);
            }
            if (i < _composePlan.segments.Count - 1)
            {
                var downBtn = new Button(() => { MoveSegment(index, 1); Refresh(); }) { text = "↓" };
                downBtn.style.width = 28;
                header.Add(downBtn);
            }

            var deleteBtn = new Button(() =>
            {
                _composePlan.segments.RemoveAt(index);
                if (_composePlan.segments.Count == 0)
                    _composePlan = MotionCompositionPlanUtility.CreateDefault(_window.Settings.compositionPrompt, _window.Settings.model);
                MotionCompositionPlanUtility.EnsureIds(_composePlan);
                Refresh();
            }) { text = "✕" };
            deleteBtn.style.width = 28;
            header.Add(deleteBtn);

            card.Add(header);

            // Prompt
            var promptField = new TextField("Prompt") { value = segment.prompt ?? "", multiline = true };
            promptField.RegisterValueChangedCallback(evt => segment.prompt = evt.newValue);
            card.Add(promptField);

            // Model
            var installed = _window.InstalledModels;
            var choices = new List<MotionModel>();
            foreach (MotionModel m in Enum.GetValues(typeof(MotionModel)))
            {
                if (installed.Count == 0 || installed.Contains(m))
                    choices.Add(m);
            }
            if (choices.Count == 0)
                choices.Add(MotionModel.T2MGpt);
            if (!choices.Contains(segment.model))
                segment.model = choices[0];

            var modelField = new PopupField<MotionModel>(
                "Model", choices, segment.model,
                m => MotionGenWindow.GetMotionModelDisplayName(m),
                m => MotionGenWindow.GetMotionModelDisplayName(m));
            modelField.RegisterValueChangedCallback(evt => segment.model = evt.newValue);
            card.Add(modelField);

            // Duration
            var durSlider = new Slider("Duration", 0.25f, 8.0f) { value = segment.durationHintSeconds, showInputField = true };
            durSlider.RegisterValueChangedCallback(evt =>
            {
                segment.durationHintSeconds = evt.newValue;
                RebuildTimeline();
            });
            card.Add(durSlider);

            // Anchors (depends on type)
            if (segment.type == MotionCompositionSegmentKind.Locomotion)
            {
                AddAnchorPopup(card, "Start Anchor", segment.anchorStart, anchorOptions, v => { segment.anchorStart = v; segment.anchorStay = null; });
                AddAnchorPopup(card, "End Anchor", segment.anchorEnd, anchorOptions, v => { segment.anchorEnd = v; segment.anchorStay = null; });
            }
            else
            {
                AddAnchorPopup(card, "Stay Anchor", segment.anchorStay, anchorOptions, v => { segment.anchorStay = v; segment.anchorStart = null; segment.anchorEnd = null; });
            }

            // Transition (if not last)
            if (i < _composePlan.segments.Count - 1)
            {
                var transition = MotionCompositionPlanUtility.GetOrCreateTransition(_composePlan, segment.id);
                var transLabel = new Label("Transition") { style = { unityFontStyleAndWeight = FontStyle.Bold, marginTop = 4 } };
                card.Add(transLabel);
                var transPrompt = new TextField("Prompt") { value = transition.prompt ?? "transition" };
                transPrompt.RegisterValueChangedCallback(evt => transition.prompt = evt.newValue);
                card.Add(transPrompt);
                var transDur = new Slider("Duration", 0f, 1.5f) { value = transition.durationHintSeconds, showInputField = true };
                transDur.RegisterValueChangedCallback(evt => transition.durationHintSeconds = evt.newValue);
                card.Add(transDur);
            }

            _segmentsContainer.Add(card);
        }
    }

    private void AddAnchorPopup(VisualElement parent, string label, string currentValue,
        IReadOnlyList<string> options, Action<string> onChange)
    {
        var selectedIndex = 0;
        if (!string.IsNullOrWhiteSpace(currentValue))
        {
            for (var i = 1; i < options.Count; i++)
            {
                if (string.Equals(options[i], currentValue, StringComparison.OrdinalIgnoreCase))
                { selectedIndex = i; break; }
            }
        }

        var popup = new PopupField<string>(label, options.ToList(), selectedIndex);
        popup.RegisterValueChangedCallback(evt =>
        {
            var idx = options.ToList().IndexOf(evt.newValue);
            onChange(idx <= 0 ? null : evt.newValue);
        });
        parent.Add(popup);
    }

    private void RebuildTimeline()
    {
        if (_timelineStrip == null) return;
        _timelineStrip.Clear();

        var totalDuration = _composePlan.segments.Sum(s => s?.durationHintSeconds ?? 0f);
        if (totalDuration <= 0) return;

        foreach (var segment in _composePlan.segments)
        {
            if (segment == null) continue;
            var segIndex = segment.id;
            var block = new VisualElement();
            block.AddToClassList("mg-timeline__segment");
            block.AddToClassList($"mg-timeline__segment--{segment.type.ToString().ToLowerInvariant()}");
            block.style.flexBasis = 0;
            block.style.minWidth = 0;
            block.style.flexGrow = Mathf.Max(segment.durationHintSeconds, 0.0001f);
            block.tooltip = $"{segment.type}: {segment.prompt} ({segment.durationHintSeconds:0.#}s)";
            block.RegisterCallback<ClickEvent>(_ =>
            {
                // Scroll to the corresponding segment card
                if (_segmentsContainer != null && segIndex >= 0 && segIndex < _segmentsContainer.childCount)
                {
                    var card = _segmentsContainer[segIndex];
                    var scrollView = _segmentsContainer.GetFirstAncestorOfType<ScrollView>();
                    scrollView?.ScrollTo(card);
                }
            });
            var label = new Label($"{segment.id + 1}");
            label.style.unityTextAlign = TextAnchor.MiddleCenter;
            label.style.fontSize = 10;
            block.Add(label);
            _timelineStrip.Add(block);
        }
    }

    private void RebuildValidation(IReadOnlyDictionary<string, MotionAnchorSnapshot> anchors)
    {
        if (_validationContainer == null) return;
        _validationContainer.Clear();

        var validation = MotionCompositionPlanUtility.Validate(_composePlan, anchors);

        if (validation.IsValid && validation.warnings.Count == 0)
        {
            var ok = new Label("Plan is valid.");
            ok.AddToClassList("mg-status");
            ok.AddToClassList("mg-status--success");
            _validationContainer.Add(ok);
        }

        foreach (var err in validation.errors)
        {
            var lbl = new Label(err);
            lbl.AddToClassList("mg-status");
            lbl.AddToClassList("mg-status--error");
            _validationContainer.Add(lbl);
        }

        foreach (var warn in validation.warnings)
        {
            var lbl = new Label(warn);
            lbl.AddToClassList("mg-status");
            lbl.AddToClassList("mg-status--warning");
            _validationContainer.Add(lbl);
        }

        _generateBtn?.SetEnabled(validation.IsValid && !_window.IsGenerating);
    }

    private void MoveSegment(int index, int direction)
    {
        var next = index + direction;
        if (index < 0 || index >= _composePlan.segments.Count || next < 0 || next >= _composePlan.segments.Count) return;
        var seg = _composePlan.segments[index];
        _composePlan.segments.RemoveAt(index);
        _composePlan.segments.Insert(next, seg);
        MotionCompositionPlanUtility.EnsureIds(_composePlan);
    }

    private void SetStatus(string msg, string type = "info")
    {
        if (_statusLabel == null) return;
        _statusLabel.text = msg;
        _statusLabel.RemoveFromClassList("mg-hidden");
    }

    private void SetGenerating(bool generating)
    {
        _window.IsGenerating = generating;
        if (_generateBtn != null)
        {
            _generateBtn.text = generating ? "Generating..." : "▶ Generate Composition";
            _generateBtn.SetEnabled(!generating);
        }
    }

    // Async operations

    private async Task DecomposeAsync()
    {
        var settings = _window.Settings;
        var prompt = _promptField?.value ?? settings.compositionPrompt;
        settings.compositionPrompt = prompt;
        settings.EnsureDefaults();
        settings.Save();

        var anchors = DiscoverAnchors();
        SetGenerating(true);
        RefreshLlmHint();

        try
        {
            if (settings.localLlmEnabled)
            {
                var plannerReady = await EnsurePlannerReadyAsync(settings);
                if (!plannerReady.ok)
                {
                    SetStatus(plannerReady.message ?? "Local planner is unavailable.", "error");
                    _window.Status = "Local planner unavailable.";
                    return;
                }
            }

            if (string.IsNullOrWhiteSpace(settings.llmEndpoint))
            {
                SetStatus("Configure an LLM endpoint in Settings first.", "warning");
                return;
            }

            SetStatus(settings.localLlmEnabled ? "Local planner ready. Sending decomposition request..." : "Decomposing composition prompt...", "info");
            _window.Status = settings.localLlmEnabled ? "Waiting for local planner response..." : "Decomposing...";

            await RefreshModelStatusAsync();

            var result = await MotionGenLLMDecomposer.TryDecomposeAsync(
                prompt,
                anchors,
                settings,
                BuildPlannerModelStatusSnapshot(),
                message => UpdatePlannerProgress(message));
            if (!result.ok)
            {
                SetStatus(result.error ?? "LLM decomposition failed.", "error");
                return;
            }

            _composePlan = result.plan ?? MotionCompositionPlanUtility.CreateDefault(prompt, settings.model);
            MotionCompositionPlanUtility.EnsureIds(_composePlan);
            MaterializeLlmAnchors(_composePlan);
            SetStatus($"Decomposed into {_composePlan.segments.Count} segment(s).", "success");
            _window.Status = $"Decomposed into {_composePlan.segments.Count} segment(s).";
            Refresh();
        }
        catch (Exception ex)
        {
            SetStatus("LLM decomposition failed.", "error");
            Debug.LogError($"[MotionGen] Decomposition failed: {ex}");
        }
        finally
        {
            SetGenerating(false);
        }
    }

    private void RefreshLlmHint()
    {
        if (_llmHint == null)
            return;

        var settings = _window.Settings;
        var hasPlanner = settings != null && (settings.localLlmEnabled || !string.IsNullOrWhiteSpace(settings.llmEndpoint));
        if (hasPlanner)
            _llmHint.AddToClassList("mg-hidden");
        else
            _llmHint.RemoveFromClassList("mg-hidden");
    }

    private async Task<(bool ok, string message)> EnsurePlannerReadyAsync(MotionGenEditorSettings settings)
    {
        if (settings == null)
            return (false, "MotionGen settings are unavailable.");

        if (!settings.localLlmEnabled)
            return (true, null);

        MotionGenLocalLlmManager.ApplyLocalPlannerSettings(settings);
        settings.Save();
        RefreshLlmHint();

        if (settings.localLlmAutoStart)
        {
            SetStatus("Starting local planner...", "info");
            _window.Status = "Starting local planner...";
            return await MotionGenLocalLlmManager.StartLocalPlannerAndWaitForHealthAsync(settings);
        }

        SetStatus("Checking local planner...", "info");
        _window.Status = "Checking local planner...";
        var pingResult = await MotionGenLocalLlmManager.PingLocalPlannerAsync(settings);
        if (pingResult.ok)
            return pingResult;

        return (false, pingResult.message + " Start it from Settings or enable auto-start.");
    }

    private void UpdatePlannerProgress(string message)
    {
        if (string.IsNullOrWhiteSpace(message))
            return;

        SetStatus(message, "info");
        _window.Status = message;
    }

    private async Task GenerateCompositionAsync()
    {
        var settings = _window.Settings;
        settings.compositionPrompt = _promptField?.value ?? settings.compositionPrompt;
        _composePlan.sequenceSummary = _sequenceSummary?.value ?? _composePlan.sequenceSummary;
        _composePlan.styleContext = _styleContext?.value ?? _composePlan.styleContext;

        MotionCompositionPlanUtility.EnsureIds(_composePlan);
        var anchors = DiscoverAnchors();
        var validation = MotionCompositionPlanUtility.Validate(_composePlan, anchors);
        if (!validation.IsValid)
        {
            SetStatus(validation.errors.FirstOrDefault() ?? "Plan is invalid.", "error");
            return;
        }

        if (!GenerationPanel.TryResolveSeed(settings.seedText, out var useRandomSeed, out var baseSeed))
        {
            SetStatus("Seed must be blank or a valid integer.", "warning");
            return;
        }

        var generationName = _window.ResolveGenerationName();
        var exportDirectory = _window.ResolveExportDirectory();
        var mirrorRootAssetPath = MotionGenWindow.NormalizeMirrorRootAssetPath(settings.defaultMirrorRootAssetPath);

        settings.EnsureDefaults();
        settings.Save();
        SetGenerating(true);
        SetStatus("Generating composition...", "info");
        _window.Status = "Generating composition...";

        try
        {
            var segmentReplies = new List<(MotionCompositionSegment segment, GenerateReply reply)>();
            var seedGen = new System.Random();
            using var client = new MotionClient(settings.serverHost, settings.serverPort);

            for (var i = 0; i < _composePlan.segments.Count; i++)
            {
                var segment = _composePlan.segments[i];
                var resolvedSeed = useRandomSeed ? seedGen.Next(0, int.MaxValue) : baseSeed + i;
                SetStatus($"Generating segment {i + 1}/{_composePlan.segments.Count}...", "info");

                var reply = await client.GenerateAsync(
                    segment.prompt ?? string.Empty, settings.fps, segment.durationHintSeconds, resolvedSeed, segment.model);

                if (reply?.Data == null || reply.Data.Length == 0)
                    throw new InvalidOperationException($"Backend returned no data for segment {i + 1}.");

                segmentReplies.Add((segment, reply));
            }

            var session = SaveCompositionSession(generationName, exportDirectory, mirrorRootAssetPath,
                segmentReplies, MotionCompositionPlanUtility.Clone(_composePlan), anchors, useRandomSeed, baseSeed);

            _window.History.AddSession(session);
            _window.ExpandAndSelectLatest(session);
            _window.RefreshLibrary();
            _window.ShowClipInspector(session.id, session.items[0].id);

            SetStatus($"Generated composition with {_composePlan.segments.Count} segment(s).", "success");
            _window.Status = $"Generated composition with {_composePlan.segments.Count} segment(s).";
        }
        catch (RpcException ex)
        {
            SetStatus($"Compose RPC failed: {ex.StatusCode}", "error");
            _window.Status = $"Compose RPC failed: {ex.StatusCode}";
            Debug.LogError($"[MotionGen] Compose RPC failed: {ex.StatusCode} - {ex.Status.Detail}");
        }
        catch (Exception ex)
        {
            SetStatus("Composition generation failed.", "error");
            _window.Status = "Composition generation failed.";
            Debug.LogError($"[MotionGen] Composition generation failed: {ex}");
        }
        finally
        {
            SetGenerating(false);
        }
    }

    private async Task RefreshModelStatusAsync()
    {
        if (_isRefreshingModelStatus) return;
        _isRefreshingModelStatus = true;

        try
        {
            var result = await MotionGenLocalBackendManager.QueryModelStatusAsync(_window.Settings);
            if (result.ok)
            {
                _modelStatus = result.snapshot;
                _window.UpdateInstalledModels(_modelStatus);
            }
        }
        catch (Exception ex) { Debug.LogWarning($"[MotionGen] Model status refresh failed: {ex.Message}"); }
        finally { _isRefreshingModelStatus = false; }
    }

    private MotionGenModelStatusSnapshot BuildPlannerModelStatusSnapshot()
    {
        if (_modelStatus?.models != null && _modelStatus.models.Length > 0)
            return _modelStatus;

        var installed = _window?.InstalledModels;
        if (installed == null || installed.Count == 0)
            return _modelStatus;

        return new MotionGenModelStatusSnapshot
        {
            models = installed
                .Select(model => new MotionGenModelStatusItem
                {
                    id = model.ToString(),
                    display_name = MotionGenWindow.GetMotionModelDisplayName(model),
                    status = "installed",
                })
                .ToArray()
        };
    }

    // Save composition session

    private MotionGenGenerationSession SaveCompositionSession(
        string generationName, string exportDirectory, string mirrorRootAssetPath,
        IReadOnlyList<(MotionCompositionSegment segment, GenerateReply reply)> segmentReplies,
        MotionCompositionPlan plan, IReadOnlyDictionary<string, MotionAnchorSnapshot> anchors,
        bool useRandomSeed, int baseSeed)
    {
        Directory.CreateDirectory(exportDirectory);

        var sessionId = $"{DateTime.UtcNow:yyyyMMdd_HHmmss_fff}_{Guid.NewGuid():N}".Substring(0, 24);
        var mirrorSessionAssetPath = MotionGenWindow.EnsureAssetFolder(
            $"{mirrorRootAssetPath}/{MotionGenWindow.BuildSessionFolderName(generationName, sessionId)}");

        var session = new MotionGenGenerationSession
        {
            id = sessionId,
            generationName = generationName,
            prompt = _window.Settings.compositionPrompt,
            exportDirectory = exportDirectory,
            mirrorDirectoryAssetPath = mirrorSessionAssetPath,
            createdAtUtc = DateTime.UtcNow.ToString("O"),
            versionCount = plan.segments.Count + 1,
            usedRandomSeed = useRandomSeed,
            baseSeed = baseSeed,
            isCompositionSession = true,
            compositionSequenceSummary = plan.sequenceSummary,
            compositionStyleContext = plan.styleContext,
            compositionPlanJson = JsonUtility.ToJson(plan, true),
        };

        var segmentWrites = new List<(GenerateReply replyItem, MotionCompositionSegment planSegment, string baseName, string externalPath, string mirrorBvhAssetPath)>();
        for (var i = 0; i < segmentReplies.Count; i++)
        {
            var itemReply = segmentReplies[i].reply;
            if (itemReply?.Data == null || itemReply.Data.Length == 0) continue;
            var planSegment = segmentReplies[i].segment;
            var baseName = MotionGenWindow.BuildSegmentBaseName(generationName, i);
            var externalPath = MotionGenWindow.GetUniqueExternalFilePath(Path.Combine(exportDirectory, baseName + ".bvh"));
            var mirrorBvhAssetPath = AssetDatabase.GenerateUniqueAssetPath($"{mirrorSessionAssetPath}/{baseName}.bvh");
            File.WriteAllBytes(externalPath, itemReply.Data.ToByteArray());
            File.WriteAllBytes(Path.GetFullPath(mirrorBvhAssetPath), itemReply.Data.ToByteArray());
            segmentWrites.Add((itemReply, planSegment, baseName, externalPath, mirrorBvhAssetPath));
        }

        AssetDatabase.Refresh();

        var segmentClips = new Dictionary<int, AnimationClip>();
        var segmentItems = new List<MotionGenGenerationItem>();
        foreach (var p in segmentWrites)
        {
            if (!BvhToAnimConverter.TryConvertBvhAssetToAnim(p.mirrorBvhAssetPath, out var clip, out var clipAssetPath))
                throw new InvalidOperationException($"BVH import failed for {p.mirrorBvhAssetPath}.");

            segmentClips[p.planSegment.id] = clip;
            var meta = MotionGenWindow.ParseMeta(p.replyItem.Meta);
            segmentItems.Add(new MotionGenGenerationItem
            {
                id = Guid.NewGuid().ToString("N"),
                displayName = p.baseName,
                clipName = clip != null ? clip.name : p.baseName,
                externalBvhPath = p.externalPath,
                mirroredBvhAssetPath = p.mirrorBvhAssetPath,
                clipAssetPath = clipAssetPath,
                backendFilename = p.replyItem.Filename,
                metaJson = p.replyItem.Meta,
                resolvedSeed = meta != null && meta.resolved_seed != 0 ? meta.resolved_seed : meta?.seed ?? 0,
                isCompositionResult = true,
                compositionRole = "segment",
                compositionSegmentId = p.planSegment.id,
                compositionSegmentType = p.planSegment.type.ToString(),
                compositionSegmentModel = MotionGenWindow.GetMotionModelDisplayName(p.planSegment.model),
                compositionAnchorStart = p.planSegment.anchorStart,
                compositionAnchorEnd = p.planSegment.anchorEnd,
                compositionAnchorStay = p.planSegment.anchorStay,
            });
        }

        var composedClipAssetPath = AssetDatabase.GenerateUniqueAssetPath(
            $"{mirrorSessionAssetPath}/{MotionGenWindow.BuildComposedBaseName(generationName)}.anim");

        if (!MotionGenSpatialComposer.TryComposeClipAsset(plan, segmentClips, anchors, _window.SelectedAnimator,
                composedClipAssetPath, _window.Settings.fps, out var composedClip, out var composeError))
            throw new InvalidOperationException(composeError ?? "Spatial composition failed.");

        session.items.Add(new MotionGenGenerationItem
        {
            id = Guid.NewGuid().ToString("N"),
            displayName = $"{MotionGenWindow.SanitizeFileName(generationName)}_composed",
            clipName = composedClip != null ? composedClip.name : $"{MotionGenWindow.SanitizeFileName(generationName)}_composed",
            clipAssetPath = composedClipAssetPath,
            backendFilename = "spatial_composed.anim",
            metaJson = JsonUtility.ToJson(new CompositionResultMeta
            {
                model = BuildModelSummary(plan),
                pipeline = "unity_spatial_composition",
                prompt = _window.Settings.compositionPrompt,
                requested_fps = _window.Settings.fps,
                native_frame_count = Mathf.RoundToInt(composedClip.length * Mathf.Max(1f, composedClip.frameRate)) + 1,
                native_joint_count = 22,
                composition_role = "composed",
                segment_count = plan.segments.Count,
                style_context = plan.styleContext,
            }),
            resolvedSeed = useRandomSeed ? 0 : baseSeed,
            isCompositionResult = true,
            compositionRole = "composed",
        });

        session.items.AddRange(segmentItems);
        return session;
    }

    // Helpers

    private static IReadOnlyDictionary<string, MotionAnchorSnapshot> DiscoverAnchors()
    {
        var result = new Dictionary<string, MotionAnchorSnapshot>(StringComparer.OrdinalIgnoreCase);
        foreach (var anchor in UnityEngine.Object.FindObjectsByType<MotionAnchor>(FindObjectsInactive.Include, FindObjectsSortMode.None))
        {
            if (anchor == null || !anchor.gameObject.scene.IsValid() || EditorUtility.IsPersistent(anchor)) continue;
            var snapshot = MotionAnchorSnapshot.FromAnchor(anchor);
            if (snapshot == null || string.IsNullOrWhiteSpace(snapshot.anchorName)) continue;
            result[snapshot.anchorName] = snapshot;
        }
        return result;
    }

    private static IReadOnlyList<string> BuildAnchorOptions(IReadOnlyDictionary<string, MotionAnchorSnapshot> anchors)
    {
        var options = new List<string> { "None" };
        if (anchors != null) options.AddRange(anchors.Keys.OrderBy(n => n, StringComparer.OrdinalIgnoreCase));
        return options;
    }

    private static void MaterializeLlmAnchors(MotionCompositionPlan plan)
    {
        if (plan?.createdAnchors == null || plan.createdAnchors.Count == 0)
            return;

        DestroyLlmCreatedAnchors();

        var existingNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var anchor in UnityEngine.Object.FindObjectsByType<MotionAnchor>(FindObjectsInactive.Include, FindObjectsSortMode.None))
        {
            if (anchor != null && !string.IsNullOrWhiteSpace(anchor.anchorName))
                existingNames.Add(anchor.anchorName.Trim());
        }

        foreach (var created in plan.createdAnchors)
        {
            if (created == null || string.IsNullOrWhiteSpace(created.name))
                continue;

            var resolvedName = created.name.Trim();
            if (existingNames.Contains(resolvedName))
            {
                var counter = 1;
                while (existingNames.Contains($"{resolvedName}_wp{counter}"))
                    counter++;
                resolvedName = $"{resolvedName}_wp{counter}";
            }

            var go = new GameObject($"MotionAnchor_{resolvedName}");
            Undo.RegisterCreatedObjectUndo(go, $"Create LLM waypoint anchor '{resolvedName}'");
            go.transform.position = created.position;

            var anchorComponent = go.AddComponent<MotionAnchor>();
            anchorComponent.anchorName = resolvedName;
            anchorComponent.approachDirection = created.approachDirection;
            anchorComponent.isLlmCreated = true;

            existingNames.Add(resolvedName);

            // If the LLM used the original name in segments but we renamed it, update segment references
            if (!string.Equals(resolvedName, created.name.Trim(), StringComparison.Ordinal))
            {
                foreach (var segment in plan.segments)
                {
                    if (segment == null) continue;
                    if (string.Equals(segment.anchorStart, created.name.Trim(), StringComparison.OrdinalIgnoreCase))
                        segment.anchorStart = resolvedName;
                    if (string.Equals(segment.anchorEnd, created.name.Trim(), StringComparison.OrdinalIgnoreCase))
                        segment.anchorEnd = resolvedName;
                    if (string.Equals(segment.anchorStay, created.name.Trim(), StringComparison.OrdinalIgnoreCase))
                        segment.anchorStay = resolvedName;
                }
            }
        }
    }

    private static void DestroyLlmCreatedAnchors()
    {
        var toDestroy = UnityEngine.Object.FindObjectsByType<MotionAnchor>(FindObjectsInactive.Include, FindObjectsSortMode.None)
            .Where(a => a != null && a.isLlmCreated)
            .ToArray();

        foreach (var anchor in toDestroy)
            Undo.DestroyObjectImmediate(anchor.gameObject);
    }

    private static string BuildModelSummary(MotionCompositionPlan plan)
    {
        if (plan?.segments == null || plan.segments.Count == 0) return "Unknown";
        var models = plan.segments.Where(s => s != null)
            .Select(s => MotionGenWindow.GetMotionModelDisplayName(s.model))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        return models.Length == 0 ? "Unknown" : models.Length == 1 ? models[0] : "Mixed: " + string.Join(", ", models);
    }

    [Serializable]
    private sealed class CompositionResultMeta
    {
        public string model;
        public string pipeline;
        public string prompt;
        public int requested_fps;
        public int native_frame_count;
        public int native_joint_count;
        public string composition_role;
        public int segment_count;
        public string style_context;
    }
}
#endif
