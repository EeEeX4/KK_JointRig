using System;
using System.IO;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace KK_KneeRig
{
    [BepInPlugin(Guid, PluginName, PluginVersion)]
    [BepInDependency(FleshSqueezeAdapter.PluginId, BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("marco.kkapi", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("KKABMX.Core", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("codex.koikatumanager.thighphysicscontroller", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInProcess("CharaStudio.exe")]
#if KKS
    [BepInProcess("KoikatsuSunshine.exe")]
    [BepInProcess("KoikatsuSunshine_VR.exe")]
    [BepInProcess("VRTheater.exe")]
#else
    [BepInProcess("Koikatu.exe")]
    [BepInProcess("KoikatuVR.exe")]
#endif
    public partial class KneeRigPlugin : BaseUnityPlugin
    {
        public const string Guid = "kk.kneerig";
        internal const string PluginVersion = "1.0.4.2";
#if KKS
        internal const string PluginName = "KKS_JointRig";
        internal const string ApiName = "KKSAPI";
#else
        internal const string PluginName = "KK_JointRig";
        internal const string ApiName = "KKAPI";
#endif

        internal static ManualLogSource Log;
        internal static ConfigEntry<bool> Enabled;
        internal static ConfigEntry<bool> EnableKneeL, EnableKneeR;
        internal static ConfigEntry<bool> EnableArms, EnableArmL, EnableArmR;
        internal static ConfigEntry<bool> EnableShoulders, EnableShoulderL, EnableShoulderR;
        internal static ConfigEntry<bool> EnableAutoClavicle, EnableAutoClavicleL, EnableAutoClavicleR;
        internal static ConfigEntry<bool> EnableHips, EnableHipL, EnableHipR, EnableWaist;
        internal static ConfigEntry<bool> EnableGarmentAntiClip, AutoClaviclePinHand;
        internal static ConfigEntry<float> AutoClavicleStrength;
        internal static ConfigEntry<float> CrotchAntiClipGain, GarmentAntiClipGain, ElbowAntiClipGain;
        internal static ConfigEntry<float> KneeFoldGain, ThighShelfGain, HipJcmGain;
        internal static ConfigEntry<float> HipFoldStrength, HipPullStrength;
        // The surface solver uses Clamp01. Share its range with config, sliders and numeric edits.
        private static readonly AcceptableValueRange<float> HipGainRange = new AcceptableValueRange<float>(0f, 1f);
        internal static ConfigEntry<bool> KneeRearFit, KneeCreaseFit, KneeSmoothMotion, KneeRearContour;
        internal static ConfigEntry<bool> HcSupportManyBones, SockTransferFromBody, SafeWarpKeepAlive;
        internal static ConfigEntry<bool> SilenceRuntimeLogs;
        internal static ConfigEntry<bool> ShowPanel, ShowAdvanced;
        internal static ConfigEntry<float> UiScale;
        private ConfigEntry<KeyboardShortcut> _panelShortcut;
        private ConfigEntry<bool> _recordHistory;

        private static ConfigEntry<float> FrontFit;
        private static ConfigEntry<float> FrontShelf;
        private static ConfigEntry<float> FrontSize;
        private static ConfigEntry<float> FrontSlide;
        private static ConfigEntry<float> FrontDepth;
        private static ConfigEntry<float> FrontSpin;
        private static ConfigEntry<float> FrontWidth;

        private static float ReadFrontGain(ConfigEntry<float> entry)
        {
            float value = entry == null ? 1f : entry.Value;
            return float.IsNaN(value) || float.IsInfinity(value) ? 1f : Mathf.Clamp01(value);
        }

        internal static KneeFrontGains ReadFrontGains()
        {
            KneeFrontGains g = new KneeFrontGains();
            g.SurfaceFit = FrontFit == null ? 0f : ReadFrontGain(FrontFit);
            g.Shelf = ReadFrontGain(FrontShelf);
            g.Size = ReadFrontGain(FrontSize);
            g.Slide = ReadFrontGain(FrontSlide);
            g.Depth = ReadFrontGain(FrontDepth);
            g.Spin = ReadFrontGain(FrontSpin);
            g.Width = ReadFrontGain(FrontWidth);
            return g;
        }

        internal static RigRegions GetEnabledRegionsIgnoringMaster()
        {
            RigRegions r = RigRegions.None;
            if (EnableKneeL.Value) r |= RigRegions.KneeL;
            if (EnableKneeR.Value) r |= RigRegions.KneeR;
            if (EnableArmL.Value) r |= RigRegions.ArmL;
            if (EnableArmR.Value) r |= RigRegions.ArmR;
            if (EnableShoulderL.Value) r |= RigRegions.ShoulderL;
            if (EnableShoulderR.Value) r |= RigRegions.ShoulderR;
            if (EnableAutoClavicleL.Value) r |= RigRegions.AutoClavicleL;
            if (EnableAutoClavicleR.Value) r |= RigRegions.AutoClavicleR;
            if (EnableHipL.Value) r |= RigRegions.HipL;
            if (EnableHipR.Value) r |= RigRegions.HipR;
            if (EnableWaist.Value) r |= RigRegions.Waist;
            if (EnableGarmentAntiClip.Value) r |= RigRegions.GarmentAntiClip;
            return r;
        }

        internal static RigRegions GetEnabledRegions()
        {
            if (Enabled == null || !Enabled.Value) return RigRegions.None;
            return GetEnabledRegionsIgnoringMaster();
        }

        // Separate diagnostic file: LogOutput.log is flooded by unrelated plugins
        // (571 HarmonyX + 377 Material Editor + 307 Sideloader warnings), so the lines the
        // user actually needs are impossible to find there.
        internal static string DiagPath;
        private static readonly object _diagLock = new object();

        // Contributed by T佬 (KK_BodyRigEnhance): cap synchronous disk writes in Diag()
        // when runtime verbose logs are silenced so continuous gameplay never stalls on File.AppendAllText.
        private const int DiagMaxLinesWhenSilenced = 120;
        private static int _diagLinesWritten;

        internal static void Diag(string msg)
        {
            if (DiagPath == null) return;
            bool verbose = SilenceRuntimeLogs != null && !SilenceRuntimeLogs.Value;
            if (!verbose)
            {
                if (_diagLinesWritten >= DiagMaxLinesWhenSilenced) return;
                _diagLinesWritten++;
            }
            try
            {
                lock (_diagLock)
                {
                    File.AppendAllText(DiagPath, msg + "\r\n");
                }
            }
            catch (Exception)
            {
                // Diagnostics must never break the plugin.
            }
        }

        internal static bool WillLogRuntime
        {
            get
            {
                bool verbose = SilenceRuntimeLogs != null && !SilenceRuntimeLogs.Value;
                if (verbose) return true;
                return DiagPath != null && _diagLinesWritten < DiagMaxLinesWhenSilenced;
            }
        }

        internal static void LogRuntime(string msg)
        {
            if (string.IsNullOrEmpty(msg)) return;
            Diag(msg);
            bool silence = SilenceRuntimeLogs == null || SilenceRuntimeLogs.Value;
            if (!silence && Log != null) Log.LogInfo(msg);
        }

        // Keep existing keys, defaults and migration order. Only explicit common
        // settings are exposed by ConfigurationManager, including in advanced view.
        private ConfigEntry<T> BindInternal<T>(string section, string key, T value, string description, AcceptableValueBase range = null)
        {
            return Config.Bind(section, key, value, new ConfigDescription(description, range,
                System.ComponentModel.BrowsableAttribute.No));
        }

        private static ConfigDescription CommonSetting(string name, string hint, AcceptableValueBase range)
        {
            return new ConfigDescription(hint, range, new System.ComponentModel.DisplayNameAttribute(name),
                new System.ComponentModel.CategoryAttribute(Tr(Msg.Category)));
        }

        private void BindJointSettings()
        {
            Enabled = Config.Bind("rig", "Enabled", true,
                CommonSetting(Tr(Msg.EnableCfg), Tr(Msg.EnableTip), null));
            ConfigEntry<int> side = BindInternal("rig", "Side", 0, Tr(Msg.SideCfg));
            bool left = side.Value == 0 || side.Value == 1;
            bool right = side.Value == 0 || side.Value == 2;
            EnableKneeL = BindInternal("rig", "EnableKneeL", left, Tr(Msg.KneeLeftCfg));
            EnableKneeR = BindInternal("rig", "EnableKneeR", right, Tr(Msg.KneeRightCfg));
            EnableArms = BindInternal("rig", "EnableArms", true, Tr(Msg.ArmsCfg));
            EnableArmL = BindInternal("rig", "EnableArmL", left && EnableArms.Value, Tr(Msg.ArmLeftCfg));
            EnableArmR = BindInternal("rig", "EnableArmR", right && EnableArms.Value, Tr(Msg.ArmRightCfg));
            EnableShoulders = BindInternal("rig", "EnableShoulders", true, Tr(Msg.ShouldersCfg));
            EnableShoulderL = BindInternal("rig", "EnableShoulderL", left && EnableShoulders.Value, Tr(Msg.ShoulderLeftCfg));
            EnableShoulderR = BindInternal("rig", "EnableShoulderR", right && EnableShoulders.Value, Tr(Msg.ShoulderRightCfg));
            EnableAutoClavicle = BindInternal("rig", "EnableAutoClavicle", true, Tr(Msg.ClavCfg));
            EnableAutoClavicleL = BindInternal("rig", "EnableAutoClavicleL", left && EnableAutoClavicle.Value, Tr(Msg.ClavLeftCfg));
            EnableAutoClavicleR = BindInternal("rig", "EnableAutoClavicleR", right && EnableAutoClavicle.Value, Tr(Msg.ClavRightCfg));
            AutoClavicleStrength = BindInternal("rig", "AutoClavicleStrength", 1f, Tr(Msg.Clavicle));
            AutoClaviclePinHand = BindInternal("rig", "AutoClaviclePinHand", true, Tr(Msg.Pin));
            EnableHips = BindInternal("rig", "EnableHips", true, Tr(Msg.HipsCfg));
            EnableHipL = BindInternal("rig", "EnableHipL", left && EnableHips.Value, Tr(Msg.HipLeftCfg));
            EnableHipR = BindInternal("rig", "EnableHipR", right && EnableHips.Value, Tr(Msg.HipRightCfg));
            EnableWaist = BindInternal("rig", "EnableWaist", true, Tr(Msg.WaistCfg));
            EnableGarmentAntiClip = BindInternal("rig", "EnableGarmentAntiClip", true, Tr(Msg.Clothing));
            CrotchAntiClipGain = BindInternal("rig", "CrotchAntiClipGain", 1f, Tr(Msg.Underwear));
            GarmentAntiClipGain = BindInternal("rig", "GarmentAntiClipGain", 1f, Tr(Msg.Stockings));
            ElbowAntiClipGain = BindInternal("rig", "ElbowAntiClipGain", 1f, Tr(Msg.Sleeves));
            KneeFoldGain = BindInternal("rig", "KneeFoldGain", 1f, Tr(Msg.FoldCfg));
            KneeRearFit = BindInternal("rig", "KneeRearFit", true, Tr(Msg.RearCfg));
            KneeCreaseFit = BindInternal("rig", "KneeCreaseFit", true, Tr(Msg.CreaseCfg));
            KneeSmoothMotion = BindInternal("rig", "KneeSmoothMotion", true, Tr(Msg.SmoothCfg));
            KneeRearContour = BindInternal("rig", "KneeRearContour", true, Tr(Msg.RearShapeCfg));
            ThighShelfGain = BindInternal("rig", "ThighShelfGain", 1f, Tr(Msg.Thigh));
            HipJcmGain = BindInternal("rig", "HipJcmGain", 1f, Tr(Msg.Hip), HipGainRange);
            HipFoldStrength = BindInternal("rig", "HipFoldStrength", 1f, Tr(Msg.HipFold), HipGainRange);
            HipPullStrength = BindInternal("rig", "HipPullStrength", 1f, Tr(Msg.HipPull), HipGainRange);
            FrontFit = BindInternal("knee.front", "SurfaceFit", 1f, Tr(Msg.FitCfg));
            FrontShelf = BindInternal("knee.front", "Shelf", 1f, Tr(Msg.ShelfCfg));
            FrontSize = BindInternal("knee.front", "Size", 1f, Tr(Msg.SizeCfg));
            FrontSlide = BindInternal("knee.front", "Slide", 1f, Tr(Msg.SlideCfg));
            FrontDepth = BindInternal("knee.front", "Depth", 1f, Tr(Msg.DepthCfg));
            FrontSpin = BindInternal("knee.front", "Spin", 1f, Tr(Msg.SpinCfg));
            FrontWidth = BindInternal("knee.front", "Width", 1f, Tr(Msg.WidthCfg));
            HcSupportManyBones = BindInternal("fixes", "HcSupportManyBones", true, Tr(Msg.BonesCfg));
            SockTransferFromBody = BindInternal("fixes", "SockTransferFromBody", true, Tr(Msg.SockCfg));
            SafeWarpKeepAlive = BindInternal("fixes", "SafeWarpKeepAlive", true, Tr(Msg.CacheCfg));
            SilenceRuntimeLogs = BindInternal("fixes", "SilenceRuntimeLogs", true, Tr(Msg.QuietCfg));
        }

        private void MigrateLegacyMode()
        {
            ConfigEntry<bool> migrated = BindInternal("migration", "UnifiedPathV1", false, Tr(Msg.InitCfg));
            if (migrated.Value) return;
            ConfigEntry<int> legacyMode = BindInternal("rig", "Mode", 7, Tr(Msg.ModeCfg));
            if (legacyMode.Value == 0) Enabled.Value = false;
            migrated.Value = true;
        }

        private void Awake()
        {
            Log = Logger;
            MeshHandoffV1.MainThread = System.Threading.Thread.CurrentThread.ManagedThreadId;
            BindLanguage();
            BindJointSettings();
            HcSkin.SetPluginScene(gameObject.scene);
            MigrateLegacyMode();
            ShowPanel = Config.Bind("ui", "ShowPanel", false,
                CommonSetting(Tr(Msg.PanelCfg), Tr(Msg.PanelTip), null));
            ShowPanel.SettingChanged += OnPanelVisibilityChanged;
            _panelShortcut = Config.Bind("ui", "GameShortcut",
                new KeyboardShortcut(KeyCode.K, KeyCode.LeftControl),
                CommonSetting(Tr(Msg.ShortcutCfg), Tr(Msg.ShortcutTip), null));
            ShowAdvanced = BindInternal("ui", "ShowAdvanced", false, Tr(Msg.ShowCfg));
            _recordHistory = BindInternal("diagnostics", "EventHistory", true, Tr(Msg.HistCfg));
            DumpHistory.Enable(_recordHistory.Value);
            UiScale = Config.Bind("ui", "Scale", 1f,
                CommonSetting(Tr(Msg.ScaleCfg), Tr(Msg.ScaleTip), new AcceptableValueRange<float>(0.7f, 2f)));
            ClampValues();

            try
            {
                DiagPath = Path.Combine(Paths.BepInExRootPath, PluginName + ".log");
                File.WriteAllText(DiagPath, "=== " + PluginName + " diag ===" + "\r\n");
            }
            catch (Exception)
            {
                DiagPath = null;
            }

            Log.LogInfo(PluginName + " " + PluginVersion);
            try
            {
                Harmony harmony = new Harmony(Guid);
                _harmony = harmony;

                // 先装静音：HarmonyX 的 GetTypesFromAssembly 对三个坏程序集每次调用都会
                // 重打一条 warning 加三行栈（运行期 VNGE 的 IronPython 每次执行脚本都
                // 触发全程序集扫描），实测占 LogOutput.log 的 90%。PatchQuietTypes 把
                // 结果按 Assembly 缓存，语义与原实现一致。
                try
                {
                    PatchClassProcessor quiet = new PatchClassProcessor(harmony, typeof(PatchQuietTypes));
                    quiet.Patch();
                    Log.LogInfo("Harmony：AccessTools.GetTypesFromAssembly 已静音（类型扫描结果按程序集缓存）");
                }
                catch (Exception qe)
                {
                    Log.LogWarning("Harmony：静音补丁未挂上，warning 会继续刷屏：" + qe.Message);
                }

                // PatchClassProcessor reads the [HarmonyPatch] attribute on exactly this
                // class, so it behaves like the old PatchAll(typeof(...)) without making
                // HarmonyX walk every loaded plugin assembly (that walk is what threw
                // ReflectionTypeLoadException for VideoExport / KKRagdollRevamp /
                // ScriptLoader). Manual Harmony.Patch(...) is not an option: the
                // __state/__exception parameters fail to bind (TargetParameterCountException).
                try
                {
                    new PatchClassProcessor(harmony, typeof(PatchInitShapeBody)).Patch();
                    new PatchClassProcessor(harmony, typeof(PatchShapeBodyUpdate)).Patch();
                    Log.LogInfo("Harmony：InitShapeBody / ShapeBodyInfoFemale.Update 体型生产者已挂");
                }
                catch (Exception e)
                {
                    Log.LogWarning("Harmony：体型生产者挂载失败：" + e.Message);
                }

                PatchClassProcessor processor = new PatchClassProcessor(harmony, typeof(PatchLateUpdate));
                processor.Patch();
                Log.LogInfo("Harmony：ExpressionBone.LateUpdate 已挂（PatchClassProcessor）");

                PatchClassProcessor chaProc = new PatchClassProcessor(harmony, typeof(PatchChaControlLateUpdateForce));
                chaProc.Patch();
                Log.LogInfo("Harmony：ChaControl.LateUpdateForce 本体兜底已挂（PatchClassProcessor）");

                PatchClassProcessor reloadProc = new PatchClassProcessor(harmony, typeof(PatchChaControlReloadAsync));
                reloadProc.Patch();
                Log.LogInfo("Harmony：ChaControl.ReloadAsync 换卡前自动还原已挂（PatchClassProcessor）");

                TryPatchAbmxBoneController(harmony);
                TryPatchSoma(harmony);
                TryPatchTimeline(harmony);
                TryPatchKkpePaths(harmony);
                FleshSqueezeAdapter.Install(harmony);
            }
            catch (Exception e)
            {
                Log.LogError("Harmony 挂载失败：" + e);
            }

            // Contributed by T佬 (KK_BodyRigEnhance): mark HcSkin scene snapshot dirty on scene load/unload.
            UnityEngine.SceneManagement.SceneManager.sceneLoaded += OnSceneLoadedForSkin;
            UnityEngine.SceneManagement.SceneManager.sceneUnloaded += OnSceneUnloadedForSkin;
        }

        private static Harmony _harmony;
        private static void OnSceneLoadedForSkin(UnityEngine.SceneManagement.Scene s, UnityEngine.SceneManagement.LoadSceneMode m)
        {
            HcSkin.NotifySceneTopologyChanged();
        }

        private static void OnSceneUnloadedForSkin(UnityEngine.SceneManagement.Scene s)
        {
            HcSkin.NotifySceneTopologyChanged();
            RigDriver.PurgeDeadMaps();
            RigDriver.ClearIdentityCaches();
            _abmxByChaId.Clear();
            _chaByAbmxId.Clear();
        }

        internal static void ClampValues()
        {
            if (float.IsNaN(UiScale.Value) || float.IsInfinity(UiScale.Value)) UiScale.Value = 1f;
            if (UiScale.Value < 0.7f) UiScale.Value = 0.7f;
            if (UiScale.Value > 2f) UiScale.Value = 2f;
            if (float.IsNaN(AutoClavicleStrength.Value) || float.IsInfinity(AutoClavicleStrength.Value))
                AutoClavicleStrength.Value = 1f;
            else if (AutoClavicleStrength.Value < 0f) AutoClavicleStrength.Value = 0f;
            else if (AutoClavicleStrength.Value > 1.2f) AutoClavicleStrength.Value = 1.2f;
            if (float.IsNaN(CrotchAntiClipGain.Value) || float.IsInfinity(CrotchAntiClipGain.Value)) CrotchAntiClipGain.Value = 1f;
            if (float.IsNaN(GarmentAntiClipGain.Value) || float.IsInfinity(GarmentAntiClipGain.Value)) GarmentAntiClipGain.Value = 1f;
            if (float.IsNaN(ElbowAntiClipGain.Value) || float.IsInfinity(ElbowAntiClipGain.Value)) ElbowAntiClipGain.Value = 1f;
            if (float.IsNaN(ThighShelfGain.Value) || float.IsInfinity(ThighShelfGain.Value)) ThighShelfGain.Value = 1f;
            if (float.IsNaN(HipJcmGain.Value) || float.IsInfinity(HipJcmGain.Value)) HipJcmGain.Value = 1f;
            if (float.IsNaN(HipFoldStrength.Value) || float.IsInfinity(HipFoldStrength.Value)) HipFoldStrength.Value = 1f;
            if (float.IsNaN(HipPullStrength.Value) || float.IsInfinity(HipPullStrength.Value)) HipPullStrength.Value = 1f;
            if (float.IsNaN(KneeFoldGain.Value) || float.IsInfinity(KneeFoldGain.Value)) KneeFoldGain.Value = 1f;
        }

        private void Start()
        {
            RigBlendShapes.Install(_harmony);
            InstallStudioToolbar();
        }

        private void Update()
        {
            HcSkin.ServiceReturns(false);
            JointRigInterop.Dispatch();
            if (!KneeReference.InStudio && _panelShortcut.Value.IsDown())
                TogglePanel();
            if (!ShowPanel.Value)
            {
                FinishPanelInput();
                HidePanelShield();
            }
            else if (_sliderPending && !Input.GetMouseButton(0)) FlushSlider();
            RigDriver.RefreshSettings();
        }

        private void OnApplicationFocus(bool focused)
        {
            if (!focused) FinishPanelInput();
        }

        private void OnDestroy()
        {
            JointRigInterop.Shutdown();
            MeshHandoffV1.MainThread = 0;
            FleshSqueezeAdapter.Reset();
            if (ShowPanel != null) ShowPanel.SettingChanged -= OnPanelVisibilityChanged;
            _sliderRetryAfter = 0f;
            FinishPanelInput();
            ReleasePanelShield();
            CancelTrace();
            DumpHistory.Enable(false);
            UnityEngine.SceneManagement.SceneManager.sceneLoaded -= OnSceneLoadedForSkin;
            UnityEngine.SceneManagement.SceneManager.sceneUnloaded -= OnSceneUnloadedForSkin;
            if (_harmony != null)
            {
                try { _harmony.UnpatchSelf(); }
                catch { }
                _harmony = null;
            }
            RigDriver.Shutdown();
            HcSkin.ClearSharedCache();
            HcSkin.ServiceReturns(true);
            MeshSource.ClearMeshCache();
            if (_panelFont != null) Destroy(_panelFont);
            if (_toolbarIcon != null) Destroy(_toolbarIcon);
            if (_panelTex != null) Destroy(_panelTex);
            if (_buttonTex != null) Destroy(_buttonTex);
            if (_hoverTex != null) Destroy(_hoverTex);
            foreach (Texture2D link in _linkTextures.Values) Destroy(link);
            _linkTextures.Clear();
            if (_pxTex != null)
            {
                UnityEngine.Object.Destroy(_pxTex);
                _pxTex = null;
            }
        }

        // Fixed API for the optional Studio bridge. Called on the Unity main thread.
        public bool StudioRigEnabled
        {
            get { return Enabled.Value; }
            set
            {
                if (Enabled.Value == value) return;
                Enabled.Value = value;
                RigDriver.RefreshSettings();
            }
        }

        public string StudioDumpAtFrameEnd()
        {
            string path = DumpTool.DumpAll();
            if (string.IsNullOrEmpty(path)) throw new IOException("Dump failed. See BepInEx log.");
            return path;
        }

        internal static void LogErrorOnce(Exception e)
        {
            if (_errorLogged) return;
            _errorLogged = true;
            Log.LogError("Apply 异常（只记录一次）：" + e);
        }

    }

    [HarmonyPatch(typeof(ChaControl), "InitShapeBody", new Type[] { typeof(Transform) })]
    internal static class PatchInitShapeBody
    {
        private static void Prefix(ChaControl __instance, Transform __0)
        {
            try { ShapeRegistry.Seed(__instance, __0); }
            catch (Exception e) { KneeRigPlugin.LogErrorOnce(e); }
        }
    }

    [HarmonyPatch(typeof(ShapeBodyInfoFemale), "Update")]
    internal static class PatchShapeBodyUpdate
    {
        private static void Prefix(ShapeBodyInfoFemale __instance, out RigDriver.ShapeUpdateState __state)
        {
            __state = default(RigDriver.ShapeUpdateState);
            try { __state = RigDriver.BeginShapeUpdate(__instance); }
            catch (Exception e) { KneeRigPlugin.LogErrorOnce(e); }
        }

        private static void Postfix(ShapeBodyInfoFemale __instance, RigDriver.ShapeUpdateState __state, bool __runOriginal)
        {
            if (!__runOriginal) return;
            try { RigDriver.EndShapeUpdate(__instance, __state); }
            catch (Exception e) { KneeRigPlugin.LogErrorOnce(e); }
        }
    }

    [HarmonyPatch(typeof(ExpressionBone), "LateUpdate")]
    [HarmonyAfter("com.joan6694.illusionplugins.timeline")]
    internal static class PatchLateUpdate
    {
        private struct LateUpdateState
        {
            public RigRegions Regions;
            public BoneMap Map;
            public KneeReference.BypassState Bypass;
            public bool Ready;
        }

        [HarmonyPriority(Priority.Last)]
        private static void Prefix(ExpressionBone __instance, out LateUpdateState __state)
        {
            __state = new LateUpdateState();
            try
            {
                RigRegions regions = RigDriver.Prepare(__instance, out __state.Map);
                __state.Regions = regions;
                KneeReference.Begin(__instance, regions, out __state.Bypass);
                RigDriver.ReleaseUnverified(__instance, __state.Map, regions, __state.Bypass.WritableRegions);
                KneeReference.RestoreVerifiedHelpers(__instance, __state.Bypass.WritableRegions, __state.Bypass.BeforeOn);
                RigDriver.BeginExpressionPass(__state.Map, __state.Bypass.WritableRegions);
                __state.Ready = true;
            }
            catch (Exception e)
            {
                KneeReference.Abort(__instance, ref __state.Bypass);
                KneeRigPlugin.LogErrorOnce(e);
            }
        }

        private static void Postfix(ExpressionBone __instance, ref LateUpdateState __state, bool __runOriginal)
        {
            try
            {
                if (!__state.Ready || !__runOriginal)
                {
                    __state.Bypass.WritableRegions = RigRegions.None;
                    return;
                }
                KneeReference.VerifyBeforeCommit(__instance, ref __state.Bypass);
                RigDriver.ReleaseUnverified(__instance, __state.Map, __state.Regions, __state.Bypass.WritableRegions);
                RigDriver.Apply(__instance, __state.Map, __state.Bypass.WritableRegions);
            }
            catch (Exception e) { KneeRigPlugin.LogErrorOnce(e); }
        }

        private static Exception Finalizer(ExpressionBone __instance, LateUpdateState __state, Exception __exception)
        {
            try
            {
                KneeReference.End(__instance, __state.Bypass);
                RigDriver.RecordExpression(__instance, __state.Map, __state.Regions, __state.Bypass);
            }
            catch (Exception e) { KneeRigPlugin.LogErrorOnce(e); }
            finally
            {
                try { if (__state.Ready) RigDriver.EndExpressionPass(__state.Map); }
                catch (Exception e) { KneeRigPlugin.LogErrorOnce(e); }
            }
            return __exception;
        }
    }

    [HarmonyPatch(typeof(ChaControl), "LateUpdateForce")]
    [HarmonyAfter("com.joan6694.illusionplugins.timeline")]
    internal static class PatchChaControlLateUpdateForce
    {
        private static void Postfix(ChaControl __instance)
        {
            if (__instance == null) return;
            try
            {
                ExpressionBone eb = __instance.expression;
                if (eb != null && eb.enabled && eb.gameObject.activeInHierarchy
                    && eb.dictBone != null && eb.dictBone.Count > 0)
                    return;
                if (KneeRigPlugin.HasActiveAbmxController(__instance))
                    return;
                RigDriver.RunFallback(__instance, RigDriver.CommitSource.ChaControl);
            }
            catch (Exception e) { KneeRigPlugin.LogErrorOnce(e); }
        }
    }

    [HarmonyPatch(typeof(ChaControl), "ReloadAsync")]
    internal static class PatchChaControlReloadAsync
    {
        private static void Postfix(ChaControl __instance, bool noChangeBody, ref System.Collections.IEnumerator __result)
        {
            if (__instance == null || __result == null) return;
            __result = WrapReload(__instance, noChangeBody, __result);
        }

        private static System.Collections.IEnumerator WrapReload(ChaControl cha, bool noChangeBody, System.Collections.IEnumerator inner)
        {
            int chaId = cha != null ? cha.GetInstanceID() : 0;
            int gen = 0;
            bool started = false;
            try
            {
                while (true)
                {
                    if (!started)
                    {
                        started = true;
                        try
                        {
                            gen = RigDriver.BeginReload(cha, noChangeBody);
                            KneeRigPlugin.ClearAbmxCacheFor(cha);
                        }
                        catch (Exception e) { KneeRigPlugin.LogErrorOnce(e); }
                    }
                    if (!inner.MoveNext()) break;
                    yield return inner.Current;
                }
            }
            finally
            {
                try
                {
                    IDisposable disposable = inner as IDisposable;
                    if (disposable != null) disposable.Dispose();
                }
                finally
                {
                    if (started && chaId != 0) RigDriver.EndReload(chaId, gen);
                }
            }
        }
    }
}

