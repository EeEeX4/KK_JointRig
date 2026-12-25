using System.Globalization;
using UnityEngine;

namespace KK_KneeRig
{
    internal static partial class RigDriver
    {
        private static bool EnsureSharedRigSkin(BoneMap map)
        {
            SideMap L = map.L;
            SideMap R = map.R;
            if (!L.Rig.Build(L) || !R.Rig.Build(R)) return false;
            L.Rig.RefreshFromAbmx();
            R.Rig.RefreshFromAbmx();

            bool reuseSkin = (
                !L.Skin.NeedsRebuild(L.Rig) && !R.Skin.NeedsRebuild(R.Rig)
                && L.Skin.CanReuseBuild(L.MeshRoot) && R.Skin.CanReuseBuild(R.MeshRoot));
            if (reuseSkin)
            {
                map.KneeSharedFailFrame = -1;
                return true;
            }

            int lastFail = map.KneeSharedFailFrame;
            if (lastFail >= 0 && Time.frameCount - lastFail < 30) return true;

            R.Skin.ResetMeshes();
            L.Skin.ResetMeshes();

            L.Skin.ForceBuild(L, L.Rig, L.MeshRoot);
            R.Skin.ForceBuild(R, R.Rig, R.MeshRoot);
            if (!L.Skin.CanReuseBuild(L.MeshRoot) || !R.Skin.CanReuseBuild(R.MeshRoot))
                map.KneeSharedFailFrame = Time.frameCount;
            else
                map.KneeSharedFailFrame = -1;
            return true;
        }


        private static void SolveKnee(SideMap side, bool paired, bool rigsPrepared, float shelf, bool replay)
        {
            Restore(side);
            float angle = KneeAngle(side);
            if (angle < 0f)
            {
                if (!replay) Disarm(side);
                return;
            }
            float measuredFlex = Mathf.Clamp(180f - angle, 0f, 180f);
            float flexion = Mathf.Min(measuredFlex, 175f);
            Vector3 axis;
            bool hasAxis = BendAxisWorld(side, out axis);
            if (hasAxis)
                flexion *= HcMath.Smooth01(Vector3.Dot(axis, side.Hip.right) / .5f);
            ApplyHcRig(side, flexion, paired, rigsPrepared, shelf, replay, measuredFlex, hasAxis, axis);
        }

        private static void ReleaseKneeSide(SideMap s)
        {
            s.Skin.Release();
            s.Rig.Teardown();
            Restore(s, s.Shapes);
            s.RestoreLegHelpers(5);
        }

        private static void CaptureKneeBaseline(SideMap s)
        {
            // Hip correction may still own the proximal thigh while the knee is off.
            // Remove that offset before a new HC rig captures its rest locals.
            if (s.SiriWritten || (s.HipLegSkin != null && s.HipLegSkin.HasBuilt)) RestoreHip(s);
            s.CaptureKneeHelpers();
            Restore(s);
        }


        /// <summary>Silence one side without tearing the mesh edit down every frame.</summary>
        private static void Disarm(SideMap s)
        {
            s.Rig.Reset();
            s.Skin.ApplyRamp(0f);
        }

        private static void Restore(SideMap s, ShapeRoot releasing = null)
        {
            if (s == null) return;
            // When HcRig is mounted, helper segments live under KB_Thigh00 /
            // KB_LegD0 and are restored to their post-attach rest locals by `s.Rig.Reset()`.
            if (s.Rig != null && s.Rig.Built) return;
            if (s.ThighD1 != null) s.ThighD1.localRotation = s.BaseThighD1Rot;
            if (s.ThighD2 != null) s.ThighD2.localRotation = s.BaseThighD2Rot;
            if (s.ThighD3 != null) s.ThighD3.localRotation = s.BaseThighD3Rot;
            if (s.LegD2 != null) s.LegD2.localRotation = s.BaseLegD2Rot;
            if (s.LegD3 != null) s.LegD3.localRotation = s.BaseLegD3Rot;
            RestoreReference(s.KneeF, s.BaseKneeFPos, s.BaseKneeFRot, releasing);
            RestoreReference(s.KneeB, s.BaseKneeBPos, s.BaseKneeBRot, releasing);
        }
        // Compose C2S with the RC6 local result before writing the helper.
        // The parent matrix converts displacement, while Unity's quaternion
        // chain converts rotation even when the hierarchy is non-uniformly scaled.
        private static LocalTrs ComposeC2Front(SideMap s, float measuredFlex,
            bool hasAxis, Vector3 axis, LocalTrs local)
        {
            var geometry = s.Skin.C2;
            Transform front = s.Rig.KneeF;
            if (geometry == null || front == null || front.parent == null ||
                s.Hip == null || s.Knee == null || s.Ankle == null ||
                !LocalTrs.IsFinite(geometry.Thigh) || !LocalTrs.IsFinite(geometry.Calf) ||
                !LocalTrs.IsFinite(geometry.Depth) || geometry.Thigh < 1e-5f ||
                geometry.Calf < 1e-5f || geometry.Depth < 1e-5f ||
                !LocalTrs.IsFinite(measuredFlex) || measuredFlex <= 45f) return local;

            Vector3 proximal = s.Hip.position - s.Knee.position;
            if (!LocalTrs.IsFinite(proximal) || proximal.sqrMagnitude < 1e-10f) return local;
            proximal.Normalize();

            // At a nearly folded knee the bend axis degenerates. Project
            // the hip's positive X into the plane perpendicular to the thigh.
            if (!hasAxis)
            {
                axis = Vector3.Cross(proximal, Vector3.Cross(s.Hip.right, proximal));
                if (!LocalTrs.IsFinite(axis) || axis.sqrMagnitude < 1e-8f) return local;
                axis.Normalize();
            }
            if (!LocalTrs.IsFinite(axis)) return local;
            float align = HcMath.Smooth01(2f * Vector3.Dot(axis, s.Hip.right));
            float enter = HcMath.Smooth01((measuredFlex - 45f) / 45f) * align;
            if (enter <= 0f) return local;

            float sy = enter * (1f - HcMath.Smooth01((measuredFlex - 90f) / 45f))
                * Mathf.Clamp(.2386939f * (1f - geometry.Thigh / geometry.Calf), -.10f, .10f);
            Vector3 lever = (Quaternion.AngleAxis(.25f * measuredFlex, axis) * proximal)
                * (geometry.Depth * .16f);
            Quaternion twist = Quaternion.AngleAxis(8f * enter, axis);
            Transform parent = front.parent;
            Quaternion parentRotation = parent.rotation;
            Vector3 position = parent.TransformPoint(local.P) + (lever - twist * lever);
            Quaternion rotation = twist * (parentRotation * local.R);
            Vector3 scale = local.S;
            scale.y *= 1f + sy;

            // Preserve the original collapsed-parent and finite-output guards.
            Vector3 parentScale = parent.lossyScale;
            if (!LocalTrs.IsFinite(parentScale) || Mathf.Abs(parentScale.x) < 1e-6f ||
                Mathf.Abs(parentScale.y) < 1e-6f || Mathf.Abs(parentScale.z) < 1e-6f ||
                !new LocalTrs(position, rotation, scale).Finite) return local;
            LocalTrs result = new LocalTrs(parent.worldToLocalMatrix.MultiplyPoint3x4(position),
                Quaternion.Inverse(parentRotation) * rotation, scale);
            return result.Finite ? result : local;
        }
        private static Quaternion LegPoseRotation(Quaternion rest, Quaternion basis, Quaternion twist, Quaternion cached)
        {
            if (!ShapeSlot.RotationChanged(rest, basis)) return cached;
            Quaternion value = HcMath.QuatMul(basis, twist);
            return HcMath.QuatNorm(value.x, value.y, value.z, value.w);
        }

        private static void ApplyHcRig(SideMap s, float flex, bool sharedKnees, bool rigsPrepared,
            float thighShelfGain, bool fastTimelinePass, float measuredFlex, bool hasAxis, Vector3 axisWorld)
        {
            HcRig rig = s.Rig;
            if (rig == null) return;
            if (fastTimelinePass)
            {
                if (!rig.Built) return;
                rig.SyncMounts();
            }
            else
            {
                if (!rigsPrepared && !rig.Build(s)) return;

                // Shared skin preparation already refreshed both rigs.
                if (!sharedKnees)
                    rig.RefreshFromAbmx(false);

                // Sync only the three mount carriers on built steady-state frames; the full
                // 13-Transform Reset() runs only when the skin has not yet been built.
                if (!s.Skin.HasBuilt)
                {
                    rig.Reset(false);
                    // FIX 2c: guarantee `rig.BridgeFScale` is published before first DeltasV10.
                    s.Skin.Ensure(s, rig, s.MeshRoot);
                }
                else
                {
                    rig.SyncMounts();
                }
            }

            Quaternion curHip = s.Hip.localRotation;
            Quaternion curKnee = s.Knee.localRotation;
            Vector3 kneePos = s.Knee.localPosition;
            Quaternion curAnk = s.Ankle != null ? s.Ankle.localRotation : rig.RestAnkleRot;
            Vector3 ankPos = s.Ankle != null ? s.Ankle.localPosition : Vector3.zero;

            float gRamp;
            HcDeltasV10 d;
            HcCompoundDeltas comp;
            Quaternion qF, qB, qDrop, qUnDrop;
            Vector3 pF, sF, pB, sB;
            Quaternion rF, rB;
            Quaternion r1, r2, r3, rl2, rl3;

            float foldGain = Mathf.Clamp01(KneeRigPlugin.KneeFoldGain.Value);
            KneeEnvelope profile = s.Skin.Envelope;
            KneeFrontGains front = KneeRigPlugin.ReadFrontGains();
            bool smoothMotion = s.Skin.CreaseFit && KneeRigPlugin.KneeSmoothMotion.Value;
            if (rig.CachedEnvelope != profile || rig.CachedFoldGain != foldGain ||
                rig.CachedSmoothMotion != smoothMotion || !rig.CachedFront.Same(front))
            {
                rig.InvalidatePoseCache();
                rig.CachedEnvelope = profile;
                rig.CachedFoldGain = foldGain;
                rig.CachedSmoothMotion = smoothMotion;
                rig.CachedFront = front;
            }
            if (!rig.TryGetPoseCache(flex, curHip, curKnee, kneePos, curAnk, ankPos,
                out gRamp, out d, out comp, out qF, out qB, out qDrop, out qUnDrop,
                out pF, out rF, out sF, out pB, out rB, out sB,
                out r1, out r2, out r3, out rl2, out rl3))
            {
                gRamp = HcMath.GirthRamp(flex);
                d = HcMath.DeltasV10(flex, gRamp, rig.ScaleL, rig.IsoMult,
                    rig.GirthRatio, rig.RzHip, rig.RxHip,
                    rig.BridgeFScale.y, rig.SzThigh03);
                front.Apply(ref d);
                if (s.Skin.RearGain >= 0f)
                {
                    HcMath.RearMotion(ref d, rig.IsoMult * s.Skin.RearGain, rig.RzHip);
                    if (s.Skin.CreaseFit)
                        HcMath.CreaseMotion(ref d, rig.IsoMult, s.Skin.RearGain, rig.RzHip);
                    if (smoothMotion)
                        HcMath.SmoothRearMotion(ref d, rig.IsoMult, rig.ScaleL, s.Skin.RearGain, rig.RzHip);
                }
                else if (profile != null)
                    profile.Apply(ref d, rig.IsoMult, rig.RzHip, rig.CalfDepthRatio, foldGain);

                // Express this solve's bend axis in each driving bone's local frame.
                Vector3 axisIso = Vector3.zero;
                Vector3 axisKn = Vector3.zero;
                bool hasIso = false;
                bool hasKn = false;
                if (hasAxis)
                {
                    if (rig.IsoHip != null)
                        hasIso = LocalAxis(rig.IsoHip.rotation, axisWorld, out axisIso);
                    if (rig.KneeRoot != null)
                        hasKn = LocalAxis(rig.KneeRoot.rotation, axisWorld, out axisKn);
                }
                qF = HcMath.RotOf(hasIso, axisIso, d.RotF);
                front.FitSurface(ref d, qF, rig.ScaleL * rig.IsoMult);
                qB = HcMath.RotOf(hasIso, axisIso, d.RotB);
                qDrop = HcMath.RotOf(hasKn, axisKn, d.Drop);
                qUnDrop = HcMath.RotOf(hasKn, axisKn, -d.Drop);

                float aF = HcMath.AlphaDf * gRamp;
                float aB = HcMath.AlphaDb * gRamp;
                HcMath.BridgeTrs(rig.BridgeFPos, rig.BridgeFRot, rig.BridgeFScale, aF,
                    out pF, out rF, out sF);
                HcMath.BridgeTrs(rig.BridgeBPos, rig.BridgeBRot, rig.BridgeBScale, aB,
                    out pB, out rB, out sB);

                Quaternion qHipRel = HcMath.QuatMul(HcMath.QuatInv(rig.RestHipRot), curHip);
                Quaternion qAnkRel = HcMath.QuatMul(HcMath.QuatInv(rig.RestAnkleRot), curAnk);
                float twRaw = HcMath.AnatomicalThighTwistDeg(qHipRel);
                float twUnwrapped = rig.UnwrapThighTwist(twRaw, qHipRel, s.Side == "L");
                comp = HcMath.CompoundLimbDeltas(qHipRel, qAnkRel, rig.ScaleL, twUnwrapped);

                r1 = HcMath.QuatMul(rig.D1Rot0, comp.QTw1);
                r1 = HcMath.QuatNorm(r1.x, r1.y, r1.z, r1.w);
                r2 = HcMath.QuatMul(rig.D2Rot0, comp.QTw2);
                r2 = HcMath.QuatNorm(r2.x, r2.y, r2.z, r2.w);
                r3 = HcMath.QuatMul(rig.D3Rot0, comp.QTw3);
                r3 = HcMath.QuatNorm(r3.x, r3.y, r3.z, r3.w);
                rl2 = HcMath.QuatMul(rig.LegD2Rot0, comp.QLeg02);
                rl2 = HcMath.QuatNorm(rl2.x, rl2.y, rl2.z, rl2.w);
                rl3 = HcMath.QuatMul(rig.LegD3Rot0, comp.QLeg03);
                rl3 = HcMath.QuatNorm(rl3.x, rl3.y, rl3.z, rl3.w);

                rig.StorePoseCache(flex, curHip, curKnee, kneePos, curAnk, ankPos,
                    gRamp, d, comp, qF, qB, qDrop, qUnDrop,
                    pF, rF, sF, pB, rB, sB,
                    r1, r2, r3, rl2, rl3);
            }

            // 1) KB_KneeFPivot: the eccentric patellar pivot -- rides 0.58223*f (quadratic
            //    saturation past 145 deg) about its own centre, plus a per-frame lever
            //    translation scaled by IsoMult. Also carries the lower anterior-knee portion
            //    of ThighShelfGain so the slider smoothly shapes both distal thigh and patella.
            if (rig.KneeFPivot != null)
            {
                float kfDz = d.KfDzIso * thighShelfGain
                    + (thighShelfGain - 1f) * 0.010f * gRamp * rig.IsoMult;
                rig.KneeFPivot.localPosition = rig.PivotFPos
                    + new Vector3(d.KfDxIso, d.KfDyIso, kfDz);
                rig.KneeFPivot.localRotation = qF;
                rig.KneeFPivot.localScale = Vector3.one;
            }

            // 2) KB_KneeBPivot: the eccentric popliteal pivot (0.25*f, X tuck past 90 deg).
            if (rig.KneeBPivot != null)
            {
                rig.KneeBPivot.localPosition = rig.PivotBPos
                    + new Vector3(0f, d.KbDyIso, d.KbDzIso);
                rig.KneeBPivot.localRotation = qB;
                rig.KneeBPivot.localScale = new Vector3(d.KbSx, d.KbSy, d.KbSz);
            }

            // 3) The back skin node carries the ramped 3-D bridge.
            if (rig.KneeB != null)
            {
                rig.KneeB.localPosition = pB;
                rig.KneeB.localRotation = rB;
                rig.KneeB.localScale = sB;
            }

            // 4) UPGRADE 3: +qDrop at the ankle, -qDrop on the leg01 pivot, identity on
            //    the leg02/leg03 pivot -> the calf segment sinks parallel and the ankle
            //    (r ~ 0 about KB_Leg00) cannot move.
            if (rig.Leg00 != null)
            {
                rig.Leg00.localPosition = new Vector3(0f, -rig.CalfPivot, 0f);
                rig.Leg00.localRotation = qDrop;
                rig.Leg00.localScale = Vector3.one;
            }
            if (rig.Leg01 != null)
            {
                rig.Leg01.localPosition = new Vector3(0f, rig.CalfPivot, -rig.Leg01Back);
                rig.Leg01.localRotation = qUnDrop;
                rig.Leg01.localScale = new Vector3(d.Leg01Sx, 1f, d.Leg01Sz);
            }
            if (rig.LegD0 != null)
            {
                rig.LegD0.localPosition = new Vector3(0f, rig.CalfPivot, -rig.Leg01Back);
                rig.LegD0.localRotation = Quaternion.identity;
                rig.LegD0.localScale = Vector3.one;
            }

            // 5) Batch 1 (>62 deg distal thigh shelf) + Batch 2 (singularity-free XZY/
            //    Swing-Twist 3-segment thigh counter-twist & ankle twist/swing distribution)
            //    + Batch 3 (>80 deg twist-invariant deep-hip knee-anchored relief), 1:1 with
            //    `hc_v10_clean.HarnessV10.drive`.
            if (rig.Thigh00 != null)
            {
                rig.Thigh00.localPosition = new Vector3(comp.Th00Rx, comp.Th00Dy, comp.Th00Rz);
                rig.Thigh00.localRotation = Quaternion.identity;
                rig.Thigh00.localScale = new Vector3(1f, comp.Th00Sy, 1f);
            }
            LocalTrs d1 = s.LegPose(0, new LocalTrs(rig.D1Pos0, rig.D1Rot0, rig.D1Scale0), 0f);
            LocalTrs d2 = s.LegPose(1, new LocalTrs(rig.D2Pos0, rig.D2Rot0, rig.D2Scale0), 0f);
            LocalTrs d3 = s.LegPose(2, new LocalTrs(rig.D3Pos0, rig.D3Rot0, rig.D3Scale0), 0f);
            LocalTrs leg2 = s.LegPose(3, new LocalTrs(rig.LegD2Pos0, rig.LegD2Rot0, rig.LegD2Scale0), rig.Leg01Back);
            LocalTrs leg3 = s.LegPose(4, new LocalTrs(rig.LegD3Pos0, rig.LegD3Rot0, rig.LegD3Scale0), rig.Leg01Back);
            if (s.ThighD1 != null)
            {
                r1 = LegPoseRotation(rig.D1Rot0, d1.R, comp.QTw1, r1);
                s.ThighD1.localPosition = d1.P;
                s.ThighD1.localRotation = r1;
                s.ThighD1.localScale = d1.S;
            }
            if (s.ThighD2 != null)
            {
                s.ThighD2.localPosition = d2.P + new Vector3(
                    -HcMath.DeepHipMidT2 * comp.Th00Rx, 0f, -HcMath.DeepHipMidT2 * comp.Th00Rz);
                s.ThighD2.localRotation = LegPoseRotation(rig.D2Rot0, d2.R, comp.QTw2, r2);
                s.ThighD2.localScale = d2.S;
            }
            if (s.ThighD3 != null)
            {
                Vector3 p30 = d3.P;
                float y3Cancel = comp.DeepHipU > 0f
                    ? (-comp.Th00Dy - (comp.Th00Sy - 1f) * p30.y) / comp.Th00Sy
                    : 0f;
                // Under extreme thigh axial roll (>45 deg), the anterior knee shelf (+Z / +X bulge)
                // rotates onto the lateral/inferior silhouette of the thigh and creates a local lump.
                // Smoothly attenuate it over 45..115 deg twist while keeping <=45 deg squats bit-exact.
                float absTw = comp.TwHipLim < 0f ? -comp.TwHipLim : comp.TwHipLim;
                float twDamp = HcMath.Smooth01((absTw - 45f) / 70f);
                float shelfDz = d.T3Dz * thighShelfGain * (1f - 0.55f * twDamp);
                float shelfSx = 1f + (d.T3Sx - 1f) * thighShelfGain * (1f - 0.75f * twDamp);
                s.ThighD3.localPosition = new Vector3(
                    p30.x - comp.Th00Rx,
                    p30.y + y3Cancel,
                    p30.z - comp.Th00Rz + shelfDz);
                s.ThighD3.localRotation = LegPoseRotation(rig.D3Rot0, d3.R, comp.QTw3, r3);
                s.ThighD3.localScale = new Vector3(
                    d3.S.x * shelfSx, d3.S.y / comp.Th00Sy, d3.S.z);
            }
            if (s.LegD2 != null)
            {
                s.LegD2.localPosition = leg2.P;
                s.LegD2.localRotation = LegPoseRotation(rig.LegD2Rot0, leg2.R, comp.QLeg02, rl2);
                s.LegD2.localScale = leg2.S;
            }
            if (s.LegD3 != null)
            {
                s.LegD3.localPosition = leg3.P;
                s.LegD3.localRotation = LegPoseRotation(rig.LegD3Rot0, leg3.R, comp.QLeg03, rl3);
                s.LegD3.localScale = leg3.S;
            }

            // 6) the weight field: patch once (idempotent), then re-ramp THIS side only.
            if (!fastTimelinePass && !sharedKnees) s.Skin.Ensure(s, rig, s.MeshRoot);
            if (rig.KneeF != null)
            {
                LocalTrs frontTrs = new LocalTrs(pF, rF, new Vector3(
                    sF.x, sF.y, 1f + (sF.z - 1f) * thighShelfGain));
                frontTrs = ComposeC2Front(s, measuredFlex, hasAxis, axisWorld, frontTrs);
                frontTrs.Write(rig.KneeF);
            }
            s.Skin.ApplyRamp(flex);

            if (KneeRigPlugin.WillLogRuntime && Time.frameCount - _lastDiagFrame >= 300)
            {
                _lastDiagFrame = Time.frameCount;
                string distF = "(缺)";
                string distB = "(缺)";
                if (rig.KneeF != null)
                    distF = Vector3.Distance(rig.KneeF.position, s.Knee.position)
                        .ToString("F3", CultureInfo.InvariantCulture);
                if (rig.KneeB != null)
                    distB = Vector3.Distance(rig.KneeB.position, s.Knee.position)
                        .ToString("F3", CultureInfo.InvariantCulture);

                KneeRigPlugin.LogRuntime(string.Format(CultureInfo.InvariantCulture,
                    "[HCDiag] {0} flex={1:F1} f={2:F1} ramp={3:F2} | rotF={4:F1} rotB={5:F1} drop={6:F2} hipTw={15:F1} ankTw={16:F1} lift={17:F1} deepU={18:F1} girth={7:F4} rzHip={8:F4} dfY={19:F3} kbS=({20:F2},{21:F2}) | thighD3={9} leg01={10} | F={11} B={12} distF={13} distB={14}",
                    s.Side, flex, d.F, gRamp, d.RotF, d.RotB, d.Drop, rig.GirthRatio, rig.RzHip,
                    FmtPos(s.ThighD3), FmtPos(rig.Leg01), FmtPos(rig.KneeF), FmtPos(rig.KneeB),
                    distF, distB, comp.TwHipLim, comp.TwAnkLim, comp.HipLiftDeg, comp.DeepHipU,
                    rig.BridgeFScale.y, d.KbSy, d.KbSz));
            }

            if (flex >= 1f && !s.Logged)
            {
                s.Logged = true;
                KneeRigPlugin.LogRuntime(string.Format(CultureInfo.InvariantCulture,
                    "[Rig] {0} HCRig HC-Conserved active: flex={1:F1}° ramp={2:F2} rotF={3:F1}° rotB={4:F1}° drop={5:F2}° scaleL={6:F5} isoMult={7:F5} girth={8:F5} rzHip={9:F5} back={10:F4}m mounts={11} meshes={12}",
                    s.Side, flex, gRamp, d.RotF, d.RotB, d.Drop, rig.ScaleL, rig.IsoMult,
                    rig.GirthRatio, rig.RzHip, rig.Leg01Back, rig.MountCount,
                    s.Skin.EditedMeshes));
            }
        }

        /// <summary>
        /// `local_axis(q_space)` of `hc_v10_clean.drive`: the world bend axis expressed in
        /// a bone's local frame (false when the axis degenerates there).
        /// </summary>
        private static bool LocalAxis(Quaternion spaceRot, Vector3 axisWorld,
            out Vector3 axisLocal)
        {
            axisLocal = HcMath.QuatInv(spaceRot) * axisWorld;
            float n = axisLocal.magnitude;
            if (n < 1e-9f)
            {
                axisLocal = Vector3.zero;
                return false;
            }
            axisLocal = axisLocal / n;
            return true;
        }

        private static string FmtPos(Transform t)
        {
            if (t == null) return "(缺)";
            Vector3 p = t.position;
            return "(" + p.x.ToString("F3", CultureInfo.InvariantCulture)
                + "," + p.y.ToString("F3", CultureInfo.InvariantCulture)
                + "," + p.z.ToString("F3", CultureInfo.InvariantCulture) + ")";
        }

        private static bool BendAxisWorld(SideMap s, out Vector3 axisWorld)
        {
            axisWorld = Vector3.zero;
            if (s == null || s.Hip == null || s.Knee == null || s.Ankle == null) return false;
            Vector3 uThigh = s.Hip.position - s.Knee.position;
            Vector3 calf = s.Ankle.position - s.Knee.position;
            if (uThigh.sqrMagnitude < 1e-10f || calf.sqrMagnitude < 1e-10f) return false;
            uThigh.Normalize();
            calf.Normalize();
            Vector3 straight = -uThigh;
            Vector3 ax = Vector3.Cross(straight, calf);
            if (ax.sqrMagnitude < 1e-8f) return false;
            ax.Normalize();
            axisWorld = ax;
            return true;
        }
        private static float KneeAngle(SideMap s)
        {
            if (s == null || s.Hip == null || s.Knee == null || s.Ankle == null) return -1f;
            Vector3 a = s.Hip.position - s.Knee.position;
            Vector3 b = s.Ankle.position - s.Knee.position;
            if (a.sqrMagnitude < 1e-10f || b.sqrMagnitude < 1e-10f) return -1f;
            return Vector3.Angle(a, b);
        }
    }
}
