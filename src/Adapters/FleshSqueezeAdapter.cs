using System;
using System.Reflection;
using BepInEx;
using BepInEx.Bootstrap;
using HarmonyLib;
using UnityEngine;

namespace KK_KneeRig
{
    // Adapter for the two known preview.27 builds. No assembly reference to FleshSqueeze.
    internal static class FleshSqueezeAdapter
    {
#if KKS
        internal const string PluginId = "fleshsqueeze.kks";
        private const string Build = "0e89abef-dcf9-49bf-9134-3375a23d2133";
        private const string Legacy = "kks.kneerig.fusion.rebind";
#else
        internal const string PluginId = "fleshsqueeze.kk";
        private const string Build = "eacfb3ed-ef84-4f7b-8dd9-79d9c3a6c2b2";
        private const string Legacy = "kk.kneerig.fusion.rebind";
#endif
        private const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic;
        private static FieldInfo _renderer;
        private static bool _active;

        internal static void Install(Harmony harmony)
        {
            if (_active || !KneeReference.InStudio) return;
            PluginInfo plugin;
            if (!Chainloader.PluginInfos.TryGetValue(PluginId, out plugin) || plugin.Instance == null) return;
            Assembly assembly = plugin.Instance.GetType().Assembly;
            if (assembly.ManifestModule.ModuleVersionId.ToString() != Build)
            {
                KneeRigPlugin.Log.LogWarning("Skipping unknown FleshSqueeze build " + assembly.ManifestModule.ModuleVersionId);
                return;
            }
            Attach(harmony, assembly);
        }

        private static void Attach(Harmony harmony, Assembly assembly)
        {
            try
            {
                var data = assembly.GetType("FleshSqueeze.Runtime.MeshData", true);
                var handle = assembly.GetType("FleshSqueeze.Runtime.MeshHandle", true);
                var args = new Type[] { typeof(Mesh) };
                var clone = data.GetMethod("Clone", Flags | BindingFlags.Static, null, args, null);
                var swap = handle.GetMethod("Swap", Flags | BindingFlags.Instance, null, args, null);
                _renderer = handle.GetField("Renderer", Flags | BindingFlags.Instance);
                if (clone == null || clone.ReturnType != typeof(Mesh) || swap == null
                    || _renderer == null || _renderer.FieldType != typeof(SkinnedMeshRenderer))
                    throw new MissingMemberException("Incompatible MeshData.Clone or MeshHandle.Swap");
                if (AlreadyPatched(clone) || AlreadyPatched(swap)) return;
                var t = typeof(FleshSqueezeAdapter);
                harmony.Patch(clone, null, new HarmonyMethod(t, "AfterClone"), null, null, null);
                harmony.Patch(swap, new HarmonyMethod(t, "BeforeSwap"), new HarmonyMethod(t, "AfterSwap"), null, null, null);
                _active = true;
                KneeRigPlugin.Log.LogInfo("FleshSqueeze mesh handoff enabled");
            }
            catch (Exception e) { Disable(e); }
        }

        private static bool AlreadyPatched(MethodInfo method)
        {
            var hooks = Harmony.GetPatchInfo(method);
            if (hooks != null)
                foreach (string owner in hooks.Owners)
                    if (owner == Legacy || owner == KneeRigPlugin.Guid) return true;
            return false;
        }

        private static void Disable(Exception e)
        {
            _active = false;
            KneeRigPlugin.Log.LogWarning("FleshSqueeze handoff disabled: " + e);
        }

        internal static void Reset() { _active = false; _renderer = null; }

        private static void AfterClone(Mesh __0, Mesh __result)
        {
            if (!_active) return;
            try { MeshHandoffV1.TryCleanCopy(__0, __result); }
            catch (Exception e) { Disable(e); }
        }

        private static void BeforeSwap(object __instance, Mesh __0, out MeshHandoffV1.CompleteSwap __state)
        {
            __state = null;
            if (!_active || !MeshHandoffV1.OnMainThread) return;
            try
            {
                var renderer = _renderer.GetValue(__instance) as SkinnedMeshRenderer;
                if (renderer != null) __state = MeshHandoffV1.BeginSwap(renderer, renderer.sharedMesh, __0);
            }
            catch (Exception e) { Disable(e); }
        }

        private static void AfterSwap(MeshHandoffV1.CompleteSwap __state)
        {
            if (__state == null) return;
            try { __state(); }
            catch (Exception e) { Disable(e); }
        }
    }
}

