using System.Globalization;
using UnityEngine;

namespace KK_KneeRig
{
    internal static partial class RigDriver
    {
        private static void RestoreHip(SideMap s)
        {
            if (s == null) return;
            if (s.SiriWritten)
            {
                RestoreShapeBone(s.Shapes, s.SiriSlot, s.SiriD);
                if (s.ThighD1 != null)
                {

                    bool rb = s.Rig != null && s.Rig.Built;
                    // Ownership is P/S only. R belongs to native Thigh or the knee solver,
                    // including during a hip release, a reload and an editor-driven pose.
                    LocalTrs basis = rb
                        ? new LocalTrs(s.Rig.D1Pos0, s.Rig.D1Rot0, s.Rig.D1Scale0)
                        : s.LegHelper(0,s.ThighD1,new LocalTrs(s.BaseThighD1Pos,s.BaseThighD1Rot,s.BaseThighD1Scale),0f);
                    if (!rb) basis = s.LegPose(0,basis,0f);
                    s.ThighD1.localPosition = basis.P;
                    s.ThighD1.localScale = basis.S;
                }
                RestoreShapeBone(s.Shapes, s.LegSlot, s.LegS);
                s.SiriWritten = false;
            }
            if (s.HipLegSkin != null) s.HipLegSkin.Release();
            s.HipCacheValid = false;
        }

        private static void ApplyHipSide(SideMap s, bool fastTimelinePass, float pull)
        {
            Quaternion curThigh = s.Hip.localRotation;
            Quaternion restThigh = (s.Rig != null && s.Rig.Built) ? s.Rig.RestHipRot : s.BaseHipRot;
            Quaternion qRel = HcMath.QuatMul(HcMath.QuatInv(restThigh), curThigh);
            HcMath.HcHipSiriDeltas hd;
            if (s.HipCacheValid
                && curThigh.x == s.HipCacheThighRot.x && curThigh.y == s.HipCacheThighRot.y
                && curThigh.z == s.HipCacheThighRot.z && curThigh.w == s.HipCacheThighRot.w
                && restThigh.x == s.HipCacheRestRot.x && restThigh.y == s.HipCacheRestRot.y
                && restThigh.z == s.HipCacheRestRot.z && restThigh.w == s.HipCacheRestRot.w)
            {
                hd = s.HipCacheDeltas;
            }
            else
            {
                hd = HcMath.ComputeHipSiriDeltas(qRel, s.Side == "L");
                s.HipCacheThighRot = curThigh;
                s.HipCacheRestRot = restThigh;
                s.HipCacheDeltas = hd;
                s.HipCacheValid = true;
            }

            if (s.HipLegSkin != null)
                s.HipLegSkin.ApplyPosterior(s, ref hd, fastTimelinePass, pull);

            s.SiriDiagnostic = ApplyHipBone(s.Shapes.Slots[(int)s.SiriSlot],
                new LocalTrs(hd.PosOffset, hd.RotDelta, hd.ScaleMult));
            s.SiriWritten = true;

            if (s.ThighD1 != null)
            {
                bool rb = s.Rig != null && s.Rig.Built;
                LocalTrs rest = rb ? new LocalTrs(s.Rig.D1Pos0, s.Rig.D1Rot0, s.Rig.D1Scale0)
                    : s.LegHelper(0, s.ThighD1, new LocalTrs(s.BaseThighD1Pos, s.BaseThighD1Rot, s.BaseThighD1Scale), 0f);
                rest = s.LegPose(0, rest, 0f);
                Vector3 d1PosBase = rest.P;
                Vector3 d1SclBase = rest.S;
                // Decouple cf_d_thigh01 (hip socket / lower glute) from KB_Thigh00's DeepHip -Z/-Y pull
                // so deep squats keep the glute-thigh junction full while thigh02/03 still clear the belly.
                Vector3 deepCancel = Vector3.zero;
                if (rb && s.Rig.Thigh00 != null)
                {
                    Vector3 t0p = s.Rig.Thigh00.localPosition;
                    float sy = s.Rig.Thigh00.localScale.y;
                    if (sy < 0.1f) sy = 1f;
                    // Fade deepCancel smoothly above 115 deg lift so overhead poses keep cf_d_thigh01
                    // moving forward-down with KB_Thigh00 into the full glute-to-hamstring curve.
                    float cancelK = 1f - 0.85f * HcMath.Smooth01((hd.LiftDeg - 115f) / 40f);
                    deepCancel = new Vector3(-t0p.x * cancelK, (-t0p.y / sy) * cancelK, -t0p.z * cancelK);
                }
                s.ThighD1.localPosition = d1PosBase + deepCancel + hd.Thigh1PosOffset;
                s.ThighD1.localScale = new Vector3(
                    d1SclBase.x * hd.Thigh1ScaleMult.x,
                    d1SclBase.y * hd.Thigh1ScaleMult.y,
                    d1SclBase.z * hd.Thigh1ScaleMult.z);
            }
            s.LegDiagnostic = ApplyHipBone(s.Shapes.Slots[(int)s.LegSlot],
                new LocalTrs(hd.LegSPosOffset, hd.LegSRotDelta, hd.LegSScaleMult));

            if (hd.FlexDeg >= 5f && !s.HipLogged)
            {
                s.HipLogged = true;
                if (KneeRigPlugin.WillLogRuntime)
                    KneeRigPlugin.LogRuntime(string.Format(CultureInfo.InvariantCulture,
                        "[HipRig] {0} active: flex={1:F1}° ext={2:F1}° abd={3:F1}° off=({4:F1},{5:F1},{6:F1})mm",
                        s.Side, hd.FlexDeg, hd.ExtDeg, hd.AbdDeg,
                        hd.PosOffset.x * 1000f, hd.PosOffset.y * 1000f, hd.PosOffset.z * 1000f));
            }
        }

        private static HipBoneDiagnostic ApplyHipBone(ShapeSlot slot, LocalTrs delta)
        {
            LocalTrs basis = slot.CurrentEffective;
            ApplyBoneDelta(slot.Target, basis, delta);
            return new HipBoneDiagnostic
            {
                Base = basis, Delta = delta, Committed = LocalTrs.Read(slot.Target),
                Source = slot.EditorChannels != TrsChannels.None ? ShapeSource.Kkpe : slot.Source, Revision = slot.ShapeRevision
            };
        }

        private static void RestoreWaistSpine(TorsoMap t)
        {
            if (t == null) return;
            if (t.Shapes != null)
            {
                t.Shapes.Waist.Remove(t.WaistS1);
                t.Shapes.Spine1.Remove(t.SpineS1);
                t.Shapes.Spine2.Remove(t.SpineS2);
            }
            t.CacheValid = false;
        }

        private static void ApplyWaistSpine(TorsoMap t)
        {
            if (t == null || !t.Resolved) return;
            Quaternion q1 = t.Spine1J != null ? t.Spine1J.localRotation : Quaternion.identity;
            Quaternion q2 = t.Spine2J != null ? t.Spine2J.localRotation : Quaternion.identity;
            Quaternion q3 = t.Spine3J != null ? t.Spine3J.localRotation : Quaternion.identity;

            HcMath.HcWaistSpineDeltas wd;
            if (t.CacheValid
                && q1.x == t.CacheQ1.x && q1.y == t.CacheQ1.y && q1.z == t.CacheQ1.z && q1.w == t.CacheQ1.w
                && q2.x == t.CacheQ2.x && q2.y == t.CacheQ2.y && q2.z == t.CacheQ2.z && q2.w == t.CacheQ2.w
                && q3.x == t.CacheQ3.x && q3.y == t.CacheQ3.y && q3.z == t.CacheQ3.z && q3.w == t.CacheQ3.w)
            {
                wd = t.CacheDeltas;
            }
            else
            {
                wd = HcMath.ComputeWaistSpineDeltas(q1, q2, q3);
                t.CacheQ1 = q1; t.CacheQ2 = q2; t.CacheQ3 = q3;
                t.CacheDeltas = wd;
                t.CacheValid = true;
            }

            t.Shapes.Waist.Apply(t.WaistS1, new LocalTrs(wd.WaistPos, wd.WaistRot, wd.WaistScale));
            t.Shapes.Spine1.Apply(t.SpineS1, new LocalTrs(wd.Spine1Pos, wd.Spine1Rot, wd.Spine1Scale));
            t.Shapes.Spine2.Apply(t.SpineS2, new LocalTrs(wd.Spine2Pos, wd.Spine2Rot, wd.Spine2Scale));

            if ((wd.BendDeg >= 5f || Mathf.Abs(wd.TwistDeg) >= 5f) && !t.Logged)
            {
                t.Logged = true;
                if (KneeRigPlugin.WillLogRuntime)
                    KneeRigPlugin.LogRuntime(string.Format(CultureInfo.InvariantCulture,
                        "[WaistRig] active: bend={0:F1}° twist={1:F1}° s1Scale=({2:F3},{3:F3},{4:F3})",
                        wd.BendDeg, wd.TwistDeg, wd.Spine1Scale.x, wd.Spine1Scale.y, wd.Spine1Scale.z));
            }
        }

        private static void ApplyBoneDelta(Transform bone, LocalTrs basis, LocalTrs delta)
        {
            Quaternion q = HcMath.QuatMul(basis.R, delta.R);
            LocalTrs result = new LocalTrs(basis.P + delta.P, HcMath.QuatNorm(q.x, q.y, q.z, q.w),
                Vector3.Scale(basis.S, delta.S));
            result.Write(bone);
        }

        private static void RestoreShapeBone(ShapeRoot shapes, ShapeBone index, Transform bone)
        {
            if (shapes == null || !shapes.Has(index, bone, TrsChannels.None)) return;
            ShapeSlot slot = shapes.Slots[(int)index];
            if (bone.parent == slot.OriginalParent) slot.CurrentEffective.Write(bone);
        }
    }
}
