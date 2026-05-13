#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Motion;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using MotionGen;
namespace MotionGen.Editor;


public class LibraryPanel
{
    private readonly MotionGenWindow _window;
    private VisualElement _root;
    private ScrollView _listView;
    private TextField _searchField;
    private VisualElement _statusDot;
    private Button _reanalyseBtn;
    private readonly HashSet<string> _expandedSessionIds = new HashSet<string>();

    public LibraryPanel(MotionGenWindow window)
    {
        _window = window;
    }

    public void Bind(VisualElement container)
    {
        container.Clear();
        var tree = MotionGenWindow.LoadUxml("LibraryPanel");
        if (tree != null)
            tree.CloneTree(container);

        _root = container;
        _listView = _root.Q<ScrollView>("library__list");
        _searchField = _root.Q<TextField>("library__search");
        _statusDot = _root.Q("library__status-dot");
        _reanalyseBtn = _root.Q<Button>("library__reanalyse-btn");

        _searchField?.RegisterValueChangedCallback(_ => Refresh());
        _root.Q<Button>("library__new-generation-btn")?.RegisterCallback<ClickEvent>(_ => _window.ShowGenerationHub());
        _reanalyseBtn?.RegisterCallback<ClickEvent>(_ => ReanalyseSelectedSession());
        _window.InstalledModelsChanged -= UpdateAnalysisActionState;
        _window.InstalledModelsChanged += UpdateAnalysisActionState;

        Refresh();
    }

    public void Refresh()
    {
        if (_listView == null) return;
        _listView.Clear();

        var history = _window.History;
        if (history == null || history.sessions.Count == 0)
        {
            var empty = new Label("No generations yet. Click '+ New Generation' to start.");
            empty.AddToClassList("mg-status");
            empty.AddToClassList("mg-status--info");
            empty.style.marginTop = 16;
            empty.style.marginLeft = 8;
            empty.style.marginRight = 8;
            _listView.Add(empty);
            UpdateAnalysisActionState();
            return;
        }

        var filter = _searchField?.value?.Trim() ?? string.Empty;

        foreach (var session in history.sessions)
        {
            if (session == null) continue;

            var matchingItems = session.items
                .Where(item => item != null && MatchesFilter(session, item, filter))
                .ToList();

            if (matchingItems.Count == 0 && !string.IsNullOrEmpty(filter))
                continue;

            var itemsToShow = matchingItems.Count > 0 ? matchingItems : session.items.Where(i => i != null).ToList();

            // Session header
            var header = CreateSessionHeader(session, itemsToShow.Count);
            _listView.Add(header);

            // Items (shown if expanded)
            var isExpanded = _expandedSessionIds.Contains(session.id);
            if (isExpanded)
            {
                foreach (var item in itemsToShow)
                {
                    var row = CreateClipRow(session, item);
                    _listView.Add(row);
                }
            }
        }

        UpdateAnalysisActionState();
    }

    public void ExpandSession(string sessionId)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
            return;

        _expandedSessionIds.Add(sessionId);
    }

    private VisualElement CreateSessionHeader(MotionGenGenerationSession session, int visibleCount)
    {
        var isExpanded = _expandedSessionIds.Contains(session.id);

        var header = new VisualElement();
        header.AddToClassList("mg-session-header");

        var foldout = new Label(isExpanded ? "▾" : "▸");
        foldout.AddToClassList("mg-session-header__foldout");
        header.Add(foldout);

        var name = new Label(session.generationName ?? "Unnamed");
        name.AddToClassList("mg-session-header__name");
        header.Add(name);

        var ts = new Label(MotionGenWindow.TryFormatTimestamp(session.createdAtUtc));
        ts.AddToClassList("mg-session-header__timestamp");
        header.Add(ts);

        var badge = new Label(visibleCount.ToString());
        badge.AddToClassList("mg-session-header__badge");
        if (session.isCompositionSession)
        {
            badge.text = $"⚡ {visibleCount}";
            badge.tooltip = "Composition session";
        }
        header.Add(badge);

        header.RegisterCallback<ClickEvent>(_ =>
        {
            if (_expandedSessionIds.Contains(session.id))
                _expandedSessionIds.Remove(session.id);
            else
                _expandedSessionIds.Add(session.id);
            Refresh();
        });

        header.RegisterCallback<ContextualMenuPopulateEvent>(evt =>
        {
            evt.menu.AppendAction("Delete Batch", _ => DeleteSession(session));
        });

        return header;
    }

    private VisualElement CreateClipRow(MotionGenGenerationSession session, MotionGenGenerationItem item)
    {
        var isSelected = session.id == _window.SelectedSessionId && item.id == _window.SelectedGenerationItemId;

        var row = new VisualElement();
        row.AddToClassList("mg-clip-row");
        if (isSelected)
            row.AddToClassList("mg-clip-row--selected");

        var qualityBadgeText = MotionGenWindow.BuildQualityBadgeText(item.qualityReport);
        var qualityTooltip = MotionGenWindow.BuildQualityTooltip(item.qualityReport);
        if (!string.IsNullOrWhiteSpace(qualityBadgeText))
        {
            var qualityLabel = new Label(qualityBadgeText);
            qualityLabel.AddToClassList("mg-badge");
            qualityLabel.AddToClassList("mg-badge--quality");
            qualityLabel.tooltip = qualityTooltip;
            row.Add(qualityLabel);
        }

        var nameLabel = new Label(item.displayName ?? item.clipName ?? "clip");
        nameLabel.AddToClassList("mg-clip-row__name");
        nameLabel.tooltip = qualityTooltip;
        row.Add(nameLabel);

        row.tooltip = qualityTooltip;

        // Model badge
        var meta = MotionGenWindow.ParseMeta(item.metaJson);
        var modelText = GetItemModelLabel(item, meta);
        if (!string.IsNullOrWhiteSpace(modelText))
        {
            var modelLabel = new Label(modelText);
            modelLabel.AddToClassList("mg-clip-row__model");
            row.Add(modelLabel);
        }

        if (_window.IsInbetweenStartClip(session, item))
        {
            var startLabel = new Label("start");
            startLabel.AddToClassList("mg-badge");
            row.Add(startLabel);
        }

        if (_window.IsInbetweenEndClip(session, item))
        {
            var endLabel = new Label("end");
            endLabel.AddToClassList("mg-badge");
            row.Add(endLabel);
        }

        // Type indicator
        if (item.isCompositionResult)
        {
            var typeLabel = new Label(item.compositionRole == "segment" ? "seg" : "comp");
            typeLabel.AddToClassList("mg-badge");
            typeLabel.AddToClassList("mg-badge--composed");
            row.Add(typeLabel);
        }
        else if (item.isEditResult)
        {
            var typeLabel = new Label("edit");
            typeLabel.AddToClassList("mg-badge");
            typeLabel.AddToClassList("mg-badge--edited");
            row.Add(typeLabel);
        }
        else if (item.isInbetweenResult)
        {
            var typeLabel = new Label("inb");
            typeLabel.AddToClassList("mg-badge");
            row.Add(typeLabel);
        }
        else if (item.isConcatenationResult)
        {
            var typeLabel = new Label("concat");
            typeLabel.AddToClassList("mg-badge");
            row.Add(typeLabel);
        }

        // Click to select
        row.RegisterCallback<ClickEvent>(_ =>
        {
            _window.ShowClipInspector(session.id, item.id);
            Refresh();
        });

        ConfigureClipRowDrag(row, session, item);

        // Right-click context menu
        row.RegisterCallback<ContextualMenuPopulateEvent>(evt =>
        {
            evt.menu.AppendAction("Apply to Character", _ =>
            {
                var clip = MotionGenWindow.LoadPreferredClip(item);
                if (clip != null)
                    _window.ApplyGeneratedClip(clip);
            });
            evt.menu.AppendAction("Reveal in Explorer", _ =>
            {
                MotionGenWindow.RevealExport(item.externalBvhPath);
            });
            evt.menu.AppendAction("Open in Animation Window", _ =>
            {
                var clip = MotionGenWindow.LoadSourceClip(item);
                if (clip != null)
                    _window.OpenAnimationWindow(clip);
            });
            evt.menu.AppendAction("Use As In-Between Start", _ => _window.AssignInbetweenEndpoint(session, item, assignStart: true));
            evt.menu.AppendAction("Use As In-Between End", _ => _window.AssignInbetweenEndpoint(session, item, assignStart: false));
            if (item.isInbetweenResult)
                evt.menu.AppendAction("Concatenate With Sources", _ => ConcatenateInbetween(session, item));
            evt.menu.AppendAction("Save Copy To Project", _ => SaveAnimationCopy(item));
            evt.menu.AppendAction("Reanalyse Session", _ => ReanalyseSession(session));
            evt.menu.AppendAction("Delete Animation", _ => DeleteAnimation(session, item));
        });

        return row;
    }

    private void ConfigureClipRowDrag(VisualElement row, MotionGenGenerationSession session, MotionGenGenerationItem item)
    {
        if (row == null || session == null || item == null)
            return;

        var dragStart = Vector2.zero;
        var isDragArmed = false;

        row.RegisterCallback<MouseDownEvent>(evt =>
        {
            if (evt.button != 0)
                return;

            dragStart = evt.mousePosition;
            isDragArmed = true;
            row.CaptureMouse();
        });

        row.RegisterCallback<MouseMoveEvent>(evt =>
        {
            if (!isDragArmed || !row.HasMouseCapture())
                return;

            if ((evt.mousePosition - dragStart).sqrMagnitude < 16f)
                return;

            StartClipDrag(session, item);
            isDragArmed = false;

            if (row.HasMouseCapture())
                row.ReleaseMouse();

            evt.StopPropagation();
        });

        row.RegisterCallback<MouseUpEvent>(evt =>
        {
            if (evt.button != 0)
                return;

            isDragArmed = false;
            if (row.HasMouseCapture())
                row.ReleaseMouse();
        });

        row.RegisterCallback<MouseCaptureOutEvent>(_ => isDragArmed = false);
    }

    private static void StartClipDrag(MotionGenGenerationSession session, MotionGenGenerationItem item)
    {
        if (session == null || item == null)
            return;

        var clip = MotionGenWindow.LoadPreferredClip(item);
        DragAndDrop.PrepareStartDrag();
        DragAndDrop.objectReferences = clip != null
            ? new UnityEngine.Object[] { clip }
            : Array.Empty<UnityEngine.Object>();
        DragAndDrop.SetGenericData(MotionGenWindow.InbetweenDragPayloadKey, new MotionGenWindow.InbetweenDragPayload
        {
            sessionId = session.id,
            itemId = item.id,
        });
        DragAndDrop.StartDrag(item.displayName ?? item.clipName ?? clip?.name ?? "Motion Clip");
    }

    private void SaveAnimationCopy(MotionGenGenerationItem item)
    {
        if (item == null)
            return;

        if (_window.TrySaveHistoryItemCopy(item, out var message) && !string.IsNullOrWhiteSpace(message))
        {
            _window.Status = message;
            return;
        }

        if (!string.IsNullOrWhiteSpace(message))
            _window.Status = message;
    }

    private void DeleteAnimation(MotionGenGenerationSession session, MotionGenGenerationItem item)
    {
        if (session == null || item == null)
            return;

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

        if (_window.TryDeleteHistoryItem(session, item, out var message))
        {
            _window.Status = message;
            Refresh();
            return;
        }

        if (!string.IsNullOrWhiteSpace(message))
            _window.Status = message;
    }

    private void DeleteSession(MotionGenGenerationSession session)
    {
        if (session == null)
            return;

        if (!EditorUtility.DisplayDialog(
                "Delete Batch",
                $"Delete the batch '{session.generationName ?? "session"}' and all of its generated animation assets?",
                "Delete",
                "Cancel"))
        {
            return;
        }

        if (_window.TryDeleteSession(session, out var message))
        {
            _window.Status = message;
            Refresh();
            return;
        }

        if (!string.IsNullOrWhiteSpace(message))
            _window.Status = message;
    }

    private void ReanalyseSelectedSession()
    {
        ReanalyseSession(_window.GetSelectedSession());
    }

    private void ReanalyseSession(MotionGenGenerationSession session)
    {
        if (session == null)
        {
            _window.Status = "Select a generated batch before reanalysing quality.";
            UpdateAnalysisActionState();
            return;
        }

        _window.Status = "Analysing quality...";

        try
        {
            var succeeded = _window.TryAnalyseSessionQuality(session, persistHistory: true, out var message);
            if (succeeded)
            {
                _window.ExpandAndSelectLatest(session);
                var topItem = session.items?.FirstOrDefault(item => item != null);
                if (topItem != null)
                    _window.ShowClipInspector(session.id, topItem.id);
            }

            _window.Status = message ?? _window.Status;
        }
        catch (Exception ex)
        {
            Debug.LogError($"[MotionGen] V2 library quality reanalysis failed: {ex}");
            _window.Status = $"Quality reanalysis failed: {ex.Message}";
        }

        Refresh();
    }

    private void UpdateAnalysisActionState()
    {
        if (_reanalyseBtn == null)
            return;

        var selectedSession = _window.GetSelectedSession();
        var canRunAnalysis = _window.SelectedAnimator != null
            && _window.SelectedAnimator.isHuman
            && _window.CanAnalyseSession(selectedSession);
        _reanalyseBtn.SetEnabled(canRunAnalysis);
    }

    private bool MatchesFilter(MotionGenGenerationSession session, MotionGenGenerationItem item, string filter)
    {
        if (string.IsNullOrEmpty(filter)) return true;
        var f = filter.ToLowerInvariant();
        return (item.displayName ?? "").ToLowerInvariant().Contains(f)
            || (session.prompt ?? "").ToLowerInvariant().Contains(f)
            || (session.generationName ?? "").ToLowerInvariant().Contains(f);
    }

    private static string GetItemModelLabel(MotionGenGenerationItem item, MotionGenWindow.MotionReplyMeta meta)
    {
        if (item.isCompositionResult && !string.IsNullOrWhiteSpace(item.compositionSegmentModel))
            return item.compositionSegmentModel;
        return meta?.model;
    }

    private void ConcatenateSelectedInbetween()
    {
        ConcatenateInbetween(_window.GetSelectedSession(), _window.GetSelectedHistoryItem());
    }

    private void ConcatenateInbetween(MotionGenGenerationSession transitionSession, MotionGenGenerationItem transitionItem)
    {
        if (transitionItem == null || !transitionItem.isInbetweenResult)
        {
            _window.Status = "Select an in-between result before concatenating clips.";
            return;
        }

        try
        {
            if (!TryCreateConcatenatedInbetweenSession(
                    transitionSession,
                    new[] { transitionItem },
                    preserveTransitionSourceReference: true,
                    out var session,
                    out var error))
            {
                _window.Status = error ?? "Unable to resolve the source clips for this in-between result.";
                return;
            }

            _window.History.AddSession(session);
            _window.TryAutoAnalyseSessionQuality(session, persistHistory: true, out var qualityMessage);
            _window.ExpandAndSelectLatest(session);

            var autoApplyClip = MotionGenWindow.LoadPreferredClip(session.items.FirstOrDefault());
            if (_window.Settings.autoApplyOnGenerate && _window.SelectedAnimator != null && autoApplyClip != null)
                _window.ApplyGeneratedClip(autoApplyClip);

            _window.RefreshLibrary();
            _window.ShowClipInspector(session.id, session.items[0].id);

            _window.Status = MotionGenWindow.CombineStatusMessage("Concatenated the selected in-between clip.", qualityMessage);
        }
        catch (Exception ex)
        {
            _window.Status = "Concatenation failed.";
            Debug.LogError($"[MotionGen] Concatenation failed: {ex}");
        }
    }

    public bool TryCreateConcatenatedInbetweenSession(
        MotionGenGenerationSession transitionSession,
        IEnumerable<MotionGenGenerationItem> transitionItems,
        bool preserveTransitionSourceReference,
        out MotionGenGenerationSession session,
        out string error)
    {
        session = null;
        error = null;

        var candidateItems = transitionItems?
            .Where(item => item != null && item.isInbetweenResult)
            .ToList();

        if (candidateItems == null || candidateItems.Count == 0)
        {
            error = "Select at least one in-between result before concatenating clips.";
            return false;
        }

        if (!TryResolveEndpointClip(candidateItems[0], useStart: true, out _, out var startLabel, out error)
            || !TryResolveEndpointClip(candidateItems[0], useStart: false, out _, out var endLabel, out error))
        {
            error ??= "Unable to resolve the source clips for this in-between result.";
            return false;
        }

        var generationName = BuildConcatenationName(startLabel, endLabel);
        var exportDirectory = _window.ResolveExportDirectory();
        var mirrorRootAssetPath = MotionGenWindow.NormalizeMirrorRootAssetPath(_window.Settings.defaultMirrorRootAssetPath);
        Directory.CreateDirectory(exportDirectory);

        var sessionId = $"{DateTime.UtcNow:yyyyMMdd_HHmmss_fff}_{Guid.NewGuid():N}".Substring(0, 24);
        var mirrorSessionAssetPath = MotionGenWindow.EnsureAssetFolder(
            $"{mirrorRootAssetPath}/{MotionGenWindow.BuildSessionFolderName(generationName, sessionId)}");

        session = new MotionGenGenerationSession
        {
            id = sessionId,
            generationName = generationName,
            prompt = candidateItems[0]?.inbetweenPrompt ?? transitionSession?.prompt,
            exportDirectory = exportDirectory,
            mirrorDirectoryAssetPath = mirrorSessionAssetPath,
            createdAtUtc = DateTime.UtcNow.ToString("O"),
            versionCount = candidateItems.Count,
            usedRandomSeed = false,
            baseSeed = candidateItems[0]?.resolvedSeed ?? 0,
        };

        for (var index = 0; index < candidateItems.Count; index++)
        {
            if (!TryAppendConcatenatedInbetweenItem(
                    session,
                    transitionSession,
                    candidateItems[index],
                    index,
                    candidateItems.Count,
                    preserveTransitionSourceReference,
                    out error))
            {
                return false;
            }
        }

        session.versionCount = session.items.Count;
        if (session.items.Count == 0)
        {
            error = "No in-between clips were available to concatenate.";
            session = null;
            return false;
        }

        return true;
    }

    private bool TryAppendConcatenatedInbetweenItem(
        MotionGenGenerationSession session,
        MotionGenGenerationSession transitionSession,
        MotionGenGenerationItem transitionItem,
        int index,
        int totalCount,
        bool preserveTransitionSourceReference,
        out string error)
    {
        error = null;

        var transitionClip = MotionGenWindow.LoadPreferredClip(transitionItem);
        if (transitionClip == null)
        {
            error = "The selected in-between result is missing its clip asset.";
            return false;
        }

        if (!TryResolveEndpointClip(transitionItem, useStart: true, out var startClip, out var startLabel, out error)
            || !TryResolveEndpointClip(transitionItem, useStart: false, out var endClip, out var endLabel, out error))
        {
            error ??= "Unable to resolve the source clips for this in-between result.";
            return false;
        }

        var transitionMeta = MotionGenWindow.ParseMeta(transitionItem.metaJson);
        var baseName = totalCount > 1
            ? MotionGenWindow.BuildVersionBaseName(session.generationName, index)
            : MotionGenWindow.BuildFileSystemBaseName(session.generationName);
        var clipAssetPath = AssetDatabase.GenerateUniqueAssetPath(
            $"{session.mirrorDirectoryAssetPath}/{baseName}.anim");

        var useInterpolatedBridge = string.IsNullOrWhiteSpace(transitionItem?.inbetweenPrompt)
            || string.Equals(transitionMeta?.pipeline, "momask_linear_inbetween_bvh", StringComparison.OrdinalIgnoreCase)
            || string.Equals(transitionMeta?.pipeline, "mdm_linear_inbetween_bvh", StringComparison.OrdinalIgnoreCase)
            || string.Equals(transitionMeta?.pipeline, "t2m_gpt_linear_inbetween_bvh", StringComparison.OrdinalIgnoreCase);

        AnimationClip concatenatedClip;
        string concatenateError;
        bool concatenated;

        if (useInterpolatedBridge)
        {
            concatenated = MotionGenSpatialComposer.TryConcatenateInterpolatedInbetweenClipAsset(
                startClip,
                endClip,
                transitionItem?.inbetweenFillDurationSeconds ?? 0.75f,
                clipAssetPath,
                _window.Settings.fps,
                out concatenatedClip,
                out concatenateError);
        }
        else
        {
            concatenated = MotionGenSpatialComposer.TryConcatenateAnchoredInbetweenClipAsset(
                startClip,
                transitionClip,
                endClip,
                Mathf.Max(0, transitionMeta?.start_anchor_frames ?? 0),
                Mathf.Max(0, transitionMeta?.end_anchor_frames ?? 0),
                clipAssetPath,
                _window.Settings.fps,
                out concatenatedClip,
                out concatenateError);
        }

        if (!concatenated)
        {
            error = concatenateError ?? "Clip concatenation failed.";
            return false;
        }

        session.items.Add(new MotionGenGenerationItem
        {
            id = Guid.NewGuid().ToString("N"),
            displayName = baseName,
            clipName = concatenatedClip != null ? concatenatedClip.name : baseName,
            clipAssetPath = clipAssetPath,
            backendFilename = Path.GetFileName(clipAssetPath),
            metaJson = JsonUtility.ToJson(new ConcatenationResultMeta
            {
                model = "MoMask + Unity",
                pipeline = "unity_clip_concatenation",
                prompt = session.prompt,
                requested_fps = _window.Settings.fps,
                native_frame_count = concatenatedClip != null
                    ? Mathf.RoundToInt(concatenatedClip.length * Mathf.Max(1f, concatenatedClip.frameRate)) + 1
                    : 0,
                native_joint_count = 22,
                start_source = startLabel,
                end_source = endLabel,
            }),
            resolvedSeed = transitionItem?.resolvedSeed ?? 0,
            isConcatenationResult = true,
            sourceSessionId = preserveTransitionSourceReference ? transitionSession?.id : null,
            sourceItemId = preserveTransitionSourceReference ? transitionItem?.id : null,
            sourceClipAssetPath = preserveTransitionSourceReference
                ? MotionGenWindow.GetPreferredClipAssetPath(transitionItem)
                : null,
            inbetweenStartSessionId = transitionItem?.inbetweenStartSessionId,
            inbetweenStartItemId = transitionItem?.inbetweenStartItemId,
            inbetweenStartClipAssetPath = transitionItem?.inbetweenStartClipAssetPath,
            inbetweenEndSessionId = transitionItem?.inbetweenEndSessionId,
            inbetweenEndItemId = transitionItem?.inbetweenEndItemId,
            inbetweenEndClipAssetPath = transitionItem?.inbetweenEndClipAssetPath,
            inbetweenPrompt = transitionItem?.inbetweenPrompt,
            inbetweenFillDurationSeconds = transitionItem?.inbetweenFillDurationSeconds ?? 0f,
        });

        return true;
    }

    private bool TryResolveEndpointClip(MotionGenGenerationItem transitionItem, bool useStart,
        out AnimationClip clip, out string label, out string error)
    {
        clip = null;
        label = useStart ? "start" : "end";
        error = null;

        if (transitionItem == null)
        {
            error = "The selected in-between result is missing.";
            return false;
        }

        var sessionId = useStart ? transitionItem.inbetweenStartSessionId : transitionItem.inbetweenEndSessionId;
        var itemId = useStart ? transitionItem.inbetweenStartItemId : transitionItem.inbetweenEndItemId;
        var sourceItem = _window.FindHistoryItem(sessionId, itemId);
        if (sourceItem != null)
        {
            clip = MotionGenWindow.LoadPreferredClip(sourceItem);
            label = sourceItem.displayName ?? sourceItem.clipName ?? label;
            if (clip != null)
                return true;
        }

        var assetPath = (useStart ? transitionItem.inbetweenStartClipAssetPath : transitionItem.inbetweenEndClipAssetPath) ?? string.Empty;
        assetPath = assetPath.Replace("\\", "/");
        if (!string.IsNullOrWhiteSpace(assetPath))
        {
            clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(assetPath);
            label = Path.GetFileNameWithoutExtension(assetPath);
            if (clip != null)
                return true;
        }

        error = $"Unable to load the {(useStart ? "start" : "end")} source clip referenced by this in-between result.";
        return false;
    }

    private static string BuildConcatenationName(string startLabel, string endLabel)
    {
        return $"{MotionGenWindow.SanitizeFileName(startLabel)}_to_{MotionGenWindow.SanitizeFileName(endLabel)}_concatenated";
    }

    [Serializable]
    private sealed class ConcatenationResultMeta
    {
        public string model;
        public string pipeline;
        public string prompt;
        public int requested_fps;
        public int native_frame_count;
        public int native_joint_count;
        public string start_source;
        public string end_source;
    }

    public void UpdateConnectionStatus(bool? connected)
    {
        if (_statusDot == null) return;
        _statusDot.RemoveFromClassList("mg-status-dot--connected");
        _statusDot.RemoveFromClassList("mg-status-dot--disconnected");
        _statusDot.RemoveFromClassList("mg-status-dot--unknown");
        _statusDot.AddToClassList(connected switch
        {
            true => "mg-status-dot--connected",
            false => "mg-status-dot--disconnected",
            null => "mg-status-dot--unknown"
        });
    }
}
#endif
