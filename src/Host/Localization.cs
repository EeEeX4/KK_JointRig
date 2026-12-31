using System;
using System.Globalization;
using BepInEx.Configuration;
using UnityEngine;

[assembly: System.Reflection.AssemblyVersion(KK_KneeRig.KneeRigPlugin.PluginVersion)]
[assembly: System.Reflection.AssemblyFileVersion(KK_KneeRig.KneeRigPlugin.PluginVersion)]
[assembly: System.Reflection.AssemblyInformationalVersion(KK_KneeRig.KneeRigPlugin.PluginVersion)]

namespace KK_KneeRig
{
    public partial class KneeRigPlugin
    {
        internal enum PanelLanguage { Auto, Chinese, English, Japanese, Korean }
        private ConfigEntry<PanelLanguage> _language;
        private static PanelLanguage _activeLanguage;
        private PanelLanguage _systemLanguage;
        private GUIStyle _toggleStyle, _sliderLabel, _statusStyle;
        private Font _panelFont;
        private bool _fontReady;

        private static PanelLanguage ResolveLanguage(string culture)
        {
            string code = (culture ?? "").Split('-', '_')[0].ToLowerInvariant();
            switch (code)
            {
                case "zh": return PanelLanguage.Chinese;
                case "ja": return PanelLanguage.Japanese;
                case "ko": return PanelLanguage.Korean;
                default: return PanelLanguage.English;
            }
        }

        private void BindLanguage()
        {
            // Unity's Mono can return an empty UI culture on Windows.
            string system = Application.systemLanguage.ToString();
            if (system.StartsWith("Chinese", StringComparison.Ordinal)) _systemLanguage = PanelLanguage.Chinese;
            else if (system == "Japanese") _systemLanguage = PanelLanguage.Japanese;
            else if (system == "Korean") _systemLanguage = PanelLanguage.Korean;
            else if (system == "Unknown") _systemLanguage = ResolveLanguage(CultureInfo.CurrentUICulture.Name);
            else _systemLanguage = PanelLanguage.English;
            _activeLanguage = _systemLanguage;
            // The saved preference is unavailable until this entry has been bound.
            // Make this one tooltip readable even before the user can choose a language.
            int tip = (int)Msg.LanguageTip;
            string help = string.Join("\n", new string[] {
                Messages[tip, 0], Messages[tip, 1], Messages[tip, 2], Messages[tip, 3]
            });
            _language = Config.Bind("ui", "Language", PanelLanguage.Auto,
                new ConfigDescription(help, null,
                    new System.ComponentModel.DisplayNameAttribute("Language / 语言 / 言語 / 언어")));
            ApplyLanguage();
        }

        // Switch at the start of a layout pass so every GUI event uses the same text.
        private void ApplyLanguage()
        {
            PanelLanguage next = _language.Value;
            if ((int)next < 1 || (int)next > 4) next = _systemLanguage;
            if (_activeLanguage == next) return;
            _activeLanguage = next;
            _resetWinHeight = true;
        }

        private void SelectLanguage(PanelLanguage value)
        {
            if (_language.Value == value) return;
            FinishPanelInput();
            _language.Value = value;
            if (!Config.SaveOnConfigSet) Config.Save();
        }

        private bool _languageMenuOpen;
        private static readonly string[] LanguageNames = { "Auto", "中文", "English", "日本語", "한국어" };
        private static readonly Rect LanguageButtonRect = new Rect(201f, 9f, 76f, 21f);
        private const float LanguageRowHeight = 23f;
        private static readonly Rect LanguageMenuRect = new Rect(LanguageButtonRect.xMax - 104f,
            LanguageButtonRect.yMax + 3f, 104f, 8f + LanguageRowHeight * LanguageNames.Length);

        private void DrawLanguageButton()
        {
            GUI.backgroundColor = _languageMenuOpen
                ? new Color(0.09f, 0.46f, 0.37f) : new Color(0.23f, 0.32f, 0.42f);
            string label = LanguageNames[(int)_activeLanguage] + (_languageMenuOpen ? "  ▴" : "  ▾");
            if (GUI.Button(LanguageButtonRect, label, _jointBtnStyle))
            {
                FinishPanelInput();
                _languageMenuOpen = !_languageMenuOpen;
            }
        }

        private static Rect LanguageRow(int i)
        {
            return new Rect(LanguageMenuRect.x + 4f, LanguageMenuRect.y + 4f + i * LanguageRowHeight,
                LanguageMenuRect.width - 8f, LanguageRowHeight - 1f);
        }

        // Handle the overlay before the window's scroll view and joint controls.
        private void HandleLanguageMenu(Event ev)
        {
            if (!_languageMenuOpen) return;
            if (ev.type == EventType.KeyDown && ev.keyCode == KeyCode.Escape)
            {
                _languageMenuOpen = false;
                ev.Use();
                return;
            }
            if (ev.type != EventType.MouseDown && ev.type != EventType.ScrollWheel) return;
            Vector2 point = ev.mousePosition / _drawScale - new Vector2(_win.x, _win.y);
            if (ev.type == EventType.ScrollWheel)
            {
                if (LanguageMenuRect.Contains(point)) ev.Use();
                return;
            }
            if (LanguageButtonRect.Contains(point)) return; // Let the header button toggle itself.
            _languageMenuOpen = false;
            if (!LanguageMenuRect.Contains(point))
            {
                // A dismissal click in the body must not change a joint.
                if (point.y >= LanguageMenuRect.y && _win.Contains(ev.mousePosition / _drawScale)) ev.Use();
                return;
            }
            if (ev.button == 0)
            {
                for (int i = 0; i < LanguageNames.Length; i++)
                {
                    if (!LanguageRow(i).Contains(point)) continue;
                    SelectLanguage((PanelLanguage)i);
                    break;
                }
            }
            ev.Use();
        }

        // Render last, outside the scroll view. No layout space or extra input controls.
        private void PaintLanguageMenu()
        {
            if (!_languageMenuOpen || Event.current.type != EventType.Repaint) return;
            Color saved = GUI.backgroundColor;
            GUI.backgroundColor = Color.white;
            GUI.Box(LanguageMenuRect, GUIContent.none, _panelStyle);
            for (int i = 0; i < LanguageNames.Length; i++)
            {
                Rect row = LanguageRow(i);
                bool selected = (int)_language.Value == i;
                GUI.backgroundColor = selected ? new Color(0.09f, 0.46f, 0.37f)
                    : row.Contains(Event.current.mousePosition) ? new Color(0.31f, 0.43f, 0.55f)
                    : new Color(0.20f, 0.26f, 0.34f);
                string label = i == 0 ? "Auto · " + LanguageNames[(int)_systemLanguage] : LanguageNames[i];
                GUI.Label(row, label, _jointBtnStyle);
            }
            GUI.backgroundColor = saved;
        }

        private void InitPanelFont()
        {
            if (_fontReady) return;
            _fontReady = true;
            _toggleStyle = new GUIStyle(GUI.skin.toggle);
            _sliderLabel = new GUIStyle(GUI.skin.label);
            _sliderLabel.fontSize = _toggleStyle.fontSize = 12;
            _smallLabelStyle.padding = new RectOffset(0, 0, 0, 0);
            _smallLabelStyle.wordWrap = false;
            _statusStyle = new GUIStyle(_smallLabelStyle);
            _statusStyle.padding = new RectOffset(0, 0, 3, 3);
            _statusStyle.wordWrap = true;
            _statusStyle.stretchWidth = true;
            try
            {
                // Keep the font local to KneeRig. The game and other mods share GUI.skin.
                _panelFont = Font.CreateDynamicFontFromOSFont(new string[] {
                    "Segoe UI", "Microsoft YaHei", "Yu Gothic", "MS Gothic", "Malgun Gothic",
                    "Noto Sans CJK SC", "Noto Sans CJK JP", "Noto Sans CJK KR", "Arial"
                }, 13);
                if (_panelFont == null) return;
                _panelFont.hideFlags = HideFlags.HideAndDontSave;
                _titleStyle.font = _smallLabelStyle.font = _jointBtnStyle.font = _headBadgeStyle.font =
                    _foldStyle.font = _toggleStyle.font = _sliderLabel.font = _statusStyle.font = _panelFont;
            }
            catch (Exception ex) { Log.LogWarning(PluginName + " font fallback: " + ex.Message); }
        }

        private static string Tr(Msg id)
        {
            int col = (int)_activeLanguage - 1;
            return Messages[(int)id, col < 0 || col > 3 ? 1 : col];
        }

        private enum Msg
        {
            Hide,
            DumpHint,
            HistoryStarted,
            HistoryCleared,
            Active,
            Inactive,
            Waiting,
            NotReady,
            DisabledHint,
            TargetHint,
            Mixed,
            Abmx,
            BothActive,
            BothDisabled,
            BothWaiting,
            LeftState,
            RightState,
            Enabled,
            Disabled,
            Character,
            Global,
            AllOn,
            AllOff,
            DefaultTarget,
            Target,
            Reset,
            Custom,
            Right,
            Left,
            Head,
            ClavR,
            ClavL,
            ShoulderR,
            ShoulderL,
            ElbowR,
            ElbowL,
            Spine,
            HipR,
            HipL,
            KneeR,
            KneeL,
            Advanced,
            Clavicle,
            Pin,
            Clothing,
            Underwear,
            Stockings,
            Sleeves,
            Thigh,
            Hip,
            HipFold,
            HipPull,
            Export,
            Stop,
            HistoryOn,
            HistoryOff,
            Copy,
            Copied,
            Saving,
            Failed,
            Partial,
            ExportFailed,
            NoTarget,
            Tracing,
            SaveTrace,
            TracePartial,
            TraceSaved,
            Category,
            EnableCfg,
            EnableTip,
            PanelCfg,
            PanelTip,
            ShortcutCfg,
            ShortcutTip,
            ScaleCfg,
            ScaleTip,
            Toolbar,
            ToolbarFailed,
            SliderError,
            SideCfg,
            ArmsCfg,
            ShouldersCfg,
            ClavCfg,
            HipsCfg,
            WaistCfg,
            FoldCfg,
            RearCfg,
            CreaseCfg,
            SmoothCfg,
            RearShapeCfg,
            FitCfg,
            ShelfCfg,
            SizeCfg,
            SlideCfg,
            DepthCfg,
            SpinCfg,
            WidthCfg,
            BonesCfg,
            SockCfg,
            CacheCfg,
            QuietCfg,
            InitCfg,
            ModeCfg,
            ShowCfg,
            HistCfg,
            KneeLeftCfg,
            KneeRightCfg,
            ArmLeftCfg,
            ArmRightCfg,
            ShoulderLeftCfg,
            ShoulderRightCfg,
            ClavLeftCfg,
            ClavRightCfg,
            HipLeftCfg,
            HipRightCfg,
            LanguageTip,
        }

        // Simplified Chinese, English, Japanese, Korean. Keep the row order in sync with Msg.
        private static readonly string[,] Messages = {
            { "隐藏", "Hide", "隠す", "숨기기" }, // Hide
            { "导出当前快照并追踪 12 秒，可提前停止", "Save a snapshot and trace up to 12 seconds.", "現在の状態を保存し、最長12秒間記録します", "현재 상태를 저장하고 최대 12초간 기록합니다" }, // DumpHint
            { "常驻记录已开启", "History enabled.", "履歴の記録を開始しました", "기록을 시작했습니다" }, // HistoryStarted
            { "常驻记录已关闭，内存历史已清空", "History disabled and cleared.", "履歴の記録を停止し、履歴を消去しました", "기록을 중지하고 저장된 내역을 지웠습니다" }, // HistoryCleared
            { "已生效", "Active", "有効", "적용됨" }, // Active
            { "修正已关闭", "Off", "無効", "꺼짐" }, // Inactive
            { "等待蒙皮绑定", "Binding", "バインド待ち", "바인딩 대기" }, // Waiting
            { "尚未就绪", "Not ready", "準備中", "준비 중" }, // NotReady
            { "插件已关闭，图中保留原有设置", PluginName + " is off. Your settings are saved.", "停止中です。各部位の設定は保持されます", "플러그인이 꺼져도 부위별 설정은 유지됩니다" }, // DisabledHint
            { "由上方目标和下方部位开关控制", "Choose a target, then select joints below.", "対象を選び、下の図で部位を切り替えます", "대상을 선택한 후 아래에서 부위를 설정하세요" }, // TargetHint
            { "各角色膝盖状态不同，请在作用对象中选择角色", "Knee settings vary. Select a character.", "膝の状態が異なります。対象を選んでください", "무릎 상태가 다릅니다. 캐릭터를 선택하세요" }, // Mixed
            { "ABMX 接口不可用，骨骼修正已暂停", "ABMX unavailable. Bone corrections paused.", "ABMX に接続できないため骨補正を一時停止中です", "ABMX를 사용할 수 없어 뼈 보정을 일시 중지했습니다" }, // Abmx
            { "双膝补正已生效", "Both knee corrections are active.", "両膝の補正が有効です", "양쪽 무릎 보정이 적용 중입니다" }, // BothActive
            { "插件中的双膝修正已关闭", "Both knees are off in " + PluginName + ".", "両膝の補正はオフです", "양쪽 무릎 보정이 꺼져 있습니다" }, // BothDisabled
            { "双膝正在等待身体蒙皮绑定", "Waiting for both knees to bind.", "両膝のバインドを待っています", "양쪽 무릎 바인딩 대기 중" }, // BothWaiting
            { "左膝", "L knee ", "左膝 ", "왼쪽 무릎 " }, // LeftState
            { "  ·  右膝", "  ·  R knee ", "  ·  右膝 ", "  ·  오른쪽 무릎 " }, // RightState
            { "插件已启用", "Enabled", "有効", "사용 중" }, // Enabled
            { "插件已关闭", "Disabled", "無効", "사용 안 함" }, // Disabled
            { "当前角色", "Character", "選択中", "캐릭터" }, // Character
            { "全局关节", "Global", "全体", "전체" }, // Global
            { "全开", "All on", "全てオン", "모두 켜기" }, // AllOn
            { "全关", "All off", "全てオフ", "모두 끄기" }, // AllOff
            { "全局（默认）", "Global (default)", "全体（既定）", "전체 (기본값)" }, // DefaultTarget
            { "作用对象  ", "Target  ", "対象  ", "대상  " }, // Target
            { "恢复全局", "Reset", "全体設定", "초기화" }, // Reset
            { "  [独立]", "  [Custom]", "  [個別]", "  [개별]" }, // Custom
            { "右侧 (R)", "Right (R)", "右側 (R)", "오른쪽 (R)" }, // Right
            { "左侧 (L)", "Left (L)", "左側 (L)", "왼쪽 (L)" }, // Left
            { "头", "Head", "頭", "머리" }, // Head
            { "R 锁骨", "R Clav.", "R 鎖骨", "R 쇄골" }, // ClavR
            { "L 锁骨", "L Clav.", "L 鎖骨", "L 쇄골" }, // ClavL
            { "R 肩", "R Shldr", "R 肩", "R 어깨" }, // ShoulderR
            { "L 肩", "L Shldr", "L 肩", "L 어깨" }, // ShoulderL
            { "R 肘", "R Elbow", "R 肘", "R 팔꿈치" }, // ElbowR
            { "L 肘", "L Elbow", "L 肘", "L 팔꿈치" }, // ElbowL
            { "腰 / 脊", "Spine", "腰・背骨", "허리·척추" }, // Spine
            { "R 胯", "R Hip", "R 股関節", "R 고관절" }, // HipR
            { "L 胯", "L Hip", "L 股関節", "L 고관절" }, // HipL
            { "R 膝", "R Knee", "R 膝", "R 무릎" }, // KneeR
            { "L 膝", "L Knee", "L 膝", "L 무릎" }, // KneeL
            { "修正强度与衣物防穿模", "Strength and clothing fit", "補正強度と衣装の貫通対策", "보정 강도 및 의상 관통 방지" }, // Advanced
            { "锁骨联动强度", "Clavicle motion", "鎖骨の連動強度", "쇄골 연동 강도" }, // Clavicle
            { "  屈肘时保持手腕位置", "  Keep wrist in place when bending elbow", "  肘を曲げたときに手首の位置を維持", "  팔꿈치를 굽힐 때 손목 위치 유지" }, // Pin
            { "  贴身衣物防穿模", "  Reduce clothing clipping", "  密着した衣装の貫通を軽減", "  밀착 의상 관통 방지" }, // Clothing
            { "内裤防穿模幅度", "Underwear", "下着の補正", "속옷 보정" }, // Underwear
            { "丝袜防穿模幅度", "Stockings", "ストッキング", "스타킹 보정" }, // Stockings
            { "袖子防穿模幅度", "Sleeves", "袖の補正", "소매 보정" }, // Sleeves
            { "膝前大腿凸起", "Thigh above knee", "膝上のふくらみ", "무릎 위 볼륨" }, // Thigh
            { "髋部凹陷矫正", "Hip contour", "腰のくぼみ補正", "골반 윤곽 보정" }, // Hip
            { "臀腿折纹强度", "Hip fold", "お尻のしわ", "엉덩이 주름" }, // HipFold
            { "腿根牵拉强度", "Thigh pull", "脚の付け根の引き", "허벅지 당김" }, // HipPull
            { "导出 Dump", "Export dump", "Dump 出力", "덤프 내보내기" }, // Export
            { "停止并保存", "Stop & save", "停止して保存", "중지 및 저장" }, // Stop
            { "常驻记录：开", "History on", "履歴オン", "기록 켜짐" }, // HistoryOn
            { "常驻记录：关", "History off", "履歴オフ", "기록 꺼짐" }, // HistoryOff
            { "复制路径", "Copy path", "パスをコピー", "경로 복사" }, // Copy
            { "已复制文件路径", "File path copied.", "パスをコピーしました", "파일 경로를 복사했습니다" }, // Copied
            { "正在保存当前快照和历史…", "Saving snapshot and history…", "状態と履歴を保存中…", "현재 상태와 기록을 저장 중…" }, // Saving
            { "诊断失败，请查看日志", "Diagnostics failed. Check the log.", "診断に失敗しました。ログを確認してください", "진단에 실패했습니다. 로그를 확인하세요" }, // Failed
            { "已保存初始快照，追踪未完成", "Snapshot saved. Trace incomplete.", "状態を保存しました。記録は未完了です", "현재 상태를 저장했습니다. 추적은 완료되지 않았습니다" }, // Partial
            { "导出失败，请查看日志", "Export failed. Check the log.", "出力に失敗しました。ログを確認してください", "내보내기에 실패했습니다. 로그를 확인하세요" }, // ExportFailed
            { "已保存快照，未找到可追踪的角色", "Snapshot saved. No character to track.", "保存しました。記録対象が見つかりません", "저장했습니다. 추적할 캐릭터가 없습니다" }, // NoTarget
            { "已保存快照，请复现问题，12 秒后自动结束", "Reproduce the issue now. Trace ends in 12 s.", "問題を再現してください。12秒後に自動停止します", "문제를 재현하세요. 12초 후 자동으로 중지됩니다" }, // Tracing
            { "正在保存深度诊断…", "Saving trace…", "診断記録を保存中…", "진단 기록을 저장 중…" }, // SaveTrace
            { "已保存快照和部分追踪，请查看日志", "Partial trace saved. Check the log.", "一部のみ保存しました。ログを確認してください", "일부만 저장했습니다. 로그를 확인하세요" }, // TracePartial
            { "快照和追踪已保存到同一个 Dump", "Snapshot and trace saved in one dump.", "状態と記録を1つの Dump に保存しました", "현재 상태와 추적을 덤프 파일 하나에 저장했습니다" }, // TraceSaved
            { "关节修正", "Joint correction", "関節補正", "관절 보정" }, // Category
            { "启用关节修正", "Enable joint correction", "関節補正を有効にする", "관절 보정 사용" }, // EnableCfg
            { "控制全局关节修正。关闭时恢复原生状态。", "Disable to restore the game's joint settings.", "オフにするとゲーム標準の状態に戻ります。", "끄면 게임 기본 상태로 돌아갑니다." }, // EnableTip
            { "显示关节面板", "Show joint panel", "関節パネルを表示", "관절 패널 표시" }, // PanelCfg
            { "在游戏按左 Ctrl + K，或在工作室点击 RIG 按钮。", "Press Left Ctrl + K in game or click RIG in Studio.", "ゲームでは左 Ctrl + K、スタジオでは RIG を押します。", "게임에서 왼쪽 Ctrl + K를 누르거나 스튜디오에서 RIG를 클릭하세요." }, // PanelTip
            { "游戏面板快捷键", "Panel shortcut", "パネルのショートカット", "패널 단축키" }, // ShortcutCfg
            { "游戏及角色编辑器中显示或隐藏菜单。默认左 Ctrl + K，工作室仍用 RIG。", "Toggle the panel in game and in the character editor. Default is Left Ctrl + K. Use RIG in Studio.", "ゲームとキャラメイクでパネルを表示・非表示にします。既定は左 Ctrl + K。スタジオでは RIG を使います。", "게임과 캐릭터 에디터에서 패널을 열거나 닫습니다. 기본값은 왼쪽 Ctrl + K입니다. 스튜디오에서는 RIG를 사용하세요." }, // ShortcutTip
            { "面板缩放", "Panel scale", "パネルの倍率", "패널 크기" }, // ScaleCfg
            { "标题栏可调至 70%–200%，点击百分比恢复 100%。", "Use the title bar to set 70–200%. Click the percentage to reset to 100%.", "タイトルバーで70～200%に調整できます。倍率を押すと100%に戻ります。", "제목 표시줄에서 70~200%로 조절하세요. 백분율을 누르면 100%로 돌아갑니다." }, // ScaleTip
            { "未找到 " + ApiName + " 工作室工具栏，请通过 F1 设置打开关节面板。", ApiName + " toolbar unavailable. Open the panel in F1 settings.", ApiName + " ツールバーが見つかりません。F1 の設定でパネルを開いてください。", ApiName + " 도구 모음을 찾을 수 없습니다. F1 설정에서 패널을 여세요." }, // Toolbar
            { "工作室按钮注册失败，可通过 F1 设置打开关节面板。 ", "RIG button unavailable. Open the panel in F1 settings. ", "RIG ボタンを登録できません。F1 の設定でパネルを開いてください。 ", "RIG 버튼을 등록할 수 없습니다. F1 설정에서 패널을 여세요. " }, // ToolbarFailed
            { "滑条设置保存失败，将重试 ", "Could not save slider settings. Retrying. ", "スライダー設定を保存できません。再試行します。 ", "슬라이더 설정을 저장하지 못했습니다. 다시 시도합니다. " }, // SliderError
            { "左右侧默认设置。", "Default side selection.", "左右の初期設定。", "기본 좌우 설정입니다." }, // SideCfg
            { "手臂默认设置。", "Default arm correction.", "腕補正の初期設定。", "기본 팔 보정입니다." }, // ArmsCfg
            { "肩部默认设置。", "Default shoulder correction.", "肩補正の初期設定。", "기본 어깨 보정입니다." }, // ShouldersCfg
            { "锁骨默认设置。", "Default clavicle motion.", "鎖骨連動の初期設定。", "기본 쇄골 연동입니다." }, // ClavCfg
            { "髋部默认设置。", "Default hip correction.", "股関節補正の初期設定。", "기본 고관절 보정입니다." }, // HipsCfg
            { "开启腰脊跟随修正。", "Enable spine correction.", "腰と背骨の追従補正。", "허리와 척추 보정을 켭니다." }, // WaistCfg
            { "膝窝支撑强度。", "Back-of-knee support.", "膝裏の支えの強さ。", "무릎 뒤쪽 지지 강도입니다." }, // FoldCfg
            { "膝后骨和蒙皮联合调整。", "Adjust bones and skin behind the knee.", "膝裏の骨とスキニングを連動。", "무릎 뒤 뼈와 스키닝을 함께 조정합니다." }, // RearCfg
            { "保留膝后接触轮廓。", "Preserve contact behind the knee.", "膝裏の密着感を維持。", "무릎 뒤쪽의 밀착감을 유지합니다." }, // CreaseCfg
            { "平滑膝后运动。", "Smooth motion behind the knee.", "膝裏の動きを滑らかにします。", "무릎 뒤쪽 움직임을 부드럽게 합니다." }, // SmoothCfg
            { "平滑膝后蒙皮轮廓。", "Smooth the back of the knee.", "膝裏の輪郭を滑らかにします。", "무릎 뒤쪽 윤곽을 부드럽게 합니다." }, // RearShapeCfg
            { "膝前轮廓拟合强度。", "Kneecap contour strength.", "膝前面の輪郭補正。", "무릎 앞쪽 윤곽 보정 강도입니다." }, // FitCfg
            { "膝前推移。", "Kneecap offset.", "膝前面の移動量。", "무릎 앞쪽 이동량입니다." }, // ShelfCfg
            { "膝前体积。", "Kneecap volume.", "膝前面のボリューム。", "무릎 앞쪽 볼륨입니다." }, // SizeCfg
            { "膝前滑动。", "Kneecap slide.", "膝前面のスライド。", "무릎 앞쪽 밀림입니다." }, // SlideCfg
            { "膝前深度。", "Kneecap depth.", "膝前面の奥行き。", "무릎 앞쪽 깊이입니다." }, // DepthCfg
            { "膝前旋转。", "Kneecap rotation.", "膝前面の回転。", "무릎 앞쪽 회전입니다." }, // SpinCfg
            { "膝前宽度。", "Kneecap width.", "膝前面の幅。", "무릎 앞쪽 너비입니다." }, // WidthCfg
            { "支持骨骼数量较多的网格。", "Support meshes with many bones.", "ボーン数の多いメッシュに対応。", "뼈가 많은 메시를 지원합니다." }, // BonesCfg
            { "贴身衣物从身体对齐权重。", "Match fitted clothing weights to the body.", "密着した衣装のウェイトを体に合わせます。", "밀착 의상의 가중치를 몸에 맞춥니다." }, // SockCfg
            { "换装和换体时维护网格缓存。", "Maintain the mesh cache on outfit or body changes.", "着替えや体の変更時にメッシュキャッシュを更新。", "의상이나 신체 변경 시 메시 캐시를 관리합니다." }, // CacheCfg
            { "静默运行期信息日志。", "Suppress routine runtime logs.", "通常の動作ログを抑制。", "일반 실행 로그를 숨깁니다." }, // QuietCfg
            { "设置已初始化。", "Settings initialized.", "設定の初期化が完了しました。", "설정 초기화가 완료되었습니다." }, // InitCfg
            { "初始修正模式。", "Initial rig mode.", "初期の動作モード。", "초기 작동 모드입니다." }, // ModeCfg
            { "展开修正强度。", "Expand strength settings.", "補正強度の設定を展開。", "보정 강도 설정을 펼칩니다." }, // ShowCfg
            { "保留近期诊断记录。", "Keep recent diagnostics.", "直近の診断履歴を保持。", "최근 진단 기록을 유지합니다." }, // HistCfg
            { "开启左膝修正。", "Correct the left knee.", "左膝の補正。", "왼쪽 무릎 보정." }, // KneeLeftCfg
            { "开启右膝修正。", "Correct the right knee.", "右膝の補正。", "오른쪽 무릎 보정." }, // KneeRightCfg
            { "开启左肘和手臂修正。", "Correct the left elbow and arm.", "左肘と左腕の補正。", "왼쪽 팔꿈치와 팔 보정." }, // ArmLeftCfg
            { "开启右肘和手臂修正。", "Correct the right elbow and arm.", "右肘と右腕の補正。", "오른쪽 팔꿈치와 팔 보정." }, // ArmRightCfg
            { "开启左肩修正。", "Correct the left shoulder.", "左肩の補正。", "왼쪽 어깨 보정." }, // ShoulderLeftCfg
            { "开启右肩修正。", "Correct the right shoulder.", "右肩の補正。", "오른쪽 어깨 보정." }, // ShoulderRightCfg
            { "开启左锁骨联动。", "Move the left clavicle automatically.", "左鎖骨の自動連動。", "왼쪽 쇄골 자동 연동." }, // ClavLeftCfg
            { "开启右锁骨联动。", "Move the right clavicle automatically.", "右鎖骨の自動連動。", "오른쪽 쇄골 자동 연동." }, // ClavRightCfg
            { "开启左髋修正。", "Correct the left hip.", "左股関節の補正。", "왼쪽 고관절 보정." }, // HipLeftCfg
            { "开启右髋修正。", "Correct the right hip.", "右股関節の補正。", "오른쪽 고관절 보정." }, // HipRightCfg
            { "自动跟随系统语言。配置管理器中的说明在重启后更新。", "Auto follows the system language. Restart to refresh configuration descriptions.", "Auto はシステム言語に従います。設定画面の説明は再起動後に切り替わります。", "Auto는 시스템 언어를 따릅니다. 설정 관리자의 설명은 다시 시작하면 바뀝니다." }, // LanguageTip
        };
    }
}

