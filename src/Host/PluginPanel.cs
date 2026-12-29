using System;
using System.Globalization;
using BepInEx.Configuration;
using UnityEngine;

namespace KK_KneeRig
{
    public partial class KneeRigPlugin
    {
        private const float PanelWidth = 348f;
        private float _drawScale, _bodyLimit;
        private float _contentHeight = 440f, _viewportHeight;
        private Vector2 _panelScroll;
        private Rect _win = new Rect(340f, 24f, PanelWidth, 0f);
        private bool _resetWinHeight;
        private bool _layoutAdvanced, _layoutAntiClip, _layoutHasProfile;
        private string _studioJointHint = "";
        private static bool _errorLogged;
        private Texture2D _pxTex;
        private readonly System.Collections.Generic.Dictionary<Vector3, Texture2D> _linkTextures =
            new System.Collections.Generic.Dictionary<Vector3, Texture2D>();
        private Texture2D _panelTex, _buttonTex, _hoverTex;
        private GUIStyle _panelStyle, _titleStyle;
        private GUIStyle _jointBtnStyle;
        private GUIStyle _smallLabelStyle;
        private GUIStyle _headBadgeStyle;
        private GUIStyle _foldStyle;

        private int _targetEbId; // 0 = Global
        private ChaControl _targetCharacter;
        private bool _showCharPicker;
        private bool _layoutCharPicker;
        // Keep the exact character displayed at Layout until the click is handled.
        private readonly System.Collections.Generic.List<RigDriver.CharacterChoice> _choices =
            new System.Collections.Generic.List<RigDriver.CharacterChoice>(8);

        private void ToggleTargetRegion(bool editChar, int ebId, RigRegions flag)
        {
            if (editChar)
            {
                CharacterProfile p = RigDriver.GetOrCreateProfile(ebId, _targetCharacter);
                if (p != null)
                {
                    p.Regions ^= flag;
                    RigDriver.ProfileRegionsDirty = true;
                }
                return;
            }
            UpdateGlobalJoints(delegate
            {
                if (flag == RigRegions.KneeL) EnableKneeL.Value = !EnableKneeL.Value;
                else if (flag == RigRegions.KneeR) EnableKneeR.Value = !EnableKneeR.Value;
                else if (flag == RigRegions.ArmL) { EnableArmL.Value = !EnableArmL.Value; SyncLegacyFlags(); }
                else if (flag == RigRegions.ArmR) { EnableArmR.Value = !EnableArmR.Value; SyncLegacyFlags(); }
                else if (flag == RigRegions.ShoulderL) { EnableShoulderL.Value = !EnableShoulderL.Value; SyncLegacyFlags(); }
                else if (flag == RigRegions.ShoulderR) { EnableShoulderR.Value = !EnableShoulderR.Value; SyncLegacyFlags(); }
                else if (flag == RigRegions.AutoClavicleL) { EnableAutoClavicleL.Value = !EnableAutoClavicleL.Value; SyncLegacyFlags(); }
                else if (flag == RigRegions.AutoClavicleR) { EnableAutoClavicleR.Value = !EnableAutoClavicleR.Value; SyncLegacyFlags(); }
                else if (flag == RigRegions.HipL) { EnableHipL.Value = !EnableHipL.Value; SyncLegacyFlags(); }
                else if (flag == RigRegions.HipR) { EnableHipR.Value = !EnableHipR.Value; SyncLegacyFlags(); }
                else if (flag == RigRegions.Waist) EnableWaist.Value = !EnableWaist.Value;
                else if (flag == RigRegions.GarmentAntiClip) EnableGarmentAntiClip.Value = !EnableGarmentAntiClip.Value;
            });
        }

        private void SetTargetAllJoints(bool editChar, int ebId, bool on)
        {
            if (!editChar)
            {
                UpdateGlobalJoints(delegate { SetAllJoints(on); });
                return;
            }
            CharacterProfile p = RigDriver.GetOrCreateProfile(ebId, _targetCharacter);
            if (p == null) return;
            const RigRegions allJoints = RigRegions.KneeL | RigRegions.KneeR
                | RigRegions.ArmL | RigRegions.ArmR
                | RigRegions.ShoulderL | RigRegions.ShoulderR
                | RigRegions.AutoClavicleL | RigRegions.AutoClavicleR
                | RigRegions.HipL | RigRegions.HipR
                | RigRegions.Waist;
            if (on) p.Regions |= allJoints;
            else p.Regions &= ~allJoints;
            RigDriver.ProfileRegionsDirty = true;
        }

        private void ChangePanelScale(int step)
        {
            int percent = step == 0 ? 100 : Mathf.Clamp(Mathf.RoundToInt(UiScale.Value * 100f) + step, 70, 200);
            if (Mathf.Approximately(UiScale.Value, percent / 100f)) return;
            UiScale.Value = percent / 100f;
            if (!Config.SaveOnConfigSet) Config.Save();
        }

        private void DrawPanelHeader()
        {
            GUI.Label(new Rect(11f, 4f, 92f, 30f), PluginName + "\n" + PluginVersion, _titleStyle);
            Color bg = GUI.backgroundColor;
            bool enabledBefore = GUI.enabled;
            GUI.backgroundColor = new Color(0.23f, 0.32f, 0.42f);
            GUI.enabled = enabledBefore && UiScale.Value > 0.7f;
            if (GUI.Button(new Rect(105f, 9f, 21f, 21f), "-", _jointBtnStyle)) ChangePanelScale(-10);
            GUI.enabled = enabledBefore;
            string size = Mathf.RoundToInt(UiScale.Value * 100f) + "%";
            if (GUI.Button(new Rect(128f, 9f, 43f, 21f), size, _jointBtnStyle)) ChangePanelScale(0);
            GUI.enabled = enabledBefore && UiScale.Value < 2f;
            if (GUI.Button(new Rect(173f, 9f, 21f, 21f), "+", _jointBtnStyle)) ChangePanelScale(10);
            GUI.enabled = enabledBefore;
            DrawLanguageButton();
            GUI.backgroundColor = new Color(0.34f, 0.28f, 0.33f);
            if (GUI.Button(new Rect(283f, 9f, 53f, 21f), Tr(Msg.Hide), _jointBtnStyle)) ShowPanel.Value = false;
            GUI.backgroundColor = bg;
        }

        private Msg _dumpMessage = Msg.DumpHint;
        private string _dumpFile;
        private bool _layoutCopy;

        private void ToggleHistory()
        {
            _recordHistory.Value = !DumpHistory.Enabled;
            DumpHistory.Enable(_recordHistory.Value);
            _dumpMessage = DumpHistory.Enabled ? Msg.HistoryStarted : Msg.HistoryCleared;
        }

        private void PanelDump()
        {
            if (_trace != null) { _trace.Stop = true; return; }
            if (_targetEbId != 0 && !RigDriver.IsProfileOwner(_targetEbId, _targetCharacter)) return;
            BeginTrace(_targetEbId);
        }

        // A small nine-slice backing keeps text legible over the scene and joint lines.
        private static Texture2D PanelTile(Color fill, Color border)
        {
            Texture2D tile = new Texture2D(12, 12, TextureFormat.ARGB32, false, true);
            tile.hideFlags = HideFlags.HideAndDontSave;
            tile.wrapMode = TextureWrapMode.Clamp;
            for (int y = 0; y < 12; y++)
            for (int x = 0; x < 12; x++)
            {
                float dx = Mathf.Max(0f, Mathf.Abs(x - 5.5f) - 2f);
                float dy = Mathf.Max(0f, Mathf.Abs(y - 5.5f) - 2f);
                float radius = Mathf.Sqrt(dx * dx + dy * dy);
                Color c = Color.Lerp(fill, border, radius - 2.5f);
                c.a = Mathf.Clamp01(4.5f - radius);
                tile.SetPixel(x, y, c);
            }
            tile.Apply(false, true);
            return tile;
        }

        private static void SetTile(GUIStyle style, Texture2D normal, Texture2D hover)
        {
            style.border = new RectOffset(5, 5, 5, 5);
            style.normal.background = style.onNormal.background = normal;
            style.focused.background = style.onFocused.background = normal;
            style.hover.background = style.onHover.background = hover;
            style.active.background = style.onActive.background = hover;
        }

        private void EnsureUiResources()
        {
            if (_pxTex == null)
            {
                _pxTex = new Texture2D(1, 1, TextureFormat.ARGB32, false);
                _pxTex.SetPixel(0, 0, Color.white);
                _pxTex.Apply();
                _pxTex.hideFlags = HideFlags.HideAndDontSave;
            }
            if (_panelStyle == null)
            {
                _panelTex = PanelTile(new Color32(39, 45, 54, 255), new Color32(82, 91, 103, 255));
                _buttonTex = PanelTile(Color.white, new Color(0.82f, 0.86f, 0.89f));
                _hoverTex = PanelTile(new Color(0.84f, 0.90f, 0.96f), Color.white);
                _panelStyle = new GUIStyle(GUI.skin.window);
                SetTile(_panelStyle, _panelTex, _panelTex);
                _panelStyle.padding = new RectOffset(12, 12, 41, 9);
                _titleStyle = new GUIStyle(GUI.skin.label);
                _titleStyle.alignment = TextAnchor.MiddleLeft;
                _titleStyle.fontStyle = FontStyle.Bold;
                _titleStyle.fontSize = 11;
                _titleStyle.padding = new RectOffset(0, 0, 0, 0);
                _titleStyle.wordWrap = false;
                _titleStyle.normal.textColor = new Color(0.55f, 0.95f, 0.88f);
            }
            if (_jointBtnStyle == null)
            {
                _jointBtnStyle = new GUIStyle(GUI.skin.button);
                SetTile(_jointBtnStyle, _buttonTex, _hoverTex);
                _jointBtnStyle.fontSize = 12;
                _jointBtnStyle.fontStyle = FontStyle.Bold;
                _jointBtnStyle.alignment = TextAnchor.MiddleCenter;
                _jointBtnStyle.wordWrap = false;
                _jointBtnStyle.padding = new RectOffset(2, 2, 1, 1);
                _jointBtnStyle.margin = new RectOffset(0, 0, 0, 0);
            }
            if (_smallLabelStyle == null)
            {
                _smallLabelStyle = new GUIStyle(GUI.skin.label);
                _smallLabelStyle.fontSize = 11;
                _smallLabelStyle.normal.textColor = new Color(0.82f, 0.87f, 0.92f);
                _smallLabelStyle.alignment = TextAnchor.MiddleCenter;
            }
            if (_headBadgeStyle == null)
            {
                _headBadgeStyle = new GUIStyle(GUI.skin.box);
                _headBadgeStyle.fontSize = 10;
                _headBadgeStyle.alignment = TextAnchor.MiddleCenter;
                _headBadgeStyle.normal.textColor = new Color(0.80f, 0.84f, 0.90f, 0.9f);
                _headBadgeStyle.padding = new RectOffset(0, 0, 0, 0);
            }
            if (_foldStyle == null)
            {
                _foldStyle = new GUIStyle(GUI.skin.button);
                _foldStyle.alignment = TextAnchor.MiddleLeft;
                _foldStyle.fontSize = 12;
                _foldStyle.clipping = TextClipping.Clip;
                _foldStyle.wordWrap = false;
                _foldStyle.padding = new RectOffset(8, 6, 2, 2);
            }
            InitPanelFont();
        }

        private void DrawLine(Vector2 a, Vector2 b, float width, Color color)
        {
            if (_pxTex == null || Event.current.type != EventType.Repaint) return;
            Vector2 d = b - a;
            // RotateAroundPivot mixes window and group coordinates under a scaled
            // IMGUI matrix. Cache the fixed links as local, tintable 2x masks.
            const float pad = 2f;
            Rect rect = new Rect(Mathf.Min(a.x, b.x) - pad, Mathf.Min(a.y, b.y) - pad,
                Mathf.Abs(d.x) + 2f * pad, Mathf.Abs(d.y) + 2f * pad);
            Vector3 key = new Vector3(d.x, d.y, width);
            Texture2D tex;
            if (!_linkTextures.TryGetValue(key, out tex))
            {
                int w = Mathf.CeilToInt(rect.width * 2f), h = Mathf.CeilToInt(rect.height * 2f);
                Color32[] pixels = new Color32[w * h];
                float inv = 1f / Mathf.Max(d.sqrMagnitude, 0.001f);
                for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    Vector2 p = new Vector2(rect.x + (x + 0.5f) * 0.5f, rect.y + (y + 0.5f) * 0.5f) - a;
                    float distance = (p - d * Mathf.Clamp01(Vector2.Dot(p, d) * inv)).magnitude;
                    float cover = Mathf.Clamp01(width + 0.5f - 2f * distance);
                    pixels[(h - y - 1) * w + x] = new Color32(255, 255, 255, (byte)(255f * cover));
                }
                tex = new Texture2D(w, h, TextureFormat.ARGB32, false);
                tex.hideFlags = HideFlags.HideAndDontSave;
                tex.wrapMode = TextureWrapMode.Clamp;
                tex.SetPixels32(pixels);
                tex.Apply(false, true);
                _linkTextures.Add(key, tex);
            }
            Color savedColor = GUI.color;
            GUI.color = color;
            GUI.DrawTexture(rect, tex);
            GUI.color = savedColor;
        }

        private void DrawBoxFill(Rect r, Color fill, Color border)
        {
            if (_pxTex == null) return;
            Color saved = GUI.color;
            GUI.color = fill;
            GUI.DrawTexture(r, _pxTex);
            GUI.color = border;
            GUI.DrawTexture(new Rect(r.x, r.y, r.width, 1f), _pxTex);
            GUI.DrawTexture(new Rect(r.x, r.y + r.height - 1f, r.width, 1f), _pxTex);
            GUI.DrawTexture(new Rect(r.x, r.y, 1f, r.height), _pxTex);
            GUI.DrawTexture(new Rect(r.x + r.width - 1f, r.y, 1f, r.height), _pxTex);
            GUI.color = saved;
        }

        private bool DrawJointButton(Rect r, string label, bool isOn, bool masterOn)
        {
            Color savedBg = GUI.backgroundColor;
            Color savedContent = GUI.contentColor;
            if (isOn)
            {
                GUI.backgroundColor = masterOn
                    ? new Color(0.09f, 0.46f, 0.37f)
                    : new Color(0.23f, 0.34f, 0.33f);
                GUI.contentColor = masterOn ? Color.white : new Color(0.82f, 0.86f, 0.84f, 1f);
            }
            else
            {
                GUI.backgroundColor = new Color(0.25f, 0.28f, 0.33f);
                GUI.contentColor = new Color(0.68f, 0.70f, 0.74f, 1f);
            }
            bool clicked = GUI.Button(r, label, _jointBtnStyle);
            GUI.backgroundColor = savedBg;
            GUI.contentColor = savedContent;
            return clicked;
        }

        // BepInEx normally saves on each setting change. A joint edit may also
        // update legacy keys, so persist the complete edit once.
        private delegate void JointEdit();
        private void UpdateGlobalJoints(JointEdit update)
        {
            bool autoSave = Config.SaveOnConfigSet;
            Config.SaveOnConfigSet = false;
            try { update(); }
            finally
            {
                Config.SaveOnConfigSet = autoSave;
                if (autoSave) Config.Save();
            }
        }

        private static void SyncLegacyFlags()
        {
            EnableArms.Value = EnableArmL.Value || EnableArmR.Value;
            EnableShoulders.Value = EnableShoulderL.Value || EnableShoulderR.Value;
            EnableAutoClavicle.Value = EnableAutoClavicleL.Value || EnableAutoClavicleR.Value;
            EnableHips.Value = EnableHipL.Value || EnableHipR.Value;
        }

        private static void SetAllJoints(bool on)
        {
            EnableKneeL.Value = on;
            EnableKneeR.Value = on;
            EnableArmL.Value = on;
            EnableArmR.Value = on;
            EnableShoulderL.Value = on;
            EnableShoulderR.Value = on;
            EnableAutoClavicleL.Value = on;
            EnableAutoClavicleR.Value = on;
            EnableHipL.Value = on;
            EnableHipR.Value = on;
            EnableWaist.Value = on;
            SyncLegacyFlags();
        }

        private static string KneeStatusText(string gate)
        {
            switch (gate)
            {
                case "Bound": return Tr(Msg.Active);
                case "Off": return Tr(Msg.Inactive);
                case "Waiting": return Tr(Msg.Waiting);
                default: return Tr(Msg.NotReady);
            }
        }

        // The diagram edits settings. Report the actual state of the target
        // separately, without changing the character's native joint switches.
        private string StudioJointHint()
        {
            if (!Enabled.Value) return Tr(Msg.DisabledHint);
            if (_choices.Count == 0) return Tr(Msg.TargetHint);
            int id = _targetEbId != 0 ? _targetEbId : _choices[0].Id;
            string left = RigDriver.GetKneeGate(id, true);
            string right = RigDriver.GetKneeGate(id, false);
            if (_targetEbId == 0)
            {
                for (int i = 1; i < _choices.Count; i++)
                {
                    if (RigDriver.GetKneeGate(_choices[i].Id, true) != left
                        || RigDriver.GetKneeGate(_choices[i].Id, false) != right)
                        return Tr(Msg.Mixed);
                }
            }
            if (left == "AbmxUnavailable" || right == "AbmxUnavailable")
                return Tr(Msg.Abmx);
            if (left == "Bound" && right == "Bound") return Tr(Msg.BothActive);
            if (left == "Off" && right == "Off") return Tr(Msg.BothDisabled);
            if (left == "Waiting" && right == "Waiting") return Tr(Msg.BothWaiting);
            return Tr(Msg.LeftState) + KneeStatusText(left) + Tr(Msg.RightState) + KneeStatusText(right);
        }

        private void OnGUI()
        {
            if (!ShowPanel.Value) return;
            int screenWidth = Screen.width;
            int screenHeight = Screen.height;
            if (screenWidth <= 0 || screenHeight <= 0) return;
            EnsureUiResources();
            if (Event.current.type == EventType.Layout || _drawScale <= 0f)
            {
                ApplyLanguage();
                int prevCharCount = _choices.Count;
                RigDriver.GetCharacterList(_choices);
                if (_targetEbId != 0 && !RigDriver.IsProfileOwner(_targetEbId, _targetCharacter))
                {
                    FinishPanelInput();
                    _targetEbId = 0;
                    _targetCharacter = null;
                }
                _resetWinHeight |= _layoutAdvanced != ShowAdvanced.Value
                    || _layoutCharPicker != _showCharPicker
                    || (_showCharPicker && prevCharCount != _choices.Count);
                _layoutCopy = !string.IsNullOrEmpty(_dumpFile);
                _layoutAdvanced = ShowAdvanced.Value;
                _layoutCharPicker = _showCharPicker;
                CharacterProfile profile;
                _layoutHasProfile = RigDriver.TryGetProfile(_targetEbId, out profile)
                    && ReferenceEquals(profile.Character, _targetCharacter);
                _layoutAntiClip = _layoutHasProfile
                    ? (profile.Regions & RigRegions.GarmentAntiClip) != 0 : EnableGarmentAntiClip.Value;
                if (!_layoutAdvanced || (!_layoutAntiClip && IsGarmentEditor())) FinishPanelInput();
                if (KneeReference.InStudio) _studioJointHint = StudioJointHint();
                LayoutPanel(screenWidth, screenHeight);
            }

            float sc = _drawScale;
            float maxW = screenWidth / sc;
            float maxH = screenHeight / sc;
            ClampWindowPosition(maxW, maxH);
            HandleLanguageMenu(Event.current);
            Matrix4x4 old = GUI.matrix;
            GUI.matrix = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, new Vector3(sc, sc, 1f));
            try
            {
                _win = GUILayout.Window(0x4B4E, _win, Draw, "", _panelStyle, GUILayout.Width(PanelWidth));
            }
            finally
            {
                GUI.matrix = old;
                if (Event.current.rawType == EventType.MouseUp && Event.current.button == 0) FlushSlider();
            }
            ClampWindowPosition(maxW, maxH);
            if (Event.current.type == EventType.Repaint)
                UpdatePanelShield(new Rect(_win.x * sc, _win.y * sc, _win.width * sc, _win.height * sc));
        }

        // A header click changes the preference immediately. Only the next
        // layout may change the window matrix or consume a pending resize.
        private void LayoutPanel(int screenWidth, int screenHeight)
        {
            // Fit the frame, never overwrite the user's preferred size on a small display.
            float preferred = UiScale.Value;
            if (float.IsNaN(preferred) || float.IsInfinity(preferred)) preferred = 1f;
            float sc = Mathf.Min(Mathf.Clamp(preferred, 0.7f, 2f),
                Mathf.Min(screenWidth / PanelWidth, screenHeight / 182f));
            float bodyLimit = Mathf.Floor(screenHeight / sc - 92f);
            if (_drawScale != sc || _bodyLimit != bodyLimit)
            {
                if (_drawScale > 0f)
                {
                    _win.x *= _drawScale / sc;
                    _win.y *= _drawScale / sc;
                }
                _drawScale = sc;
                _bodyLimit = bodyLimit;
                _resetWinHeight = true;
            }

            float nextHeight = Mathf.Min(bodyLimit, _contentHeight);
            if (_viewportHeight != nextHeight) _resetWinHeight = true;
            _viewportHeight = nextHeight;
            if (_resetWinHeight)
            {
                _win.height = 0f;
                _resetWinHeight = false;
            }
        }

        private void ClampWindowPosition(float maxW, float maxH)
        {
            _win.x = Mathf.Clamp(_win.x, 0f, Mathf.Max(0f, maxW - _win.width));
            _win.y = Mathf.Clamp(_win.y, 0f, Mathf.Max(0f, maxH - _win.height));
        }

        // XUnity can translate even cached, already localized IMGUI text. Scope
        // the opt-out to this window callback and respect an existing pause.
        private delegate void ChangePause();
        private static class PanelTranslation
        {
            private delegate bool ReadPause();
            private static readonly ReadPause IsPaused;
            private static readonly ChangePause Pause, Resume;

            static PanelTranslation()
            {
                try
                {
                    const string ns = "XUnity.AutoTranslator.Plugin.Core";
                    foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
                    {
                        if (assembly.GetName().Name != ns) continue;
                        var api = assembly.GetType(ns + ".AutoTranslator");
                        var property = api == null ? null : api.GetProperty("Default");
                        object translator = property == null ? null : property.GetValue(null, null);
                        if (translator == null) return;
                        Type type = translator.GetType();
                        var read = type.GetMethod("IsTemporarilyDisabled",
                            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public |
                            System.Reflection.BindingFlags.NonPublic, null, Type.EmptyTypes, null);
                        var pause = type.GetMethod("DisableAutoTranslator", Type.EmptyTypes);
                        var resume = type.GetMethod("EnableAutoTranslator", Type.EmptyTypes);
                        if (read == null || pause == null || resume == null) return;
                        Pause = (ChangePause)Delegate.CreateDelegate(typeof(ChangePause), translator, pause);
                        Resume = (ChangePause)Delegate.CreateDelegate(typeof(ChangePause), translator, resume);
                        IsPaused = (ReadPause)Delegate.CreateDelegate(typeof(ReadPause), translator, read);
                        return;
                    }
                }
                catch (Exception ex)
                {
                    Log.LogWarning("Optional XUnity panel integration unavailable: " + ex.Message);
                }
            }

            internal static ChangePause Suspend()
            {
                if (IsPaused == null || IsPaused()) return null;
                Pause();
                return Resume;
            }
        }

        private void Draw(int id)
        {
            ChangePause resume = PanelTranslation.Suspend();
            try { DrawContents(); }
            finally { if (resume != null) resume(); }
        }

        private void DrawContents()
        {
            DrawPanelHeader();
            bool masterOn = Enabled.Value;

            bool editChar = _targetEbId != 0;
            CharacterProfile activeProfile = null;
            if (editChar && RigDriver.IsProfileOwner(_targetEbId, _targetCharacter))
            {
                RigDriver.TryGetProfile(_targetEbId, out activeProfile);
                if (activeProfile != null && !ReferenceEquals(activeProfile.Character, _targetCharacter))
                    activeProfile = null;
            }
            RigRegions viewRegions = (editChar && activeProfile != null)
                ? activeProfile.Regions
                : GetEnabledRegionsIgnoringMaster();
            float viewClavStr = (editChar && activeProfile != null)
                ? activeProfile.AutoClavicleStrength : AutoClavicleStrength.Value;
            bool viewClavPin = (editChar && activeProfile != null)
                ? activeProfile.AutoClaviclePinHand : AutoClaviclePinHand.Value;
            float viewCrotchClipGain = (editChar && activeProfile != null)
                ? activeProfile.CrotchAntiClipGain : CrotchAntiClipGain.Value;
            float viewAntiClipGain = (editChar && activeProfile != null)
                ? activeProfile.GarmentAntiClipGain : GarmentAntiClipGain.Value;
            float viewElbowClipGain = (editChar && activeProfile != null)
                ? activeProfile.ElbowAntiClipGain : ElbowAntiClipGain.Value;
            float viewThighShelfGain = (editChar && activeProfile != null)
                ? activeProfile.ThighShelfGain : ThighShelfGain.Value;
            float viewHipJcmGain = (editChar && activeProfile != null)
                ? activeProfile.HipJcmGain : HipJcmGain.Value;
            float viewHipFoldStrength = (editChar && activeProfile != null)
                ? activeProfile.HipFoldStrength : HipFoldStrength.Value;
            float viewHipPullStrength = (editChar && activeProfile != null)
                ? activeProfile.HipPullStrength : HipPullStrength.Value;
            bool viewAntiClipOn = (viewRegions & RigRegions.GarmentAntiClip) != 0;

            // Top control bar
            GUILayout.BeginHorizontal();
            Color savedBg = GUI.backgroundColor;
            GUI.backgroundColor = masterOn
                ? new Color(0.09f, 0.46f, 0.37f)
                : new Color(0.64f, 0.26f, 0.23f);
            if (GUILayout.Button(masterOn ? Tr(Msg.Enabled) : Tr(Msg.Disabled), _jointBtnStyle, GUILayout.Height(24f), GUILayout.Width(96f)))
            {
                Enabled.Value = !masterOn;
                masterOn = Enabled.Value;
            }
            GUI.backgroundColor = savedBg;
            GUILayout.FlexibleSpace();
            GUILayout.Label(editChar ? Tr(Msg.Character) : Tr(Msg.Global), _smallLabelStyle, GUILayout.Width(64f), GUILayout.Height(24f));
            GUI.backgroundColor = new Color(0.24f, 0.33f, 0.43f);
            if (GUILayout.Button(Tr(Msg.AllOn), _jointBtnStyle, GUILayout.Height(24f), GUILayout.Width(60f)))
                SetTargetAllJoints(editChar, _targetEbId, true);
            GUILayout.Space(5f);
            if (GUILayout.Button(Tr(Msg.AllOff), _jointBtnStyle, GUILayout.Height(24f), GUILayout.Width(60f)))
                SetTargetAllJoints(editChar, _targetEbId, false);
            GUI.backgroundColor = savedBg;
            GUILayout.EndHorizontal();
            GUILayout.Space(6f);
            _panelScroll = GUILayout.BeginScrollView(_panelScroll, false, false, GUIStyle.none,
                GUI.skin.verticalScrollbar, GUILayout.Width(324f), GUILayout.Height(_viewportHeight));
            GUILayout.BeginVertical(GUILayout.Width(302f));

            // Expandable Target Dropdown (Global + all characters in scene)
            string currentTargetName = Tr(Msg.DefaultTarget);
            if (editChar)
            {
                for (int ci = 0; ci < _choices.Count; ci++)
                {
                    if (_choices[ci].Id == _targetEbId)
                    {
                        currentTargetName = _choices[ci].Name;
                        break;
                    }
                }
                if (activeProfile != null) currentTargetName += " *";
            }
            GUILayout.BeginHorizontal();
            GUI.backgroundColor = editChar
                ? new Color(0.26f, 0.56f, 0.86f, 1.0f)
                : new Color(0.30f, 0.34f, 0.40f, 0.95f);
            if (GUILayout.Button((_layoutCharPicker ? "▾ " : "▸ ") + Tr(Msg.Target) + currentTargetName, _foldStyle, GUILayout.Height(22f)))
            {
                _showCharPicker = !_layoutCharPicker;
                _resetWinHeight = true;
            }
            GUI.backgroundColor = savedBg;
            if (_layoutHasProfile)
            {
                GUI.backgroundColor = new Color(0.24f, 0.33f, 0.43f);
                if (GUILayout.Button(Tr(Msg.Reset), _jointBtnStyle, GUILayout.Height(22f), GUILayout.Width(64f)))
                {
                    FinishPanelInput();
                    RigDriver.ResetProfile(_targetEbId, _targetCharacter);
                }
                GUI.backgroundColor = savedBg;
            }
            GUILayout.EndHorizontal();

            if (_layoutCharPicker)
            {
                GUILayout.BeginVertical(GUI.skin.box);
                GUI.backgroundColor = !editChar
                    ? new Color(0.26f, 0.56f, 0.86f, 1.0f)
                    : new Color(0.25f, 0.27f, 0.32f, 0.9f);
                if (GUILayout.Button("  " + Tr(Msg.DefaultTarget), _foldStyle, GUILayout.Height(20f)))
                {
                    FinishPanelInput();
                    _targetEbId = 0;
                    _targetCharacter = null;
                    _showCharPicker = false;
                    _resetWinHeight = true;
                }
                for (int ci = 0; ci < _choices.Count; ci++)
                {
                    int cid = _choices[ci].Id;
                    bool isSel = (cid == _targetEbId);
                    bool hasCust = RigDriver.HasProfile(cid);
                    GUI.backgroundColor = isSel
                        ? new Color(0.26f, 0.56f, 0.86f, 1.0f)
                        : new Color(0.25f, 0.27f, 0.32f, 0.9f);
                    string label = "  " + _choices[ci].Name + (hasCust ? Tr(Msg.Custom) : "");
                    if (GUILayout.Button(label, _foldStyle, GUILayout.Height(20f)))
                    {
                        ChaControl target = _choices[ci].Owner;
                        if (RigDriver.IsProfileOwner(cid, target))
                        {
                            FinishPanelInput();
                            _targetEbId = cid;
                            _targetCharacter = target;
                        }
                        _showCharPicker = false;
                        _resetWinHeight = true;
                    }
                }
                GUI.backgroundColor = savedBg;
                GUILayout.EndVertical();
            }

            GUILayout.Space(4f);

            if (KneeReference.InStudio)
                GUILayout.Label(_studioJointHint, _statusStyle, GUILayout.Width(296f));
            // Anatomical Body-Map Canvas (front-facing: screen-left = character Right R, screen-right = character Left L)
            const float cw = 296f;
            const float ch = 276f;
            Rect canvas = GUILayoutUtility.GetRect(cw, ch, GUILayout.Width(cw), GUILayout.Height(ch));
            GUI.BeginGroup(canvas);

            DrawBoxFill(new Rect(0f, 0f, cw, ch),
                new Color(0.09f, 0.11f, 0.14f, 0.78f),
                new Color(0.32f, 0.36f, 0.44f, 0.65f));

            GUI.Label(new Rect(6f, 4f, 84f, 16f), Tr(Msg.Right), _smallLabelStyle);
            GUI.Label(new Rect(cw - 90f, 4f, 84f, 16f), Tr(Msg.Left), _smallLabelStyle);

            // Skeleton key points (front view)
            Vector2 pHead   = new Vector2(148f, 20f);
            Vector2 pNeck   = new Vector2(148f, 46f);
            Vector2 pClavR  = new Vector2(103f, 54f);
            Vector2 pClavL  = new Vector2(193f, 54f);
            Vector2 pShR    = new Vector2(63f,  86f);
            Vector2 pShL    = new Vector2(233f, 86f);
            Vector2 pElbR   = new Vector2(39f,  138f);
            Vector2 pElbL   = new Vector2(257f, 138f);
            Vector2 pHandR  = new Vector2(22f,  188f);
            Vector2 pHandL  = new Vector2(274f, 188f);
            Vector2 pWaist  = new Vector2(148f, 146f);
            Vector2 pPelvis = new Vector2(148f, 182f);
            Vector2 pHipR   = new Vector2(103f, 190f);
            Vector2 pHipL   = new Vector2(193f, 190f);
            Vector2 pKneeR  = new Vector2(103f, 244f);
            Vector2 pKneeL  = new Vector2(193f, 244f);
            Vector2 pFootR  = new Vector2(103f, 268f);
            Vector2 pFootL  = new Vector2(193f, 268f);

            Color lineOff = new Color(0.36f, 0.40f, 0.46f, 0.55f);
            Color lineOn  = masterOn
                ? new Color(0.30f, 0.80f, 0.56f, 0.72f)
                : new Color(0.36f, 0.52f, 0.44f, 0.45f);

            bool onWaist = (viewRegions & RigRegions.Waist) != 0;
            bool onHipR  = (viewRegions & RigRegions.HipR) != 0;
            bool onHipL  = (viewRegions & RigRegions.HipL) != 0;
            bool onClavR = (viewRegions & RigRegions.AutoClavicleR) != 0;
            bool onClavL = (viewRegions & RigRegions.AutoClavicleL) != 0;
            bool onShR   = (viewRegions & RigRegions.ShoulderR) != 0;
            bool onShL   = (viewRegions & RigRegions.ShoulderL) != 0;
            bool onArmR  = (viewRegions & RigRegions.ArmR) != 0;
            bool onArmL  = (viewRegions & RigRegions.ArmL) != 0;
            bool onKneeR = (viewRegions & RigRegions.KneeR) != 0;
            bool onKneeL = (viewRegions & RigRegions.KneeL) != 0;

            // Spine & pelvis
            DrawLine(pHead, pNeck, 2.5f, lineOff);
            DrawLine(pNeck, pWaist, 3.0f, (onWaist) ? lineOn : lineOff);
            DrawLine(pWaist, pPelvis, 3.0f, (onWaist) ? lineOn : lineOff);
            DrawLine(pPelvis, pHipR, 2.5f, (onHipR) ? lineOn : lineOff);
            DrawLine(pPelvis, pHipL, 2.5f, (onHipL) ? lineOn : lineOff);

            // Clavicles & shoulders & arms
            DrawLine(pNeck, pClavR, 2.5f, (onClavR) ? lineOn : lineOff);
            DrawLine(pNeck, pClavL, 2.5f, (onClavL) ? lineOn : lineOff);
            DrawLine(pClavR, pShR, 2.5f, (onShR) ? lineOn : lineOff);
            DrawLine(pClavL, pShL, 2.5f, (onShL) ? lineOn : lineOff);
            DrawLine(pShR, pElbR, 2.5f, (onArmR) ? lineOn : lineOff);
            DrawLine(pShL, pElbL, 2.5f, (onArmL) ? lineOn : lineOff);
            DrawLine(pElbR, pHandR, 2.0f, (onArmR) ? lineOn : lineOff);
            DrawLine(pElbL, pHandL, 2.0f, (onArmL) ? lineOn : lineOff);

            // Legs
            DrawLine(pHipR, pKneeR, 2.8f, onKneeR ? lineOn : lineOff);
            DrawLine(pHipL, pKneeL, 2.8f, onKneeL ? lineOn : lineOff);
            DrawLine(pKneeR, pFootR, 2.2f, onKneeR ? lineOn : lineOff);
            DrawLine(pKneeL, pFootL, 2.2f, onKneeL ? lineOn : lineOff);

            // Head badge
            GUI.Box(new Rect(126f, 8f, 44f, 22f), Tr(Msg.Head), _headBadgeStyle);

            // 11 Joint Buttons
                if (DrawJointButton(new Rect(72f, 42f, 62f, 24f), Tr(Msg.ClavR), onClavR, masterOn))
                    ToggleTargetRegion(editChar, _targetEbId, RigRegions.AutoClavicleR);
                if (DrawJointButton(new Rect(162f, 42f, 62f, 24f), Tr(Msg.ClavL), onClavL, masterOn))
                    ToggleTargetRegion(editChar, _targetEbId, RigRegions.AutoClavicleL);

                if (DrawJointButton(new Rect(34f, 74f, 58f, 24f), Tr(Msg.ShoulderR), onShR, masterOn))
                    ToggleTargetRegion(editChar, _targetEbId, RigRegions.ShoulderR);
                if (DrawJointButton(new Rect(204f, 74f, 58f, 24f), Tr(Msg.ShoulderL), onShL, masterOn))
                    ToggleTargetRegion(editChar, _targetEbId, RigRegions.ShoulderL);

                if (DrawJointButton(new Rect(10f, 126f, 58f, 24f), Tr(Msg.ElbowR), onArmR, masterOn))
                    ToggleTargetRegion(editChar, _targetEbId, RigRegions.ArmR);
                if (DrawJointButton(new Rect(228f, 126f, 58f, 24f), Tr(Msg.ElbowL), onArmL, masterOn))
                    ToggleTargetRegion(editChar, _targetEbId, RigRegions.ArmL);

                if (DrawJointButton(new Rect(115f, 134f, 66f, 24f), Tr(Msg.Spine), onWaist, masterOn))
                    ToggleTargetRegion(editChar, _targetEbId, RigRegions.Waist);

                if (DrawJointButton(new Rect(74f, 178f, 58f, 24f), Tr(Msg.HipR), onHipR, masterOn))
                    ToggleTargetRegion(editChar, _targetEbId, RigRegions.HipR);
                if (DrawJointButton(new Rect(164f, 178f, 58f, 24f), Tr(Msg.HipL), onHipL, masterOn))
                    ToggleTargetRegion(editChar, _targetEbId, RigRegions.HipL);

            if (DrawJointButton(new Rect(74f, 232f, 58f, 24f), Tr(Msg.KneeR), onKneeR, masterOn))
                ToggleTargetRegion(editChar, _targetEbId, RigRegions.KneeR);
            if (DrawJointButton(new Rect(164f, 232f, 58f, 24f), Tr(Msg.KneeL), onKneeL, masterOn))
                ToggleTargetRegion(editChar, _targetEbId, RigRegions.KneeL);

            GUI.EndGroup();

            GUILayout.Space(4f);

            // Adjustment controls
            if (GUILayout.Button((_layoutAdvanced ? "▾ " : "▸ ") + Tr(Msg.Advanced), _foldStyle, GUILayout.Height(22f)))
            {
                ShowAdvanced.Value = !_layoutAdvanced;
                _resetWinHeight = true;
            }
            if (_layoutAdvanced)
            {
                NumRow(Tr(Msg.Clavicle), AutoClavicleStrength, viewClavStr, 0.1f, 0f, 1.2f, "0.0");
                bool nextPin = GUILayout.Toggle(viewClavPin, Tr(Msg.Pin), _toggleStyle);
                if (nextPin != viewClavPin)
                {
                    if (editChar)
                    {
                        CharacterProfile p = RigDriver.GetOrCreateProfile(_targetEbId, _targetCharacter);
                        if (p != null) p.AutoClaviclePinHand = nextPin;
                    }
                    else AutoClaviclePinHand.Value = nextPin;
                }
                bool nextAntiClip = GUILayout.Toggle(viewAntiClipOn, Tr(Msg.Clothing), _toggleStyle);
                if (nextAntiClip != viewAntiClipOn)
                {
                    ToggleTargetRegion(editChar, _targetEbId, RigRegions.GarmentAntiClip);
                    _resetWinHeight = true;
                }
                if (_layoutAntiClip)
                {
                    SliderRow(Tr(Msg.Underwear), CrotchAntiClipGain, viewCrotchClipGain, 0f, 2.5f, "0.00");
                    SliderRow(Tr(Msg.Stockings), GarmentAntiClipGain, viewAntiClipGain, 0f, 2.5f, "0.00");
                    SliderRow(Tr(Msg.Sleeves), ElbowAntiClipGain, viewElbowClipGain, 0f, 2.5f, "0.00");
                }
                SliderRow(Tr(Msg.Thigh), ThighShelfGain, viewThighShelfGain, 0f, 1.5f, "0.00");
                SliderRow(Tr(Msg.Hip), HipJcmGain, viewHipJcmGain, HipGainRange.MinValue, HipGainRange.MaxValue, "0.00");
                SliderRow(Tr(Msg.HipFold), HipFoldStrength, viewHipFoldStrength, HipGainRange.MinValue, HipGainRange.MaxValue, "0.00");
                SliderRow(Tr(Msg.HipPull), HipPullStrength, viewHipPullStrength, HipGainRange.MinValue, HipGainRange.MaxValue, "0.00");
            }

            GUILayout.Space(4f);
            GUILayout.BeginHorizontal();
            bool wasEnabled = GUI.enabled;
            GUI.backgroundColor = new Color(0.24f, 0.33f, 0.43f);
            if (GUILayout.Button(_trace == null ? Tr(Msg.Export) : Tr(Msg.Stop), _jointBtnStyle, GUILayout.Height(24f), GUILayout.Width(96f)))
                PanelDump();
            GUI.enabled = wasEnabled && _trace == null;
            if (GUILayout.Button(DumpHistory.Enabled ? Tr(Msg.HistoryOn) : Tr(Msg.HistoryOff), _jointBtnStyle, GUILayout.Height(24f), GUILayout.Width(100f)))
                ToggleHistory();
            GUI.enabled = wasEnabled;
            GUILayout.FlexibleSpace();
            if (_layoutCopy && GUILayout.Button(Tr(Msg.Copy), _jointBtnStyle, GUILayout.Width(86f), GUILayout.Height(24f)) && !string.IsNullOrEmpty(_dumpFile))
            {
                GUIUtility.systemCopyBuffer = _dumpFile;
                _dumpMessage = Msg.Copied;
            }
            GUILayout.EndHorizontal();
            GUI.backgroundColor = savedBg;
            GUILayout.Label(Tr(_dumpMessage), _statusStyle, GUILayout.Width(296f), GUILayout.MinHeight(18f));
            GUILayout.EndVertical();
            // Unity 5.6 collapses a MaxHeight-only scroll view to a single line.
            // Measure the actual content after drawing and size the next layout.
            if (Event.current.type == EventType.Repaint)
                _contentHeight = Mathf.Max(96f, Mathf.Ceil(GUILayoutUtility.GetLastRect().yMax) + 3f);
            GUILayout.EndScrollView();
            PaintLanguageMenu();
            GUI.DragWindow(new Rect(0f, 0f, 102f, 37f));
        }

        private ConfigEntry<float> _editEntry;
        private string _editText, _editInitial;
        private float _editMin, _editMax, _sliderRetryAfter;
        private bool _editNeedFocus, _sliderPending;
        private const string EditCtrlName = "KK_KneeRig_NumEdit";

        private bool IsGarmentEditor()
        {
            return _editEntry != null && (_editEntry == CrotchAntiClipGain
                || _editEntry == GarmentAntiClipGain || _editEntry == ElbowAntiClipGain);
        }

        private void WriteNumber(ConfigEntry<float> entry, float value, bool slider)
        {
            if (_targetEbId != 0)
            {
                CharacterProfile p = RigDriver.GetOrCreateProfile(_targetEbId, _targetCharacter);
                if (p == null) return;
                if (entry == AutoClavicleStrength) p.AutoClavicleStrength = value;
                else if (entry == CrotchAntiClipGain) p.CrotchAntiClipGain = value;
                else if (entry == GarmentAntiClipGain) p.GarmentAntiClipGain = value;
                else if (entry == ElbowAntiClipGain) p.ElbowAntiClipGain = value;
                else if (entry == ThighShelfGain) p.ThighShelfGain = value;
                else if (entry == HipJcmGain) p.HipJcmGain = value;
                else if (entry == HipFoldStrength) p.HipFoldStrength = value;
                else if (entry == HipPullStrength) p.HipPullStrength = value;
                return;
            }
            if (!slider)
            {
                entry.Value = value;
                return;
            }

            // Suppress only this setter. Never leave auto-save off between
            // IMGUI events, even when Unity loses the release event.
            bool autoSave = Config.SaveOnConfigSet;
            Config.SaveOnConfigSet = false;
            try
            {
                _sliderPending = true;
                entry.Value = value;
            }
            finally { Config.SaveOnConfigSet = autoSave; }
        }

        private void OnPanelVisibilityChanged(object sender, EventArgs args)
        {
            if (!ShowPanel.Value) _languageMenuOpen = false;
            // BepInEx saves the whole file before raising SettingChanged.
            // A shortcut that hides the panel mid-drag has already flushed it.
            if (!ShowPanel.Value && Config.SaveOnConfigSet)
            {
                _sliderPending = false;
                _sliderRetryAfter = 0f;
            }
        }

        private void FlushSlider()
        {
            if (!_sliderPending || (_sliderRetryAfter > 0f && Time.realtimeSinceStartup < _sliderRetryAfter)) return;
            try
            {
                Config.Save();
                _sliderPending = false;
                _sliderRetryAfter = 0f;
            }
            catch (Exception e)
            {
                // Keep the pending value without retrying a failed disk write every frame.
                if (_sliderRetryAfter == 0f) Log.LogError(Tr(Msg.SliderError) + e.Message);
                _sliderRetryAfter = Time.realtimeSinceStartup + 5f;
            }
        }

        private void FinishPanelInput()
        {
            if (_editEntry != null) FinishNumber(true);
            FlushSlider();
        }

        private void FinishNumber(bool commit)
        {
            ConfigEntry<float> entry = _editEntry;
            string text = _editText;
            bool changed = text != _editInitial;
            _editEntry = null;
            _editText = _editInitial = null;
            _editNeedFocus = false;
            float parsed;
            if (commit && changed
                && float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out parsed)
                && !float.IsNaN(parsed) && !float.IsInfinity(parsed))
                WriteNumber(entry, Mathf.Clamp(parsed, _editMin, _editMax), false);
        }

        private void SliderRow(string label, ConfigEntry<float> entry, float v, float min, float max, string fmt)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label(label, _sliderLabel, GUILayout.Width(104f));
            float clampedIn = Mathf.Clamp(v, min, max);
            float sliderOut = GUILayout.HorizontalSlider(clampedIn, min, max, GUILayout.Width(128f));
            if (Mathf.Abs(sliderOut - clampedIn) > 1e-4f)
            {
                if (_editEntry == entry) FinishNumber(false);
                v = Mathf.Clamp(sliderOut, min, max);
                WriteNumber(entry, v, true);
            }
            EditNumber(entry, v, min, max, fmt, true);
            GUILayout.EndHorizontal();
        }

        private void NumRow(string label, ConfigEntry<float> entry, float v, float step, float min, float max, string fmt)
        {
            float d = Event.current.shift ? step * 5f : step;
            GUILayout.BeginHorizontal();
            GUILayout.Label(label, _sliderLabel, GUILayout.Width(170f));
            bool minus = GUILayout.Button("-", GUILayout.Width(24f));
            EditNumber(entry, v, min, max, fmt, false);
            bool plus = GUILayout.Button("+", GUILayout.Width(24f));
            if (minus || plus)
            {
                float next = Mathf.Clamp(Mathf.Clamp(v, min, max) + (plus ? d : -d), min, max);
                if (next != v) WriteNumber(entry, next, false);
            }
            GUILayout.EndHorizontal();
        }

        private void EditNumber(ConfigEntry<float> entry, float v, float min, float max, string fmt, bool multiplier)
        {
            Rect field = GUILayoutUtility.GetRect(52f, 18f);
            if (_editEntry != entry)
            {
                string value = v.ToString(fmt, CultureInfo.InvariantCulture);
                if (GUI.Button(field, multiplier ? value + "x" : value))
                {
                    if (_editEntry != null) FinishNumber(true);
                    _editEntry = entry;
                    _editText = _editInitial = value;
                    _editMin = min;
                    _editMax = max;
                    _editNeedFocus = true;
                }
                return;
            }

            Event ev = Event.current;
            bool key = ev.type == EventType.KeyDown;
            bool cancel = key && ev.keyCode == KeyCode.Escape;
            bool enter = key && (ev.keyCode == KeyCode.Return || ev.keyCode == KeyCode.KeypadEnter);
            // Most buttons take mouse capture without taking keyboard focus.
            bool outside = ev.rawType == EventType.MouseDown
                && (ev.type == EventType.Used || !field.Contains(ev.mousePosition));
            if (enter || cancel) ev.Use();
            GUI.SetNextControlName(EditCtrlName);
            _editText = GUI.TextField(field, _editText);
            if (_editNeedFocus && ev.type == EventType.Repaint)
            {
                GUI.FocusControl(EditCtrlName);
                _editNeedFocus = false;
            }
            else if (cancel || enter || outside ||
                (ev.type == EventType.Repaint && GUI.GetNameOfFocusedControl() != EditCtrlName))
            {
                if (GUI.GetNameOfFocusedControl() == EditCtrlName) GUI.FocusControl("");
                FinishNumber(!cancel);
            }
        }
    }
}
