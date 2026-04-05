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

public class GenerationPanel
{
    private readonly MotionGenWindowV2 _window;
    private VisualElement _root;
    private VisualElement _simpleForm;
    private VisualElement _composeForm;
    private Button _modeSimpleBtn;
    private Button _modeComposeBtn;
    private bool _isComposeMode;

    // Simple form controls
    private TextField _promptField;
    private EnumField _modelField;
    private IntegerField _fpsField;
    private FloatField _durationField;
    private IntegerField _versionsField;
    private TextField _seedField;
    private TextField _exportPathField;
    private Toggle _autoApplyField;
    private TextField _nameField;
    private Button _generateBtn;
    private Label _statusLabel;

    public GenerationPanel(MotionGenWindowV2 window)
    {
        _window = window;
    }

    public void Bind(VisualElement container)
    {
        var tree = MotionGenWindowV2.LoadUxml("GenerationPanel");
        if (tree != null)
            tree.CloneTree(container);

        _root = container;
        _simpleForm = _root.Q("gen__simple-form");
        _composeForm = _root.Q("gen__compose-form");

        // Mode toggle
        _modeSimpleBtn = _root.Q<Button>("gen__mode-simple");
        _modeComposeBtn = _root.Q<Button>("gen__mode-compose");
        _modeSimpleBtn?.RegisterCallback<ClickEvent>(_ => SetMode(false));
        _modeComposeBtn?.RegisterCallback<ClickEvent>(_ => SetMode(true));

        // Simple form fields
        _promptField = _root.Q<TextField>("gen__prompt");
        _modelField = _root.Q<EnumField>("gen__model");
        _fpsField = _root.Q<IntegerField>("gen__fps");
        _durationField = _root.Q<FloatField>("gen__duration");
        _versionsField = _root.Q<IntegerField>("gen__versions");
        _seedField = _root.Q<TextField>("gen__seed");
        _exportPathField = _root.Q<TextField>("gen__export-path");
        _autoApplyField = _root.Q<Toggle>("gen__auto-apply");
        _nameField = _root.Q<TextField>("gen__name");
        _generateBtn = _root.Q<Button>("gen__generate-btn");
        _statusLabel = _root.Q<Label>("gen__status");

        // Initialize model enum field
        _modelField?.Init(_window.Settings.model);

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

        SetMode(false);
    }

    private void LoadFromSettings()
    {
        var s = _window.Settings;
        if (s == null) return;

        if (_promptField != null) _promptField.value = s.prompt ?? "";
        if (_fpsField != null) _fpsField.value = s.fps;
        if (_durationField != null) _durationField.value = s.durationSeconds;
        if (_versionsField != null) _versionsField.value = s.versionCount;
        if (_seedField != null) _seedField.value = s.seedText ?? "";
        if (_exportPathField != null) _exportPathField.value = s.defaultExportDirectory ?? "";
        if (_autoApplyField != null) _autoApplyField.value = s.autoApplyOnGenerate;
        if (_nameField != null) _nameField.value = s.generationName ?? "";
    }

    private void SaveToSettings()
    {
        var s = _window.Settings;
        if (s == null) return;

        s.prompt = _promptField?.value ?? s.prompt;
        if (_modelField?.value is MotionModel m) s.model = m;
        s.fps = Mathf.Max(1, _fpsField?.value ?? s.fps);
        s.durationSeconds = Mathf.Max(0.1f, _durationField?.value ?? s.durationSeconds);
        s.versionCount = Mathf.Max(1, _versionsField?.value ?? s.versionCount);
        s.seedText = _seedField?.value ?? s.seedText;
        if (!string.IsNullOrWhiteSpace(_exportPathField?.value))
            s.defaultExportDirectory = _exportPathField.value;
        s.autoApplyOnGenerate = _autoApplyField?.value ?? s.autoApplyOnGenerate;
        s.generationName = _nameField?.value ?? s.generationName;
    }

    private void SetMode(bool compose)
    {
        _isComposeMode = compose;

        _modeSimpleBtn?.RemoveFromClassList("mg-generation__mode-btn--active");
        _modeComposeBtn?.RemoveFromClassList("mg-generation__mode-btn--active");

        if (compose)
        {
            _modeComposeBtn?.AddToClassList("mg-generation__mode-btn--active");
            _simpleForm?.AddToClassList("mg-hidden");
            _composeForm?.RemoveFromClassList("mg-hidden");

            // Embed composition panel inside the compose-form container
            if (_composeForm != null)
            {
                _composeForm.Clear();
                _window.BindCompositionInline(_composeForm);
            }
        }
        else
        {
            _modeSimpleBtn?.AddToClassList("mg-generation__mode-btn--active");
            _simpleForm?.RemoveFromClassList("mg-hidden");
            _composeForm?.AddToClassList("mg-hidden");
        }
    }

    private void SetStatus(string message, string type = "info")
    {
        if (_statusLabel == null) return;
        _statusLabel.text = message ?? "";
        _statusLabel.RemoveFromClassList("mg-hidden");
        _statusLabel.RemoveFromClassList("mg-status--info");
        _statusLabel.RemoveFromClassList("mg-status--error");
        _statusLabel.RemoveFromClassList("mg-status--success");
        _statusLabel.AddToClassList($"mg-status--{type}");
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

        if (!TryResolveSeed(s.seedText, out var useRandomSeed, out var baseSeed))
        {
            SetStatus("Seed must be blank or a valid integer.", "warning");
            return;
        }

        var generationName = _window.ResolveGenerationName();
        var exportDirectory = _window.ResolveExportDirectory();
        var mirrorRootAssetPath = MotionGenWindowV2.NormalizeMirrorRootAssetPath(s.defaultMirrorRootAssetPath);

        s.EnsureDefaults();
        s.Save();
        SetGenerating(true);
        SetStatus("Sending batch request...", "info");
        _window.Status = "Generating...";

        try
        {
            using var client = new MotionClient(s.serverHost, s.serverPort);
            var reply = await client.GenerateBatchAsync(
                s.prompt, s.fps, s.durationSeconds, s.versionCount, useRandomSeed, baseSeed, s.model);

            if (reply == null || reply.Items == null || reply.Items.Count == 0)
                throw new InvalidOperationException("Backend returned no generated motions.");

            var session = SaveGenerationBatch(generationName, exportDirectory, mirrorRootAssetPath, reply, useRandomSeed, baseSeed);
            _window.History.AddSession(session);
            _window.ExpandAndSelectLatest(session);

            var autoApplyClip = MotionGenWindowV2.LoadPreferredClip(session.items.FirstOrDefault());
            if (s.autoApplyOnGenerate && _window.SelectedAnimator != null && autoApplyClip != null)
                _window.ApplyGeneratedClip(autoApplyClip);

            _window.RefreshLibrary();
            _window.ShowClipInspector(session.id, session.items[0].id);
            SetStatus($"Generated {session.items.Count} {MotionGenWindowV2.GetMotionModelDisplayName(s.model)} motion(s).", "success");
            _window.Status = $"Generated {session.items.Count} motion(s).";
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
        var mirrorSessionAssetPath = MotionGenWindowV2.EnsureAssetFolder(
            $"{mirrorRootAssetPath}/{MotionGenWindowV2.SanitizeFileName(generationName)}_{sessionId}");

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

            var baseName = MotionGenWindowV2.BuildVersionBaseName(generationName, i);
            var externalPath = MotionGenWindowV2.GetUniqueExternalFilePath(Path.Combine(exportDirectory, $"{baseName}.bvh"));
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

            var meta = MotionGenWindowV2.ParseMeta(pending.replyItem.Meta);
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
}
#endif
