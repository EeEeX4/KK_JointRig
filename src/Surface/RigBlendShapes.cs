using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;

namespace KK_KneeRig
{
    internal static class RigBlendShapes
    {
        internal static bool Owns(string name)
        {
            return JointPsd.Owns(name) || ElbowPsd.Owns(name) || HipJcmPsd.IsHipJcmShape(name) || GarmentAntiClip.IsProceduralShape(name);
        }

        internal static void ClearOwned(SkinnedMeshRenderer smr, Mesh mesh)
        {
            if (mesh == null || HcSkin.DisplayMesh(smr) != mesh) return;
            int count = mesh.blendShapeCount;
            for (int i = 0; i < count; i++)
                if (smr.GetBlendShapeWeight(i) != 0f && Owns(mesh.GetBlendShapeName(i)))
                    smr.SetBlendShapeWeight(i, 0f);
        }

        // A replaced or inactive variant can be missing from both bake lists.
        // Only walk this character on full release, never in the disabled loop.
        internal static void ClearCharacter(Transform root)
        {
            if (root == null) return;
            foreach (SkinnedMeshRenderer smr in SkinCandidates.Read(root))
                ClearOwned(smr, HcSkin.DisplayMesh(smr));
        }

        private struct ShapeFrame
        {
            public string Name;
            public float Weight;
            public Vector3[] Vertices, Normals, Tangents;
        }

        // Unity cannot remove an individual BlendShape. Preserve every authored
        // frame and its renderer weight when replacing an earlier procedural bake.
        internal static Dictionary<string, float> Capture(SkinnedMeshRenderer smr, Mesh mesh,
            Predicate<string> replacing, bool removeOldShapes)
        {
            var weights = new Dictionary<string, float>(mesh.blendShapeCount, StringComparer.Ordinal);
            List<ShapeFrame> frames = removeOldShapes ? new List<ShapeFrame>(mesh.blendShapeCount) : null;
            for (int i = 0; i < mesh.blendShapeCount; i++)
            {
                string name = mesh.GetBlendShapeName(i);
                if (replacing(name)) continue;
                weights[name] = smr.GetBlendShapeWeight(i);
                if (frames == null) continue;
                int n = mesh.vertexCount;
                for (int j = 0; j < mesh.GetBlendShapeFrameCount(i); j++)
                {
                    ShapeFrame frame = new ShapeFrame();
                    frame.Name = name;
                    frame.Weight = mesh.GetBlendShapeFrameWeight(i, j);
                    frame.Vertices = new Vector3[n];
                    frame.Normals = new Vector3[n];
                    frame.Tangents = new Vector3[n];
                    mesh.GetBlendShapeFrameVertices(i, j, frame.Vertices, frame.Normals, frame.Tangents);
                    frames.Add(frame);
                }
            }
            if (frames != null)
            {
                mesh.ClearBlendShapes();
                for (int i = 0; i < frames.Count; i++)
                {
                    ShapeFrame f = frames[i];
                    mesh.AddBlendShapeFrame(f.Name, f.Weight, f.Vertices, f.Normals, f.Tangents);
                }
            }
            return weights;
        }

        // Rebinding forces Unity 5.6 to resize this renderer's blendshape weights.
        internal static void Rebind(SkinnedMeshRenderer smr, Mesh mesh,
            Transform[] bones, Transform root, Dictionary<string, float> stockWeights)
        {
            Bounds bounds = smr.localBounds;
            smr.sharedMesh = null;
            smr.sharedMesh = mesh;
            smr.bones = bones;
            smr.rootBone = root;
            smr.localBounds = bounds;
            Restore(smr, mesh, stockWeights);
            JointRigInterop.Queue(smr, mesh, SkinChanges.Shapes, -1);
        }

        internal static void Restore(SkinnedMeshRenderer smr, Mesh mesh, Dictionary<string, float> weights)
        {
            if (mesh == null || HcSkin.DisplayMesh(smr) != mesh) return;
            for (int i = 0, count = mesh.blendShapeCount; i < count; i++)
            {
                string name = mesh.GetBlendShapeName(i);
                float weight;
                if (!weights.TryGetValue(name, out weight) && !Owns(name)) continue;
                smr.SetBlendShapeWeight(i, weight);
            }
        }

        // KKShapeEditor 2.0.10 moves kkse_* to the tail. Its sparse restore
        // replays nonzero slots by name, but Unity can keep 100 in the old slot.
        // Supply the missing zero baseline only for our own generated channels.
        private static void BeforeRestore(SkinnedMeshRenderer __0, Mesh __1)
        {
            ClearOwned(__0, __1);
        }

        // If a stale copy already contained a nonzero correction, the editor
        // may have saved that value too. A disabled rig has no later pose pass.
        private static void AfterRestore(SkinnedMeshRenderer __0, Mesh __1)
        {
            if (KneeRigPlugin.Enabled != null && !KneeRigPlugin.Enabled.Value)
                ClearOwned(__0, __1);
        }

        // Clothing BlendShape uses the same four numeric indices on every
        // variant. A variant with no authored sliders can start with our JCMs.
        private static void SetClothingWeight(SkinnedMeshRenderer smr, int index, float value)
        {
            Mesh mesh = HcSkin.DisplayMesh(smr);
            if (mesh == null || index < 0 || index >= mesh.blendShapeCount) return;
            if (!Owns(mesh.GetBlendShapeName(index))) smr.SetBlendShapeWeight(index, value);
        }

        private static IEnumerable<CodeInstruction> ProtectSlots(IEnumerable<CodeInstruction> code)
        {
            MethodInfo write = AccessTools.Method(typeof(SkinnedMeshRenderer), "SetBlendShapeWeight");
            MethodInfo guarded = AccessTools.Method(typeof(RigBlendShapes), "SetClothingWeight");
            foreach (CodeInstruction op in code)
            {
                if ((op.opcode == OpCodes.Callvirt || op.opcode == OpCodes.Call) && Equals(op.operand, write))
                {
                    op.opcode = OpCodes.Call;
                    op.operand = guarded;
                }
                yield return op;
            }
        }

        internal static void Install(Harmony harmony)
        {
            if (harmony == null) return;
            foreach (Assembly a in AppDomain.CurrentDomain.GetAssemblies())
            {
                try
                {
                    Type cache = a.GetType("KKShapeEditor.BlendShapeRebuildCache", false);
                    if (cache != null)
                    {
                        MethodInfo restore = AccessTools.Method(cache, "RestoreSmrWeights",
                            new Type[] { typeof(SkinnedMeshRenderer), typeof(Mesh) });
                        if (restore != null && restore.IsStatic && restore.ReturnType == typeof(void))
                        {
                            harmony.Patch(restore, new HarmonyMethod(typeof(RigBlendShapes), "BeforeRestore"),
                                new HarmonyMethod(typeof(RigBlendShapes), "AfterRestore"));
                            KneeRigPlugin.LogRuntime("[BlendShape] KKShapeEditor named restore enabled");
                        }
                    }
                    Type cloth = a.GetType("KK_ClothingBlendShape.ChaClothesBlendShape", false);
                    if (cloth == null) continue;
                    Type ctrl = a.GetType("KK_ClothingBlendShape.ClothingBlendShapeController", false);
                    Type data = a.GetType("KK_ClothingBlendShape.BlendShapeData", false);
                    HarmonyMethod guard = new HarmonyMethod(typeof(RigBlendShapes), "ProtectSlots");
                    MethodInfo awake = AccessTools.DeclaredMethod(cloth, "Awake", Type.EmptyTypes);
                    if (awake != null) harmony.Patch(awake, null, null, guard);
                    if (ctrl != null && data != null)
                    {
                        MethodInfo set = AccessTools.DeclaredMethod(ctrl, "SetMeshWeight", new Type[] { cloth, data });
                        if (set != null) harmony.Patch(set, null, null, guard);
                    }
                    KneeRigPlugin.LogRuntime("[BlendShape] Clothing BlendShape slot protection enabled");
                }
                catch (Exception ex)
                {
                    KneeRigPlugin.Log.LogWarning("[BlendShape] " + a.GetName().Name + ": " + ex.Message);
                }
            }
        }
    }
}
