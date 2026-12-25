using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using UnityEngine;

namespace KK_KneeRig
{
    internal static partial class RigDriver
    {
        // Temporary view of an unposed torso bone. The owner may change
        // during a callback (reload, editor reset or a nested rig update).
        internal struct TorsoPass
        {
            private ShapeBinding _binding;
            private int _reloadGeneration;
            private Transform _target;
            private TorsoAdjustment _layer;

            internal void Begin(ShapeBinding binding)
            {
                ShapeRoot root = binding.Root;
                TorsoAdjustment layer = root.TorsoFor(binding.Bone);
                if (layer == null || !layer.Applied || !OwnsShapeBinding(binding)) return;
                ShapeSlot slot = root.Slots[(int)binding.Bone];
                if (slot.Target == null || slot.Target.parent != slot.OriginalParent) return;
                _binding = binding;
                _reloadGeneration = root.ReloadGeneration;
                _target = slot.Target;
                _layer = layer;
                layer.Remove(_target);
            }

            internal void Finish(bool soma)
            {
                ShapeRoot root = _binding.Root;
                if (_layer == null || _layer.Applied || root.ReloadGeneration != _reloadGeneration
                    || !ShapeRegistry.IsCurrent(root) || !OwnsShapeBinding(_binding)) return;
                ShapeSlot slot = root.Slots[(int)_binding.Bone];
                if (slot.Target == null || slot.Target != _target || slot.Target.parent != slot.OriginalParent) return;
                int frame = _layer.Frame;
                _layer.Apply(_target, _layer.Delta);
                // Reading a KKPE value before LateUpdate doesn't constitute a new pose.
                _layer.Frame = frame;
                if (soma) _layer.SomaFrame = frame;
            }
        }

        private const TrsChannels Spine2Channels = TrsChannels.Pz | TrsChannels.S;
        private const TrsChannels Spine1Channels = TrsChannels.Py | TrsChannels.Pz | TrsChannels.R | TrsChannels.S;
        private delegate Dictionary<int, ShapeInfoBase.BoneInfo> ShapeDictionary(ShapeInfoBase shape);
        private static readonly ShapeDictionary ReadShapeSource = BindShapeDictionary("dictSrc");
        private static readonly ShapeDictionary ReadShapeDestination = BindShapeDictionary("dictDst");

        private static ShapeDictionary BindShapeDictionary(string name)
        {
            FieldInfo field = typeof(ShapeInfoBase).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
            if (field == null) return null;
            try
            {
                DynamicMethod method = new DynamicMethod("ReadShape_" + name, field.FieldType,
                    new Type[] { typeof(ShapeInfoBase) }, typeof(ShapeInfoBase), true);
                ILGenerator il = method.GetILGenerator();
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldfld, field);
                il.Emit(OpCodes.Ret);
                return (ShapeDictionary)method.CreateDelegate(typeof(ShapeDictionary));
            }
            catch (Exception e)
            {
                KneeRigPlugin.LogErrorOnce(e);
                return null;
            }
        }

        private static bool IsCurrentMap(int id, BoneMap map)
        {
            if (map == null || map.MeshRoot == null || IsReloading(id)) return false;
            ChaControl cha = map.Chara;
            if (ReferenceEquals(cha, null)) return true;
            return cha != null && cha.GetInstanceID() == id && cha.loadEnd && map.MatchesChaControl(cha)
                && ReferenceEquals(map.Shapes, ShapeRegistry.Find(cha));
        }

        internal static bool IsOwnedMount(ShapeBinding binding, Transform parent)
        {
            if (parent == null) return false;
            BoneMap map;
            if (!_maps.TryGetValue(binding.Root.Character.GetInstanceID(), out map)
                || !ReferenceEquals(map.Shapes, binding.Root) || (map.ActiveRegions & binding.Region) == 0) return false;
            if (binding.Bone == ShapeBone.KneeFrontL || binding.Bone == ShapeBone.KneeFrontR)
            {
                HcRig knee = binding.Bone == ShapeBone.KneeFrontL ? map.L.Rig : map.R.Rig;
                return knee != null && parent == knee.KneeRoot;
            }
            if (ShapeRoot.IsLegHelper(binding.Bone))
            {
                bool left = binding.Bone < ShapeBone.Thigh1R;
                HcRig rig = left ? map.L.Rig : map.R.Rig;
                bool calf = binding.Bone >= (left ? ShapeBone.Calf2L : ShapeBone.Calf2R);
                return rig != null && parent == (calf ? rig.LegD0 : rig.Thigh00);
            }
            return (binding.Region & RigRegions.Arms) != 0
                && parent == (binding.Region == RigRegions.ArmL ? map.ArmL.Rig.ForearmMount : map.ArmR.Rig.ForearmMount);
        }

        internal static bool OwnsShapeBinding(ShapeBinding binding)
        {
            // Observe editor inputs on twist and reference bones without borrowing ABMX baselines.
            if (binding.Bone >= ShapeBone.Upper1L) return false;
            return DrivesShapeBinding(binding);
        }

        internal static bool DrivesShapeBinding(ShapeBinding binding)
        {
            int id = binding.Root.Character.GetInstanceID();
            BoneMap map;
            return _maps.TryGetValue(id, out map) && ReferenceEquals(map.Shapes, binding.Root)
                && binding.Root.Character.loadEnd && !IsReloading(id) && (map.ActiveRegions & binding.Region) != 0;
        }

        private static bool ReadyParent(ShapeRoot shapes, ShapeBone index, Transform target, TrsChannels shapeChannels)
        {
            return shapes != null && shapes.Has(index, target, shapeChannels)
                && target.parent == shapes.Slots[(int)index].OriginalParent;
        }

        private static bool HipSeeded(SideMap side)
        {
            return ReadyParent(side.Shapes, side.LegSlot, side.LegS, TrsChannels.None)
                && ReadyParent(side.Shapes, side.SiriSlot, side.SiriD, TrsChannels.None)
                && ReadyParent(side.Shapes, ShapeBone.Waist2, side.WaistS2, TrsChannels.None);
        }

        private static bool MountSeeded(ArmSideMap side, ShapeBone index, Transform target)
        {
            // Optional native helpers stay optional, but every present mounted target needs a seed.
            return target == null || (side.Shapes != null && side.Shapes.Has(index, target, TrsChannels.None)
                && (target.parent == side.Shapes.Slots[(int)index].OriginalParent
                    || (side.Rig.Built && target.parent == side.Rig.ForearmMount)));
        }

        private static bool TorsoSeeded(TorsoMap torso)
        {
            return ReadyParent(torso.Shapes, ShapeBone.Spine2, torso.SpineS2, Spine2Channels)
                && ReadyParent(torso.Shapes, ShapeBone.Spine1, torso.SpineS1, Spine1Channels)
                && ReadyParent(torso.Shapes, ShapeBone.Waist1, torso.WaistS1, Spine1Channels);
        }

        private static RigRegions MissingShapeRegions(BoneMap map, RigRegions regions)
        {
            RigRegions missing = RigRegions.None;
            if ((regions & RigRegions.HipL) != 0 && !HipSeeded(map.L)) missing |= RigRegions.HipL;
            if ((regions & RigRegions.HipR) != 0 && !HipSeeded(map.R)) missing |= RigRegions.HipR;
            if ((regions & RigRegions.Waist) != 0 && !TorsoSeeded(map.Torso)) missing |= RigRegions.Waist;
            if ((regions & RigRegions.ArmL) != 0 && !ArmMountsSeeded(map.ArmL)) missing |= RigRegions.ArmL;
            if ((regions & RigRegions.ArmR) != 0 && !ArmMountsSeeded(map.ArmR)) missing |= RigRegions.ArmR;
            if ((regions & RigRegions.ShoulderL) != 0 && !ShoulderSeeded(map.ArmL)) missing |= RigRegions.ShoulderL;
            if ((regions & RigRegions.ShoulderR) != 0 && !ShoulderSeeded(map.ArmR)) missing |= RigRegions.ShoulderR;
            return missing;
        }

        private static bool ArmMountsSeeded(ArmSideMap side)
        {
            return MountSeeded(side, side.ForearmSlot, side.ForearmD2)
                && MountSeeded(side, side.WristSlot, side.WristD);
        }

        private static bool ShoulderSeeded(ArmSideMap side)
        {
            return ReadyParent(side.Shapes, side.ShoulderSlot, side.Shoulder2D, TrsChannels.None)
                && side.Arm00 != null && side.Arm00.parent == side.Shoulder2D.parent;
        }

        internal static void InvalidateShapeRootForBodyReload(ChaControl cha)
        {
            ShapeRoot shapes = ShapeRegistry.Find(cha);
            if (shapes != null) shapes.InvalidateForBodyReload();
        }

        internal struct ShapeUpdateState
        {
            internal ShapeRoot Root;
            internal int Mask, Generation, ReloadGeneration;
            internal bool InitEnd;
        }

        internal static ShapeUpdateState BeginShapeUpdate(ShapeBodyInfoFemale shape)
        {
            ShapeUpdateState state = new ShapeUpdateState { Mask = shape.updateMask, InitEnd = shape.InitEnd };
            if ((state.Mask & 4) == 0 || !state.InitEnd || ReadShapeSource == null || ReadShapeDestination == null)
                return state;
            Dictionary<int, ShapeInfoBase.BoneInfo> source = ReadShapeSource(shape);
            if (source == null || source.Count == 0) return state;
            for (int i = 20; i <= 23; i++)
            {
                ShapeBinding binding;
                if (!ShapeRegistry.TryGet(ShapeTarget(shape, i), out binding) || binding.Bone != ShapeDestination(i)) continue;
                if (!ReferenceEquals(binding.Root.Character.sibBody, shape)) continue;
                state.Root = binding.Root;
                state.Generation = binding.Root.Generation;
                state.ReloadGeneration = binding.Root.ReloadGeneration;
                break;
            }
            return state;
        }

        internal static void EndShapeUpdate(ShapeBodyInfoFemale shape, ShapeUpdateState state)
        {
            ShapeRoot root = state.Root;
            if (!state.InitEnd || (state.Mask & 4) == 0 || !shape.InitEnd || !ShapeRegistry.IsCurrent(root)
                || state.Generation != root.Generation || state.ReloadGeneration != root.ReloadGeneration
                || !ReferenceEquals(root.Character.sibBody, shape)) return;
            for (int i = 20; i <= 23; i++)
            {
                ShapeBone index = ShapeDestination(i);
                Transform target = ShapeTarget(shape, i);
                if (!ReadyParent(root, index, target, TrsChannels.None)) continue;
                root.Slots[(int)index].PublishShape(LocalTrs.Read(target), i == 20 || i == 23 ? Spine2Channels : Spine1Channels);
            }
        }

        private static ShapeBone ShapeDestination(int index)
        {
            return (ShapeBone)((int)ShapeBone.Spine2 + index - 20);
        }

        private static Transform ShapeTarget(ShapeBodyInfoFemale shape, int index)
        {
            ShapeInfoBase.BoneInfo info;
            Dictionary<int, ShapeInfoBase.BoneInfo> destination = ReadShapeDestination(shape);
            return destination != null && destination.TryGetValue(index, out info) && info != null ? info.trfBone : null;
        }
    }
}
