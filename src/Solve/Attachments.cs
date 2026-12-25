using UnityEngine;

namespace KK_KneeRig
{
    internal static partial class RigDriver
    {
        // Restore only the position and rotation we captured. Never replace a live
        // editor axis with the entry pose, even for the duration of the release.
        private static void RestoreReference(Transform bone, Vector3 pos, Quaternion rot, ShapeRoot releasing)
        {
            if (bone == null) return;
            if (releasing != null)
            {
                ShapeBinding binding;
                if (!ShapeRegistry.TryGet(bone, out binding) || !ReferenceEquals(binding.Root, releasing)) return;
                ShapeSlot slot = releasing.Slots[(int)binding.Bone];
                if (bone.parent != slot.OriginalParent) return;
                TrsChannels mask = slot.EditorChannels | slot.AbmxChannels;
                if (slot.Animation != null && Time.frameCount - slot.Animation.Frame <= 2)
                    mask |= slot.Animation.Channels;
                LocalTrs restored = ShapeSlot.Merge(new LocalTrs(pos, rot, Vector3.one), slot.CurrentEffective, mask);
                pos = restored.P;
                rot = restored.R;
            }
            bone.localRotation = rot;
            bone.localPosition = pos;
        }

        private static void ApplyReferenceEdits(ShapeRoot root, ShapeBone first)
        {
            for (int i = (int)first; i <= (int)first + 1; i++)
            {
                TrsChannels channels = root.Slots[i].EditorChannels | root.Slots[i].AbmxChannels;
                if (root.Slots[i].Animation != null) channels |= root.Slots[i].Animation.Channels;
                if (channels == TrsChannels.None) continue;
                Transform bone = root.Slots[i].Target;
                if (bone == null) continue;
                Transform parent = bone.parent;
                if (parent != root.Slots[i].OriginalParent
                    && !IsOwnedMount(new ShapeBinding { Root = root, Bone = (ShapeBone)i }, parent)) continue;
                ShapeSlot.Merge(LocalTrs.Read(bone), root.Slots[i].CurrentEffective, channels).Write(bone);
            }
        }
        private static float GetHipFlexDeg(SideMap s)
        {
            if (s == null || s.Hip == null) return 0f;
            if (s.HipCacheValid) return s.HipCacheDeltas.FlexDeg;
            Quaternion restThigh = (s.Rig != null && s.Rig.Built) ? s.Rig.RestHipRot : s.BaseHipRot;
            Quaternion qRel = HcMath.QuatMul(HcMath.QuatInv(restThigh), s.Hip.localRotation);
            return HcMath.HipLiftAngle(qRel);
        }

        private static float GetKneeFlexDeg(SideMap s)
        {
            if (s == null || !s.Complete || s.Hip == null || s.Knee == null || s.Ankle == null) return 0f;
            float ang = KneeAngle(s);
            return ang < 0f ? 0f : Mathf.Clamp(180f - ang, 0f, 175f);
        }

        private static float GetElbowFlexDeg(ArmSideMap s)
        {
            if (s == null || !s.Complete || s.Arm00 == null || s.Elbow == null || s.Hand == null) return 0f;
            Vector3 u = s.Arm00.position - s.Elbow.position;
            Vector3 f = s.Hand.position - s.Elbow.position;
            if (u.sqrMagnitude < 1e-8f || f.sqrMagnitude < 1e-8f) return 0f;
            return Mathf.Clamp(180f - Vector3.Angle(u, f), 0f, 175f);
        }
    }
}
