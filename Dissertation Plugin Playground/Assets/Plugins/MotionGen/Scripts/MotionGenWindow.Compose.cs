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

public partial class MotionGenWindow
{
    private sealed class ComposeModelOption
    {
        public MotionModel model;
        public string label;
        public bool isInstalled;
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

    private MotionCompositionPlan _composePlan;
    private Vector2 _composeScroll;
    private MotionGenModelStatusSnapshot _composeModelStatus;
    private bool _isRefreshingComposeModelStatus;
    private bool _hasAttemptedComposeModelStatusRefresh;
    private string _composeModelStatusMessage = "Model availability has not been checked yet.";

    private void DrawComposeTab()
    {
        EnsureComposeState();
        var anchors = DiscoverMotionAnchorSnapshots();
        var validation = MotionCompositionPlanUtility.Validate(_composePlan, anchors);
        AppendComposeModelValidation(validation);
        var anchorOptions = BuildAnchorOptions(anchors);

        _composeScroll = EditorGUILayout.BeginScrollView(_composeScroll);

        EditorGUILayout.LabelField("Compose Motion", EditorStyles.boldLabel);
        _settings.compositionPrompt = EditorGUILayout.TextArea(_settings.compositionPrompt, GUILayout.MinHeight(70f));

        using (new EditorGUILayout.HorizontalScope())
        {
            using (new EditorGUI.DisabledScope(_isGenerating || string.IsNullOrWhiteSpace(_settings.llmEndpoint)))
            {
                if (GUILayout.Button("Decompose with LLM"))
                    _ = DecomposeCompositionPromptAsync(anchors);
            }

            if (GUILayout.Button("Add Segment"))
                AddComposeSegment();

            if (GUILayout.Button("Reset Plan"))
                ResetComposePlan();
        }

        if (!string.IsNullOrWhiteSpace(_status))
        {
            var statusType = _status.IndexOf("failed", StringComparison.OrdinalIgnoreCase) >= 0
                || _status.IndexOf("error", StringComparison.OrdinalIgnoreCase) >= 0
                ? MessageType.Error
                : (_status.IndexOf("decompos", StringComparison.OrdinalIgnoreCase) >= 0
                    || _status.IndexOf("generat", StringComparison.OrdinalIgnoreCase) >= 0
                    ? MessageType.Info
                    : MessageType.None);
            EditorGUILayout.HelpBox(_status, statusType);
        }

        if (string.IsNullOrWhiteSpace(_settings.llmEndpoint))
            EditorGUILayout.HelpBox("Manual composition mode is active. Configure an OpenAI-compatible endpoint in Settings to enable prompt decomposition.", MessageType.Info);

        EditorGUILayout.BeginVertical("box");
        EditorGUILayout.BeginHorizontal();
        EditorGUILayout.LabelField("Available Models", EditorStyles.boldLabel);
        GUILayout.FlexibleSpace();
        using (new EditorGUI.DisabledScope(_isRefreshingComposeModelStatus))
        {
            if (GUILayout.Button(_isRefreshingComposeModelStatus ? "Refreshing..." : "Refresh Models", GUILayout.Width(120f)))
                _ = RefreshComposeModelStatusAsync();
        }
        EditorGUILayout.EndHorizontal();
        EditorGUILayout.LabelField(_composeModelStatusMessage ?? string.Empty, EditorStyles.wordWrappedMiniLabel);
        EditorGUILayout.EndVertical();

        var referencedAnchors = ExtractPromptAnchorReferences(_settings.compositionPrompt);
        var missingAnchors = referencedAnchors.Where(name => !anchors.ContainsKey(name)).ToArray();
        if (missingAnchors.Length > 0)
            EditorGUILayout.HelpBox("Missing prompt anchors: " + string.Join(", ", missingAnchors), MessageType.Warning);

        DrawComposeAnchorPanel(anchors);

        EditorGUILayout.Space();
        EditorGUILayout.BeginVertical("box");
        EditorGUILayout.LabelField("Plan Summary", EditorStyles.boldLabel);
        _composePlan.sequenceSummary = EditorGUILayout.TextField("Sequence Summary", _composePlan.sequenceSummary ?? string.Empty);
        _composePlan.styleContext = EditorGUILayout.TextField("Style Context", _composePlan.styleContext ?? string.Empty);
        EditorGUILayout.EndVertical();

        EditorGUILayout.Space();
        EditorGUILayout.LabelField("Segments", EditorStyles.boldLabel);
        for (var index = 0; index < _composePlan.segments.Count; index++)
        {
            DrawComposeSegmentRow(index, anchorOptions);
            EditorGUILayout.Space(4f);
        }

        DrawCompositionValidation(validation);

        using (new EditorGUI.DisabledScope(_isGenerating || !validation.IsValid))
        {
            if (GUILayout.Button(_isGenerating ? "Generating Composition..." : "Generate Composition"))
                _ = GenerateCompositionAsync(anchors);
        }

        EditorGUILayout.EndScrollView();
    }

    private void EnsureComposeState()
    {
        if (_settings == null)
            return;

        _settings.EnsureDefaults();
        if (_composePlan == null || _composePlan.segments == null || _composePlan.segments.Count == 0)
            _composePlan = MotionCompositionPlanUtility.CreateDefault(_settings.compositionPrompt, _settings.model);

        MotionCompositionPlanUtility.EnsureIds(_composePlan);
        EnsureComposeModelStatusRefreshStarted();
    }

    private void DrawComposeAnchorPanel(IReadOnlyDictionary<string, MotionAnchorSnapshot> anchors)
    {
        EditorGUILayout.Space();
        EditorGUILayout.BeginVertical("box");
        EditorGUILayout.LabelField("Scene Anchors", EditorStyles.boldLabel);

        if (anchors.Count == 0)
        {
            EditorGUILayout.HelpBox("No MotionAnchor components were found in the active scene.", MessageType.Info);
        }
        else
        {
            foreach (var entry in anchors.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase))
            {
                var anchor = entry.Value;
                EditorGUILayout.LabelField(
                    entry.Key,
                    $"pos=({anchor.worldPosition.x:0.##}, {anchor.worldPosition.y:0.##}, {anchor.worldPosition.z:0.##}) dir=({anchor.approachDirection.x:0.##}, {anchor.approachDirection.y:0.##}, {anchor.approachDirection.z:0.##})",
                    EditorStyles.wordWrappedMiniLabel);
            }
        }

        EditorGUILayout.EndVertical();
    }

    private void DrawComposeSegmentRow(int index, IReadOnlyList<string> anchorOptions)
    {
        var segment = _composePlan.segments[index];
        if (segment == null)
            return;

        MotionCompositionPlanUtility.EnsureIds(_composePlan);

        EditorGUILayout.BeginVertical("box");
        EditorGUILayout.BeginHorizontal();
        EditorGUILayout.LabelField($"Segment {index + 1}", EditorStyles.boldLabel);
        segment.type = (MotionCompositionSegmentKind)EditorGUILayout.EnumPopup(segment.type, GUILayout.Width(110f));
        using (new EditorGUI.DisabledScope(index == 0))
        {
            if (GUILayout.Button("Up", GUILayout.Width(42f)))
                MoveComposeSegment(index, -1);
        }
        using (new EditorGUI.DisabledScope(index >= _composePlan.segments.Count - 1))
        {
            if (GUILayout.Button("Down", GUILayout.Width(50f)))
                MoveComposeSegment(index, 1);
        }
        if (GUILayout.Button("Delete", GUILayout.Width(56f)))
        {
            _composePlan.segments.RemoveAt(index);
            if (_composePlan.segments.Count == 0)
                _composePlan = MotionCompositionPlanUtility.CreateDefault(_settings.compositionPrompt, _settings != null ? _settings.model : MotionModel.T2MGpt);
            MotionCompositionPlanUtility.EnsureIds(_composePlan);
            EditorGUILayout.EndHorizontal();
            EditorGUILayout.EndVertical();
            return;
        }
        EditorGUILayout.EndHorizontal();

        segment.prompt = EditorGUILayout.TextArea(segment.prompt ?? string.Empty, GUILayout.MinHeight(42f));
        var modelOptions = BuildComposeModelOptions(segment.model);
        segment.model = DrawModelPopup("Model", segment.model, modelOptions, out var isInstalledModel);
        if (!isInstalledModel)
            EditorGUILayout.HelpBox($"Model '{GetMotionModelDisplayName(segment.model)}' is not currently installed. Refresh model status or choose an installed model.", MessageType.Warning);
        segment.durationHintSeconds = EditorGUILayout.Slider("Duration", segment.durationHintSeconds, 0.25f, 8.0f);

        if (segment.type == MotionCompositionSegmentKind.Locomotion)
        {
            segment.anchorStay = null;
            segment.anchorStart = DrawAnchorPopup("Start Anchor", segment.anchorStart, anchorOptions);
            segment.anchorEnd = DrawAnchorPopup("End Anchor", segment.anchorEnd, anchorOptions);
        }
        else
        {
            segment.anchorStart = null;
            segment.anchorEnd = null;
            segment.anchorStay = DrawAnchorPopup("Stay Anchor", segment.anchorStay, anchorOptions);
        }

        if (index < _composePlan.segments.Count - 1)
        {
            var transition = MotionCompositionPlanUtility.GetOrCreateTransition(_composePlan, segment.id);
            EditorGUILayout.Space(4f);
            EditorGUILayout.LabelField("Transition", EditorStyles.miniBoldLabel);
            transition.prompt = EditorGUILayout.TextField("Prompt", transition.prompt ?? "transition");
            transition.durationHintSeconds = EditorGUILayout.Slider("Duration", transition.durationHintSeconds, 0.0f, 1.5f);
        }

        EditorGUILayout.EndVertical();
    }

    private void MoveComposeSegment(int index, int direction)
    {
        var nextIndex = index + direction;
        if (index < 0 || index >= _composePlan.segments.Count || nextIndex < 0 || nextIndex >= _composePlan.segments.Count)
            return;

        var transitionCopies = _composePlan.transitions
            .Select(entry => entry == null
                ? null
                : new MotionCompositionTransition
                {
                    afterSegmentId = entry.afterSegmentId,
                    prompt = entry.prompt,
                    durationHintSeconds = entry.durationHintSeconds,
                })
            .ToList();

        var segment = _composePlan.segments[index];
        _composePlan.segments.RemoveAt(index);
        _composePlan.segments.Insert(nextIndex, segment);
        MotionCompositionPlanUtility.EnsureIds(_composePlan);

        for (var transitionIndex = 0; transitionIndex < _composePlan.segments.Count - 1; transitionIndex++)
        {
            var current = MotionCompositionPlanUtility.GetOrCreateTransition(_composePlan, _composePlan.segments[transitionIndex].id);
            var copy = transitionIndex < transitionCopies.Count ? transitionCopies[transitionIndex] : null;
            if (copy == null)
                continue;

            current.prompt = copy.prompt;
            current.durationHintSeconds = copy.durationHintSeconds;
        }
    }

    private string DrawAnchorPopup(string label, string currentValue, IReadOnlyList<string> anchorOptions)
    {
        var selectedIndex = 0;
        if (!string.IsNullOrWhiteSpace(currentValue))
        {
            for (var index = 1; index < anchorOptions.Count; index++)
            {
                if (!string.Equals(anchorOptions[index], currentValue, StringComparison.OrdinalIgnoreCase))
                    continue;
                selectedIndex = index;
                break;
            }
        }

        var nextIndex = EditorGUILayout.Popup(label, selectedIndex, anchorOptions.ToArray());
        return nextIndex <= 0 ? null : anchorOptions[nextIndex];
    }

    private MotionModel DrawModelPopup(string label, MotionModel currentValue, IReadOnlyList<ComposeModelOption> modelOptions, out bool isInstalledModel)
    {
        isInstalledModel = false;
        if (modelOptions == null || modelOptions.Count == 0)
            return currentValue;

        var optionLabels = modelOptions.Select(option => option.label).ToArray();
        var selectedIndex = 0;
        for (var index = 0; index < modelOptions.Count; index++)
        {
            if (modelOptions[index].model != currentValue)
                continue;

            selectedIndex = index;
            break;
        }

        var nextIndex = EditorGUILayout.Popup(label, selectedIndex, optionLabels);
        nextIndex = Mathf.Clamp(nextIndex, 0, modelOptions.Count - 1);
        isInstalledModel = modelOptions[nextIndex].isInstalled;
        return modelOptions[nextIndex].model;
    }

    private void AddComposeSegment()
    {
        MotionCompositionPlanUtility.EnsureIds(_composePlan);
        _composePlan.segments.Add(new MotionCompositionSegment
        {
            id = _composePlan.segments.Count,
            type = MotionCompositionSegmentKind.Locomotion,
            model = _settings != null ? _settings.model : MotionModel.T2MGpt,
            prompt = "walk forward",
            durationHintSeconds = 2.0f,
        });
        MotionCompositionPlanUtility.EnsureIds(_composePlan);
    }

    private void ResetComposePlan()
    {
        _composePlan = MotionCompositionPlanUtility.CreateDefault(_settings.compositionPrompt, _settings != null ? _settings.model : MotionModel.T2MGpt);
        MotionCompositionPlanUtility.EnsureIds(_composePlan);
    }

    private void EnsureComposeModelStatusRefreshStarted()
    {
        if (_hasAttemptedComposeModelStatusRefresh || _isRefreshingComposeModelStatus || _settings == null)
            return;

        _hasAttemptedComposeModelStatusRefresh = true;
        _ = RefreshComposeModelStatusAsync();
    }

    private async Task RefreshComposeModelStatusAsync()
    {
        if (_isRefreshingComposeModelStatus || _settings == null)
            return;

        _isRefreshingComposeModelStatus = true;
        _composeModelStatusMessage = "Refreshing installed model list...";
        Repaint();

        try
        {
            var result = await MotionGenLocalBackendManager.QueryModelStatusAsync(_settings);
            if (!result.ok)
            {
                _composeModelStatus = null;
                _composeModelStatusMessage = result.message ?? "Failed to query installed models.";
                return;
            }

            _composeModelStatus = result.snapshot;
            var installed = result.snapshot?.models?
                .Where(model => model != null && string.Equals(model.status, "installed", StringComparison.OrdinalIgnoreCase))
                .Select(model => model.display_name ?? model.id)
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

            _composeModelStatusMessage = installed != null && installed.Length > 0
                ? "Installed models: " + string.Join(", ", installed)
                : "No installed models were detected in the local backend manifest.";
        }
        catch (Exception ex)
        {
            _composeModelStatus = null;
            _composeModelStatusMessage = "Failed to query installed models: " + ex.Message;
        }
        finally
        {
            _isRefreshingComposeModelStatus = false;
            Repaint();
        }
    }

    private List<ComposeModelOption> BuildComposeModelOptions(MotionModel currentModel)
    {
        var options = new List<ComposeModelOption>();
        var addedModels = new HashSet<MotionModel>();

        if (_composeModelStatus?.models != null)
        {
            foreach (var modelStatus in _composeModelStatus.models)
            {
                if (modelStatus == null
                    || !string.Equals(modelStatus.status, "installed", StringComparison.OrdinalIgnoreCase)
                    || !TryMapModelIdToMotionModel(modelStatus.id, out var model))
                {
                    continue;
                }

                options.Add(new ComposeModelOption
                {
                    model = model,
                    label = string.IsNullOrWhiteSpace(modelStatus.display_name) ? GetMotionModelDisplayName(model) : modelStatus.display_name,
                    isInstalled = true,
                });
                addedModels.Add(model);
            }
        }

        if (!addedModels.Contains(currentModel))
        {
            options.Insert(0, new ComposeModelOption
            {
                model = currentModel,
                label = _composeModelStatus?.models != null ? GetMotionModelDisplayName(currentModel) + " (unavailable)" : GetMotionModelDisplayName(currentModel),
                isInstalled = _composeModelStatus?.models == null,
            });
            addedModels.Add(currentModel);
        }

        if (options.Count == 0)
        {
            foreach (MotionModel model in Enum.GetValues(typeof(MotionModel)))
            {
                if (addedModels.Contains(model))
                    continue;

                options.Add(new ComposeModelOption
                {
                    model = model,
                    label = GetMotionModelDisplayName(model),
                    isInstalled = true,
                });
            }
        }

        return options;
    }

    private void AppendComposeModelValidation(MotionCompositionValidationResult validation)
    {
        if (validation == null || _composePlan?.segments == null)
            return;

        if (_composeModelStatus?.models == null)
        {
            if (!_isRefreshingComposeModelStatus && !string.IsNullOrWhiteSpace(_composeModelStatusMessage))
                validation.warnings.Add(_composeModelStatusMessage);
            return;
        }

        var installedModels = new HashSet<MotionModel>();
        foreach (var modelStatus in _composeModelStatus.models)
        {
            if (modelStatus == null
                || !string.Equals(modelStatus.status, "installed", StringComparison.OrdinalIgnoreCase)
                || !TryMapModelIdToMotionModel(modelStatus.id, out var model))
            {
                continue;
            }

            installedModels.Add(model);
        }

        for (var index = 0; index < _composePlan.segments.Count; index++)
        {
            var segment = _composePlan.segments[index];
            if (segment == null || installedModels.Contains(segment.model))
                continue;

            validation.errors.Add($"Segment {index + 1} uses model '{GetMotionModelDisplayName(segment.model)}', which is not currently installed.");
        }
    }

    private static bool TryMapModelIdToMotionModel(string modelId, out MotionModel model)
    {
        switch ((modelId ?? string.Empty).Trim().ToLowerInvariant())
        {
            case "t2m_gpt":
            case "t2mgpt":
                model = MotionModel.T2MGpt;
                return true;
            case "momask":
                model = MotionModel.Momask;
                return true;
            case "mdm":
                model = MotionModel.Mdm;
                return true;
            default:
                model = MotionModel.T2MGpt;
                return false;
        }
    }

    private static string GetMotionModelDisplayName(MotionModel model)
    {
        return model switch
        {
            MotionModel.T2MGpt => "T2M-GPT",
            MotionModel.Momask => "MoMask",
            MotionModel.Mdm => "MDM",
            _ => model.ToString(),
        };
    }

    private void DrawCompositionValidation(MotionCompositionValidationResult validation)
    {
        EditorGUILayout.Space();
        EditorGUILayout.BeginVertical("box");
        EditorGUILayout.LabelField("Validation", EditorStyles.boldLabel);

        if (validation.IsValid)
            EditorGUILayout.HelpBox("The composition plan is valid.", MessageType.Info);

        foreach (var error in validation.errors)
            EditorGUILayout.HelpBox(error, MessageType.Error);

        foreach (var warning in validation.warnings)
            EditorGUILayout.HelpBox(warning, MessageType.Warning);

        EditorGUILayout.EndVertical();
    }

    private async Task DecomposeCompositionPromptAsync(IReadOnlyDictionary<string, MotionAnchorSnapshot> anchors)
    {
        if (_settings == null)
            return;

        _settings.EnsureDefaults();
        _settings.Save();

        _isGenerating = true;
        _status = "Decomposing composition prompt...";
        Repaint();

        try
        {
            if (_composeModelStatus == null && !_isRefreshingComposeModelStatus)
                await RefreshComposeModelStatusAsync();

            var result = await MotionGenLLMDecomposer.TryDecomposeAsync(_settings.compositionPrompt, anchors, _settings, _composeModelStatus);
            if (!result.ok)
            {
                _status = result.error ?? "LLM decomposition failed.";
                Debug.LogWarning($"[MotionGen] Composition decomposition failed: {_status}");
                return;
            }

            _composePlan = result.plan ?? MotionCompositionPlanUtility.CreateDefault(_settings.compositionPrompt, _settings.model);
            MotionCompositionPlanUtility.EnsureIds(_composePlan);
            _status = $"Decomposed into {_composePlan.segments.Count} segment(s).";
        }
        catch (Exception ex)
        {
            _status = "LLM decomposition failed.";
            Debug.LogError($"[MotionGen] Composition decomposition failed: {ex}");
        }
        finally
        {
            _isGenerating = false;
            Repaint();
        }
    }

    private async Task GenerateCompositionAsync(IReadOnlyDictionary<string, MotionAnchorSnapshot> anchors)
    {
        if (_settings == null)
            return;

        MotionCompositionPlanUtility.EnsureIds(_composePlan);
        var validation = MotionCompositionPlanUtility.Validate(_composePlan, anchors);
        AppendComposeModelValidation(validation);
        if (!validation.IsValid)
        {
            _status = validation.errors.FirstOrDefault() ?? "The composition plan is invalid.";
            Repaint();
            return;
        }

        if (!TryResolveSeedSettings(out var useRandomSeed, out var baseSeed))
        {
            _status = "Seed must be blank or a valid integer.";
            Repaint();
            return;
        }

        var generationName = ResolveGenerationName();
        var exportDirectory = ResolveExportDirectory();
        var mirrorRootAssetPath = NormalizeMirrorRootAssetPath(_settings.defaultMirrorRootAssetPath);

        _settings.EnsureDefaults();
        _settings.Save();
        _isGenerating = true;
        _status = "Generating composition...";
        Repaint();

        try
        {
            var segmentReplies = new List<(MotionCompositionSegment segment, GenerateReply reply)>();
            var seedGenerator = new System.Random();
            using var client = new MotionClient(_settings.serverHost, _settings.serverPort);
            for (var index = 0; index < _composePlan.segments.Count; index++)
            {
                var segment = _composePlan.segments[index];
                var resolvedSeed = useRandomSeed ? seedGenerator.Next(0, int.MaxValue) : baseSeed + index;
                _status = $"Generating composition segment {index + 1}/{_composePlan.segments.Count}...";
                Repaint();

                var reply = await client.GenerateAsync(
                    segment.prompt ?? string.Empty,
                    _settings.fps,
                    segment.durationHintSeconds,
                    resolvedSeed,
                    segment.model);

                if (reply == null || reply.Data == null || reply.Data.Length == 0)
                    throw new InvalidOperationException($"Backend returned no data for composition segment {index + 1}.");

                segmentReplies.Add((segment, reply));
            }

            var session = SaveCompositionSession(
                generationName,
                exportDirectory,
                mirrorRootAssetPath,
                segmentReplies,
                MotionCompositionPlanUtility.Clone(_composePlan),
                anchors,
                useRandomSeed,
                baseSeed);

            _history.AddSession(session);
            ExpandAndSelectLatest(session);

            var autoApplyClip = LoadPreferredClip(session.items.FirstOrDefault());
            if (_settings.autoApplyOnGenerate && _selectedAnimator != null && autoApplyClip != null)
                ApplyGeneratedClip(autoApplyClip);

            _activeTab = MotionGenTab.Library;
            _status = $"Generated composition with {_composePlan.segments.Count} segment(s).";
        }
        catch (RpcException ex)
        {
            _status = $"Compose RPC failed: {ex.StatusCode}";
            Debug.LogError($"[MotionGen] Compose RPC failed: {ex.StatusCode} - {ex.Status.Detail}");
        }
        catch (Exception ex)
        {
            _status = "Composition generation failed.";
            Debug.LogError($"[MotionGen] Composition generation failed: {ex}");
        }
        finally
        {
            _isGenerating = false;
            Repaint();
        }
    }

    private MotionGenGenerationSession SaveCompositionSession(
        string generationName,
        string exportDirectory,
        string mirrorRootAssetPath,
        IReadOnlyList<(MotionCompositionSegment segment, GenerateReply reply)> segmentReplies,
        MotionCompositionPlan plan,
        IReadOnlyDictionary<string, MotionAnchorSnapshot> anchors,
        bool useRandomSeed,
        int baseSeed)
    {
        Directory.CreateDirectory(exportDirectory);

        var sessionId = $"{DateTime.UtcNow:yyyyMMdd_HHmmss_fff}_{Guid.NewGuid():N}".Substring(0, 24);
        var mirrorSessionAssetPath = EnsureAssetFolder($"{mirrorRootAssetPath}/{SanitizeFileName(generationName)}_{sessionId}");
        var session = new MotionGenGenerationSession
        {
            id = sessionId,
            generationName = generationName,
            prompt = _settings.compositionPrompt,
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
        for (var index = 0; index < segmentReplies.Count; index++)
        {
            var itemReply = segmentReplies[index].reply;
            if (itemReply == null || itemReply.Data == null || itemReply.Data.Length == 0)
                continue;

            var planSegment = segmentReplies[index].segment;
            var baseName = $"{SanitizeFileName(generationName)}_seg{index + 1:00}";
            var externalPath = GetUniqueExternalFilePath(Path.Combine(exportDirectory, baseName + ".bvh"));
            var mirrorBvhAssetPath = AssetDatabase.GenerateUniqueAssetPath($"{mirrorSessionAssetPath}/{baseName}.bvh");
            File.WriteAllBytes(externalPath, itemReply.Data.ToByteArray());
            File.WriteAllBytes(Path.GetFullPath(mirrorBvhAssetPath), itemReply.Data.ToByteArray());
            segmentWrites.Add((itemReply, planSegment, baseName, externalPath, mirrorBvhAssetPath));
        }

        AssetDatabase.Refresh();

        var segmentClips = new Dictionary<int, AnimationClip>();
        var segmentItems = new List<MotionGenGenerationItem>();
        foreach (var pending in segmentWrites)
        {
            if (!BvhToAnimConverter.TryConvertBvhAssetToAnim(pending.mirrorBvhAssetPath, out var clip, out var clipAssetPath))
                throw new InvalidOperationException($"BVH import failed for {pending.mirrorBvhAssetPath}.");

            segmentClips[pending.planSegment.id] = clip;
            var meta = ParseMeta(pending.replyItem.Meta);
            segmentItems.Add(new MotionGenGenerationItem
            {
                id = Guid.NewGuid().ToString("N"),
                displayName = pending.baseName,
                clipName = clip != null ? clip.name : pending.baseName,
                externalBvhPath = pending.externalPath,
                mirroredBvhAssetPath = pending.mirrorBvhAssetPath,
                clipAssetPath = clipAssetPath,
                backendFilename = pending.replyItem.Filename,
                metaJson = pending.replyItem.Meta,
                resolvedSeed = meta != null && meta.resolved_seed != 0 ? meta.resolved_seed : meta != null ? meta.seed : 0,
                isCompositionResult = true,
                compositionRole = "segment",
                compositionSegmentId = pending.planSegment.id,
                compositionSegmentType = pending.planSegment.type.ToString(),
                compositionSegmentModel = GetMotionModelDisplayName(pending.planSegment.model),
                compositionAnchorStart = pending.planSegment.anchorStart,
                compositionAnchorEnd = pending.planSegment.anchorEnd,
                compositionAnchorStay = pending.planSegment.anchorStay,
            });
        }

        var composedClipAssetPath = AssetDatabase.GenerateUniqueAssetPath($"{mirrorSessionAssetPath}/{SanitizeFileName(generationName)}_composed.anim");
        if (!MotionGenSpatialComposer.TryComposeClipAsset(plan, segmentClips, anchors, _selectedAnimator, composedClipAssetPath, _settings.fps, out var composedClip, out var composeError))
            throw new InvalidOperationException(composeError ?? "Spatial composition failed.");

        session.items.Add(new MotionGenGenerationItem
        {
            id = Guid.NewGuid().ToString("N"),
            displayName = $"{SanitizeFileName(generationName)}_composed",
            clipName = composedClip != null ? composedClip.name : $"{SanitizeFileName(generationName)}_composed",
            externalBvhPath = null,
            mirroredBvhAssetPath = null,
            clipAssetPath = composedClipAssetPath,
            backendFilename = "spatial_composed.anim",
            metaJson = JsonUtility.ToJson(new CompositionResultMeta
            {
                model = BuildCompositionModelSummary(plan),
                pipeline = "unity_spatial_composition",
                prompt = _settings.compositionPrompt,
                requested_fps = _settings.fps,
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

    private IReadOnlyDictionary<string, MotionAnchorSnapshot> DiscoverMotionAnchorSnapshots()
    {
        var result = new Dictionary<string, MotionAnchorSnapshot>(StringComparer.OrdinalIgnoreCase);
        foreach (var anchor in UnityEngine.Object.FindObjectsOfType<MotionAnchor>(true))
        {
            if (anchor == null || !anchor.gameObject.scene.IsValid() || EditorUtility.IsPersistent(anchor))
                continue;

            var snapshot = MotionAnchorSnapshot.FromAnchor(anchor);
            if (snapshot == null || string.IsNullOrWhiteSpace(snapshot.anchorName))
                continue;

            result[snapshot.anchorName] = snapshot;
        }

        return result;
    }

    private static IReadOnlyList<string> BuildAnchorOptions(IReadOnlyDictionary<string, MotionAnchorSnapshot> anchors)
    {
        var options = new List<string> { "None" };
        if (anchors != null)
            options.AddRange(anchors.Keys.OrderBy(name => name, StringComparer.OrdinalIgnoreCase));
        return options;
    }

    private static string[] ExtractPromptAnchorReferences(string prompt)
    {
        if (string.IsNullOrWhiteSpace(prompt))
            return Array.Empty<string>();

        var anchors = new List<string>();
        var index = 0;
        while (index < prompt.Length)
        {
            var start = prompt.IndexOf('[', index);
            if (start < 0)
                break;

            var end = prompt.IndexOf(']', start + 1);
            if (end < 0)
                break;

            var name = prompt.Substring(start + 1, end - start - 1).Trim();
            if (!string.IsNullOrWhiteSpace(name))
                anchors.Add(name);
            index = end + 1;
        }

        return anchors.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static string BuildCompositionModelSummary(MotionCompositionPlan plan)
    {
        if (plan?.segments == null || plan.segments.Count == 0)
            return "Unknown";

        var models = plan.segments
            .Where(segment => segment != null)
            .Select(segment => GetMotionModelDisplayName(segment.model))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (models.Length == 0)
            return "Unknown";

        return models.Length == 1 ? models[0] : "Mixed: " + string.Join(", ", models);
    }
}
#endif