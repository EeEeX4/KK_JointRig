using System;
using System.Reflection;
using UnityEngine;

namespace KK_KneeRig
{
    public partial class KneeRigPlugin
    {
        private Texture2D _toolbarIcon;

        // KKAPI creates and positions the control, including when Studio reloads.
        // Keep the API optional for older installations and the main game.
        private void InstallStudioToolbar()
        {
            if (!KneeReference.InStudio || _toolbarIcon != null) return;
            try
            {
                foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
                {
                    Type t = assembly.GetType("KKAPI.Studio.UI.CustomToolbarButtons");
                    if (t == null) continue;
                    foreach (MethodInfo add in t.GetMethods(BindingFlags.Public | BindingFlags.Static))
                    {
                        if (add.Name != "AddLeftToolbarButton") continue;
                        ParameterInfo[] args = add.GetParameters();
                        if (args.Length != 2 || args[0].ParameterType != typeof(Texture2D)
                            || args[1].ParameterType.FullName != "System.Action") continue;
                        Delegate click = Delegate.CreateDelegate(args[1].ParameterType, this,
                            typeof(KneeRigPlugin).GetMethod("TogglePanel", BindingFlags.NonPublic | BindingFlags.Instance));
                        _toolbarIcon = MakeToolbarIcon();
                        add.Invoke(null, new object[] { _toolbarIcon, click });
                        return;
                    }
                    break;
                }
                Log.LogWarning(Tr(Msg.Toolbar));
            }
            catch (Exception ex)
            {
                Log.LogWarning(Tr(Msg.ToolbarFailed) + ex);
            }
        }

        private void TogglePanel()
        {
            if (this != null) ShowPanel.Value = !ShowPanel.Value;
        }

        // Native-size Studio tile. White articulated limb above a compact RIG caption.
        private static Texture2D MakeToolbarIcon()
        {
            Texture2D icon = new Texture2D(32, 32, TextureFormat.ARGB32, false);
            icon.name = "KK_KneeRig.Toolbar";
            icon.hideFlags = HideFlags.HideAndDontSave;
            icon.wrapMode = TextureWrapMode.Clamp;
            icon.filterMode = FilterMode.Bilinear;
            Vector2 a = new Vector2(7, 5), b = new Vector2(22, 10), c = new Vector2(10, 17);
            string[] caption = {
                "111100111001110", "100100010010000", "100100010010000",
                "111000010010110", "101000010010010", "100100010010010", "100100111001110"
            };
            for (int y = 0; y < 32; y++)
            for (int x = 0; x < 32; x++)
            {
                float bg = Mathf.Lerp(0.44f, 0.24f, y / 31f);
                if (x == 0 || y == 0) bg += 0.07f;
                if (x == 31 || y == 31) bg -= 0.06f;
                Vector2 p = new Vector2(x + 0.5f, y + 0.5f);
                float edge = Mathf.Min(BarDistance(p, a, b), BarDistance(p, c, b)) - 1.55f;
                edge = Mathf.Min(edge, Mathf.Min((p - a).magnitude, (p - c).magnitude) - 2.65f);
                float joint = (p - b).magnitude;
                edge = Mathf.Max(Mathf.Min(edge, joint - 4.45f), 2.05f - joint);
                float ink = Mathf.Clamp01(0.5f - edge);
                if (y >= 23 && y < 30 && x >= 4 && x < 28)
                {
                    int col = (x - 4) * 15 / 24;
                    if (caption[y - 23][col] == '1') ink = 1f;
                }
                float v = Mathf.Lerp(bg, 0.99f, ink);
                icon.SetPixel(x, 31 - y, new Color(v, v, v, 1f));
            }
            icon.Apply(false, true);
            return icon;
        }

        private static float BarDistance(Vector2 p, Vector2 a, Vector2 b)
        {
            Vector2 ab = b - a;
            return (p - a - ab * Mathf.Clamp01(Vector2.Dot(p - a, ab) / ab.sqrMagnitude)).magnitude;
        }
    }
}
