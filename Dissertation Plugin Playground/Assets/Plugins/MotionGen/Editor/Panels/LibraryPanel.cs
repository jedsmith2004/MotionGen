#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

public class LibraryPanel
{
    private readonly MotionGenWindowV2 _window;
    private VisualElement _root;
    private ScrollView _listView;
    private TextField _searchField;
    private VisualElement _statusDot;
    private readonly HashSet<string> _expandedSessionIds = new HashSet<string>();

    public LibraryPanel(MotionGenWindowV2 window)
    {
        _window = window;
    }

    public void Bind(VisualElement container)
    {
        container.Clear();
        var tree = MotionGenWindowV2.LoadUxml("LibraryPanel");
        if (tree != null)
            tree.CloneTree(container);

        _root = container;
        _listView = _root.Q<ScrollView>("library__list");
        _searchField = _root.Q<TextField>("library__search");
        _statusDot = _root.Q("library__status-dot");

        _searchField?.RegisterValueChangedCallback(_ => Refresh());
        _root.Q<Button>("library__new-generation-btn")?.RegisterCallback<ClickEvent>(_ => _window.ShowGenerationHub());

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

        var ts = new Label(MotionGenWindowV2.TryFormatTimestamp(session.createdAtUtc));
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

        return header;
    }

    private VisualElement CreateClipRow(MotionGenGenerationSession session, MotionGenGenerationItem item)
    {
        var isSelected = session.id == _window.SelectedSessionId && item.id == _window.SelectedGenerationItemId;

        var row = new VisualElement();
        row.AddToClassList("mg-clip-row");
        if (isSelected)
            row.AddToClassList("mg-clip-row--selected");

        var nameLabel = new Label(item.displayName ?? item.clipName ?? "clip");
        nameLabel.AddToClassList("mg-clip-row__name");
        row.Add(nameLabel);

        // Model badge
        var meta = MotionGenWindowV2.ParseMeta(item.metaJson);
        var modelText = GetItemModelLabel(item, meta);
        if (!string.IsNullOrWhiteSpace(modelText))
        {
            var modelLabel = new Label(modelText);
            modelLabel.AddToClassList("mg-clip-row__model");
            row.Add(modelLabel);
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

        // Click to select
        row.RegisterCallback<ClickEvent>(_ =>
        {
            _window.ShowClipInspector(session.id, item.id);
            Refresh();
        });

        // Right-click context menu
        row.RegisterCallback<ContextualMenuPopulateEvent>(evt =>
        {
            evt.menu.AppendAction("Apply to Character", _ =>
            {
                var clip = MotionGenWindowV2.LoadPreferredClip(item);
                if (clip != null)
                    _window.ApplyGeneratedClip(clip);
            });
            evt.menu.AppendAction("Reveal in Explorer", _ =>
            {
                MotionGenWindowV2.RevealExport(item.externalBvhPath);
            });
            evt.menu.AppendAction("Open in Animation Window", _ =>
            {
                var clip = MotionGenWindowV2.LoadSourceClip(item);
                if (clip != null)
                    _window.OpenAnimationWindow(clip);
            });
        });

        return row;
    }

    private bool MatchesFilter(MotionGenGenerationSession session, MotionGenGenerationItem item, string filter)
    {
        if (string.IsNullOrEmpty(filter)) return true;
        var f = filter.ToLowerInvariant();
        return (item.displayName ?? "").ToLowerInvariant().Contains(f)
            || (session.prompt ?? "").ToLowerInvariant().Contains(f)
            || (session.generationName ?? "").ToLowerInvariant().Contains(f);
    }

    private static string GetItemModelLabel(MotionGenGenerationItem item, MotionGenWindowV2.MotionReplyMeta meta)
    {
        if (item.isCompositionResult && !string.IsNullOrWhiteSpace(item.compositionSegmentModel))
            return item.compositionSegmentModel;
        return meta?.model;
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
