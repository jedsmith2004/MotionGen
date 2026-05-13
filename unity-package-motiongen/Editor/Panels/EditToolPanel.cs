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


public class EditToolPanel
{
    private readonly MotionGenWindow _window;
    private VisualElement _root;
    private VisualElement _form;
    private VisualElement _unavailable;
    private Label _unavailableMsg;
    private VisualElement _installBtns;
    private VisualElement _modelContainer;
    private PopupField<MotionModel> _modelPopup;
    private TextField _promptField;
    private IntegerField _versionsField;
    private TextField _seedField;
    private VisualElement _rangesContainer;
    private Button _generateBtn;
    private Label _statusLabel;

    private static readonly MotionModel[] EditCapableModels = { MotionModel.Momask, MotionModel.Mdm };

    private MotionModel _editModel = MotionModel.Mdm;
    private string _editPrompt = "";
    private int _editVersionCount = 1;
    private string _editSeedText = "";
    private readonly List<EditRangeDraft> _editRangeDrafts = new List<EditRangeDraft>();

    private sealed class EditRangeDraft
    {
        public float startSeconds;
        public float endSeconds;
    }

    public EditToolPanel(MotionGenWindow window)
    {
        _window = window;
    }

    public void Bind(VisualElement container)
    {
        container.Clear();
        var tree = MotionGenWindow.LoadUxml("EditToolPanel");
        if (tree != null)
            tree.CloneTree(container);

        _root = container;

        _form = _root.Q("edit__form");
        _unavailable = _root.Q("edit__unavailable");
        _unavailableMsg = _root.Q<Label>("edit__unavailable-msg");
        _installBtns = _root.Q("edit__install-btns");

        _modelContainer = _root.Q("edit__model-container");
        _promptField = _root.Q<TextField>("edit__prompt");
        _versionsField = _root.Q<IntegerField>("edit__versions");
        _seedField = _root.Q<TextField>("edit__seed");
        _rangesContainer = _root.Q("edit__ranges-container");
        _generateBtn = _root.Q<Button>("edit__generate-btn");
        _statusLabel = _root.Q<Label>("edit__status");

        RebuildModelPopup();
        _window.InstalledModelsChanged += RebuildModelPopup;

        _root.Q<Button>("edit__add-window-btn")?.RegisterCallback<ClickEvent>(_ => AddWindow());
        _root.Q<Button>("edit__full-clip-btn")?.RegisterCallback<ClickEvent>(_ => SetFullClip());
        _generateBtn?.RegisterCallback<ClickEvent>(evt => { var __ = GenerateEditedAsync(); });

        EnsureDefaultRanges();
        RebuildRangeRows();
    }

    private void EnsureDefaultRanges()
    {
        if (_editRangeDrafts.Count > 0) return;
        var item = _window.GetSelectedHistoryItem();
        var clip = MotionGenWindow.LoadSourceClip(item);
        var length = clip != null ? MotionGenWindow.GetClipLength(clip) : 2f;
        _editRangeDrafts.Add(new EditRangeDraft { startSeconds = 0f, endSeconds = length });
    }

    private void AddWindow()
    {
        var item = _window.GetSelectedHistoryItem();
        var clip = MotionGenWindow.LoadSourceClip(item);
        var length = clip != null ? MotionGenWindow.GetClipLength(clip) : 2f;
        _editRangeDrafts.Add(new EditRangeDraft { startSeconds = 0f, endSeconds = Mathf.Min(0.5f, length) });
        RebuildRangeRows();
    }

    private void SetFullClip()
    {
        var item = _window.GetSelectedHistoryItem();
        var clip = MotionGenWindow.LoadSourceClip(item);
        var length = clip != null ? MotionGenWindow.GetClipLength(clip) : 2f;
        _editRangeDrafts.Clear();
        _editRangeDrafts.Add(new EditRangeDraft { startSeconds = 0f, endSeconds = length });
        RebuildRangeRows();
    }

    private void RebuildModelPopup()
    {
        if (_modelContainer == null) return;
        _modelContainer.Clear();

        var installed = _window.InstalledModels;
        var choices = new List<MotionModel>();
        foreach (var m in EditCapableModels)
        {
            if (installed.Count == 0 || installed.Contains(m))
                choices.Add(m);
        }

        // If no edit-capable model is available, show unavailable state
        if (installed.Count > 0 && choices.Count == 0)
        {
            _form?.AddToClassList("mg-hidden");
            _unavailable?.RemoveFromClassList("mg-hidden");
            if (_unavailableMsg != null)
                _unavailableMsg.text = "Motion editing requires MoMask or MDM. Install at least one to use this tool.";

            if (_installBtns != null)
            {
                _installBtns.Clear();
                foreach (var m in EditCapableModels)
                {
                    if (installed.Contains(m)) continue;
                    var modelId = m;
                    var btn = new Button(() => _window.ShowSettingsAndInstall(modelId));
                    btn.text = $"Install {MotionGenWindow.GetMotionModelDisplayName(m)}";
                    btn.AddToClassList("mg-btn-primary");
                    btn.style.height = 24;
                    _installBtns.Add(btn);
                }
            }
            return;
        }

        // At least one edit-capable model is available (or status not yet queried)
        _form?.RemoveFromClassList("mg-hidden");
        _unavailable?.AddToClassList("mg-hidden");

        if (choices.Count == 0)
            choices.Add(MotionModel.Mdm);

        if (!choices.Contains(_editModel))
            _editModel = choices[0];

        _modelPopup = new PopupField<MotionModel>(
            "Edit Model", choices, _editModel,
            m => MotionGenWindow.GetMotionModelDisplayName(m),
            m => MotionGenWindow.GetMotionModelDisplayName(m));

        _modelContainer.Add(_modelPopup);
    }

    private void RebuildRangeRows()
    {
        if (_rangesContainer == null) return;
        _rangesContainer.Clear();

        for (var i = 0; i < _editRangeDrafts.Count; i++)
        {
            var index = i;
            var draft = _editRangeDrafts[i];

            var row = new VisualElement();
            row.AddToClassList("mg-row");
            row.style.marginBottom = 2;

            var startField = new FloatField($"Start {i + 1}") { value = draft.startSeconds };
            startField.style.flexGrow = 1;
            startField.RegisterValueChangedCallback(evt => draft.startSeconds = Mathf.Max(0f, evt.newValue));
            row.Add(startField);

            var endField = new FloatField("End") { value = draft.endSeconds };
            endField.style.flexGrow = 1;
            endField.RegisterValueChangedCallback(evt => draft.endSeconds = Mathf.Max(draft.startSeconds, evt.newValue));
            row.Add(endField);

            var removeBtn = new Button(() =>
            {
                _editRangeDrafts.RemoveAt(index);
                RebuildRangeRows();
            }) { text = "✕" };
            removeBtn.style.width = 24;
            row.Add(removeBtn);

            _rangesContainer.Add(row);
        }
    }

    private void SetStatus(string msg, string type = "info")
    {
        if (_statusLabel == null) return;
        _statusLabel.text = msg ?? "";
        _statusLabel.RemoveFromClassList("mg-hidden");
        _statusLabel.RemoveFromClassList("mg-status--info");
        _statusLabel.RemoveFromClassList("mg-status--warning");
        _statusLabel.RemoveFromClassList("mg-status--error");
        _statusLabel.RemoveFromClassList("mg-status--success");
        _statusLabel.AddToClassList($"mg-status--{type}");
    }

    private void SetGenerating(bool generating)
    {
        _window.IsGenerating = generating;
        if (_generateBtn != null)
        {
            _generateBtn.text = generating ? "Editing..." : "Generate Edited Variants";
            _generateBtn.SetEnabled(!generating);
        }
    }

    private async Task GenerateEditedAsync()
    {
        var item = _window.GetSelectedHistoryItem();
        var sourceClip = MotionGenWindow.LoadSourceClip(item);
        if (item == null || sourceClip == null) return;

        var animator = _window.SelectedAnimator;
        if (animator == null || !animator.isHuman)
        {
            SetStatus("Select a humanoid Animator in the scene first.", "warning");
            return;
        }

        // Read fields
        if (_modelPopup != null) _editModel = _modelPopup.value;
        _editPrompt = _promptField?.value ?? "";
        _editVersionCount = Mathf.Max(1, _versionsField?.value ?? 1);
        _editSeedText = _seedField?.value ?? "";

        if (string.IsNullOrWhiteSpace(_editPrompt))
        {
            SetStatus("Enter an edit prompt.", "warning");
            return;
        }

        if (!GenerationPanel.TryResolveSeed(_editSeedText, out var useRandomSeed, out var baseSeed))
        {
            SetStatus("Seed must be blank or a valid integer.", "warning");
            return;
        }

        var editRanges = BuildEditRanges(sourceClip);
        if (editRanges.Count == 0)
        {
            SetStatus("Add at least one non-empty edit window.", "warning");
            return;
        }

        if (!TryBuildSourceMotionJointSequence(sourceClip, _window.Settings.fps, animator, out var sourceMotion, out var sourceError))
        {
            SetStatus(sourceError ?? "Failed to build source motion.", "error");
            return;
        }

        var sourceSession = _window.GetSelectedSession();
        var generationName = $"{item.displayName}_edit";
        var exportDirectory = _window.ResolveExportDirectory();
        var mirrorRootAssetPath = MotionGenWindow.NormalizeMirrorRootAssetPath(_window.Settings.defaultMirrorRootAssetPath);

        SetGenerating(true);
        SetStatus("Sending edit batch request...", "info");
        _window.Status = "Editing...";

        try
        {
            using var client = new MotionClient(_window.Settings.serverHost, _window.Settings.serverPort);
            var reply = await client.EditBatchAsync(
                _editPrompt,
                _window.Settings.fps,
                _editVersionCount,
                useRandomSeed,
                baseSeed,
                _editModel,
                sourceMotion,
                editRanges);

            if (reply == null || reply.Items == null || reply.Items.Count == 0)
                throw new InvalidOperationException("Backend returned no edited motions.");

            var session = SaveEditedBatch(generationName, exportDirectory, mirrorRootAssetPath,
                reply, useRandomSeed, baseSeed, sourceSession, item, sourceClip, _editPrompt, editRanges);

            _window.History.AddSession(session);
            _window.TryAutoAnalyseSessionQuality(session, persistHistory: true, out var qualityMessage);
            _window.ExpandAndSelectLatest(session);

            var autoApplyClip = MotionGenWindow.LoadPreferredClip(session.items.FirstOrDefault());
            if (_window.Settings.autoApplyOnGenerate && _window.SelectedAnimator != null && autoApplyClip != null)
                _window.ApplyGeneratedClip(autoApplyClip);

            _window.RefreshLibrary();
            _window.ShowClipInspector(session.id, session.items[0].id);

            var statusMessage = MotionGenWindow.CombineStatusMessage(
                $"Generated {session.items.Count} edited variant(s).",
                qualityMessage);
            SetStatus(statusMessage, "success");
            _window.Status = statusMessage;
        }
        catch (RpcException ex)
        {
            SetStatus($"Edit RPC failed: {ex.StatusCode}", "error");
            _window.Status = $"Edit RPC failed: {ex.StatusCode}";
            Debug.LogError($"[MotionGen] Edit batch RPC failed: {ex.StatusCode} - {ex.Status.Detail}");
        }
        catch (Exception ex)
        {
            SetStatus("Edit failed.", "error");
            _window.Status = "Edit failed.";
            Debug.LogError($"[MotionGen] Edit batch failed: {ex}");
        }
        finally
        {
            SetGenerating(false);
        }
    }

    private List<EditRange> BuildEditRanges(AnimationClip sourceClip)
    {
        var maxTime = MotionGenWindow.GetClipLength(sourceClip);
        var result = new List<EditRange>();
        foreach (var draft in _editRangeDrafts)
        {
            if (draft == null) continue;
            var start = Mathf.Clamp(draft.startSeconds, 0f, maxTime);
            var end = Mathf.Clamp(draft.endSeconds, start, maxTime);
            if (end <= start) continue;
            result.Add(new EditRange { StartSeconds = start, EndSeconds = end });
        }
        return result;
    }

    private static bool TryBuildSourceMotionJointSequence(AnimationClip sourceClip, int sampleFps, Animator animator,
        out MotionJointSequence sequence, out string error)
    {
        return MotionGenPoseSampler.TrySampleClipSequence(sourceClip, sampleFps, animator, out sequence, out error);
    }

    private MotionGenGenerationSession SaveEditedBatch(string generationName, string exportDirectory,
        string mirrorRootAssetPath, BatchEditReply reply, bool useRandomSeed, int baseSeed,
        MotionGenGenerationSession sourceSession, MotionGenGenerationItem sourceItem,
        AnimationClip sourceClip, string editPrompt, List<EditRange> editRanges)
    {
        Directory.CreateDirectory(exportDirectory);

        var sessionId = $"{DateTime.UtcNow:yyyyMMdd_HHmmss_fff}_{Guid.NewGuid():N}".Substring(0, 24);
        var mirrorSessionAssetPath = MotionGenWindow.EnsureAssetFolder(
            $"{mirrorRootAssetPath}/{MotionGenWindow.BuildSessionFolderName(generationName, sessionId)}");

        var session = new MotionGenGenerationSession
        {
            id = sessionId,
            generationName = generationName,
            prompt = editPrompt,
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
                throw new InvalidOperationException($"Unexpected format: {itemReply.Format}");

            var baseName = MotionGenWindow.BuildVersionBaseName(generationName, i);
            var externalPath = MotionGenWindow.GetUniqueExternalFilePath(Path.Combine(exportDirectory, $"{baseName}.bvh"));
            var mirrorBvhAssetPath = AssetDatabase.GenerateUniqueAssetPath($"{mirrorSessionAssetPath}/{baseName}.bvh");

            File.WriteAllBytes(externalPath, itemReply.Data.ToByteArray());
            File.WriteAllBytes(Path.GetFullPath(mirrorBvhAssetPath), itemReply.Data.ToByteArray());
            pendingWrites.Add((itemReply, baseName, externalPath, mirrorBvhAssetPath));
        }

        AssetDatabase.Refresh();

        foreach (var p in pendingWrites)
        {
            if (!BvhToAnimConverter.TryConvertBvhAssetToAnim(p.mirrorBvhAssetPath, out var clip, out var clipAssetPath))
                throw new InvalidOperationException($"BVH import failed for {p.mirrorBvhAssetPath}.");

            var meta = MotionGenWindow.ParseMeta(p.replyItem.Meta);
            var windowOffset = meta?.window_start_seconds ?? 0f;
            TransferOriginalMotion(sourceClip, clip, editRanges, windowOffset);
            session.items.Add(new MotionGenGenerationItem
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
                isEditResult = true,
                sourceSessionId = sourceSession?.id,
                sourceItemId = sourceItem?.id,
                sourceClipAssetPath = sourceItem?.clipAssetPath,
                editPrompt = editPrompt,
                editRanges = editRanges
                    .Select(r => new MotionGenEditRangeRecord { startSeconds = r.StartSeconds, endSeconds = r.EndSeconds })
                    .ToList()
            });
        }

        return session;
    }

    private const int BlendFrames = 4;

    private static readonly System.Collections.Generic.HashSet<string> RootCurveProps = new()
    {
        "RootT.x", "RootT.y", "RootT.z",
        "RootQ.x", "RootQ.y", "RootQ.z", "RootQ.w"
    };

    private static void TransferOriginalMotion(AnimationClip sourceClip, AnimationClip editedClip,
        List<EditRange> editRanges, float windowStartSeconds)
    {
        if (sourceClip == null || editedClip == null || editRanges == null || editRanges.Count == 0)
            return;

        var editFps = Mathf.Max(1f, editedClip.frameRate);
        var editLength = Mathf.Max(0.001f, editedClip.length);
        var sourceLength = Mathf.Max(0.001f, sourceClip.length);

        // The output clip must cover the full source duration.
        var targetFps = editFps;
        var targetLength = sourceLength;
        var frameCount = Mathf.Max(2, Mathf.RoundToInt(targetLength * targetFps) + 1);

        // Merge ALL curves from the source clip so unedited regions retain the exact original pose.
        var srcBindings = AnimationUtility.GetCurveBindings(sourceClip);
        foreach (var binding in srcBindings)
        {
            var srcCurve = AnimationUtility.GetEditorCurve(sourceClip, binding);
            if (srcCurve == null)
                continue;

            // Root curves (RootT, RootQ) always come from the source – the model reconstructs
            // root by integrating velocity from the origin so its root trajectory is in a
            // completely different coordinate space.  Keeping the source root ensures the
            // character stays on its original path; only body-pose (muscle) curves are blended.
            if (RootCurveProps.Contains(binding.propertyName))
            {
                AnimationUtility.SetEditorCurve(editedClip, binding, srcCurve);
                continue;
            }

            var editCurve = AnimationUtility.GetEditorCurve(editedClip, binding);

            var mergedCurve = new AnimationCurve();
            for (var frame = 0; frame < frameCount; frame++)
            {
                var time = Mathf.Min(targetLength, frame / targetFps);
                var srcVal = srcCurve.Evaluate(Mathf.Min(sourceLength, time));

                // The edited clip covers [windowStartSeconds .. windowStartSeconds + editLength]
                // in the source timeline. Map source time into the edited clip's local time.
                var editLocalTime = time - windowStartSeconds;
                float val;
                if (editCurve != null && editLocalTime >= 0f && editLocalTime <= editLength)
                {
                    var editVal = editCurve.Evaluate(editLocalTime);
                    var editWeight = ComputeEditWeight(time, editRanges, targetLength, targetFps);
                    val = Mathf.Lerp(srcVal, editVal, editWeight);
                }
                else
                {
                    val = srcVal;
                }

                mergedCurve.AddKey(new Keyframe(time, val));
            }

            AnimationUtility.SetEditorCurve(editedClip, binding, mergedCurve);
        }

        // Remove any curves present in the edited clip but not in the source (model artifacts).
        var editBindings = AnimationUtility.GetCurveBindings(editedClip);
        var srcBindingSet = new System.Collections.Generic.HashSet<EditorCurveBinding>(srcBindings);
        foreach (var binding in editBindings)
        {
            if (!srcBindingSet.Contains(binding))
                AnimationUtility.SetEditorCurve(editedClip, binding, null);
        }

        editedClip.EnsureQuaternionContinuity();
        EditorUtility.SetDirty(editedClip);
    }

    private static float ComputeEditWeight(float time, List<EditRange> editRanges, float clipLength, float fps)
    {
        var blendDuration = BlendFrames / fps;

        foreach (var range in editRanges)
        {
            var start = range.StartSeconds;
            var end = Mathf.Min(range.EndSeconds, clipLength);
            if (end <= start)
                continue;

            if (time >= start && time <= end)
            {
                var distFromStart = time - start;
                var distFromEnd = end - time;

                if (distFromStart < blendDuration && start > 0f)
                    return Mathf.Clamp01(distFromStart / blendDuration);
                if (distFromEnd < blendDuration && end < clipLength)
                    return Mathf.Clamp01(distFromEnd / blendDuration);

                return 1f;
            }
        }

        return 0f;
    }
}
#endif
