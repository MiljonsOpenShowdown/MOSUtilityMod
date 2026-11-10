using System.Globalization;
using System.Text;
using HMUI;
using UnityEngine;

namespace MOSUtilityMod.UI
{
    /// <summary>One-shot Info logs describing where the right menu screen and our panel actually are. Main thread only.</summary>
    internal static class PlacementDiagnostics
    {
        private static readonly Vector3[] Corners = new Vector3[4];

        public static void LogPlacement(ScreenSystem screenSystem, RectTransform right, RectTransform ours, RectTransform oursContent)
        {
            var sb = new StringBuilder("MOSUtilityMod placement:");
            sb.Append("\n  ScreenSystem: ").Append(Path(screenSystem != null ? screenSystem.transform : null))
                .Append(" (scene '").Append(screenSystem != null ? screenSystem.gameObject.scene.name : "?").Append("')");
            AppendRect(sb, "rightScreen", right);
            AppendCanvas(sb, "rightScreen", right);
            AppendRect(sb, "ours", ours);
            AppendCanvas(sb, "ours", ours);
            AppendCorners(sb, "ours content (flat, pre-curve)", oursContent);
            Plugin.Log.Info(sb.ToString());
        }

        /// <summary>Logs the view currently on the right screen (e.g. TA Patch Notes on TA's main menu).</summary>
        public static void LogRightScreenView(ViewController view)
        {
            var sb = new StringBuilder("MOSUtilityMod right-screen view: ").Append(view.GetType().FullName);
            var rect = (RectTransform)view.transform;
            AppendRect(sb, "view", rect);
            AppendCanvas(sb, "view", rect);
            AppendCorners(sb, "view (flat, pre-curve)", rect);
            for (int i = 0; i < rect.childCount; i++)
            {
                if (rect.GetChild(i) is RectTransform child && child.gameObject.activeInHierarchy)
                {
                    AppendCorners(sb, "view content '" + child.name + "' (flat, pre-curve)", child);
                }
            }

            Plugin.Log.Info(sb.ToString());
        }

        private static void AppendRect(StringBuilder sb, string label, RectTransform t)
        {
            if (t == null)
            {
                sb.Append("\n  ").Append(label).Append(": <null>");
                return;
            }

            sb.Append("\n  ").Append(label).Append(": ").Append(Path(t)).Append(" activeSelf=").Append(t.gameObject.activeSelf)
                .Append("\n    parent=").Append(Path(t.parent))
                .Append("\n    local pos=").Append(V(t.localPosition)).Append(" rot=").Append(V(t.localEulerAngles)).Append(" scale=").Append(V(t.localScale))
                .Append("\n    world pos=").Append(V(t.position)).Append(" rot=").Append(V(t.eulerAngles)).Append(" lossyScale=").Append(V(t.lossyScale))
                .Append("\n    rect=").Append(V(t.rect.size)).Append(" sizeDelta=").Append(V(t.sizeDelta)).Append(" pivot=").Append(V(t.pivot))
                .Append(" anchorMin=").Append(V(t.anchorMin)).Append(" anchorMax=").Append(V(t.anchorMax)).Append(" anchoredPos3D=").Append(V(t.anchoredPosition3D));
            AppendCorners(sb, label + " rect (flat, pre-curve)", t);
        }

        private static void AppendCanvas(StringBuilder sb, string label, RectTransform t)
        {
            if (t == null)
            {
                return;
            }

            var own = t.GetComponent<Canvas>();
            sb.Append("\n    ").Append(label).Append(" own Canvas: ");
            if (own == null)
            {
                sb.Append("none");
            }
            else
            {
                sb.Append("renderMode=").Append(own.renderMode).Append(" overrideSorting=").Append(own.overrideSorting)
                    .Append(" sortingOrder=").Append(own.sortingOrder).Append(" isRoot=").Append(own.isRootCanvas);
            }

            var ownCurve = t.GetComponent<CurvedCanvasSettings>();
            sb.Append(" own CurvedCanvasSettings: ").Append(ownCurve != null ? F(ownCurve.radius) : "none");

            // What a Graphic below this object resolves (CurvedCanvasSettingsHelper): its canvas' settings, else the root canvas'.
            var canvases = t.GetComponentsInParent<Canvas>(true);
            if (canvases.Length > 0)
            {
                var root = canvases[canvases.Length - 1];
                var rootCurve = root.GetComponent<CurvedCanvasSettings>();
                sb.Append("\n    nearest canvas=").Append(Path(canvases[0].transform))
                    .Append(" root canvas=").Append(Path(root.transform))
                    .Append(" root CurvedCanvasSettings=").Append(rootCurve != null ? F(rootCurve.radius) : "none");
            }

            foreach (var curve in t.GetComponentsInParent<CurvedCanvasSettings>(true))
            {
                sb.Append("\n    CurvedCanvasSettings in parents: ").Append(Path(curve.transform)).Append(" radius=").Append(F(curve.radius));
            }
        }

        private static void AppendCorners(StringBuilder sb, string label, RectTransform t)
        {
            if (t == null)
            {
                return;
            }

            t.GetWorldCorners(Corners);
            sb.Append("\n    ").Append(label).Append(" world corners BL=").Append(V(Corners[0])).Append(" TL=").Append(V(Corners[1]))
                .Append(" TR=").Append(V(Corners[2])).Append(" BR=").Append(V(Corners[3]));
        }

        private static string Path(Transform t)
        {
            if (t == null)
            {
                return "<null>";
            }

            var path = t.name;
            for (var p = t.parent; p != null; p = p.parent)
            {
                path = p.name + "/" + path;
            }

            return path;
        }

        private static string F(float f) => f.ToString("0.###", CultureInfo.InvariantCulture);

        private static string V(Vector2 v) => "(" + F(v.x) + ", " + F(v.y) + ")";

        private static string V(Vector3 v) => "(" + F(v.x) + ", " + F(v.y) + ", " + F(v.z) + ")";
    }
}
