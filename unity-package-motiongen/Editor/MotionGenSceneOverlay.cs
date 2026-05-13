#if UNITY_EDITOR
using System.Linq;
using UnityEditor;
using UnityEngine;
using MotionGen;
namespace MotionGen.Editor;


public class MotionGenSceneOverlay
{
    private readonly MotionGenWindow _window;

    public MotionGenSceneOverlay(MotionGenWindow window)
    {
        _window = window;
    }

    public void OnSceneGUI(SceneView sceneView)
    {
        // Only draw when we have a clip inspector with the Path tool active
        var pathTool = GetActivePathTool();
        if (pathTool == null || !pathTool.ShowPathOverlay)
            return;

        var animator = _window.SelectedAnimator;
        if (animator == null) return;

        var item = _window.GetSelectedHistoryItem();
        var clip = MotionGenWindow.LoadSourceClip(item);
        if (clip == null) return;

        DrawGeneratedPathOverlay(pathTool);
        DrawCorrectedPathOverlay(pathTool);
        DrawCurrentPreviewMarker(animator);
        DrawPathKeyHandles(pathTool);
    }

    private PathToolPanel GetActivePathTool()
    {
        // Access the path tool panel through the window
        // This is set when the path tool tab is active in the clip inspector
        return _window.ActivePathToolPanel;
    }

    private void DrawGeneratedPathOverlay(PathToolPanel pathTool)
    {
        var samples = pathTool.GeneratedPathSamples;
        if (samples == null || samples.Count < 2) return;

        Handles.color = new Color(1f, 1f, 1f, 0.35f);
        Handles.DrawAAPolyLine(4f, samples.ToArray());
        Handles.SphereHandleCap(0, samples[0], Quaternion.identity, 0.05f, EventType.Repaint);
        Handles.SphereHandleCap(0, samples[samples.Count - 1], Quaternion.identity, 0.05f, EventType.Repaint);
    }

    private void DrawCorrectedPathOverlay(PathToolPanel pathTool)
    {
        var keys = pathTool.PathEditKeys;
        if (keys == null || keys.Count < 2) return;

        Handles.color = new Color(0.2f, 0.8f, 0.3f, 0.95f);
        Handles.DrawAAPolyLine(5f, keys.Select(k => k.position).ToArray());
    }

    private void DrawCurrentPreviewMarker(Animator animator)
    {
        var hips = animator.GetBoneTransform(HumanBodyBones.Hips);
        var pos = hips != null ? hips.position
            : (animator.avatar != null && animator.avatar.isHuman) ? animator.rootPosition
            : animator.transform.position;

        Handles.color = Color.cyan;
        Handles.SphereHandleCap(0, pos, Quaternion.identity, 0.06f, EventType.Repaint);
    }

    private void DrawPathKeyHandles(PathToolPanel pathTool)
    {
        var keys = pathTool.PathEditKeys;
        if (keys == null || keys.Count == 0) return;

        var selectedIndex = pathTool.SelectedPathKeyIndex;

        for (var i = 0; i < keys.Count; i++)
        {
            var key = keys[i];
            var handleSize = HandleUtility.GetHandleSize(key.position) * 0.08f;
            Handles.color = i == selectedIndex ? Color.yellow : Color.green;

            if (Handles.Button(key.position, Quaternion.identity, handleSize, handleSize, Handles.SphereHandleCap))
                pathTool.SelectedPathKeyIndex = i;

            if (i != selectedIndex) continue;

            EditorGUI.BeginChangeCheck();
            var nextPosition = Handles.PositionHandle(key.position, Quaternion.identity);
            if (EditorGUI.EndChangeCheck())
            {
                pathTool.OnPathKeyMoved(i, nextPosition);
                SceneView.RepaintAll();
            }
        }
    }
}
#endif
