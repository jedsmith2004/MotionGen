#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using MotionGen;
namespace MotionGen.Editor;


public sealed class MotionGenBlindReviewWindow : EditorWindow
{
    private const float LeftPaneWidth = 312f;
    private const float RightPaneWidth = 356f;
    private const float QueueRowHeight = 72f;
    private const float PreviewHeight = 392f;

    private static readonly Color HeaderTint = new Color(0.19f, 0.22f, 0.26f, 1f);
    private static readonly Color AccentTint = new Color(0.23f, 0.45f, 0.69f, 1f);
    private static readonly Color AccentSoftTint = new Color(0.18f, 0.35f, 0.55f, 1f);
    private static readonly Color PreviewTint = new Color(0.12f, 0.13f, 0.15f, 1f);
    private static readonly Color PaneTint = new Color(0.20f, 0.22f, 0.25f, 1f);
    private static readonly Color QueueSelectedTint = new Color(0.18f, 0.34f, 0.52f, 1f);
    private static readonly Color QueueRowTint = new Color(0.23f, 0.24f, 0.27f, 1f);
    private static readonly Color BorderTint = new Color(0.10f, 0.11f, 0.13f, 1f);
    private static readonly Color SuccessTint = new Color(0.24f, 0.52f, 0.32f, 1f);
    private static readonly Color WarningTint = new Color(0.62f, 0.48f, 0.20f, 1f);
    private static readonly Color NeutralChipTint = new Color(0.26f, 0.27f, 0.30f, 1f);
    private static readonly Color MutedTextTint = new Color(0.78f, 0.80f, 0.83f, 1f);
    private static readonly Color SecondaryTextTint = new Color(0.58f, 0.61f, 0.65f, 1f);

    private sealed class BlindReviewEntry
    {
        public string blindId;
        public string taskId;
        public string family;
        public string operation;
        public string prompt;
        public string clipPath;
        public string clipAssetPath;
        public int? semanticAlignment;
        public int? naturalness;
        public int? physicalPlausibility;
        public int? continuity;
        public int? overallUtility;
        public int? withinTaskRank;
        public string notes;

        public bool ContinuityApplies => !string.Equals(operation, "generate", StringComparison.OrdinalIgnoreCase);

        public bool HasReviewData => semanticAlignment.HasValue
            || naturalness.HasValue
            || physicalPlausibility.HasValue
            || (ContinuityApplies && continuity.HasValue)
            || overallUtility.HasValue
            || withinTaskRank.HasValue
            || !string.IsNullOrWhiteSpace(notes);
    }

    private sealed class PacketCandidate
    {
        public string packetPath;
        public string runName;
        public string mirrorAssetFolderPath;
        public DateTime modifiedUtc;
        public int priority;
    }

    private readonly List<BlindReviewEntry> _entries = new List<BlindReviewEntry>();
    private readonly Dictionary<string, string> _clipAssetPathByBlindId = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    private MotionGenClipPreviewRenderer _previewRenderer;
    private Vector2 _queueScroll;
    private Vector2 _detailsScroll;
    private string _packetPath;
    private string _mirrorFolderAssetPath;
    private string _status = "Searching for the latest model-fit blind review packet...";
    private string _runLabel = "No packet loaded";
    private string _reviewerName = "Internal Reviewer";
    private string _searchText = string.Empty;
    private string _familyFilter = string.Empty;
    private int _currentIndex = -1;
    private AnimationClip _currentClip;
    private Animator _previewAnimator;
    private double _lastPreviewTickTime;
    private float _previewTime;
    private bool _loopPreview = true;

    private GUIStyle _titleStyle;
    private GUIStyle _subtitleStyle;
    private GUIStyle _sectionTitleStyle;
    private GUIStyle _labelStyle;
    private GUIStyle _secondaryLabelStyle;
    private GUIStyle _queueTitleStyle;
    private GUIStyle _queuePromptStyle;
    private GUIStyle _badgeStyle;
    private GUIStyle _chipStyle;
    private GUIStyle _chipSelectedStyle;
    private GUIStyle _chipMutedStyle;
    private GUIStyle _previewOverlayStyle;
    private GUIStyle _previewTitleStyle;
    private GUIStyle _textAreaStyle;
    private GUIStyle _centeredMutedStyle;

    [MenuItem("Window/MotionGen/Model-Fit Blind Review")]
    public static void ShowWindow()
    {
        var window = GetWindow<MotionGenBlindReviewWindow>();
        window.titleContent = new GUIContent("Model-Fit Review");
        window.minSize = new Vector2(1320f, 820f);
        window.Show();
    }

    private void OnEnable()
    {
        _previewRenderer = new MotionGenClipPreviewRenderer();
        _lastPreviewTickTime = EditorApplication.timeSinceStartup;
        EditorApplication.update += OnEditorUpdate;
        RefreshPreviewAnimatorFromSelection(forceAssign: true);
        TryAutoLoadLatestPacket();
    }

    private void OnDisable()
    {
        EditorApplication.update -= OnEditorUpdate;

        if (_previewRenderer != null)
        {
            _previewRenderer.Dispose();
            _previewRenderer = null;
        }
    }

    private void OnSelectionChange()
    {
        RefreshPreviewAnimatorFromSelection(forceAssign: false);
    }

    private void OnEditorUpdate()
    {
        var now = EditorApplication.timeSinceStartup;
        var delta = Mathf.Max(0f, (float)(now - _lastPreviewTickTime));
        _lastPreviewTickTime = now;

        if (_currentClip != null && _loopPreview)
        {
            var clipLength = Mathf.Max(_currentClip.length, 0.01f);
            _previewTime = Mathf.Repeat(_previewTime + delta, clipLength);
            Repaint();
        }
    }

    private void OnGUI()
    {
        EnsureStyles();

        DrawToolbar();

        EditorGUILayout.Space(6f);

        using (new EditorGUILayout.HorizontalScope())
        {
            DrawLeftPane();
            GUILayout.Space(8f);
            DrawCenterPane();
            GUILayout.Space(8f);
            DrawRightPane();
        }
    }

    private void DrawToolbar()
    {
        var rect = EditorGUILayout.GetControlRect(false, 70f);
        EditorGUI.DrawRect(rect, HeaderTint);

        var innerRect = new Rect(rect.x + 14f, rect.y + 10f, rect.width - 28f, rect.height - 20f);
        var titleRect = new Rect(innerRect.x, innerRect.y, innerRect.width * 0.45f, 24f);
        var subtitleRect = new Rect(innerRect.x, innerRect.y + 24f, innerRect.width * 0.5f, 18f);

        GUI.Label(titleRect, "MotionGen Internal Model-Fit Review", _titleStyle);
        GUI.Label(subtitleRect, "Blind review queue, preview, ratings, and ranking", _subtitleStyle);

        var actionsRect = new Rect(innerRect.xMax - 520f, innerRect.y + 2f, 520f, 26f);
        using (new GUILayout.AreaScope(actionsRect))
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.FlexibleSpace();
                GUILayout.Button("Load Packet", GUILayout.Width(92f), GUILayout.Height(22f));
                GUILayout.Button("Reload Packet", GUILayout.Width(96f), GUILayout.Height(22f));
                GUILayout.Button("Reveal Clips", GUILayout.Width(92f), GUILayout.Height(22f));
                GUILayout.Button("Export Reviewer CSV", GUILayout.Width(128f), GUILayout.Height(22f));
            }
        }

        var badgeRect = new Rect(innerRect.xMax - 328f, innerRect.y + 30f, 120f, 20f);
        DrawBadge(badgeRect, _runLabel, AccentSoftTint);
        DrawBadge(new Rect(badgeRect.xMax + 8f, badgeRect.y, 86f, 20f), $"{_entries.Count} clips", SuccessTint);
        DrawBadge(new Rect(badgeRect.xMax + 100f, badgeRect.y, 108f, 20f), $"{CountDistinctTasks()} tasks", WarningTint);

        var statusRect = new Rect(innerRect.x + innerRect.width * 0.46f, innerRect.y + 31f, innerRect.width * 0.32f, 18f);
        GUI.Label(statusRect, _status, _secondaryLabelStyle);
    }

    private void DrawLeftPane()
    {
        using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox, GUILayout.Width(LeftPaneWidth), GUILayout.ExpandHeight(true)))
        {
            DrawPacketSummarySection();
            GUILayout.Space(8f);
            DrawQueueSection();
        }
    }

    private void DrawPacketSummarySection()
    {
        DrawSectionTitle("Packet", "Current study run");

        using (new EditorGUI.DisabledScope(true))
        {
            EditorGUILayout.TextField("Packet CSV", ShortenPath(_packetPath));
            EditorGUILayout.TextField("Mirrored Clips", _mirrorFolderAssetPath ?? "Not resolved");
        }

        _reviewerName = EditorGUILayout.TextField("Reviewer", _reviewerName);

        var previewAnimator = (Animator)EditorGUILayout.ObjectField("Preview Character", _previewAnimator, typeof(Animator), true);
        if (previewAnimator != _previewAnimator)
            AssignPreviewAnimator(previewAnimator);

        EditorGUILayout.Space(4f);

        var progressRect = GUILayoutUtility.GetRect(10f, 18f, GUILayout.ExpandWidth(true));
        var reviewedCount = CountReviewedEntries();
        var fraction = _entries.Count > 0 ? reviewedCount / (float)_entries.Count : 0f;
        EditorGUI.ProgressBar(progressRect, fraction, _entries.Count > 0 ? $"Reviewed {reviewedCount} / {_entries.Count}" : "No clips loaded");

        EditorGUILayout.Space(6f);
        using (new EditorGUILayout.HorizontalScope())
        {
            DrawMiniStat("Tasks", CountDistinctTasks().ToString(CultureInfo.InvariantCulture));
            DrawMiniStat("Reviewed", CountReviewedEntries().ToString(CultureInfo.InvariantCulture));
            DrawMiniStat("Humanoid", _previewAnimator != null ? "Bound" : "Default");
        }

        EditorGUILayout.Space(6f);
        using (new EditorGUILayout.HorizontalScope())
        {
            GUILayout.Button("Load Packet", GUILayout.Height(22f));
            GUILayout.Button("Reload", GUILayout.Height(22f));
        }

        using (new EditorGUILayout.HorizontalScope())
        {
            GUILayout.Button("Previous Clip", GUILayout.Height(22f));
            GUILayout.Button("Next Clip", GUILayout.Height(22f));
        }
    }

    private void DrawQueueSection()
    {
        DrawSectionTitle("Queue", "Filter and select clips");

        _searchText = EditorGUILayout.TextField("Filter", _searchText);

        var families = GetFamilyOptions();
        var familyDisplay = families.Select(HumanizeLabelOrAll).ToArray();
        var currentFamilyIndex = Mathf.Max(0, Array.IndexOf(families, _familyFilter ?? string.Empty));
        var selectedFamilyIndex = EditorGUILayout.Popup("Family", currentFamilyIndex, familyDisplay);
        if (selectedFamilyIndex >= 0 && selectedFamilyIndex < families.Length)
            _familyFilter = families[selectedFamilyIndex];

        EditorGUILayout.Space(4f);

        var filteredIndices = GetFilteredIndices();
        _queueScroll = EditorGUILayout.BeginScrollView(_queueScroll);
        for (var listIndex = 0; listIndex < filteredIndices.Count; listIndex++)
        {
            var entryIndex = filteredIndices[listIndex];
            var entry = _entries[entryIndex];
            var rowRect = GUILayoutUtility.GetRect(10f, QueueRowHeight, GUILayout.ExpandWidth(true));
            DrawQueueRow(rowRect, entry, entryIndex == _currentIndex);

            if (Event.current.type == EventType.MouseDown && rowRect.Contains(Event.current.mousePosition))
            {
                SetCurrentIndex(entryIndex);
                Event.current.Use();
            }
        }

        if (filteredIndices.Count == 0)
        {
            var emptyRect = GUILayoutUtility.GetRect(10f, 42f, GUILayout.ExpandWidth(true));
            GUI.Label(emptyRect, "No clips match the current filter.", _centeredMutedStyle);
        }

        EditorGUILayout.EndScrollView();
    }

    private void DrawCenterPane()
    {
        using (new EditorGUILayout.VerticalScope(GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true)))
        {
            DrawPreviewSection();
            GUILayout.Space(8f);
            DrawContextSection();
        }
    }

    private void DrawPreviewSection()
    {
        using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
        {
            DrawSectionTitle("Preview", "Current blind clip");

            var previewRect = GUILayoutUtility.GetRect(10f, PreviewHeight, GUILayout.ExpandWidth(true));
            EditorGUI.DrawRect(previewRect, PreviewTint);
            DrawPreview(previewRect);

            EditorGUILayout.Space(6f);

            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Button("|<", GUILayout.Width(36f), GUILayout.Height(22f));
                GUILayout.Button("<", GUILayout.Width(28f), GUILayout.Height(22f));
                GUILayout.Button("Pause", GUILayout.Width(54f), GUILayout.Height(22f));
                GUILayout.Button(">", GUILayout.Width(28f), GUILayout.Height(22f));
                GUILayout.Button(">|", GUILayout.Width(36f), GUILayout.Height(22f));

                var clipLength = _currentClip != null ? Mathf.Max(_currentClip.length, 0.01f) : 1f;
                var normalizedTime = _currentClip != null ? _previewTime / clipLength : 0f;
                var newNormalizedTime = GUILayout.HorizontalSlider(normalizedTime, 0f, 1f, GUILayout.Height(18f));
                if (_currentClip != null && Math.Abs(newNormalizedTime - normalizedTime) > 0.0001f)
                    _previewTime = Mathf.Clamp(newNormalizedTime * clipLength, 0f, clipLength);

                _loopPreview = EditorGUILayout.ToggleLeft("Loop", _loopPreview, GUILayout.Width(52f));
            }

            var currentFrame = _currentClip != null ? Mathf.RoundToInt(_previewTime * Mathf.Max(_currentClip.frameRate, 1f)) : 0;
            var transportLabel = _currentClip != null
                ? $"{_previewTime:0.00}s / {_currentClip.length:0.00}s    Frame {currentFrame}"
                : "No mirrored animation clip resolved for the current blind entry.";
            EditorGUILayout.LabelField(transportLabel, _secondaryLabelStyle);
        }
    }

    private void DrawPreview(Rect previewRect)
    {
        var entry = GetCurrentEntry();
        if (entry == null)
        {
            GUI.Label(previewRect, "No blind review clip selected.", _centeredMutedStyle);
            return;
        }

        if (_currentClip != null && _previewRenderer != null && Event.current.type == EventType.Repaint)
        {
            var texture = _previewRenderer.Render(_currentClip, _previewTime, Mathf.RoundToInt(previewRect.width), Mathf.RoundToInt(previewRect.height), _previewAnimator);
            if (texture != null)
                GUI.DrawTexture(previewRect, texture, ScaleMode.ScaleToFit, true);
        }

        var overlayRect = new Rect(previewRect.x + 12f, previewRect.y + 10f, previewRect.width - 24f, 44f);
        GUI.Label(new Rect(overlayRect.x, overlayRect.y, overlayRect.width, 22f), entry.blindId + "  ·  " + HumanizeLabel(entry.family), _previewTitleStyle);
        GUI.Label(new Rect(overlayRect.x, overlayRect.y + 24f, overlayRect.width, 18f), ShortenLabel(entry.prompt, 110), _previewOverlayStyle);

        var footerRect = new Rect(previewRect.x + 12f, previewRect.yMax - 30f, previewRect.width - 24f, 18f);
        GUI.Label(footerRect, _previewAnimator != null ? "Previewing selected humanoid character" : "Previewing default humanoid avatar", _previewOverlayStyle);
    }

    private void DrawContextSection()
    {
        var entry = GetCurrentEntry();

        using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
        {
            DrawSectionTitle("Context", "Prompt and variants");

            if (entry == null)
            {
                EditorGUILayout.LabelField("Load a blind review packet to populate prompt and task context.", _secondaryLabelStyle);
                return;
            }

            DrawReadOnlyField("Prompt", entry.prompt);

            using (new EditorGUILayout.HorizontalScope())
            {
                DrawMiniStat("Blind", entry.blindId);
                DrawMiniStat("Family", HumanizeLabel(entry.family));
                DrawMiniStat("Variants", GetSiblings(entry).Count.ToString(CultureInfo.InvariantCulture));
            }

            EditorGUILayout.Space(8f);
            EditorGUILayout.LabelField("Within-Task Candidates", _sectionTitleStyle);
            EditorGUILayout.Space(2f);

            var siblings = GetSiblings(entry);
            foreach (var sibling in siblings)
            {
                var siblingRect = GUILayoutUtility.GetRect(10f, 48f, GUILayout.ExpandWidth(true));
                DrawSiblingRow(siblingRect, sibling, sibling.blindId == entry.blindId);

                if (Event.current.type == EventType.MouseDown && siblingRect.Contains(Event.current.mousePosition))
                {
                    var siblingIndex = _entries.IndexOf(sibling);
                    if (siblingIndex >= 0)
                        SetCurrentIndex(siblingIndex);
                    Event.current.Use();
                }
            }
        }
    }

    private void DrawRightPane()
    {
        using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox, GUILayout.Width(RightPaneWidth), GUILayout.ExpandHeight(true)))
        {
            _detailsScroll = EditorGUILayout.BeginScrollView(_detailsScroll);

            DrawRubricSection();
            GUILayout.Space(8f);
            DrawRankingSection();
            GUILayout.Space(8f);
            DrawNotesSection();
            GUILayout.Space(8f);
            DrawActionsSection();

            EditorGUILayout.EndScrollView();
        }
    }

    private void DrawRubricSection()
    {
        var entry = GetCurrentEntry();

        DrawSectionTitle("Ratings", "Review rubric");

        if (entry == null)
        {
            EditorGUILayout.LabelField("Select a blind clip to view the rubric.", _secondaryLabelStyle);
            return;
        }

        entry.semanticAlignment = DrawDiscreteSelector("Semantic", entry.semanticAlignment, 5, true, "-", "Prompt alignment");
        entry.naturalness = DrawDiscreteSelector("Naturalness", entry.naturalness, 5, true, "-", "Motion quality");
        entry.physicalPlausibility = DrawDiscreteSelector("Physical", entry.physicalPlausibility, 5, true, "-", "Artefact severity");

        if (entry.ContinuityApplies)
            entry.continuity = DrawDiscreteSelector("Continuity", entry.continuity, 5, true, "-", "Seam quality");
        else
            DrawStaticField("Continuity", "N/A for pure generation tasks");

        entry.overallUtility = DrawDiscreteSelector("Utility", entry.overallUtility, 5, true, "-", "Routing usefulness");
    }

    private void DrawRankingSection()
    {
        var entry = GetCurrentEntry();

        DrawSectionTitle("Ranking", "Within-task order");

        if (entry == null)
        {
            EditorGUILayout.LabelField("Select a blind clip to review task ranking.", _secondaryLabelStyle);
            return;
        }

        var siblingCount = Mathf.Max(GetSiblings(entry).Count, 1);
        entry.withinTaskRank = DrawDiscreteSelector("Rank", entry.withinTaskRank, siblingCount, true, "-", "1 = best within task");

        EditorGUILayout.Space(4f);
        DrawStaticField("Variants", siblingCount.ToString(CultureInfo.InvariantCulture));
    }

    private void DrawNotesSection()
    {
        var entry = GetCurrentEntry();

        DrawSectionTitle("Notes");

        if (entry == null)
        {
            EditorGUILayout.LabelField("Select a blind clip to attach review notes.", _secondaryLabelStyle);
            return;
        }

        entry.notes = EditorGUILayout.TextArea(entry.notes ?? string.Empty, _textAreaStyle, GUILayout.MinHeight(100f));
    }

    private void DrawActionsSection()
    {
        DrawSectionTitle("Actions");

        GUILayout.Button("Save Current Review", GUILayout.Height(24f));
        GUILayout.Button("Mark Task Complete", GUILayout.Height(24f));
        GUILayout.Button("Open Blind Packet CSV", GUILayout.Height(24f));
        GUILayout.Button("Export Reviewer Packet", GUILayout.Height(24f));
    }

    private void DrawPacketSummaryRow(string label, string value)
    {
        using (new EditorGUILayout.HorizontalScope())
        {
            GUILayout.Label(label, _labelStyle, GUILayout.Width(92f));
            GUILayout.Label(value, _secondaryLabelStyle);
        }
    }

    private void DrawMiniStat(string label, string value)
    {
        using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox, GUILayout.ExpandWidth(true)))
        {
            GUILayout.Label(label, _secondaryLabelStyle);
            GUILayout.Label(value, _sectionTitleStyle);
        }
    }

    private void DrawSectionTitle(string title, string subtitle = null)
    {
        GUILayout.Label(title, _sectionTitleStyle);
        if (!string.IsNullOrWhiteSpace(subtitle))
            GUILayout.Label(subtitle, _secondaryLabelStyle);
        EditorGUILayout.Space(4f);
    }

    private void DrawReadOnlyField(string label, string value)
    {
        EditorGUILayout.LabelField(label, _labelStyle);
        EditorGUILayout.TextArea(value ?? string.Empty, _textAreaStyle, GUILayout.MinHeight(38f));
        EditorGUILayout.Space(4f);
    }

    private void DrawStaticField(string label, string value)
    {
        using (new EditorGUILayout.HorizontalScope())
        {
            GUILayout.Label(label, _labelStyle, GUILayout.Width(92f));
            GUILayout.Label(value, _secondaryLabelStyle);
        }

        EditorGUILayout.Space(2f);
    }

    private void DrawQueueRow(Rect rect, BlindReviewEntry entry, bool isCurrent)
    {
        DrawFramedRect(rect, isCurrent ? QueueSelectedTint : QueueRowTint);

        var blindRect = new Rect(rect.x + 10f, rect.y + 8f, 56f, 18f);
        var titleRect = new Rect(rect.x + 74f, rect.y + 6f, rect.width - 84f, 18f);
        var promptRect = new Rect(rect.x + 74f, rect.y + 24f, rect.width - 84f, 28f);
        var footerRect = new Rect(rect.x + 74f, rect.yMax - 18f, rect.width - 84f, 14f);
        var statusDotRect = new Rect(rect.x + rect.width - 18f, rect.y + 9f, 8f, 8f);

        DrawBadge(blindRect, entry.blindId, isCurrent ? AccentTint : NeutralChipTint);
        GUI.Label(titleRect, HumanizeLabel(entry.family), _queueTitleStyle);
        GUI.Label(promptRect, ShortenLabel(entry.prompt, 86), _queuePromptStyle);
        GUI.Label(footerRect, entry.HasReviewData ? "Reviewed" : "Pending review", _secondaryLabelStyle);
        EditorGUI.DrawRect(statusDotRect, entry.HasReviewData ? SuccessTint : WarningTint);
    }

    private void DrawSiblingRow(Rect rect, BlindReviewEntry sibling, bool isCurrent)
    {
        DrawFramedRect(rect, isCurrent ? QueueSelectedTint : QueueRowTint);
        DrawBadge(new Rect(rect.x + 8f, rect.y + 8f, 54f, 18f), sibling.blindId, isCurrent ? AccentTint : NeutralChipTint);

        var titleRect = new Rect(rect.x + 72f, rect.y + 6f, rect.width - 82f, 18f);
        var metaRect = new Rect(rect.x + 72f, rect.y + 24f, rect.width - 82f, 16f);

        var utilityLabel = sibling.overallUtility.HasValue
            ? $"Utility {sibling.overallUtility.Value}/5"
            : "Utility pending";
        var rankLabel = sibling.withinTaskRank.HasValue
            ? $"Rank {sibling.withinTaskRank.Value}"
            : "Rank pending";

        GUI.Label(titleRect, utilityLabel + "  ·  " + rankLabel, _queueTitleStyle);
        GUI.Label(metaRect, string.IsNullOrWhiteSpace(sibling.clipAssetPath) ? "Mirrored clip unresolved" : Path.GetFileName(sibling.clipAssetPath), _secondaryLabelStyle);
    }

    private void DrawBadge(Rect rect, string label, Color color)
    {
        var content = new GUIContent(label);
        var size = _badgeStyle.CalcSize(content);
        var width = Mathf.Max(rect.width, size.x + 14f);
        var badgeRect = new Rect(rect.x, rect.y, width, rect.height);
        DrawFramedRect(badgeRect, color);
        GUI.Label(badgeRect, content, _badgeStyle);
    }

    private int? DrawDiscreteSelector(string label, int? value, int maxValue, bool allowEmpty, string emptyLabel, string hint)
    {
        var rect = GUILayoutUtility.GetRect(10f, 34f, GUILayout.ExpandWidth(true));
        var labelRect = new Rect(rect.x, rect.y + 1f, 86f, 16f);
        var hintRect = new Rect(rect.x, rect.y + 17f, 110f, 14f);
        var chipX = rect.x + 118f;
        var chipWidth = 30f;
        var chipHeight = 24f;
        var chipGap = 6f;

        GUI.Label(labelRect, label, _labelStyle);
        GUI.Label(hintRect, hint, _secondaryLabelStyle);

        var newValue = value;
        for (var index = 1; index <= maxValue; index++)
        {
            var chipRect = new Rect(chipX + (index - 1) * (chipWidth + chipGap), rect.y + 5f, chipWidth, chipHeight);
            var isSelected = value.HasValue && value.Value == index;
            DrawChip(chipRect, index.ToString(CultureInfo.InvariantCulture), isSelected, false);

            if (Event.current.type == EventType.MouseDown && chipRect.Contains(Event.current.mousePosition))
            {
                newValue = isSelected && allowEmpty ? (int?)null : index;
                Event.current.Use();
                Repaint();
            }
        }

        if (allowEmpty)
        {
            var emptyRect = new Rect(chipX + maxValue * (chipWidth + chipGap) + 6f, rect.y + 5f, 42f, chipHeight);
            var isEmpty = !value.HasValue;
            DrawChip(emptyRect, emptyLabel, isEmpty, true);

            if (Event.current.type == EventType.MouseDown && emptyRect.Contains(Event.current.mousePosition))
            {
                newValue = null;
                Event.current.Use();
                Repaint();
            }
        }

        return newValue;
    }

    private void DrawChip(Rect rect, string label, bool isSelected, bool muted)
    {
        DrawFramedRect(rect, isSelected ? AccentTint : (muted ? PaneTint : NeutralChipTint));
        GUI.Label(rect, label, isSelected ? _chipSelectedStyle : (muted ? _chipMutedStyle : _chipStyle));
    }

    private void DrawFramedRect(Rect rect, Color fillColor)
    {
        EditorGUI.DrawRect(rect, BorderTint);
        EditorGUI.DrawRect(new Rect(rect.x + 1f, rect.y + 1f, rect.width - 2f, rect.height - 2f), fillColor);
    }

    private void EnsureStyles()
    {
        if (_titleStyle != null)
            return;

        _titleStyle = new GUIStyle(EditorStyles.boldLabel)
        {
            fontSize = 17,
            fontStyle = FontStyle.Bold,
            normal = { textColor = Color.white }
        };

        _subtitleStyle = new GUIStyle(EditorStyles.label)
        {
            fontSize = 11,
            normal = { textColor = MutedTextTint }
        };

        _sectionTitleStyle = new GUIStyle(EditorStyles.boldLabel)
        {
            fontSize = 12,
            fontStyle = FontStyle.Bold,
            normal = { textColor = Color.white }
        };

        _labelStyle = new GUIStyle(EditorStyles.label)
        {
            fontSize = 11,
            fontStyle = FontStyle.Bold,
            normal = { textColor = Color.white }
        };

        _secondaryLabelStyle = new GUIStyle(EditorStyles.label)
        {
            fontSize = 10,
            wordWrap = false,
            clipping = TextClipping.Clip,
            normal = { textColor = SecondaryTextTint }
        };

        _queueTitleStyle = new GUIStyle(EditorStyles.label)
        {
            fontSize = 11,
            fontStyle = FontStyle.Bold,
            normal = { textColor = Color.white },
            clipping = TextClipping.Clip
        };

        _queuePromptStyle = new GUIStyle(EditorStyles.label)
        {
            fontSize = 10,
            wordWrap = true,
            normal = { textColor = MutedTextTint }
        };

        _badgeStyle = new GUIStyle(EditorStyles.centeredGreyMiniLabel)
        {
            alignment = TextAnchor.MiddleCenter,
            fontStyle = FontStyle.Bold,
            fontSize = 10,
            normal = { textColor = Color.white }
        };

        _chipStyle = new GUIStyle(EditorStyles.centeredGreyMiniLabel)
        {
            alignment = TextAnchor.MiddleCenter,
            fontStyle = FontStyle.Bold,
            fontSize = 10,
            normal = { textColor = MutedTextTint }
        };

        _chipSelectedStyle = new GUIStyle(_chipStyle)
        {
            normal = { textColor = Color.white }
        };

        _chipMutedStyle = new GUIStyle(_chipStyle)
        {
            normal = { textColor = SecondaryTextTint }
        };

        _previewOverlayStyle = new GUIStyle(EditorStyles.label)
        {
            fontSize = 11,
            normal = { textColor = new Color(0.92f, 0.94f, 0.97f, 0.92f) }
        };

        _previewTitleStyle = new GUIStyle(EditorStyles.boldLabel)
        {
            fontSize = 13,
            fontStyle = FontStyle.Bold,
            normal = { textColor = Color.white }
        };

        _textAreaStyle = new GUIStyle(EditorStyles.textArea)
        {
            wordWrap = true
        };

        _centeredMutedStyle = new GUIStyle(EditorStyles.centeredGreyMiniLabel)
        {
            alignment = TextAnchor.MiddleCenter,
            wordWrap = true,
            normal = { textColor = MutedTextTint }
        };
    }

    private void TryAutoLoadLatestPacket()
    {
        string packetPath;
        string mirrorAssetFolderPath;
        if (TryFindLatestPacket(out packetPath, out mirrorAssetFolderPath))
        {
            TryLoadPacket(packetPath, mirrorAssetFolderPath, true);
            return;
        }

        _entries.Clear();
        _currentIndex = -1;
        _currentClip = null;
        _packetPath = null;
        _mirrorFolderAssetPath = null;
        _runLabel = "No packet found";
        _status = "No blind review packet was found under motion-backend/study_runs.";
    }

    private bool TryFindLatestPacket(out string packetPath, out string mirrorAssetFolderPath)
    {
        packetPath = null;
        mirrorAssetFolderPath = null;

        var repositoryRoot = GetRepositoryRootPath();
        if (string.IsNullOrWhiteSpace(repositoryRoot))
            return false;

        var studyRunsPath = Path.Combine(repositoryRoot, "motion-backend", "study_runs");
        if (!Directory.Exists(studyRunsPath))
            return false;

        var candidates = new List<PacketCandidate>();
        var packetPaths = Directory.GetFiles(studyRunsPath, "blind_review_packet.csv", SearchOption.AllDirectories);
        foreach (var candidatePacketPath in packetPaths)
        {
            var summaryDirectory = Directory.GetParent(candidatePacketPath);
            var runDirectory = summaryDirectory != null ? summaryDirectory.Parent : null;
            if (runDirectory == null)
                continue;

            var runName = runDirectory.Name;
            var mirrorFolder = FindMirrorFolderForRun(runName);
            var isPrimaryRun = runName.StartsWith("model_fit_20", StringComparison.OrdinalIgnoreCase)
                && runName.IndexOf("smoke", StringComparison.OrdinalIgnoreCase) < 0
                && runName.IndexOf("pilot", StringComparison.OrdinalIgnoreCase) < 0;

            var priority = 0;
            if (!string.IsNullOrWhiteSpace(mirrorFolder))
                priority += 100;
            if (isPrimaryRun)
                priority += 50;
            if (runName.IndexOf("smoke", StringComparison.OrdinalIgnoreCase) < 0)
                priority += 10;

            candidates.Add(new PacketCandidate
            {
                packetPath = candidatePacketPath,
                runName = runName,
                mirrorAssetFolderPath = mirrorFolder,
                modifiedUtc = File.GetLastWriteTimeUtc(candidatePacketPath),
                priority = priority
            });
        }

        var bestCandidate = candidates
            .OrderByDescending(candidate => candidate.priority)
            .ThenByDescending(candidate => candidate.modifiedUtc)
            .FirstOrDefault();

        if (bestCandidate == null)
            return false;

        packetPath = bestCandidate.packetPath;
        mirrorAssetFolderPath = bestCandidate.mirrorAssetFolderPath;
        return true;
    }

    private bool TryLoadPacket(string packetPath, string mirrorAssetFolderPath, bool preferSuggestedClip)
    {
        List<BlindReviewEntry> parsedEntries;
        string error;
        if (!TryParsePacket(packetPath, out parsedEntries, out error))
        {
            _entries.Clear();
            _currentIndex = -1;
            _currentClip = null;
            _status = error;
            _runLabel = "Packet load failed";
            return false;
        }

        _entries.Clear();
        _entries.AddRange(parsedEntries);
        _packetPath = packetPath;
        _mirrorFolderAssetPath = string.IsNullOrWhiteSpace(mirrorAssetFolderPath)
            ? FindMirrorFolderForRun(Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(packetPath)) ?? string.Empty))
            : mirrorAssetFolderPath;
        _runLabel = Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(packetPath)) ?? string.Empty);

        ResolveClipAssetPaths();

        var startIndex = preferSuggestedClip ? GetSuggestedDefaultIndex() : 0;
        SetCurrentIndex(startIndex >= 0 ? startIndex : 0);

        _status = $"Loaded {_entries.Count} blind review clips from {_runLabel}.";
        return true;
    }

    private bool TryParsePacket(string packetPath, out List<BlindReviewEntry> entries, out string error)
    {
        entries = new List<BlindReviewEntry>();
        error = null;

        if (string.IsNullOrWhiteSpace(packetPath) || !File.Exists(packetPath))
        {
            error = "Blind review packet CSV not found.";
            return false;
        }

        var lines = File.ReadAllLines(packetPath);
        if (lines.Length <= 1)
        {
            error = "Blind review packet CSV is empty.";
            return false;
        }

        var headers = ParseCsvLine(lines[0]);
        var headerLookup = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var headerIndex = 0; headerIndex < headers.Count; headerIndex++)
            headerLookup[headers[headerIndex]] = headerIndex;

        for (var lineIndex = 1; lineIndex < lines.Length; lineIndex++)
        {
            var line = lines[lineIndex];
            if (string.IsNullOrWhiteSpace(line))
                continue;

            var fields = ParseCsvLine(line);
            entries.Add(new BlindReviewEntry
            {
                blindId = GetCsvField(fields, headerLookup, "blind_id"),
                taskId = GetCsvField(fields, headerLookup, "task_id"),
                family = GetCsvField(fields, headerLookup, "family"),
                operation = GetCsvField(fields, headerLookup, "operation"),
                prompt = GetCsvField(fields, headerLookup, "prompt"),
                clipPath = GetCsvField(fields, headerLookup, "clip_path"),
                semanticAlignment = ParseNullableInt(GetCsvField(fields, headerLookup, "semantic_alignment_1_5")),
                naturalness = ParseNullableInt(GetCsvField(fields, headerLookup, "naturalness_1_5")),
                physicalPlausibility = ParseNullableInt(GetCsvField(fields, headerLookup, "physical_plausibility_1_5")),
                continuity = ParseNullableInt(GetCsvField(fields, headerLookup, "continuity_1_5_or_na")),
                overallUtility = ParseNullableInt(GetCsvField(fields, headerLookup, "overall_utility_1_5")),
                withinTaskRank = ParseNullableInt(GetCsvField(fields, headerLookup, "within_task_rank")),
                notes = GetCsvField(fields, headerLookup, "notes")
            });
        }

        if (entries.Count == 0)
        {
            error = "Blind review packet CSV did not contain any clip rows.";
            return false;
        }

        return true;
    }

    private void ResolveClipAssetPaths()
    {
        _clipAssetPathByBlindId.Clear();

        foreach (var entry in _entries)
        {
            if (entry == null || string.IsNullOrWhiteSpace(entry.blindId))
                continue;

            string assetPath;
            if (!_clipAssetPathByBlindId.TryGetValue(entry.blindId, out assetPath))
            {
                assetPath = FindClipAssetPath(entry.blindId);
                _clipAssetPathByBlindId[entry.blindId] = assetPath ?? string.Empty;
            }

            entry.clipAssetPath = string.IsNullOrWhiteSpace(assetPath) ? null : assetPath;
        }
    }

    private string FindClipAssetPath(string blindId)
    {
        var searchFolders = new List<string>();
        if (!string.IsNullOrWhiteSpace(_mirrorFolderAssetPath) && AssetDatabase.IsValidFolder(_mirrorFolderAssetPath))
            searchFolders.Add(_mirrorFolderAssetPath);

        const string blindReviewRoot = "Assets/MotionGen/Generated/Mirrored/BlindReview";
        if (AssetDatabase.IsValidFolder(blindReviewRoot) && !searchFolders.Contains(blindReviewRoot))
            searchFolders.Add(blindReviewRoot);

        foreach (var searchFolder in searchFolders)
        {
            var assetGuids = AssetDatabase.FindAssets(blindId + " t:AnimationClip", new[] { searchFolder });
            string fallbackPath = null;
            foreach (var assetGuid in assetGuids)
            {
                var assetPath = AssetDatabase.GUIDToAssetPath(assetGuid);
                if (string.IsNullOrWhiteSpace(assetPath))
                    continue;

                if (!assetPath.EndsWith(".anim", StringComparison.OrdinalIgnoreCase))
                    continue;

                var assetName = Path.GetFileNameWithoutExtension(assetPath);
                if (assetName.StartsWith(blindId + "_", StringComparison.OrdinalIgnoreCase))
                    return assetPath;

                if (fallbackPath == null)
                    fallbackPath = assetPath;
            }

            if (!string.IsNullOrWhiteSpace(fallbackPath))
                return fallbackPath;
        }

        return null;
    }

    private int GetSuggestedDefaultIndex()
    {
        var preferredBlindIds = new[] { "B029", "B032", "B027", "B018", "B038", "B061" };
        foreach (var blindId in preferredBlindIds)
        {
            var foundIndex = _entries.FindIndex(entry => string.Equals(entry.blindId, blindId, StringComparison.OrdinalIgnoreCase));
            if (foundIndex >= 0)
                return foundIndex;
        }

        return _entries.FindIndex(entry => string.Equals(entry.family, "high_amplitude_athletic", StringComparison.OrdinalIgnoreCase));
    }

    private void SetCurrentIndex(int index)
    {
        if (_entries.Count == 0)
        {
            _currentIndex = -1;
            _currentClip = null;
            return;
        }

        _currentIndex = Mathf.Clamp(index, 0, _entries.Count - 1);
        LoadCurrentClip();
        Repaint();
    }

    private void LoadCurrentClip()
    {
        _currentClip = null;

        var entry = GetCurrentEntry();
        if (entry == null)
            return;

        if (!string.IsNullOrWhiteSpace(entry.clipAssetPath))
            _currentClip = AssetDatabase.LoadAssetAtPath<AnimationClip>(entry.clipAssetPath);

        if (_currentClip != null)
        {
            _previewTime = Mathf.Clamp(_currentClip.length * GetDefaultPreviewNormalizedTime(entry), 0f, Mathf.Max(_currentClip.length - 0.02f, 0f));
            _status = $"Loaded {entry.blindId} for humanoid preview.";
        }
        else
        {
            _previewTime = 0f;
            _status = $"Selected {entry.blindId}, but no mirrored .anim asset was resolved.";
        }
    }

    private BlindReviewEntry GetCurrentEntry()
    {
        return _currentIndex >= 0 && _currentIndex < _entries.Count ? _entries[_currentIndex] : null;
    }

    private float GetDefaultPreviewNormalizedTime(BlindReviewEntry entry)
    {
        if (entry == null)
            return 0.35f;

        if (string.Equals(entry.family, "high_amplitude_athletic", StringComparison.OrdinalIgnoreCase))
            return 0.28f;
        if (string.Equals(entry.family, "expressive_rhythmic", StringComparison.OrdinalIgnoreCase))
            return 0.42f;
        if (string.Equals(entry.operation, "edit", StringComparison.OrdinalIgnoreCase))
            return 0.55f;
        if (string.Equals(entry.operation, "inbetween", StringComparison.OrdinalIgnoreCase))
            return 0.50f;

        return 0.35f;
    }

    private void RefreshPreviewAnimatorFromSelection(bool forceAssign)
    {
        var selectedGameObject = Selection.activeGameObject;
        var selectedAnimator = selectedGameObject != null ? selectedGameObject.GetComponentInChildren<Animator>() : null;
        if (selectedAnimator == null || selectedAnimator.avatar == null || !selectedAnimator.isHuman)
            return;

        if (forceAssign || _previewAnimator == null)
        {
            _previewAnimator = selectedAnimator;
            Repaint();
        }
    }

    private void AssignPreviewAnimator(Animator animator)
    {
        if (animator == null)
        {
            _previewAnimator = null;
            _status = "Preview avatar reset to the default humanoid.";
            return;
        }

        if (animator.avatar == null || !animator.isHuman)
        {
            _status = "Preview character must use a humanoid avatar.";
            return;
        }

        _previewAnimator = animator;
        _status = $"Preview character bound to {animator.name}.";
    }

    private List<int> GetFilteredIndices()
    {
        var indices = new List<int>();
        for (var entryIndex = 0; entryIndex < _entries.Count; entryIndex++)
        {
            var entry = _entries[entryIndex];
            if (entry == null)
                continue;

            if (!string.IsNullOrWhiteSpace(_familyFilter)
                && !string.Equals(entry.family, _familyFilter, StringComparison.OrdinalIgnoreCase))
                continue;

            if (!string.IsNullOrWhiteSpace(_searchText))
            {
                var haystack = string.Join(
                    " ",
                    entry.blindId,
                    entry.taskId,
                    entry.family,
                    entry.operation,
                    entry.prompt,
                    entry.clipPath);

                if (haystack.IndexOf(_searchText, StringComparison.OrdinalIgnoreCase) < 0)
                    continue;
            }

            indices.Add(entryIndex);
        }

        return indices;
    }

    private string[] GetFamilyOptions()
    {
        var families = _entries
            .Select(entry => entry.family ?? string.Empty)
            .Where(family => !string.IsNullOrWhiteSpace(family))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(family => family, StringComparer.OrdinalIgnoreCase)
            .ToList();

        families.Insert(0, string.Empty);
        return families.ToArray();
    }

    private List<BlindReviewEntry> GetSiblings(BlindReviewEntry entry)
    {
        if (entry == null)
            return new List<BlindReviewEntry>();

        return _entries
            .Where(candidate => candidate != null && string.Equals(candidate.taskId, entry.taskId, StringComparison.OrdinalIgnoreCase))
            .OrderBy(candidate => candidate.blindId, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private int CountReviewedEntries()
    {
        return _entries.Count(entry => entry != null && entry.HasReviewData);
    }

    private int CountDistinctTasks()
    {
        return _entries
            .Where(entry => entry != null && !string.IsNullOrWhiteSpace(entry.taskId))
            .Select(entry => entry.taskId)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Count();
    }

    private int CountDistinctFamilies()
    {
        return _entries
            .Where(entry => entry != null && !string.IsNullOrWhiteSpace(entry.family))
            .Select(entry => entry.family)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Count();
    }

    private int CountDistinctOperations()
    {
        return _entries
            .Where(entry => entry != null && !string.IsNullOrWhiteSpace(entry.operation))
            .Select(entry => entry.operation)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Count();
    }

    private string FindMirrorFolderForRun(string runName)
    {
        if (string.IsNullOrWhiteSpace(runName))
            return null;

        const string blindReviewRoot = "Assets/MotionGen/Generated/Mirrored/BlindReview";
        if (!AssetDatabase.IsValidFolder(blindReviewRoot))
            return null;

        var directPath = blindReviewRoot + "/" + runName + "_blind_review_packet";
        if (AssetDatabase.IsValidFolder(directPath))
            return directPath;

        var blindReviewRootFullPath = AssetPathToFullPath(blindReviewRoot);
        if (string.IsNullOrWhiteSpace(blindReviewRootFullPath) || !Directory.Exists(blindReviewRootFullPath))
            return null;

        foreach (var childDirectory in Directory.GetDirectories(blindReviewRootFullPath))
        {
            var childName = Path.GetFileName(childDirectory);
            if (string.IsNullOrWhiteSpace(childName))
                continue;

            if (string.Equals(childName, runName, StringComparison.OrdinalIgnoreCase)
                || childName.StartsWith(runName + "_", StringComparison.OrdinalIgnoreCase)
                || childName.IndexOf(runName, StringComparison.OrdinalIgnoreCase) >= 0)
                return blindReviewRoot + "/" + childName.Replace('\\', '/');
        }

        return null;
    }

    private static List<string> ParseCsvLine(string line)
    {
        var values = new List<string>();
        if (line == null)
            return values;

        var current = string.Empty;
        var insideQuotes = false;
        for (var charIndex = 0; charIndex < line.Length; charIndex++)
        {
            var character = line[charIndex];
            if (character == '"')
            {
                if (insideQuotes && charIndex + 1 < line.Length && line[charIndex + 1] == '"')
                {
                    current += '"';
                    charIndex++;
                }
                else
                {
                    insideQuotes = !insideQuotes;
                }

                continue;
            }

            if (character == ',' && !insideQuotes)
            {
                values.Add(current);
                current = string.Empty;
                continue;
            }

            current += character;
        }

        values.Add(current);
        return values;
    }

    private static string GetCsvField(IReadOnlyList<string> fields, IReadOnlyDictionary<string, int> headerLookup, string fieldName)
    {
        int fieldIndex;
        if (!headerLookup.TryGetValue(fieldName, out fieldIndex))
            return string.Empty;

        if (fieldIndex < 0 || fieldIndex >= fields.Count)
            return string.Empty;

        return fields[fieldIndex] ?? string.Empty;
    }

    private static int? ParseNullableInt(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        if (string.Equals(value, "n/a", StringComparison.OrdinalIgnoreCase))
            return null;

        int parsedValue;
        return int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out parsedValue)
            ? parsedValue
            : (int?)null;
    }

    private static string HumanizeLabelOrAll(string value)
    {
        return string.IsNullOrWhiteSpace(value) ? "All families" : HumanizeLabel(value);
    }

    private static string HumanizeLabel(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return "Unspecified";

        var tokens = value
            .Replace('-', ' ')
            .Replace('_', ' ')
            .Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);

        for (var tokenIndex = 0; tokenIndex < tokens.Length; tokenIndex++)
        {
            var token = tokens[tokenIndex].Trim();
            if (token.Length == 0)
                continue;

            tokens[tokenIndex] = char.ToUpperInvariant(token[0]) + token.Substring(1).ToLowerInvariant();
        }

        return string.Join(" ", tokens);
    }

    private static string ShortenLabel(string value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length <= maxLength)
            return value;

        return value.Substring(0, Math.Max(0, maxLength - 1)).TrimEnd() + "...";
    }

    private static string ShortenPath(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return "Not loaded";

        if (value.Length <= 72)
            return value;

        return "..." + value.Substring(value.Length - 69);
    }

    private static string GetRepositoryRootPath()
    {
        var projectRoot = GetProjectRootPath();
        var repositoryRoot = !string.IsNullOrWhiteSpace(projectRoot) ? Directory.GetParent(projectRoot) : null;
        return repositoryRoot != null ? repositoryRoot.FullName : null;
    }

    private static string GetProjectRootPath()
    {
        var assetsDirectory = Directory.GetParent(Application.dataPath);
        return assetsDirectory != null ? assetsDirectory.FullName : null;
    }

    private static string AssetPathToFullPath(string assetPath)
    {
        var projectRoot = GetProjectRootPath();
        if (string.IsNullOrWhiteSpace(projectRoot) || string.IsNullOrWhiteSpace(assetPath) || !assetPath.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase))
            return null;

        var relativePath = assetPath.Substring("Assets/".Length).Replace('/', Path.DirectorySeparatorChar);
        return Path.Combine(projectRoot, "Assets", relativePath);
    }
}
#endif