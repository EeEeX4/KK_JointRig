using UnityEngine;

namespace KK_KneeRig
{
    // Local deltas are computed from captured inputs. Never accumulate a correction
    // by reading the previous frame's corrected waist rotation.
    internal static class TorsoResponse
    {
        internal static Quaternion Waist(Quaternion rest, HcMath.HcHipSiriDeltas l, HcMath.HcHipSiriDeltas r)
        {
            float bend = Mathf.Clamp(-.12f * (l.FlexDeg + r.FlexDeg) + .08f * (l.ExtDeg + r.ExtDeg), -28f, 15f);
            float tilt = Mathf.Clamp(.08f * (l.AbdDeg - r.AbdDeg), -12f, 12f);
            Quaternion delta = HcMath.QuatMul(HcMath.AxisAngle(tilt, Vector3.forward),
                                                HcMath.AxisAngle(bend, Vector3.right));
            Quaternion q = HcMath.QuatMul(rest, delta);
            return HcMath.QuatNorm(q.x, q.y, q.z, q.w);
        }
    }

    internal static partial class RigDriver
    {
        private static void EnterRegions(BoneMap map, RigRegions parts)
        {
            RigRegions entering = parts & ~map.ActiveRegions;
            if ((entering & RigRegions.KneeL) != 0) CaptureKneeBaseline(map.L);
            if ((entering & RigRegions.KneeR) != 0) CaptureKneeBaseline(map.R);
            if ((entering & RigRegions.ArmL) != 0) map.ArmL.CaptureElbowHelpers();
            if ((entering & RigRegions.ArmR) != 0) map.ArmR.CaptureElbowHelpers();
            map.ActiveRegions |= entering;
        }

        private static void ApplyRegionsCore(BoneMap map, RigRegions regions, bool fastTimelinePass)
        {
            ShapeRoot root = map.Shapes;
            if (root != null) root.Editor.Refresh(root);
            if (!fastTimelinePass) EnterRegions(map, regions);
            if ((regions & RigRegions.Knees) != 0) Knees(map,regions,fastTimelinePass);
            if ((regions & (RigRegions.AutoClavicleL | RigRegions.AutoClavicleR)) != 0)
                Clavicles(map,regions);
            if ((regions & RigRegions.Arms) != 0) Arms(map,regions,fastTimelinePass);
            if ((regions & RigRegions.ShoulderL) != 0) ApplyShoulderSide(map.ArmL,fastTimelinePass);
            if ((regions & RigRegions.ShoulderR) != 0) ApplyShoulderSide(map.ArmR,fastTimelinePass);
            if ((regions & (RigRegions.HipL | RigRegions.HipR)) != 0) Hips(map,regions,fastTimelinePass);
            if ((regions & RigRegions.Waist) != 0) ApplyWaistSpine(map.Torso);
            if (root == null) return;
            if ((regions & RigRegions.KneeL) != 0) ApplyReferenceEdits(root,ShapeBone.KneeFrontL);
            if ((regions & RigRegions.KneeR) != 0) ApplyReferenceEdits(root,ShapeBone.KneeFrontR);
            if ((regions & RigRegions.ArmL) != 0) ApplyReferenceEdits(root,ShapeBone.ElbowFrontL);
            if ((regions & RigRegions.ArmR) != 0) ApplyReferenceEdits(root,ShapeBone.ElbowFrontR);
            root.TrackAnimation(true);
        }

        private static void Knees(BoneMap map,RigRegions regions,bool replay)
        {
            bool paired = (regions & RigRegions.Knees) == RigRegions.Knees;
            bool rigsPrepared = paired && !replay && EnsureSharedRigSkin(map);
            float shelf = GetThighShelfGain(map.Profile);
            if ((regions & RigRegions.KneeL) != 0) SolveKnee(map.L,paired,rigsPrepared,shelf,replay);
            if ((regions & RigRegions.KneeR) != 0) SolveKnee(map.R,paired,rigsPrepared,shelf,replay);
        }

        private static void Clavicles(BoneMap map,RigRegions regions)
        {
            float strength;
            bool pin;
            GetAutoClavicleParams(map.Profile,out strength,out pin);
            if ((regions & RigRegions.AutoClavicleL) != 0) ApplyAutoClavicleSide(map.ArmL,strength,pin);
            if ((regions & RigRegions.AutoClavicleR) != 0) ApplyAutoClavicleSide(map.ArmR,strength,pin);
        }

        private static void Arms(BoneMap map,RigRegions regions,bool replay)
        {
            bool paired = (regions & RigRegions.Arms) == RigRegions.Arms;
            bool rigsPrepared = paired && !replay && EnsureSharedArmSkin(map);
            if ((regions & RigRegions.ArmL) != 0) ApplyArmSide(map.ArmL,paired,rigsPrepared,replay);
            if ((regions & RigRegions.ArmR) != 0) ApplyArmSide(map.ArmR,paired,rigsPrepared,replay);
        }

        private static HcMath.HcHipSiriDeltas HipOutput(SideMap side, bool owned, bool replay, float pull)
        {
            if (!owned || side == null) return default(HcMath.HcHipSiriDeltas);
            ApplyHipSide(side,replay,pull);
            return side.HipCacheValid ? side.HipCacheDeltas : default(HcMath.HcHipSiriDeltas);
        }

        private static void Hips(BoneMap m,RigRegions regions,bool replay)
        {
            float pull = GetHipPullStrength(m.Profile);
            HcMath.HcHipSiriDeltas left = HipOutput(m.L,(regions & RigRegions.HipL) != 0,replay,pull);
            HcMath.HcHipSiriDeltas right = HipOutput(m.R,(regions & RigRegions.HipR) != 0,replay,pull);
            Transform waist = m.L != null && m.L.WaistS2 != null ? m.L.WaistS2 : (m.R == null ? null : m.R.WaistS2);
            if (waist != null && m.Shapes != null && m.Shapes.Has(ShapeBone.Waist2,waist,TrsChannels.None))
            {
                Quaternion rest = m.Shapes.Slots[(int)ShapeBone.Waist2].CurrentEffective.R;
                m.LastCommit.Waist2Rotation = TorsoResponse.Waist(rest,left,right);
                waist.localRotation = m.LastCommit.Waist2Rotation;
            }
            if (m.MeshRoot == null) return;
            float gain = GetHipJcmGain(m.Profile);
            if (gain <= .0001f) { m.HipJcm.ResetWeights(); return; }
            if (!replay) m.HipJcm.Ensure(m.MeshRoot);
            m.HipJcm.Apply(left,right,gain,GetHipFoldStrength(m.Profile));
        }
    }
}
