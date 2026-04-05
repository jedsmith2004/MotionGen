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

public class EditToolPanel
{
    private readonly MotionGenWindowV2 _window;
    private VisualElement _root;
    private EnumField _modelField;
    private TextField _promptField;
    private IntegerField _versionsField;
    private TextField _seedField;
    private VisualElement _rangesContainer;
    private Button _generateBtn;
    private Label _statusLabel;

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

    public EditToolPanel(MotionGenWindowV2 window)
    {
        _window = window;
    }

    public void Bind(VisualElement container)
    {
        container.Clear();
        var tree = MotionGenWindowV2.LoadUxml("EditToolPanel");
        if (tree != null)
            tree.CloneTree(container);

        _root = container;

        _modelField = _root.Q<EnumField>("edit__model");
        _promptField = _root.Q<TextField>("edit__prompt");
        _versionsField = _root.Q<IntegerField>("edit__versions");
        _seedField = _root.Q<TextField>("edit__seed");
        _rangesContainer = _root.Q("edit__ranges-container");
        _generateBtn = _root.Q<Button>("edit__generate-btn");
        _statusLabel = _root.Q<Label>("edit__status");

        _modelField?.Init(_editModel);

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
        var clip = MotionGenWindowV2.LoadSourceClip(item);
        var length = clip != null ? MotionGenWindowV2.GetClipLength(clip) : 2f;
        _editRangeDrafts.Add(new EditRangeDraft { startSeconds = 0f, endSeconds = length });
    }

    private void AddWindow()
    {
        var item = _window.GetSelectedHistoryItem();
        var clip = MotionGenWindowV2.LoadSourceClip(item);
        var length = clip != null ? MotionGenWindowV2.GetClipLength(clip) : 2f;
        _editRangeDrafts.Add(new EditRangeDraft { startSeconds = 0f, endSeconds = Mathf.Min(0.5f, length) });
        RebuildRangeRows();
    }

    private void SetFullClip()
    {
        var item = _window.GetSelectedHistoryItem();
        var clip = MotionGenWindowV2.LoadSourceClip(item);
        var length = clip != null ? MotionGenWindowV2.GetClipLength(clip) : 2f;
        _editRangeDrafts.Clear();
        _editRangeDrafts.Add(new EditRangeDraft { startSeconds = 0f, endSeconds = length });
        RebuildRangeRows();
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
        _statusLabel.text = msg;
        _statusLabel.RemoveFromClassList("mg-hidden");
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
        var sourceClip = MotionGenWindowV2.LoadSourceClip(item);
        if (item == null || sourceClip == null) return;

        var animator = _window.SelectedAnimator;
        if (animator == null || !animator.isHuman)
        {
            SetStatus("Select a humanoid Animator in the scene first.", "warning");
            return;
        }

        // Read fields
        if (_modelField?.value is MotionModel m) _editModel = m;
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
        var mirrorRootAssetPath = MotionGenWindowV2.NormalizeMirrorRootAssetPath(_window.Settings.defaultMirrorRootAssetPath);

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
                reply, useRandomSeed, baseSeed, sourceSession, item, _editPrompt, editRanges);

            _window.History.AddSession(session);
            _window.ExpandAndSelectLatest(session);
            _window.RefreshLibrary();
            _window.ShowClipInspector(session.id, session.items[0].id);

            SetStatus($"Generated {session.items.Count} edited variant(s).", "success");
            _window.Status = $"Generated {session.items.Count} edited variant(s).";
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
        var maxTime = MotionGenWindowV2.GetClipLength(sourceClip);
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
        sequence = null;
        error = null;

        if (animator == null || !animator.isHuman)
        {
            error = "A selected humanoid Animator is required to sample source joints.";
            return false;
        }

        var joints = ResolveEditJointTransforms(animator, out error);
        if (joints == null) return false;

        var fps = Mathf.Max(1, sampleFps);
        var frameCount = Mathf.Max(4, Mathf.CeilToInt(MotionGenWindowV2.GetClipLength(sourceClip) * fps) + 1);
        var positions = new List<float>(frameCount * joints.Length * 3);

        var go = animator.gameObject;
        AnimationMode.StartAnimationMode();
        try
        {
            for (var frame = 0; frame < frameCount; frame++)
            {
                var time = Mathf.Min(MotionGenWindowV2.GetClipLength(sourceClip), frame / (float)fps);
                AnimationMode.SampleAnimationClip(go, sourceClip, time);

                foreach (var t in joints)
                {
                    if (t == null)
                    {
                        error = "Missing humanoid transform while sampling source motion.";
                        return false;
                    }
                    var p = t.position;
                    positions.Add(p.x);
                    positions.Add(p.y);
                    positions.Add(p.z);
                }
            }
        }
        finally
        {
            AnimationMode.StopAnimationMode();
            animator.Rebind();
            animator.Update(0f);
        }

        sequence = new MotionJointSequence { Fps = fps, FrameCount = frameCount, JointCount = joints.Length };
        sequence.JointPositions.Add(positions);
        return true;
    }

    private static Transform[] ResolveEditJointTransforms(Animator animator, out string error)
    {
        error = null;
        var required = new[]
        {
            HumanBodyBones.Hips, HumanBodyBones.LeftUpperLeg, HumanBodyBones.RightUpperLeg,
            HumanBodyBones.Spine, HumanBodyBones.LeftLowerLeg, HumanBodyBones.RightLowerLeg,
            HumanBodyBones.Chest, HumanBodyBones.LeftFoot, HumanBodyBones.RightFoot,
            HumanBodyBones.UpperChest, HumanBodyBones.LeftToes, HumanBodyBones.RightToes,
            HumanBodyBones.Neck, HumanBodyBones.LeftShoulder, HumanBodyBones.RightShoulder,
            HumanBodyBones.Head, HumanBodyBones.LeftUpperArm, HumanBodyBones.RightUpperArm,
            HumanBodyBones.LeftLowerArm, HumanBodyBones.RightLowerArm,
            HumanBodyBones.LeftHand, HumanBodyBones.RightHand
        };

        var transforms = new Transform[required.Length];
        for (var i = 0; i < required.Length; i++)
        {
            var bone = required[i];
            var t = animator.GetBoneTransform(bone);
            if (t == null && bone == HumanBodyBones.UpperChest)
                t = animator.GetBoneTransform(HumanBodyBones.Chest);
            if (t == null) { error = $"Selected humanoid is missing bone mapping for {bone}."; return null; }
            transforms[i] = t;
        }
        return transforms;
    }

    private MotionGenGenerationSession SaveEditedBatch(string generationName, string exportDirectory,
        string mirrorRootAssetPath, BatchEditReply reply, bool useRandomSeed, int baseSeed,
        MotionGenGenerationSession sourceSession, MotionGenGenerationItem sourceItem,
        string editPrompt, List<EditRange> editRanges)
    {
        Directory.CreateDirectory(exportDirectory);

        var sessionId = $"{DateTime.UtcNow:yyyyMMdd_HHmmss_fff}_{Guid.NewGuid():N}".Substring(0, 24);
        var mirrorSessionAssetPath = MotionGenWindowV2.EnsureAssetFolder(
            $"{mirrorRootAssetPath}/{MotionGenWindowV2.SanitizeFileName(generationName)}_{sessionId}");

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

            var baseName = MotionGenWindowV2.BuildVersionBaseName(generationName, i);
            var externalPath = MotionGenWindowV2.GetUniqueExternalFilePath(Path.Combine(exportDirectory, $"{baseName}.bvh"));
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

            var meta = MotionGenWindowV2.ParseMeta(p.replyItem.Meta);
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
}
#endif
