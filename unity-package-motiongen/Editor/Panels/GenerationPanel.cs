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


public class GenerationPanel
{
    private const int InbetweenAnchorFrameCount = 8;

    private readonly MotionGenWindow _window;
    private VisualElement _root;
    private VisualElement _simpleForm;
    private VisualElement _composeForm;
    private VisualElement _inbetweenForm;
    private Button _modeSimpleBtn;
    private Button _modeComposeBtn;
    private Button _modeInbetweenBtn;
    private bool _isComposeMode;

    private enum Mode { Simple, Compose, InBetween }
    private Mode _activeMode = Mode.Simple;

    // Simple form controls
    private TextField _promptField;
    private VisualElement _modelContainer;
    private PopupField<MotionModel> _modelPopup;
    private FloatField _durationField;
    private IntegerField _versionsField;
    private TextField _seedField;
    private TextField _exportPathField;
    private Toggle _autoApplyField;
    private Toggle _autoDecomposeField;
    private TextField _nameField;
    private Button _generateBtn;
    private Label _statusLabel;

    // In-between form controls
    private VisualElement _inbetweenStartBox;
    private VisualElement _inbetweenEndBox;
    private Label _inbetweenStartLabel;
    private Label _inbetweenEndLabel;
    private Button _clearEndpointsBtn;
    private TextField _inbetweenPromptField;
    private VisualElement _inbetweenModelContainer;
    private PopupField<MotionModel> _inbetweenModelPopup;
    private MotionModel _inbetweenSelectedModel = MotionModel.Momask;
    private FloatField _inbetweenDurationField;
    private IntegerField _inbetweenVariantsField;
    private TextField _inbetweenSeedField;
    private Button _generateInbetweenBtn;
    private Label _inbetweenStatusLabel;
    private bool _isGeneratingInbetween;

    public GenerationPanel(MotionGenWindow window)
    {
        _window = window;
    }

    public void Bind(VisualElement container)
    {
        var tree = MotionGenWindow.LoadUxml("GenerationPanel");
        if (tree != null)
            tree.CloneTree(container);

        _root = container;
        _simpleForm = _root.Q("gen__simple-form");
        _composeForm = _root.Q("gen__compose-form");
        _inbetweenForm = _root.Q("gen__inbetween-form");

        // Mode toggle
        _modeSimpleBtn = _root.Q<Button>("gen__mode-simple");
        _modeComposeBtn = _root.Q<Button>("gen__mode-compose");
        _modeInbetweenBtn = _root.Q<Button>("gen__mode-inbetween");
        _modeSimpleBtn?.RegisterCallback<ClickEvent>(_ => SetMode(Mode.Simple));
        _modeComposeBtn?.RegisterCallback<ClickEvent>(_ => SetMode(Mode.Compose));
        _modeInbetweenBtn?.RegisterCallback<ClickEvent>(_ => SetMode(Mode.InBetween));

        // Simple form fields
        _promptField = _root.Q<TextField>("gen__prompt");
        _modelContainer = _root.Q("gen__model-container");
        _durationField = _root.Q<FloatField>("gen__duration");
        _versionsField = _root.Q<IntegerField>("gen__versions");
        _seedField = _root.Q<TextField>("gen__seed");
        _exportPathField = _root.Q<TextField>("gen__export-path");
        _autoApplyField = _root.Q<Toggle>("gen__auto-apply");
        _autoDecomposeField = _root.Q<Toggle>("gen__auto-decompose");
        _nameField = _root.Q<TextField>("gen__name");
        _generateBtn = _root.Q<Button>("gen__generate-btn");
        _statusLabel = _root.Q<Label>("gen__status");

        // Initialize model popup with installed models
        RebuildModelPopup();
        _window.InstalledModelsChanged += RebuildModelPopup;

        // Load current settings
        LoadFromSettings();

        // Browse button
        _root.Q<Button>("gen__browse-btn")?.RegisterCallback<ClickEvent>(_ =>
        {
            var path = EditorUtility.OpenFolderPanel("Choose Motion Export Folder", _window.ResolveExportDirectory(), string.Empty);
            if (!string.IsNullOrWhiteSpace(path))
            {
                _exportPathField.value = path;
                _window.Settings.defaultExportDirectory = path;
            }
        });

        // Generate button
        _generateBtn?.RegisterCallback<ClickEvent>(evt => { var __ = GenerateAsync(); });

        // In-between form
        _inbetweenStartBox = _root.Q("gen__inbetween-start-box");
        _inbetweenEndBox = _root.Q("gen__inbetween-end-box");
        _inbetweenStartLabel = _root.Q<Label>("gen__inbetween-start-label");
        _inbetweenEndLabel = _root.Q<Label>("gen__inbetween-end-label");
        _clearEndpointsBtn = _root.Q<Button>("gen__inbetween-clear-btn");
        _inbetweenPromptField = _root.Q<TextField>("gen__inbetween-prompt");
        _inbetweenModelContainer = _root.Q("gen__inbetween-model-container");
        _inbetweenDurationField = _root.Q<FloatField>("gen__inbetween-duration");
        _inbetweenVariantsField = _root.Q<IntegerField>("gen__inbetween-variants");
        _inbetweenSeedField = _root.Q<TextField>("gen__inbetween-seed");
        _generateInbetweenBtn = _root.Q<Button>("gen__inbetween-generate-btn");
        _inbetweenStatusLabel = _root.Q<Label>("gen__inbetween-status");

        RebuildInbetweenModelPlaceholder();

        _clearEndpointsBtn?.RegisterCallback<ClickEvent>(_ => _window.ClearInbetweenEndpoints());
        _generateInbetweenBtn?.RegisterCallback<ClickEvent>(_ => { var __ = GenerateInbetweenAsync(); });
        ConfigureInbetweenDropTarget(_inbetweenStartBox, assignStart: true);
        ConfigureInbetweenDropTarget(_inbetweenEndBox, assignStart: false);

        SetMode(Mode.Simple);
    }

    private void ConfigureInbetweenDropTarget(VisualElement target, bool assignStart)
    {
        if (target == null)
            return;

        target.tooltip = "Drop a MotionGen library clip or any AnimationClip asset here.";

        target.RegisterCallback<DragUpdatedEvent>(evt =>
        {
            if (!TryResolveDraggedInbetweenEndpoint(out _, out _, out _))
                return;

            DragAndDrop.visualMode = DragAndDropVisualMode.Copy;
            SetInbetweenDropTargetState(target, isActive: true);
            evt.StopPropagation();
        });

        target.RegisterCallback<DragLeaveEvent>(_ => SetInbetweenDropTargetState(target, isActive: false));
        target.RegisterCallback<DragPerformEvent>(evt =>
        {
            SetInbetweenDropTargetState(target, isActive: false);

            if (!TryResolveDraggedInbetweenEndpoint(out var session, out var item, out var clip))
                return;

            DragAndDrop.AcceptDrag();

            if (item != null && session != null)
                _window.AssignInbetweenEndpoint(session, item, assignStart);
            else if (clip != null)
                _window.AssignInbetweenEndpoint(clip, assignStart);

            RefreshInbetweenState();
            evt.StopPropagation();
        });
    }

    private bool TryResolveDraggedInbetweenEndpoint(out MotionGenGenerationSession session, out MotionGenGenerationItem item, out AnimationClip clip)
    {
        session = null;
        item = null;
        clip = null;

        var payload = DragAndDrop.GetGenericData(MotionGenWindow.InbetweenDragPayloadKey) as MotionGenWindow.InbetweenDragPayload;
        if (payload != null && !string.IsNullOrWhiteSpace(payload.itemId))
        {
            session = _window.History?.sessions?.FirstOrDefault(candidate =>
                candidate != null && string.Equals(candidate.id, payload.sessionId, StringComparison.OrdinalIgnoreCase));
            item = _window.FindHistoryItem(payload.sessionId, payload.itemId);
            if (item != null)
                return true;
        }

        clip = DragAndDrop.objectReferences?.OfType<AnimationClip>().FirstOrDefault();
        return clip != null;
    }

    private static void SetInbetweenDropTargetState(VisualElement target, bool isActive)
    {
        if (target == null)
            return;

        var borderColor = isActive ? new Color(0.30f, 0.68f, 0.96f, 1f) : new Color(1f, 1f, 1f, 0.08f);
        var backgroundColor = isActive ? new Color(0.20f, 0.39f, 0.56f, 0.14f) : Color.clear;

        target.style.borderTopColor = borderColor;
        target.style.borderRightColor = borderColor;
        target.style.borderBottomColor = borderColor;
        target.style.borderLeftColor = borderColor;
        target.style.backgroundColor = backgroundColor;
    }

    private void LoadFromSettings()
    {
        var s = _window.Settings;
        if (s == null) return;

        if (_promptField != null) _promptField.value = s.prompt ?? "";
        if (_durationField != null) _durationField.value = s.durationSeconds;
        if (_versionsField != null) _versionsField.value = s.versionCount;
        if (_seedField != null) _seedField.value = s.seedText ?? "";
        if (_exportPathField != null) _exportPathField.value = s.defaultExportDirectory ?? "";
        if (_autoApplyField != null) _autoApplyField.value = s.autoApplyOnGenerate;
        if (_nameField != null) _nameField.value = s.generationName ?? "";
        RefreshDurationFieldState();
    }

    private void SaveToSettings()
    {
        var s = _window.Settings;
        if (s == null) return;

        s.prompt = _promptField?.value ?? s.prompt;
        if (_modelPopup != null) s.model = _modelPopup.value;
        s.durationSeconds = Mathf.Max(0.1f, _durationField?.value ?? s.durationSeconds);
        s.versionCount = Mathf.Max(1, _versionsField?.value ?? s.versionCount);
        s.seedText = _seedField?.value ?? s.seedText;
        if (!string.IsNullOrWhiteSpace(_exportPathField?.value))
            s.defaultExportDirectory = _exportPathField.value;
        s.autoApplyOnGenerate = _autoApplyField?.value ?? s.autoApplyOnGenerate;
        s.generationName = _nameField?.value ?? s.generationName;
    }

    private static bool ModelSupportsDuration(MotionModel model)
    {
        return model == MotionModel.Momask || model == MotionModel.Mdm;
    }

    private static bool ModelSupportsInbetween(MotionModel model)
    {
        return model == MotionModel.Momask || model == MotionModel.Mdm;
    }

    private MotionModel ResolvePreferredInbetweenModel()
    {
        var selectedModel = _modelPopup != null ? _modelPopup.value : _window.Settings?.model ?? MotionModel.T2MGpt;
        if (ModelSupportsInbetween(selectedModel)
            && (_window.InstalledModels.Count == 0 || _window.IsModelInstalled(selectedModel)))
        {
            return selectedModel;
        }

        var fallbackOrder = new[] { MotionModel.Momask, MotionModel.Mdm };
        foreach (var candidate in fallbackOrder)
        {
            if (!ModelSupportsInbetween(candidate))
                continue;
            if (_window.InstalledModels.Count > 0 && !_window.IsModelInstalled(candidate))
                continue;

            if (_modelPopup != null && _modelPopup.value != candidate)
                _modelPopup.value = candidate;
            if (_window.Settings != null)
                _window.Settings.model = candidate;
            return candidate;
        }

        return selectedModel;
    }

    private MotionModel GetDisplayedInbetweenModel()
    {
        var selectedModel = _modelPopup != null ? _modelPopup.value : _window.Settings?.model ?? MotionModel.T2MGpt;
        if (ModelSupportsInbetween(selectedModel)
            && (_window.InstalledModels.Count == 0 || _window.IsModelInstalled(selectedModel)))
        {
            return selectedModel;
        }

        var fallbackOrder = new[] { MotionModel.Momask, MotionModel.Mdm };
        foreach (var candidate in fallbackOrder)
        {
            if (!ModelSupportsInbetween(candidate))
                continue;
            if (_window.InstalledModels.Count > 0 && !_window.IsModelInstalled(candidate))
                continue;

            return candidate;
        }

        return MotionModel.Momask;
    }

    private float ResolveRequestedDurationSeconds(MotionGenEditorSettings settings)
    {
        if (settings == null || !ModelSupportsDuration(settings.model))
            return 0f;

        return Mathf.Max(0.1f, settings.durationSeconds);
    }

    private void RefreshDurationFieldState()
    {
        if (_durationField == null)
            return;

        var selectedModel = _modelPopup != null ? _modelPopup.value : _window.Settings?.model ?? MotionModel.T2MGpt;
        var supportsDuration = ModelSupportsDuration(selectedModel);
        _durationField.SetEnabled(supportsDuration);
        _durationField.tooltip = supportsDuration
            ? "Duration is used by MoMask and MDM generation."
            : "T2M-GPT ignores duration in the current backend.";
    }

    private void SetMode(Mode mode)
    {
        _activeMode = mode;
        _isComposeMode = mode == Mode.Compose;

        _modeSimpleBtn?.RemoveFromClassList("mg-generation__mode-btn--active");
        _modeComposeBtn?.RemoveFromClassList("mg-generation__mode-btn--active");
        _modeInbetweenBtn?.RemoveFromClassList("mg-generation__mode-btn--active");

        _simpleForm?.AddToClassList("mg-hidden");
        _composeForm?.AddToClassList("mg-hidden");
        _inbetweenForm?.AddToClassList("mg-hidden");

        switch (mode)
        {
            case Mode.Compose:
                _modeComposeBtn?.AddToClassList("mg-generation__mode-btn--active");
                _composeForm?.RemoveFromClassList("mg-hidden");
                if (_composeForm != null)
                {
                    _composeForm.Clear();
                    _window.BindCompositionInline(_composeForm);
                }
                break;

            case Mode.InBetween:
                _modeInbetweenBtn?.AddToClassList("mg-generation__mode-btn--active");
                _inbetweenForm?.RemoveFromClassList("mg-hidden");
                RefreshInbetweenState();
                break;

            default:
                _modeSimpleBtn?.AddToClassList("mg-generation__mode-btn--active");
                _simpleForm?.RemoveFromClassList("mg-hidden");
                break;
        }
    }

    public void SwitchToInbetweenMode()
    {
        SetMode(Mode.InBetween);
    }

    public void RefreshInbetweenState()
    {
        var startClip = _window.ResolveInbetweenStartClip(out var startSession, out var startItem, out var startDisplayName);
        var endClip = _window.ResolveInbetweenEndClip(out var endSession, out var endItem, out var endDisplayName);

        if (_inbetweenStartLabel != null)
            _inbetweenStartLabel.text = BuildInbetweenEndpointLabel(startItem, startSession, startClip, startDisplayName);

        if (_inbetweenEndLabel != null)
            _inbetweenEndLabel.text = BuildInbetweenEndpointLabel(endItem, endSession, endClip, endDisplayName);

        _clearEndpointsBtn?.SetEnabled(startItem != null || endItem != null || startClip != null || endClip != null);

        var selectedModel = ResolvePreferredInbetweenModel();
        var modelAvailable = _window.InstalledModels.Count == 0 || _window.IsModelInstalled(selectedModel);
        var canGenerate = !_isGeneratingInbetween
            && startClip != null
            && endClip != null
            && _window.SelectedAnimator != null
            && _window.SelectedAnimator.isHuman
            && ModelSupportsInbetween(selectedModel)
            && modelAvailable;
        _generateInbetweenBtn?.SetEnabled(canGenerate);
    }

    private static string BuildInbetweenEndpointLabel(MotionGenGenerationItem item, MotionGenGenerationSession session, AnimationClip clip, string displayName)
    {
        var resolvedName = !string.IsNullOrWhiteSpace(displayName)
            ? displayName
            : item?.displayName ?? item?.clipName ?? clip?.name;

        if (string.IsNullOrWhiteSpace(resolvedName))
            return "Drop a clip here";

        return item != null
            ? $"{resolvedName} ({session?.generationName ?? "session"})"
            : $"{resolvedName} (Unity asset)";
    }

    private void SetStatus(string message, string type = "info")
    {
        if (_statusLabel == null) return;
        _statusLabel.text = message ?? "";
        _statusLabel.RemoveFromClassList("mg-hidden");
        _statusLabel.RemoveFromClassList("mg-status--info");
        _statusLabel.RemoveFromClassList("mg-status--warning");
        _statusLabel.RemoveFromClassList("mg-status--error");
        _statusLabel.RemoveFromClassList("mg-status--success");
        _statusLabel.AddToClassList($"mg-status--{type}");
    }

    private void RebuildModelPopup()
    {
        if (_modelContainer == null) return;
        _modelContainer.Clear();

        var installed = _window.InstalledModels;
        var choices = new List<MotionModel>();
        foreach (MotionModel m in Enum.GetValues(typeof(MotionModel)))
        {
            if (installed.Count == 0 || installed.Contains(m))
                choices.Add(m);
        }

        if (choices.Count == 0)
            choices.Add(MotionModel.T2MGpt);

        var current = _window.Settings.model;
        if (!choices.Contains(current))
            current = choices[0];

        _modelPopup = new PopupField<MotionModel>(
            "Model", choices, current,
            m => MotionGenWindow.GetMotionModelDisplayName(m),
            m => MotionGenWindow.GetMotionModelDisplayName(m));

        _modelPopup.RegisterValueChangedCallback(_ => RefreshDurationFieldState());
        _modelContainer.Add(_modelPopup);
        RefreshDurationFieldState();
    }

    private void RebuildInbetweenModelPlaceholder()
    {
        if (_inbetweenModelContainer == null)
            return;

        _inbetweenModelContainer.Clear();

        var choices = new List<MotionModel> { MotionModel.Momask, MotionModel.Mdm };
        var current = choices.Contains(_inbetweenSelectedModel)
            ? _inbetweenSelectedModel
            : GetDisplayedInbetweenModel();
        if (!choices.Contains(current))
            current = choices[0];

        _inbetweenSelectedModel = current;

        _inbetweenModelPopup = new PopupField<MotionModel>(
            "In-Between Model", choices, current,
            m => MotionGenWindow.GetMotionModelDisplayName(m),
            m => MotionGenWindow.GetMotionModelDisplayName(m));

        // TODO: Wire this popup to a dedicated in-between model selection path once the UI/backend contract exists.
        _inbetweenModelPopup.tooltip = "Not wired yet. In-between generation still follows the main Model selection.";
        _inbetweenModelPopup.RegisterValueChangedCallback(evt => _inbetweenSelectedModel = evt.newValue);
        _inbetweenModelContainer.Add(_inbetweenModelPopup);
    }

    private void SetGenerating(bool generating)
    {
        _window.IsGenerating = generating;
        if (_generateBtn != null)
        {
            _generateBtn.text = generating ? "Generating..." : "▶ Generate";
            _generateBtn.SetEnabled(!generating);
        }
    }

    private async Task GenerateAsync()
    {
        SaveToSettings();
        var s = _window.Settings;

        if (string.IsNullOrWhiteSpace(s.prompt))
        {
            SetStatus("Prompt is empty.", "warning");
            return;
        }

        // If auto-decompose is checked, run full decompose+generate pipeline without switching mode
        if (_autoDecomposeField != null && _autoDecomposeField.value)
        {
            SetGenerating(true);
            SetStatus("Auto-decomposing and generating...", "info");
            _window.Status = "Auto-decomposing...";
            try
            {
                await _window.AutoDecomposeAndGenerateAsync(s.prompt);
                SetStatus("Composition complete.", "success");
            }
            catch (Exception ex)
            {
                SetStatus("Auto-decompose failed.", "error");
                _window.Status = "Auto-decompose failed.";
                Debug.LogError($"[MotionGen] Auto-decompose and generate failed: {ex}");
            }
            finally
            {
                SetGenerating(false);
            }
            return;
        }

        if (!TryResolveSeed(s.seedText, out var useRandomSeed, out var baseSeed))
        {
            SetStatus("Seed must be blank or a valid integer.", "warning");
            return;
        }

        var generationName = _window.ResolveGenerationName();
        var exportDirectory = _window.ResolveExportDirectory();
        var mirrorRootAssetPath = MotionGenWindow.NormalizeMirrorRootAssetPath(s.defaultMirrorRootAssetPath);

        s.EnsureDefaults();
        s.Save();
        SetGenerating(true);
        SetStatus("Sending batch request...", "info");
        _window.Status = "Generating...";

        try
        {
            var durationSeconds = ResolveRequestedDurationSeconds(s);
            using var client = new MotionClient(s.serverHost, s.serverPort);
            var reply = await client.GenerateBatchAsync(
                s.prompt,
                MotionGenEditorSettings.FixedGenerationFps,
                durationSeconds,
                s.versionCount,
                useRandomSeed,
                baseSeed,
                s.model);

            if (reply == null || reply.Items == null || reply.Items.Count == 0)
                throw new InvalidOperationException("Backend returned no generated motions.");

            var session = SaveGenerationBatch(generationName, exportDirectory, mirrorRootAssetPath, reply, useRandomSeed, baseSeed);
            _window.History.AddSession(session);
            _window.TryAutoAnalyseSessionQuality(session, persistHistory: true, out var qualityMessage);
            _window.ExpandAndSelectLatest(session);

            var generatedClip = MotionGenWindow.LoadPreferredClip(session.items.FirstOrDefault());
            if (s.autoApplyOnGenerate && _window.SelectedAnimator != null && generatedClip != null)
                _window.ApplyGeneratedClip(generatedClip);

            _window.RefreshLibrary();
            _window.ShowClipInspector(session.id, session.items[0].id);
            MotionGenWindow.RevealAssetInProjectWindow(generatedClip);
            var statusMessage = MotionGenWindow.CombineStatusMessage(
                $"Generated {session.items.Count} {MotionGenWindow.GetMotionModelDisplayName(s.model)} motion(s).",
                qualityMessage);
            SetStatus(statusMessage, "success");
            _window.Status = MotionGenWindow.CombineStatusMessage(
                $"Generated {session.items.Count} motion(s).",
                qualityMessage);
        }
        catch (RpcException ex)
        {
            SetStatus($"RPC failed: {ex.StatusCode}", "error");
            _window.Status = $"RPC failed: {ex.StatusCode}";
            Debug.LogError($"[MotionGen] Batch generate RPC failed: {ex.StatusCode} - {ex.Status.Detail}");
        }
        catch (Exception ex)
        {
            SetStatus("Generate failed.", "error");
            _window.Status = "Generate failed.";
            Debug.LogError($"[MotionGen] Batch generate failed: {ex}");
        }
        finally
        {
            SetGenerating(false);
        }
    }

    private MotionGenGenerationSession SaveGenerationBatch(
        string generationName, string exportDirectory, string mirrorRootAssetPath,
        BatchGenerateReply reply, bool useRandomSeed, int baseSeed)
    {
        Directory.CreateDirectory(exportDirectory);

        var sessionId = $"{DateTime.UtcNow:yyyyMMdd_HHmmss_fff}_{Guid.NewGuid():N}".Substring(0, 24);
        var mirrorSessionAssetPath = MotionGenWindow.EnsureAssetFolder(
            $"{mirrorRootAssetPath}/{MotionGenWindow.BuildSessionFolderName(generationName, sessionId)}");

        var session = new MotionGenGenerationSession
        {
            id = sessionId,
            generationName = generationName,
            prompt = _window.Settings.prompt,
            exportDirectory = exportDirectory,
            mirrorDirectoryAssetPath = mirrorSessionAssetPath,
            createdAtUtc = DateTime.UtcNow.ToString("O"),
            versionCount = reply.Items.Count,
            usedRandomSeed = useRandomSeed,
            baseSeed = baseSeed
        };

        var pendingWrites = new List<(GenerateReply replyItem, string baseName, string externalPath, string mirrorBvhAssetPath)>();
        for (var i = 0; i < reply.Items.Count; i++)
        {
            var itemReply = reply.Items[i];
            if (itemReply?.Data == null || itemReply.Data.Length == 0) continue;
            if (itemReply.Format != MotionFormat.Bvh)
                throw new InvalidOperationException($"Unexpected response format: {itemReply.Format}");

            var baseName = MotionGenWindow.BuildVersionBaseName(generationName, i);
            var externalPath = MotionGenWindow.GetUniqueExternalFilePath(Path.Combine(exportDirectory, $"{baseName}.bvh"));
            var mirrorBvhAssetPath = AssetDatabase.GenerateUniqueAssetPath($"{mirrorSessionAssetPath}/{baseName}.bvh");

            File.WriteAllBytes(externalPath, itemReply.Data.ToByteArray());
            File.WriteAllBytes(Path.GetFullPath(mirrorBvhAssetPath), itemReply.Data.ToByteArray());
            pendingWrites.Add((itemReply, baseName, externalPath, mirrorBvhAssetPath));
        }

        AssetDatabase.Refresh();

        foreach (var pending in pendingWrites)
        {
            if (!BvhToAnimConverter.TryConvertBvhAssetToAnim(pending.mirrorBvhAssetPath, out var clip, out var clipAssetPath))
                throw new InvalidOperationException($"BVH import failed for {pending.mirrorBvhAssetPath}.");

            var meta = MotionGenWindow.ParseMeta(pending.replyItem.Meta);
            session.items.Add(new MotionGenGenerationItem
            {
                id = Guid.NewGuid().ToString("N"),
                displayName = pending.baseName,
                clipName = clip != null ? clip.name : pending.baseName,
                externalBvhPath = pending.externalPath,
                mirroredBvhAssetPath = pending.mirrorBvhAssetPath,
                clipAssetPath = clipAssetPath,
                backendFilename = pending.replyItem.Filename,
                metaJson = pending.replyItem.Meta,
                resolvedSeed = meta != null && meta.resolved_seed != 0 ? meta.resolved_seed : meta?.seed ?? 0
            });
        }

        return session;
    }

    public static bool TryResolveSeed(string seedText, out bool useRandomSeed, out int baseSeed)
    {
        var text = (seedText ?? "").Trim();
        if (string.IsNullOrWhiteSpace(text))
        {
            useRandomSeed = true;
            baseSeed = 0;
            return true;
        }
        useRandomSeed = false;
        return int.TryParse(text, out baseSeed);
    }

    // In-between generation

    private void SetInbetweenStatus(string message, string type = "info")
    {
        if (_inbetweenStatusLabel == null) return;
        _inbetweenStatusLabel.text = message ?? "";
        _inbetweenStatusLabel.RemoveFromClassList("mg-hidden");
        _inbetweenStatusLabel.RemoveFromClassList("mg-status--info");
        _inbetweenStatusLabel.RemoveFromClassList("mg-status--warning");
        _inbetweenStatusLabel.RemoveFromClassList("mg-status--error");
        _inbetweenStatusLabel.RemoveFromClassList("mg-status--success");
        _inbetweenStatusLabel.AddToClassList($"mg-status--{type}");
    }

    private void SetGeneratingInbetween(bool generating)
    {
        _isGeneratingInbetween = generating;
        _window.IsGenerating = generating;
        if (_generateInbetweenBtn != null)
            _generateInbetweenBtn.text = generating ? "Generating..." : "▶ Generate In-Between";
        RefreshInbetweenState();
    }

    private async Task GenerateInbetweenAsync()
    {
        var startClip = _window.ResolveInbetweenStartClip(out var startSession, out var startItem, out var startDisplayName);
        var endClip = _window.ResolveInbetweenEndClip(out var endSession, out var endItem, out var endDisplayName);

        if (startClip == null || endClip == null)
        {
            SetInbetweenStatus("Select both a start clip and an end clip from the Library first.", "warning");
            return;
        }

        if (_window.SelectedAnimator == null || !_window.SelectedAnimator.isHuman)
        {
            SetInbetweenStatus("Select a humanoid Animator in the scene to sample start and end poses.", "warning");
            return;
        }

        var selectedModel = ResolvePreferredInbetweenModel();
        if (!ModelSupportsInbetween(selectedModel))
        {
            SetInbetweenStatus($"{selectedModel} does not support in-betweening in the current MotionGen workflow.", "warning");
            return;
        }

        if (_window.InstalledModels.Count > 0 && !_window.IsModelInstalled(selectedModel))
        {
            SetInbetweenStatus($"{selectedModel} must be installed before generating an in-between clip.", "warning");
            return;
        }

        var prompt = _inbetweenPromptField?.value?.Trim() ?? "";

        var fillDuration = Mathf.Max(0.1f, _inbetweenDurationField?.value ?? 0.75f);
        var variantCount = Mathf.Max(1, _inbetweenVariantsField?.value ?? 1);
        var seedText = _inbetweenSeedField?.value ?? "";

        if (!TryResolveSeed(seedText, out var useRandomSeed, out var baseSeed))
        {
            SetInbetweenStatus("Seed must be blank or a valid integer.", "warning");
            return;
        }

        var sampleFps = MotionGenEditorSettings.FixedGenerationFps;
        if (!MotionGenPoseSampler.TrySampleEndpointWindow(
                startClip,
                _window.SelectedAnimator,
                InbetweenAnchorFrameCount,
                sampleFps,
                useTail: true,
                out var startPose,
                out var startError))
        {
            SetInbetweenStatus(startError ?? "Failed to sample the start anchor window.", "error");
            return;
        }

        if (!MotionGenPoseSampler.TrySampleEndpointWindow(
                endClip,
                _window.SelectedAnimator,
                InbetweenAnchorFrameCount,
                sampleFps,
                useTail: false,
                out var endPose,
                out var endError))
        {
            SetInbetweenStatus(endError ?? "Failed to sample the end anchor window.", "error");
            return;
        }

        var generationName = BuildInbetweenGenerationName(
            startDisplayName ?? startItem?.displayName ?? startItem?.clipName ?? startClip.name,
            endDisplayName ?? endItem?.displayName ?? endItem?.clipName ?? endClip.name);
        var exportDirectory = _window.ResolveExportDirectory();
        var mirrorRootAssetPath = MotionGenWindow.NormalizeMirrorRootAssetPath(_window.Settings.defaultMirrorRootAssetPath);

        SetGeneratingInbetween(true);
        SetInbetweenStatus("Generating in-between variants...", "info");
        _window.Status = "Generating in-between variants...";

        try
        {
            using var client = new MotionClient(_window.Settings.serverHost, _window.Settings.serverPort);
            var reply = await client.InbetweenBatchAsync(
                prompt,
                MotionGenEditorSettings.FixedGenerationFps,
                fillDuration,
                variantCount,
                useRandomSeed,
                baseSeed,
                selectedModel,
                startPose,
                endPose);

            if (reply?.Items == null || reply.Items.Count == 0)
                throw new InvalidOperationException("Backend returned no in-between motions.");

            var startClipAssetPath = startItem != null
                ? MotionGenWindow.GetPreferredClipAssetPath(startItem) ?? startItem.clipAssetPath
                : AssetDatabase.GetAssetPath(startClip);
            var endClipAssetPath = endItem != null
                ? MotionGenWindow.GetPreferredClipAssetPath(endItem) ?? endItem.clipAssetPath
                : AssetDatabase.GetAssetPath(endClip);

            var transitionSession = SaveInbetweenBatch(
                generationName,
                exportDirectory,
                mirrorRootAssetPath,
                reply,
                useRandomSeed,
                baseSeed,
                startSession,
                startItem,
                endSession,
                endItem,
                startClipAssetPath,
                endClipAssetPath,
                prompt,
                fillDuration);

            if (!_window.TryCreateInbetweenConcatenationSession(
                    transitionSession,
                    preserveTransitionSourceReference: false,
                    out var session,
                    out var concatenateError))
            {
                throw new InvalidOperationException(concatenateError ?? "Unable to assemble the in-between result with its source clips.");
            }

            _window.DeleteTransientSessionAssets(transitionSession);

            _window.History.AddSession(session);
            _window.TryAutoAnalyseSessionQuality(session, persistHistory: true, out var qualityMessage);
            _window.ExpandAndSelectLatest(session);

            var generatedClip = MotionGenWindow.LoadPreferredClip(session.items.FirstOrDefault());
            if (_window.Settings.autoApplyOnGenerate && _window.SelectedAnimator != null && generatedClip != null)
                _window.ApplyGeneratedClip(generatedClip);

            _window.RefreshLibrary();
            _window.ShowClipInspector(session.id, session.items[0].id);
            MotionGenWindow.RevealAssetInProjectWindow(generatedClip);

            var statusMessage = MotionGenWindow.CombineStatusMessage(
                $"Generated {session.items.Count} in-between variant(s) with their source clips.",
                qualityMessage);
            SetInbetweenStatus(statusMessage, "success");
            _window.Status = statusMessage;
        }
        catch (RpcException ex)
        {
            SetInbetweenStatus($"In-between RPC failed: {ex.StatusCode}", "error");
            _window.Status = $"In-between RPC failed: {ex.StatusCode}";
            Debug.LogError($"[MotionGen] In-between RPC failed: {ex.StatusCode} - {ex.Status.Detail}");
        }
        catch (Exception ex)
        {
            SetInbetweenStatus("In-between generation failed.", "error");
            _window.Status = "In-between generation failed.";
            Debug.LogError($"[MotionGen] In-between generation failed: {ex}");
        }
        finally
        {
            SetGeneratingInbetween(false);
        }
    }

    private MotionGenGenerationSession SaveInbetweenBatch(
        string generationName,
        string exportDirectory,
        string mirrorRootAssetPath,
        BatchInbetweenReply reply,
        bool useRandomSeed,
        int baseSeed,
        MotionGenGenerationSession startSession,
        MotionGenGenerationItem startItem,
        MotionGenGenerationSession endSession,
        MotionGenGenerationItem endItem,
        string startClipAssetPath,
        string endClipAssetPath,
        string prompt,
        float fillDuration)
    {
        Directory.CreateDirectory(exportDirectory);

        var sessionId = $"{DateTime.UtcNow:yyyyMMdd_HHmmss_fff}_{Guid.NewGuid():N}".Substring(0, 24);
        var mirrorSessionAssetPath = MotionGenWindow.EnsureAssetFolder(
            $"{mirrorRootAssetPath}/{MotionGenWindow.BuildSessionFolderName(generationName, sessionId)}");

        var session = new MotionGenGenerationSession
        {
            id = sessionId,
            generationName = generationName,
            prompt = prompt,
            exportDirectory = exportDirectory,
            mirrorDirectoryAssetPath = mirrorSessionAssetPath,
            createdAtUtc = DateTime.UtcNow.ToString("O"),
            versionCount = reply.Items.Count,
            usedRandomSeed = useRandomSeed,
            baseSeed = baseSeed,
        };

        var pendingWrites = new List<(GenerateReply replyItem, string baseName, string externalPath, string mirrorBvhAssetPath)>();

        for (var index = 0; index < reply.Items.Count; index++)
        {
            var itemReply = reply.Items[index];
            if (itemReply?.Data == null || itemReply.Data.Length == 0)
                continue;

            if (itemReply.Format != MotionFormat.Bvh)
                throw new InvalidOperationException($"Unexpected format: {itemReply.Format}");

            var baseName = MotionGenWindow.BuildVersionBaseName(generationName, index);
            var externalPath = MotionGenWindow.GetUniqueExternalFilePath(Path.Combine(exportDirectory, $"{baseName}.bvh"));
            var mirrorBvhAssetPath = AssetDatabase.GenerateUniqueAssetPath($"{mirrorSessionAssetPath}/{baseName}.bvh");
            File.WriteAllBytes(externalPath, itemReply.Data.ToByteArray());
            File.WriteAllBytes(Path.GetFullPath(mirrorBvhAssetPath), itemReply.Data.ToByteArray());
            pendingWrites.Add((itemReply, baseName, externalPath, mirrorBvhAssetPath));
        }

        AssetDatabase.Refresh();

        foreach (var pending in pendingWrites)
        {
            if (!BvhToAnimConverter.TryConvertBvhAssetToAnim(pending.mirrorBvhAssetPath, out var clip, out var clipAssetPath))
                throw new InvalidOperationException($"BVH import failed for {pending.mirrorBvhAssetPath}.");

            var meta = MotionGenWindow.ParseMeta(pending.replyItem.Meta);
            session.items.Add(new MotionGenGenerationItem
            {
                id = Guid.NewGuid().ToString("N"),
                displayName = pending.baseName,
                clipName = clip != null ? clip.name : pending.baseName,
                externalBvhPath = pending.externalPath,
                mirroredBvhAssetPath = pending.mirrorBvhAssetPath,
                clipAssetPath = clipAssetPath,
                backendFilename = pending.replyItem.Filename,
                metaJson = pending.replyItem.Meta,
                resolvedSeed = meta != null && meta.resolved_seed != 0 ? meta.resolved_seed : meta?.seed ?? 0,
                isInbetweenResult = true,
                inbetweenStartSessionId = startSession?.id,
                inbetweenStartItemId = startItem?.id,
                inbetweenStartClipAssetPath = startClipAssetPath,
                inbetweenEndSessionId = endSession?.id,
                inbetweenEndItemId = endItem?.id,
                inbetweenEndClipAssetPath = endClipAssetPath,
                inbetweenPrompt = prompt,
                inbetweenFillDurationSeconds = fillDuration,
            });
        }

        return session;
    }

    private static string BuildInbetweenGenerationName(string startName, string endName)
    {
        var sanitizedStartName = MotionGenWindow.SanitizeFileName(startName);
        var sanitizedEndName = MotionGenWindow.SanitizeFileName(endName);
        return $"{sanitizedStartName}_to_{sanitizedEndName}_inbetween";
    }
}
#endif
