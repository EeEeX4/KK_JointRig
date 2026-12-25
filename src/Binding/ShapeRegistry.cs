using System;
using System.Collections.Generic;
using UnityEngine;

namespace KK_KneeRig
{
    internal struct ShapeBinding
    {
        internal ShapeRoot Root;
        internal ShapeBone Bone;

        internal RigRegions Region
        {
            get
            {
                switch (Bone)
                {
                    case ShapeBone.LegL:
                    case ShapeBone.SiriL: return RigRegions.HipL;
                    case ShapeBone.LegR:
                    case ShapeBone.SiriR: return RigRegions.HipR;
                    case ShapeBone.Waist2: return RigRegions.HipL | RigRegions.HipR;
                    case ShapeBone.ShoulderL: return RigRegions.ShoulderL;
                    case ShapeBone.ShoulderR: return RigRegions.ShoulderR;
                    case ShapeBone.Upper1L:
                    case ShapeBone.Upper2L:
                    case ShapeBone.Upper3L:
                    case ShapeBone.HandL:
                    case ShapeBone.ElbowFrontL:
                    case ShapeBone.ElbowBackL:
                    case ShapeBone.ForearmL:
                    case ShapeBone.WristL: return RigRegions.ArmL;
                    case ShapeBone.Upper1R:
                    case ShapeBone.Upper2R:
                    case ShapeBone.Upper3R:
                    case ShapeBone.HandR:
                    case ShapeBone.ElbowFrontR:
                    case ShapeBone.ElbowBackR:
                    case ShapeBone.ForearmR:
                    case ShapeBone.WristR: return RigRegions.ArmR;
                    case ShapeBone.Thigh1L: return RigRegions.KneeL | RigRegions.HipL;
                    case ShapeBone.Thigh1R: return RigRegions.KneeR | RigRegions.HipR;
                    case ShapeBone.Thigh2L:
                    case ShapeBone.KneeFrontL:
                    case ShapeBone.KneeBackL:
                    case ShapeBone.Thigh3L:
                    case ShapeBone.Calf2L:
                    case ShapeBone.Calf3L: return RigRegions.KneeL;
                    case ShapeBone.Thigh2R:
                    case ShapeBone.KneeFrontR:
                    case ShapeBone.KneeBackR:
                    case ShapeBone.Thigh3R:
                    case ShapeBone.Calf2R:
                    case ShapeBone.Calf3R: return RigRegions.KneeR;
                    default: return RigRegions.Waist;
                }
            }
        }
    }

    // Own both indexes and the lifetime of shape baselines. A callback may
    // outlive its root during a body reload. Validate identity before use.
    internal static class ShapeRegistry
    {
        private static readonly string[] ShapeBoneNames =
        {
            "cf_s_leg_L", "cf_s_leg_R", "cf_d_siri_L", "cf_d_siri_R",
            "cf_s_spine02", "cf_s_spine01", "cf_s_waist01", "cf_s_waist02",
            "cf_d_shoulder02_L", "cf_d_shoulder02_R",
            "cf_d_forearm02_L", "cf_d_forearm02_R", "cf_d_wrist_L", "cf_d_wrist_R",
            "cf_d_thigh01_L", "cf_d_thigh02_L", "cf_d_thigh03_L", "cf_d_leg02_L", "cf_d_leg03_L",
            "cf_d_thigh01_R", "cf_d_thigh02_R", "cf_d_thigh03_R", "cf_d_leg02_R", "cf_d_leg03_R",
            "cf_d_arm01_L", "cf_d_arm02_L", "cf_d_arm03_L", "cf_d_hand_L",
            "cf_d_arm01_R", "cf_d_arm02_R", "cf_d_arm03_R", "cf_d_hand_R",
            "cf_d_kneeF_L", "cf_s_kneeB_L", "cf_d_kneeF_R", "cf_s_kneeB_R",
            "cf_s_elbo_L", "cf_s_elboback_L", "cf_s_elbo_R", "cf_s_elboback_R"
        };
        private static readonly Dictionary<Transform, ShapeRoot> _shapeRoots = new Dictionary<Transform, ShapeRoot>();
        private static readonly Dictionary<Transform, ShapeBinding> _shapeTargets = new Dictionary<Transform, ShapeBinding>();
        private static int _rootGeneration;

        private static readonly Dictionary<string, int> SlotByName = IndexNames();

        private static Dictionary<string, int> IndexNames()
        {
            var result = new Dictionary<string, int>(ShapeBoneNames.Length, StringComparer.Ordinal);
            for (int i = 0; i < ShapeBoneNames.Length; i++) result.Add(ShapeBoneNames[i], i);
            return result;
        }

        internal static void Seed(ChaControl cha, Transform root)
        {
            if (cha == null || root == null || cha.objBodyBone != root.gameObject) return;
            ShapeRoot existing;
            if (_shapeRoots.TryGetValue(root, out existing)) return;

            ShapeRoot shapes = new ShapeRoot(cha, root, ++_rootGeneration);
            Transform[] descendants = root.GetComponentsInChildren<Transform>(true);
            for (int i = 0; i < descendants.Length; i++)
            {
                Transform target = descendants[i];
                if (target == null) continue;
                int slot;
                if (!SlotByName.TryGetValue(target.name, out slot) || shapes.Slots[slot].Target != null) continue;
                LocalTrs stock = LocalTrs.Read(target);
                if (!stock.Finite) continue;
                shapes.Slots[slot] = new ShapeSlot
                {
                    Target = target, OriginalParent = target.parent, Stock = stock, Shape = stock,
                    Effective = stock, Valid = TrsChannels.All, RootGeneration = shapes.Generation,
                    Source = ShapeSource.Stock
                };
                _shapeTargets[target] = new ShapeBinding { Root = shapes, Bone = (ShapeBone)slot };
            }
            _shapeRoots.Add(root, shapes);
        }

        internal static ShapeRoot Find(ChaControl cha)
        {
            ShapeRoot shapes;
            if (cha == null || cha.objBodyBone == null
                || !_shapeRoots.TryGetValue(cha.objBodyBone.transform, out shapes)
                || !ReferenceEquals(shapes.Character, cha)) return null;
            return shapes;
        }

        internal static bool IsCurrent(ShapeRoot shapes)
        {
            return shapes != null && ReferenceEquals(Find(shapes.Character), shapes);
        }

        internal static bool TryGet(Transform target, out ShapeBinding binding)
        {
            binding = default(ShapeBinding);
            return target != null && _shapeTargets.TryGetValue(target, out binding)
                && IsCurrent(binding.Root) && binding.Root.Has(binding.Bone, target, TrsChannels.None);
        }

        internal static string NameOf(ShapeBone bone)
        {
            return ShapeBoneNames[(int)bone];
        }

        internal static void Clear()
        {
            _shapeRoots.Clear();
            _shapeTargets.Clear();
        }

        private static void RemoveTarget(Transform target, ShapeRoot root)
        {
            ShapeBinding owner;
            if (!ReferenceEquals(target, null) && _shapeTargets.TryGetValue(target, out owner)
                && ReferenceEquals(owner.Root, root)) _shapeTargets.Remove(target);
        }

        internal static void Purge(Predicate<int> isReloading)
        {
            List<ShapeRoot> retired = null;
            foreach (ShapeRoot root in _shapeRoots.Values)
            {
                if (root.Root == null || root.Character == null
                    || (!IsCurrent(root) && !isReloading(root.Character.GetInstanceID())))
                {
                    if (retired == null) retired = new List<ShapeRoot>();
                    retired.Add(root);
                }
                else
                {
                    for (int i = 0; i < root.Slots.Length; i++)
                    {
                        Transform target = root.Slots[i].Target;
                        if (target != null || ReferenceEquals(target, null)) continue;
                        RemoveTarget(target, root);
                        root.Slots[i] = default(ShapeSlot);
                    }
                }
            }
            if (retired == null) return;
            for (int i = 0; i < retired.Count; i++)
            {
                ShapeRoot root = retired[i];
                for (int j = 0; j < root.Slots.Length; j++)
                    RemoveTarget(root.Slots[j].Target, root);
                _shapeRoots.Remove(root.Root);
            }
        }
    }
}
