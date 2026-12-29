using System;
using HarmonyLib;
using UnityEngine;

namespace KK_KneeRig
{
    public partial class KneeRigPlugin
    {
        private static bool _abmxPatched;
        private static bool _abmxShapeBoundaryReady;
        internal static bool AbmxBindingFailed { get { return _abmxBoneControllerType != null && !_abmxShapeBoundaryReady; } }
        private static Type _abmxBoneControllerType;
        private static System.Reflection.PropertyInfo _abmxChaControlProp;
        private static readonly System.Collections.Generic.Dictionary<int, Behaviour> _abmxByChaId
            = new System.Collections.Generic.Dictionary<int, Behaviour>();
        private static readonly System.Collections.Generic.Dictionary<int, ChaControl> _chaByAbmxId
            = new System.Collections.Generic.Dictionary<int, ChaControl>();

        // Soma can recapture cf_s_waist01 as its animation baseline during
        // LateUpdate. Let it see its previous output without our pose, then
        // compose the current correction once onto the new physics result.
        private static int _somaBellyId;

        private static void TryPatchSoma(Harmony harmony)
        {
            try
            {
                foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
                {
                    Type t = assembly.GetType("ThighPhysicsController.ThighFleshJiggle", false);
                    if (t == null) continue;
                    SomaArmPose.Initialize(t);
                    const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance
                        | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
                    var late = t.GetMethod("LateUpdate", flags, null, Type.EmptyTypes, null);
                    var owner = t.GetField("ChaControlRef", flags);
                    var part = t.GetField("_partId", flags);
                    if (late == null || late.ReturnType != typeof(void) || owner == null
                        || owner.FieldType != typeof(ChaControl) || part == null || !part.FieldType.IsEnum
                        || Enum.GetUnderlyingType(part.FieldType) != typeof(int))
                        throw new NotSupportedException("Unexpected belly solver signature");
                    _somaBellyId = Convert.ToInt32(Enum.Parse(part.FieldType, "Belly"));
                    SomaBellyPatch.Method = late;
                    new PatchClassProcessor(harmony, typeof(SomaBellyPatch)).Patch();
                    Log.LogInfo("Soma Dynamics belly pose composition enabled");
                    var release = t.GetMethod("ReleaseLayer", flags, null, Type.EmptyTypes, null);
                    if (release != null && release.ReturnType == typeof(void))
                    {
                        SomaReleasePatch.Method = release;
                        new PatchClassProcessor(harmony, typeof(SomaReleasePatch)).Patch();
                        Log.LogInfo("Soma Dynamics belly layer release isolation enabled");
                    }
                    return;
                }
            }
            catch (Exception e) { Log.LogWarning("Soma belly compatibility unavailable: " + e.Message); }
        }

        [HarmonyPatch]
        private static class SomaBellyPatch
        {
            internal static System.Reflection.MethodBase Method;
            private static System.Reflection.MethodBase TargetMethod() { return Method; }

            [HarmonyPriority(Priority.Last)]
            private static void Prefix(ChaControl ___ChaControlRef, int ____partId, bool __runOriginal,
                out RigDriver.TorsoPass __state)
            {
                __state = default(RigDriver.TorsoPass);
                if (!__runOriginal || ____partId != _somaBellyId) return;
                ShapeRoot root = ShapeRegistry.Find(___ChaControlRef);
                if (root == null || !root.Waist.Applied || root.Waist.Frame != Time.frameCount) return;
                __state.Begin(new ShapeBinding { Root = root, Bone = ShapeBone.Waist1 });
            }

            private static Exception Finalizer(RigDriver.TorsoPass __state, Exception __exception)
            {
                __state.Finish(true);
                return __exception;
            }
        }

        // Soma also releases its last write in Update and on disable. At that
        // point the live waist can still include our PREVIOUS pose. Expose the
        // physics output so Soma can recognize and undo it before recapture.
        // Inside the LateUpdate pass the layer is already removed, so this
        // inner pass is a no-op. Finish(false) preserves the old pose frame.
        [HarmonyPatch]
        private static class SomaReleasePatch
        {
            internal static System.Reflection.MethodBase Method;
            private static System.Reflection.MethodBase TargetMethod() { return Method; }

            [HarmonyPriority(Priority.Last)]
            private static void Prefix(ChaControl ___ChaControlRef, int ____partId, bool __runOriginal,
                out RigDriver.TorsoPass __state)
            {
                __state = default(RigDriver.TorsoPass);
                if (!__runOriginal || ____partId != _somaBellyId) return;
                ShapeRoot root = ShapeRegistry.Find(___ChaControlRef);
                if (root == null || !root.Waist.Applied) return;
                __state.Begin(new ShapeBinding { Root = root, Bone = ShapeBone.Waist1 });
            }

            private static Exception Finalizer(RigDriver.TorsoPass __state, Exception __exception)
            {
                __state.Finish(false);
                return __exception;
            }
        }

        private static void TryPatchAbmxBoneController(Harmony harmony)
        {
            try
            {
                System.Reflection.Assembly[] asms = AppDomain.CurrentDomain.GetAssemblies();
                Type bcType = null;
                for (int i = 0; i < asms.Length; i++)
                {
                    System.Reflection.Assembly a = asms[i];
                    if (a == null) continue;
                    bcType = a.GetType("KKABMX.Core.BoneController", false);
                    if (bcType != null) break;
                }
                if (bcType == null) return;
                _abmxBoneControllerType = bcType;

                System.Reflection.MethodInfo mi = bcType.GetMethod(
                    "LateUpdate",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic,
                    null,
                    Type.EmptyTypes,
                    null);
                if (mi == null) throw new MissingMethodException(bcType.FullName, "LateUpdate");

                System.Reflection.MethodInfo postfix = typeof(KneeRigPlugin).GetMethod(
                    "Postfix_AbmxBoneControllerLateUpdate",
                    System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
                if (postfix == null) return;

                harmony.Patch(mi, null, new HarmonyMethod(postfix));
                _abmxChaControlProp = bcType.GetProperty(
                    "ChaControl",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.FlattenHierarchy);
                _abmxPatched = true;
                try
                {
                    AbmxShapeAdapter.Install(harmony, bcType.Assembly);
                    _abmxShapeBoundaryReady = true;
                    Log.LogInfo("Harmony：KKABMX CollectBaseline / Apply / Reset 体型边界已挂 " + AbmxShapeAdapter.InterfaceName);
                }
                catch (Exception e)
                {
                    _abmxShapeBoundaryReady = false;
                    Log.LogWarning("KKABMX 体型接口不可用，暂停共用骨骼的关节修正。 " + e.Message);
                }
                Log.LogInfo("Harmony：KKABMX.Core.BoneController.LateUpdate 后置兜底已挂");
            }
            catch (Exception e)
            {
                Log.LogWarning("Harmony：KKABMX 后置兜底补丁未挂上：" + e.Message);
            }
        }

        private static readonly System.Collections.Generic.List<int> _deadAbmxIds
            = new System.Collections.Generic.List<int>();

        internal static void PurgeDeadAbmxControllers()
        {
            foreach (var entry in _abmxByChaId)
                if (entry.Value == null) _deadAbmxIds.Add(entry.Key);
            for (int i = 0; i < _deadAbmxIds.Count; i++) _abmxByChaId.Remove(_deadAbmxIds[i]);
            _deadAbmxIds.Clear();
            foreach (var entry in _chaByAbmxId)
                if (entry.Value == null) _deadAbmxIds.Add(entry.Key);
            for (int i = 0; i < _deadAbmxIds.Count; i++) _chaByAbmxId.Remove(_deadAbmxIds[i]);
            _deadAbmxIds.Clear();
        }

        internal static void ClearAbmxCacheFor(ChaControl cha)
        {
            if (cha == null) return;
            int id = cha.GetInstanceID();
            Behaviour bc;
            if (_abmxByChaId.TryGetValue(id, out bc))
            {
                if (bc != null) _chaByAbmxId.Remove(bc.GetInstanceID());
                _abmxByChaId.Remove(id);
            }
        }

        internal static bool HasActiveAbmxController(ChaControl cha)
        {
            if (!_abmxPatched || _abmxBoneControllerType == null || cha == null) return false;
            int id = cha.GetInstanceID();
            Behaviour bc;
            if (!_abmxByChaId.TryGetValue(id, out bc) || bc == null)
            {
                bc = cha.GetComponent(_abmxBoneControllerType) as Behaviour;
                _abmxByChaId[id] = bc;
            }
            return bc != null && bc.enabled && bc.gameObject.activeInHierarchy;
        }

        private static void Postfix_AbmxBoneControllerLateUpdate(object __instance)
        {
            Behaviour bc = __instance as Behaviour;
            if (bc == null) return;
            try
            {
                int bcId = bc.GetInstanceID();
                ChaControl cha;
                if (!_chaByAbmxId.TryGetValue(bcId, out cha) || cha == null)
                {
                    if (_abmxChaControlProp != null)
                        cha = _abmxChaControlProp.GetValue(__instance, null) as ChaControl;
                    if (cha == null)
                        cha = bc.GetComponent<ChaControl>();
                    if (cha == null) return;
                    _chaByAbmxId[bcId] = cha;
                    _abmxByChaId[cha.GetInstanceID()] = bc;
                }

                ExpressionBone eb = cha.expression;
                if (eb != null && eb.enabled && eb.gameObject.activeInHierarchy
                    && eb.dictBone != null && eb.dictBone.Count > 0)
                    return;
                RigDriver.RunFallback(cha, RigDriver.CommitSource.Abmx);
            }
            catch (Exception e)
            {
                LogErrorOnce(e);
            }
        }

        // KKPE 2.x stores character-relative paths for Timeline bone tracks.
        // Resolve only failed lookups, leaving the XML and valid tracks alone.
        private static void TryPatchKkpePaths(Harmony harmony)
        {
            try
            {
                foreach (System.Reflection.Assembly a in AppDomain.CurrentDomain.GetAssemblies())
                {
                    string an = a.GetName().Name;
                    if (an != "KKPE" && an != "KKSPE") continue;
                    KkpeShapeAdapter.Bind(a, harmony);
                    Type t = a.GetType("HSPE.AMModules.BonesEditor+TimelineCompatibility", false);
                    if (t == null) return;
                    var read = t.GetMethod("ReadParameterFromXml",
                        System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
                    if (read == null || read.ReturnType != typeof(object)) return;
                    var args = read.GetParameters();
                    if (args.Length != 2 || args[0].ParameterType.FullName != "Studio.ObjectCtrlInfo"
                        || args[1].ParameterType.FullName != "System.Xml.XmlNode") return;
                    harmony.Patch(read, null, new HarmonyMethod(typeof(KneeRigPlugin), "Postfix_KkpePath"));
                    Log.LogInfo("KKPE Timeline bone path fallback enabled");
                    return;
                }
            }
            catch (Exception e) { Log.LogWarning("KKPE path compatibility unavailable: " + e.Message); }
        }

        private static void Postfix_KkpePath(object __0, object __1, ref object __result)
        {
            if (__result == null || __0 == null || __1 == null) return;
            try
            {
                Type pair = __result.GetType();
                var value = pair.GetField("value");
                if (value == null || value.FieldType != typeof(Transform) || value.GetValue(__result) != null) return;
                var key = pair.GetField("key");
                if (key == null) return;
                object editor = key.GetValue(__result);
                var get = __1.GetType().GetMethod("GetAttribute", new Type[] { typeof(string) });
                if (editor == null || get == null) return;
                string path = get.Invoke(__1, new object[] { "parameter" }) as string;
                if (string.IsNullOrEmpty(path)) return;
                object guide = ReadMember(__0, "guideObject");
                Transform root = ReadMember(guide, "transformTarget") as Transform;
                if (root == null) return;
                Transform target = FindAlternateTrack(root, path);
                if (target != null) __result = Activator.CreateInstance(pair, new object[] { editor, target });
            }
            catch (Exception e) { LogErrorOnce(e); }
        }

        private static object ReadMember(object instance, string name)
        {
            if (instance == null) return null;
            Type type = instance.GetType();
            var field = type.GetField(name);
            if (field != null) return field.GetValue(instance);
            var property = type.GetProperty(name);
            return property != null ? property.GetValue(instance, null) : null;
        }

        // Only the direct children that HcArmRig / HcRig reparent, with the
        // original ancestor and every descendant preserved on the same side.
        private static readonly string[,] MountedTracks = {
            { "cf_j_forearm01_@/", "cf_j_forearm01_@/KB_ElboRoot_@/KB_Forearm00_@/KB_ForearmMount_@/", "cf_s_forearm01_@", "cf_d_forearm02_@", "cf_d_wrist_@" },
            { "cf_j_thigh00_@/", "cf_j_thigh00_@/KB_Thigh00_@/", "cf_d_thigh01_@", "cf_d_thigh02_@", "cf_d_thigh03_@" },
            { "cf_j_thigh00_@/cf_j_leg01_@/", "cf_j_thigh00_@/KB_KneeRoot_@/", "cf_d_kneeF_@", null, null },
            { "cf_j_thigh00_@/cf_j_leg01_@/", "cf_j_thigh00_@/KB_KneeRoot_@/KB_Leg00_@/KB_LegD0_@/", "cf_d_leg02_@", "cf_d_leg03_@", null },
            { "cf_j_thigh00_@/cf_j_leg01_@/", "cf_j_thigh00_@/KB_KneeRoot_@/KB_Leg00_@/KB_Leg01_@/KB_Leg01Mount_@/", "cf_s_leg01_@", null, null }
        };

        internal static Transform FindAlternateTrack(Transform root, string path)
        {
            foreach (char side in "LR")
            for (int i = 0; i < MountedTracks.GetLength(0); i++)
            for (int dir = 0; dir < 2; dir++)
            {
                string from = MountedTracks[i, dir].Replace('@', side);
                int at = path.IndexOf(from, StringComparison.Ordinal);
                if (at < 0 || (at != 0 && path[at - 1] != '/')) continue;
                string tail = path.Substring(at + from.Length);
                for (int j = 2; j < 5 && MountedTracks[i, j] != null; j++)
                {
                    string bone = MountedTracks[i, j].Replace('@', side);
                    if (tail != bone && !tail.StartsWith(bone + "/", StringComparison.Ordinal)) continue;
                    string alt = path.Substring(0, at) + MountedTracks[i, 1 - dir].Replace('@', side) + tail;
                    Transform parent = root;
                    foreach (string part in alt.Split('/'))
                    {
                        Transform found = null;
                        for (int k = 0; k < parent.childCount; k++)
                        {
                            Transform child = parent.GetChild(k);
                            if (child.name != part) continue;
                            if (found != null) return null;
                            found = child;
                        }
                        if (found == null) return null;
                        parent = found;
                    }
                    return parent;
                }
            }
            return null;
        }

        private static void TryPatchTimeline(Harmony harmony)
        {
            try
            {
                System.Reflection.Assembly[] asms = AppDomain.CurrentDomain.GetAssemblies();
                Type timelineType = null;
                for (int i = 0; i < asms.Length; i++)
                {
                    System.Reflection.Assembly a = asms[i];
                    if (a == null) continue;
                    string an = a.GetName().Name;
                    if (string.Equals(an, "Timeline", StringComparison.OrdinalIgnoreCase))
                    {
                        timelineType = a.GetType("Timeline.Timeline", false);
                        if (timelineType != null) break;
                    }
                }
                if (timelineType == null) return;

                System.Reflection.MethodInfo mi = timelineType.GetMethod(
                    "Interpolate",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic,
                    null,
                    new Type[] { typeof(bool) },
                    null);
                if (mi == null) return;

                System.Reflection.MethodInfo postfix = typeof(KneeRigPlugin).GetMethod(
                    "Postfix_TimelineInterpolate",
                    System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
                if (postfix == null) return;

                harmony.Patch(mi, null, new HarmonyMethod(postfix));
                Log.LogInfo("Harmony：Timeline.Interpolate(before=false) 同帧同步已挂");
            }
            catch (Exception e)
            {
                Log.LogWarning("Harmony：Timeline 同步补丁未挂上：" + e.Message);
            }
        }

        private static void Postfix_TimelineInterpolate(bool __0)
        {
            // Timeline.Interpolate(bool before): true runs in Update() before LateUpdate,
            // false runs in PostLateUpdate() / end of SeekPlaybackTime / Stop() after ExpressionBone.LateUpdate.
            if (__0) return;
            try
            {
                RigDriver.ReapplyAfterTimeline();
            }
            catch (Exception e)
            {
                LogErrorOnce(e);
            }
        }

    }
}
