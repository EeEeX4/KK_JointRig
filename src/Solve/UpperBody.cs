using System;
using System.Globalization;
using System.Reflection;
using System.Reflection.Emit;
using UnityEngine;

namespace KK_KneeRig
{
    internal static partial class RigDriver
    {
        private static bool EnsureSharedArmSkin(BoneMap map)
        {
            ArmSideMap L = map.ArmL;
            ArmSideMap R = map.ArmR;
            if (!L.Rig.Build(L) || !R.Rig.Build(R)) return false;
            L.Rig.RefreshFromAbmx();
            R.Rig.RefreshFromAbmx();

            bool skinValid = !L.Skin.NeedsRebuild(L.Rig) && !R.Skin.NeedsRebuild(R.Rig)
                && HcArmSkin.PairValid(L, R);
            if (skinValid)
            {
                map.ArmSharedFailFrame = -1;
                return true;
            }

            int lastFail = map.ArmSharedFailFrame;
            if (lastFail >= 0 && Time.frameCount - lastFail < 30) return true;

            R.Skin.ResetMeshes();
            L.Skin.ResetMeshes();
            L.Skin.ForceBuild(L, L.Rig, L.MeshRoot);
            R.Skin.ForceBuild(R, R.Rig, R.MeshRoot);

            int ignored;
            if (!L.Skin.EditsValid(L.MeshRoot, out ignored) || !R.Skin.EditsValid(R.MeshRoot, out ignored))
                map.ArmSharedFailFrame = Time.frameCount;
            else
                map.ArmSharedFailFrame = -1;
            return true;
        }

        private static void DisarmArm(ArmSideMap s)
        {
            s.Skin.Release();
            s.Rig.Teardown();
            RestoreArm(s);
        }

        private static void RestoreArm(ArmSideMap s)
        {
            if (s == null) return;
            if (s.Rig != null && s.Rig.Built) return;
            if (s.ArmD1 != null) s.ArmD1.localRotation = s.BaseArmD1Rot;
            if (s.ArmD2 != null) s.ArmD2.localRotation = s.BaseArmD2Rot;
            if (s.ArmD3 != null) s.ArmD3.localRotation = s.BaseArmD3Rot;
            if (s.HandD != null) s.HandD.localRotation = s.BaseHandDRot;
            RestoreReference(s.ElboF, s.BaseElboFPos, s.BaseElboFRot, s.Shapes);
            RestoreReference(s.ElboB, s.BaseElboBPos, s.BaseElboBRot, s.Shapes);
        }

        private static Quaternion ArmTwistBasis(ShapeRoot root, int index, Transform bone, Quaternion fallback)
        {
            if (root == null || (root.Slots[index].HelperChannels & TrsChannels.R) == 0
                || !ReferenceEquals(root.Slots[index].Target, bone)) return fallback;
            return root.Slots[index].CurrentEffective.R;
        }

        private static void ApplyArmSide(ArmSideMap s, bool sharedArms, bool rigsPrepared, bool fastTimelinePass)
        {
            HcArmRig rig = s.Rig;
            if (fastTimelinePass)
            {
                if (rig == null || !rig.Built) return;
                rig.SyncMounts();
            }
            else
            {
                if (!rigsPrepared && !rig.Build(s)) return;
                if (!sharedArms) rig.RefreshFromAbmx(false);

                if (!s.Skin.HasBuilt)
                {
                    rig.Reset();
                    s.Skin.Ensure(s, rig, s.MeshRoot);
                }
                else
                {
                    rig.SyncMounts();
                }
            }

            Quaternion curArm = s.Arm00.localRotation;
            Quaternion curElb = s.Elbow.localRotation;
            Quaternion curHand = s.Hand != null ? s.Hand.localRotation : rig.RestHandRot;

            Quaternion qElbRel = HcMath.QuatMul(HcMath.QuatInv(rig.RestElbRot), curElb);
            Vector3 inward;
            float flex = HcArmMath.ElbowPlane(qElbRel, curElb, rig.IsLeft,
                rig.IsoArm.localScale, out inward);

            HcArmDeltas d;
            Vector3 pF, pB, sF, sB;
            Quaternion rF, rB;
            if (!rig.TryGetPoseCache(flex, curArm, curElb, curHand,
                out d, out pF, out rF, out sF, out pB, out rB, out sB))
            {
                Quaternion qArmRel = HcMath.QuatMul(HcMath.QuatInv(rig.RestArm00Rot), curArm);
                Quaternion qHandRel = s.Hand != null
                    ? HcMath.QuatMul(HcMath.QuatInv(rig.RestHandRot), curHand)
                    : Quaternion.identity;

                d = HcArmMath.ComputeArmDeltas(flex, rig.IsoMult, qArmRel, qHandRel);
                HcArmMath.ShapeInnerElbow(ref d, rig.IsoMult, rig.IsoZ, rig.Arm3InArm00);
                HcArmMath.BalanceInnerElbow(ref d, rig.IsoMult, rig.IsoZ, rig.Arm3InArm00, rig.ForearmLocalInArm);
                HcArmMath.SupportObliqueElbow(ref d, inward, rig.IsoMult, rig.IsoZ,
                    rig.Arm3InArm00, rig.ForearmLocalInArm);
                float aF = HcArmMath.AlphaBridge * d.Ramp;
                float aB = HcArmMath.AlphaBridge * d.Ramp;
                HcMath.BridgeTrs(rig.BridgeFPos, rig.BridgeFRot, rig.BridgeFScale, aF, out pF, out rF, out sF);
                HcMath.BridgeTrs(rig.BridgeBPos, rig.BridgeBRot, rig.BridgeBScale, aB, out pB, out rB, out sB);

                rig.StorePoseCache(flex, curArm, curElb, curHand, d, pF, rF, sF, pB, rB, sB);
            }

            float flexSign = rig.IsLeft ? 1f : -1f;
            Vector3 hinge = new Vector3(0f, inward.z, -inward.y);
            if (rig.ElboFPivot != null)
            {
                rig.ElboFPivot.localPosition = rig.PivotFPos + new Vector3(flexSign * d.DxF, d.DzF * inward.y, d.DzF * inward.z);
                rig.ElboFPivot.localRotation = HcMath.AxisAngle(d.RotF * flexSign, hinge);
                // Start from the unexpanded pose even on a cached Timeline
                // pass. The actual skin deficit limits both pivots below.
                rig.ElboFPivot.localScale = Vector3.one;
            }
            if (rig.ElboBPivot != null)
            {
                rig.ElboBPivot.localPosition = rig.PivotBPos + new Vector3(flexSign * d.DxB, d.DzB * inward.y, d.DzB * inward.z);
                rig.ElboBPivot.localRotation = HcMath.AxisAngle(d.RotB * flexSign, hinge);
                rig.ElboBPivot.localScale = new Vector3(d.SxB, 1f, d.SzB);
            }
            rig.ResetUpperContour();
            if (rig.ElboTip != null) rig.ElboTip.localPosition = Vector3.zero;
            if (rig.ForearmRidge != null) { rig.ForearmRidge.localPosition = Vector3.zero; rig.ForearmRidge.localScale = Vector3.one; }
            if (rig.ElboF != null) { rig.ElboF.localPosition = pF; rig.ElboF.localRotation = rF; rig.ElboF.localScale = sF; }
            if (rig.ElboUpper != null) { rig.ElboUpper.localPosition = pF; rig.ElboUpper.localRotation = rF; rig.ElboUpper.localScale = sF; }
            if (rig.ElboB != null) { rig.ElboB.localPosition = pB; rig.ElboB.localRotation = rB; rig.ElboB.localScale = sB; }

            if (rig.Forearm00 != null)
            {
                rig.Forearm00.localPosition = rig.HandInElbowPos;
                rig.Forearm00.localRotation = HcMath.AxisAngle(d.RotFa0 * flexSign, Vector3.up);
                rig.Forearm00.localScale = Vector3.one;
            }
            if (rig.ForearmMount != null)
            {
                rig.ForearmMount.localPosition = -rig.HandInElbowPos;
                rig.ForearmMount.localRotation = Quaternion.identity;
                rig.ForearmMount.localScale = Vector3.one;
            }

            // These native helpers only need twist. Position and scale may
            // change independently under ABMX / KKPE, including while enabled.
            int twist = (int)(s.Side == "L" ? ShapeBone.Upper1L : ShapeBone.Upper1R);
            if (s.ArmD1 != null)
            {
                Quaternion r = HcMath.QuatMul(ArmTwistBasis(s.Shapes, twist, s.ArmD1, rig.ArmD1Rot0), d.QArmD1);
                s.ArmD1.localRotation = HcMath.QuatNorm(r.x, r.y, r.z, r.w);
            }
            if (s.ArmD2 != null)
            {
                Quaternion r = HcMath.QuatMul(ArmTwistBasis(s.Shapes, twist + 1, s.ArmD2, rig.ArmD2Rot0), d.QArmD2);
                s.ArmD2.localRotation = HcMath.QuatNorm(r.x, r.y, r.z, r.w);
            }
            if (s.ArmD3 != null)
            {
                Quaternion r = HcMath.QuatMul(ArmTwistBasis(s.Shapes, twist + 2, s.ArmD3, rig.ArmD3Rot0), d.QArmD3);
                s.ArmD3.localRotation = HcMath.QuatNorm(r.x, r.y, r.z, r.w);
            }
            if (s.ForearmD2 != null)
            {
                LocalTrs mounted = rig.ReadMountedPose(s.ForearmD2);
                Quaternion r = HcMath.QuatMul(mounted.R, d.QFaD2);
                mounted.R = HcMath.QuatNorm(r.x, r.y, r.z, r.w);
                mounted.Write(s.ForearmD2);
            }
            if (s.WristD != null)
            {
                LocalTrs mounted = rig.ReadMountedPose(s.WristD);
                Quaternion r = HcMath.QuatMul(mounted.R, d.QWrD);
                mounted.R = HcMath.QuatNorm(r.x, r.y, r.z, r.w);
                mounted.Write(s.WristD);
            }
            if (s.HandD != null)
            {
                Quaternion r = HcMath.QuatMul(ArmTwistBasis(s.Shapes, twist + 3, s.HandD, rig.HandDRot0), d.QHandD);
                s.HandD.localRotation = HcMath.QuatNorm(r.x, r.y, r.z, r.w);
            }

            if (!fastTimelinePass && !sharedArms) s.Skin.Ensure(s, rig, s.MeshRoot);
            if (rig.HasBindArmRot)
            {
                s.RestArm00Rot = rig.RestArm00Rot;
                s.RestArm00FromBind = true;
            }
            s.Skin.ApplyRamp(flex);
            s.Skin.LimitSideExpansion(rig, curElb, d.SideExpansion);
            s.Skin.ConstrainFold(rig, curElb);
            s.Skin.Pose.Drive(flex, qElbRel, rig.IsLeft);

            if (Mathf.Abs(flex) >= 1f && !s.Logged)
            {
                s.Logged = true;
                KneeRigPlugin.LogRuntime(string.Format(CultureInfo.InvariantCulture,
                    "[ArmRig] {0} active: flex={1:F1}° ramp={2:F2} rotF={3:F1}° rotB={4:F1}° rotFa0={5:F2}° twArm={6:F1}° twHand={7:F1}° scaleArm={8:F5} isoMult={9:F5} mounts={10} meshes={11}",
                    s.Side, flex, d.Ramp, d.RotF, d.RotB, d.RotFa0, d.ArmTwLim, d.HandTwLim,
                    rig.ScaleArm, rig.IsoMult, rig.MountCount, s.Skin.EditedMeshes));
            }
        }

        private static bool QuatClose(Quaternion a, Quaternion b)
        {
            float dot = a.x * b.x + a.y * b.y + a.z * b.z + a.w * b.w;
            if (dot < 0f) dot = -dot;
            return dot > 0.9999995f;
        }

        private static void RestoreAutoClavicle(ArmSideMap s)
        {
            if (s == null || !s.ClavApplied) return;
            if (s.Shoulder != null && QuatClose(s.Shoulder.localRotation, s.ClavLastShWritten))
                s.Shoulder.localRotation = s.ClavBaseShRot;
            if (s.Arm00 != null && QuatClose(s.Arm00.localRotation, s.ClavLastArmWritten))
                s.Arm00.localRotation = s.ClavBaseArmRot;
            if (s.ClavIkApplied)
            {
                if (s.Elbow != null && QuatClose(s.Elbow.localRotation, s.ClavLastElbWritten))
                    s.Elbow.localRotation = s.ClavBaseElbRot;
                if (s.Hand != null && QuatClose(s.Hand.localRotation, s.ClavLastHandWritten))
                    s.Hand.localRotation = s.ClavBaseHandRot;
            }
            s.ClavApplied = false;
            s.ClavIkApplied = false;
            s.ClavDeltaApplied = Quaternion.identity;
            s.ShCacheValid = false;
        }

        // Cached reflection handles for RootMotion.FinalIK.FullBodyBipedIK (zero extra DLL ref, zero per-frame alloc)
        private delegate float FbbikFloatGetter(object obj);
        private delegate Transform FbbikTransformGetter(object obj);
        private static bool _fbbikLookedUp;
        private static Type _fbbikType;
        private static FieldInfo _fiFbbikSolver;
        private static PropertyInfo _piLeftHandEff, _piRightHandEff;
        private static PropertyInfo _piLeftArmChain, _piRightArmChain;
        private static FieldInfo _fiChainBend;
        private static FbbikTransformGetter _getEffTarget, _getBendGoal;
        private static FbbikFloatGetter _getEffPosW, _getEffRotW, _getBendW;

        private static FbbikFloatGetter BindFloatField(Type owner, string name)
        {
            FieldInfo fi = owner.GetField(name, BindingFlags.Public | BindingFlags.Instance);
            if (fi == null || fi.FieldType != typeof(float)) return null;
            DynamicMethod dm = new DynamicMethod("KR_FbbikF_" + name, typeof(float),
                new Type[] { typeof(object) }, typeof(RigDriver), true);
            ILGenerator il = dm.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Castclass, owner);
            il.Emit(OpCodes.Ldfld, fi);
            il.Emit(OpCodes.Ret);
            return (FbbikFloatGetter)dm.CreateDelegate(typeof(FbbikFloatGetter));
        }

        private static FbbikTransformGetter BindTransformField(Type owner, string name)
        {
            FieldInfo fi = owner.GetField(name, BindingFlags.Public | BindingFlags.Instance);
            if (fi == null || fi.FieldType != typeof(Transform)) return null;
            DynamicMethod dm = new DynamicMethod("KR_FbbikT_" + name, typeof(Transform),
                new Type[] { typeof(object) }, typeof(RigDriver), true);
            ILGenerator il = dm.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Castclass, owner);
            il.Emit(OpCodes.Ldfld, fi);
            il.Emit(OpCodes.Ret);
            return (FbbikTransformGetter)dm.CreateDelegate(typeof(FbbikTransformGetter));
        }

        private static void EnsureFbbikMeta()
        {
            if (_fbbikLookedUp) return;
            _fbbikLookedUp = true;
            try
            {
                Assembly[] asms = AppDomain.CurrentDomain.GetAssemblies();
                for (int i = 0; i < asms.Length; i++)
                {
                    Type t = asms[i].GetType("RootMotion.FinalIK.FullBodyBipedIK", false);
                    if (t != null) { _fbbikType = t; break; }
                }
                if (_fbbikType == null) return;
                _fiFbbikSolver = _fbbikType.GetField("solver", BindingFlags.Public | BindingFlags.Instance);
                if (_fiFbbikSolver == null) { _fbbikType = null; return; }
                Type st = _fiFbbikSolver.FieldType;
                _piLeftHandEff = st.GetProperty("leftHandEffector", BindingFlags.Public | BindingFlags.Instance);
                _piRightHandEff = st.GetProperty("rightHandEffector", BindingFlags.Public | BindingFlags.Instance);
                _piLeftArmChain = st.GetProperty("leftArmChain", BindingFlags.Public | BindingFlags.Instance);
                _piRightArmChain = st.GetProperty("rightArmChain", BindingFlags.Public | BindingFlags.Instance);
                if (_piRightHandEff != null)
                {
                    Type et = _piRightHandEff.PropertyType;
                    _getEffTarget = BindTransformField(et, "target");
                    _getEffPosW = BindFloatField(et, "positionWeight");
                    _getEffRotW = BindFloatField(et, "rotationWeight");
                }
                if (_piRightArmChain != null)
                {
                    Type ct = _piRightArmChain.PropertyType;
                    _fiChainBend = ct.GetField("bendConstraint", BindingFlags.Public | BindingFlags.Instance);
                    if (_fiChainBend != null)
                    {
                        Type bt = _fiChainBend.FieldType;
                        _getBendGoal = BindTransformField(bt, "bendGoal");
                        _getBendW = BindFloatField(bt, "weight");
                    }
                }
            }
            catch
            {
                _fbbikType = null;
            }
        }

        private static bool TryGetStudioHandIk(ArmSideMap s, bool isLeft,
            out Vector3 ikPos, out Quaternion ikRot, out float ikPosW, out float ikRotW,
            out Vector3 polePos, out float poleWeight)
        {
            ikPos = Vector3.zero;
            ikRot = Quaternion.identity;
            ikPosW = 0f;
            ikRotW = 0f;
            polePos = Vector3.zero;
            poleWeight = 0f;

            EnsureFbbikMeta();
            if (_fbbikType == null || _getEffTarget == null || _getEffPosW == null) return false;

            int frame = Time.frameCount;
            if ((s.FbbikComp == null || s.FbbikEff == null) && frame >= s.NextFbbikSearchFrame)
            {
                // Studio can add or replace the component after the first FK frame.
                s.NextFbbikSearchFrame = frame + 30;
                s.FbbikComp = null;
                s.FbbikEff = null;
                s.FbbikBend = null;
                Transform cur = s.Arm00;
                for (int up = 0; up < 16 && cur != null; up++)
                {
                    Component c = cur.GetComponent(_fbbikType);
                    if (c != null)
                    {
                        s.FbbikComp = c as Behaviour;
                        object solver = _fiFbbikSolver.GetValue(c);
                        if (solver != null)
                        {
                            PropertyInfo piEff = isLeft ? _piLeftHandEff : _piRightHandEff;
                            PropertyInfo piChain = isLeft ? _piLeftArmChain : _piRightArmChain;
                            if (piEff != null) s.FbbikEff = piEff.GetValue(solver, null);
                            if (piChain != null && _fiChainBend != null)
                            {
                                object chain = piChain.GetValue(solver, null);
                                if (chain != null) s.FbbikBend = _fiChainBend.GetValue(chain);
                            }
                        }
                        break;
                    }
                    cur = cur.parent;
                }
            }

            if (s.FbbikComp == null || !s.FbbikComp.enabled || s.FbbikEff == null) return false;
            Transform tgt = _getEffTarget(s.FbbikEff);
            if (tgt == null) return false;
            float pw = _getEffPosW(s.FbbikEff);
            if (pw <= 0.01f) return false;

            ikPos = tgt.position;
            ikRot = tgt.rotation;
            ikPosW = Mathf.Clamp01(pw);
            ikRotW = _getEffRotW != null ? Mathf.Clamp01(_getEffRotW(s.FbbikEff)) : 0f;

            if (s.FbbikBend != null && _getBendGoal != null && _getBendW != null)
            {
                Transform bg = _getBendGoal(s.FbbikBend);
                if (bg != null)
                {
                    polePos = bg.position;
                    poleWeight = Mathf.Clamp01(_getBendW(s.FbbikBend));
                }
            }
            return true;
        }

        private static void ApplyAutoClavicleSide(ArmSideMap s, float strength, bool pinHand)
        {
            if (strength <= 1e-4f)
            {
                RestoreAutoClavicle(s);
                return;
            }

            // Recover pose-free game/user base rotations (idempotent across static FK / paused frames).
            Quaternion baseSh = s.Shoulder.localRotation;
            Quaternion baseArm = s.Arm00.localRotation;
            Quaternion baseElb = s.Elbow != null ? s.Elbow.localRotation : Quaternion.identity;
            Quaternion baseHand = s.Hand != null ? s.Hand.localRotation : Quaternion.identity;
            if (s.ClavApplied)
            {
                if (QuatClose(baseSh, s.ClavLastShWritten))
                    baseSh = s.ClavBaseShRot;
                if (QuatClose(baseArm, s.ClavLastArmWritten))
                    baseArm = s.ClavBaseArmRot;
                if (s.ClavIkApplied)
                {
                    if (s.Elbow != null && QuatClose(baseElb, s.ClavLastElbWritten))
                        baseElb = s.ClavBaseElbRot;
                    if (s.Hand != null && QuatClose(baseHand, s.ClavLastHandWritten))
                        baseHand = s.ClavBaseHandRot;
                }
            }

            bool isLeft = (s.Side == "L");
            Quaternion qClav = HcArmMath.ComputeAutoClavicleDelta(
                baseSh, baseArm, s.RestArm00Rot, isLeft, strength);
            if (Quaternion.Angle(qClav, Quaternion.identity) <= 1e-3f)
            {
                if (s.ClavApplied)
                {
                    s.Shoulder.localRotation = baseSh;
                    s.Arm00.localRotation = baseArm;
                    if (s.ClavIkApplied)
                    {
                        if (s.Elbow != null) s.Elbow.localRotation = baseElb;
                        if (s.Hand != null) s.Hand.localRotation = baseHand;
                    }
                    s.ClavApplied = false;
                    s.ClavIkApplied = false;
                    s.ClavDeltaApplied = Quaternion.identity;
                    s.ShCacheValid = false;
                }
                return;
            }

            // Temporarily set base pose so pre-clavicle hand target & elbow pole are exact.
            bool doPinHand = pinHand && s.Elbow != null && s.Hand != null;
            Vector3 targetHandPos = Vector3.zero;
            Quaternion targetHandRot = Quaternion.identity;
            Vector3 origElbowPos = Vector3.zero;
            Vector3 ikPole = Vector3.zero;
            float poleWeight = 0f;
            float len1 = 0f, len2 = 0f, wPin = 0f, wRotPin = 0f;
            if (doPinHand)
            {
                if (s.ClavApplied)
                {
                    s.Shoulder.localRotation = baseSh;
                    s.Arm00.localRotation = baseArm;
                    if (s.ClavIkApplied)
                    {
                        s.Elbow.localRotation = baseElb;
                        s.Hand.localRotation = baseHand;
                    }
                }
                Vector3 origShPos = s.Arm00.position;
                origElbowPos = s.Elbow.position;
                Vector3 baseHandPos = s.Hand.position;
                len1 = Vector3.Distance(origShPos, origElbowPos);
                len2 = Vector3.Distance(origElbowPos, baseHandPos);

                Vector3 ikPos;
                Quaternion ikRot;
                float ikPosW, ikRotW;
                if (TryGetStudioHandIk(s, isLeft, out ikPos, out ikRot, out ikPosW, out ikRotW, out ikPole, out poleWeight))
                {
                    // Studio FullBodyBipedIK is active: solve directly to the real Hand IK cube
                    // at full weight (0..165 deg), so the IK gizmo stays on the wrist throughout
                    // the entire reachable range and straightens smoothly as the cube lifts higher.
                    targetHandPos = ikPos;
                    targetHandRot = ikRotW > 0.01f ? ikRot : s.Hand.rotation;
                    wPin = ikPosW;
                    wRotPin = ikRotW > 0.01f ? ikRotW : ikPosW;
                }
                else
                {
                    // Pure FK / non-IK animation fallback: smooth C^2 ramp over 25..65 deg.
                    Quaternion restElb = (s.Rig != null && s.Rig.Built) ? s.Rig.RestElbRot : Quaternion.identity;
                    Quaternion qElbRel = HcMath.QuatMul(HcMath.QuatInv(restElb), baseElb);
                    float origFlex = Mathf.Abs(HcArmMath.ComputeElbowFlexDeg(qElbRel, isLeft));
                    wPin = HcMath.Smoother01((origFlex - 25.0f) / 40.0f);
                    wRotPin = wPin;
                    targetHandPos = baseHandPos;
                    targetHandRot = s.Hand.rotation;
                }
                if (len1 < 0.05f || len2 < 0.05f) wPin = 0f;
            }

            Quaternion outSh = HcMath.QuatMul(baseSh, qClav);
            outSh = HcMath.QuatNorm(outSh.x, outSh.y, outSh.z, outSh.w);
            Quaternion outArm = HcMath.QuatMul(HcMath.QuatInv(qClav), baseArm);
            outArm = HcMath.QuatNorm(outArm.x, outArm.y, outArm.z, outArm.w);

            s.Shoulder.localRotation = outSh;
            s.Arm00.localRotation = outArm;
            if (s.ClavIkApplied && s.Elbow != null && s.Hand != null)
            {
                s.Elbow.localRotation = baseElb;
                s.Hand.localRotation = baseHand;
            }

            bool ikDone = false;
            if (doPinHand && wPin > 1e-4f)
            {
                ikDone = SolveAutoClavicleHandIk(s, targetHandPos, targetHandRot,
                    origElbowPos, ikPole, poleWeight, len1, len2, wPin, wRotPin);
            }

            s.ClavBaseShRot = baseSh;
            s.ClavBaseArmRot = baseArm;
            s.ClavBaseElbRot = baseElb;
            s.ClavBaseHandRot = baseHand;
            s.ClavApplied = true;
            s.ClavIkApplied = ikDone;
            s.ClavDeltaApplied = qClav;
            s.ClavLastShWritten = s.Shoulder.localRotation;
            s.ClavLastArmWritten = s.Arm00.localRotation;
            s.ClavLastElbWritten = s.Elbow != null ? s.Elbow.localRotation : Quaternion.identity;
            s.ClavLastHandWritten = s.Hand != null ? s.Hand.localRotation : Quaternion.identity;
        }

        private static bool SolveAutoClavicleHandIk(ArmSideMap s,
            Vector3 targetHandPos, Quaternion targetHandRot, Vector3 origElbowPos,
            Vector3 ikPole, float poleWeight, float len1, float len2, float wPin, float wRotPin)
        {
            Vector3 shPos = s.Arm00.position;
            Vector3 curHandPos = s.Hand.position;
            Vector3 goalPos = Vector3.Lerp(curHandPos, targetHandPos, wPin);

            Vector3 sg = goalPos - shPos;
            float sgLen = sg.magnitude;
            if (sgLen < 1e-5f) return false;

            float maxReach = (len1 + len2) * 0.9999f;
            float minReach = Mathf.Abs(len1 - len2) + 0.01f;
            float d = Mathf.Clamp(sgLen, minReach, maxReach);
            Vector3 dirG = sg / sgLen;
            Vector3 reachableHandPos = shPos + dirG * d;

            Vector3 curElbPos = s.Elbow.position;
            Vector3 u1 = curElbPos - shPos;
            if (u1.sqrMagnitude < 1e-10f) return false;
            u1.Normalize();

            // Blend the bend directions on the plane perpendicular to the common goal axis.
            Vector3 perp = Vector3.ProjectOnPlane(origElbowPos - shPos, dirG);
            if (perp.sqrMagnitude < 1e-8f) perp = Vector3.ProjectOnPlane(u1, dirG);
            if (perp.sqrMagnitude < 1e-8f) perp = Vector3.ProjectOnPlane(s.Arm00.forward, dirG);
            if (perp.sqrMagnitude < 1e-8f) perp = Vector3.ProjectOnPlane(s.Arm00.up, dirG);
            perp.Normalize();
            if (poleWeight > 0f)
            {
                Vector3 targetPerp = Vector3.ProjectOnPlane(ikPole - shPos, dirG);
                if (targetPerp.sqrMagnitude >= 1e-8f)
                {
                    targetPerp.Normalize();
                    float sin = Vector3.Dot(dirG, Vector3.Cross(perp, targetPerp));
                    float cos = Vector3.Dot(perp, targetPerp);
                    float angle = Mathf.Atan2(sin, cos) * Mathf.Rad2Deg;
                    perp = Quaternion.AngleAxis(angle * poleWeight, dirG) * perp;
                }
            }

            float cosA = Mathf.Clamp((len1 * len1 + d * d - len2 * len2) / (2f * len1 * d), -1f, 1f);
            float sinA = Mathf.Sqrt(Mathf.Max(0f, 1f - cosA * cosA));
            Vector3 desiredU1 = dirG * cosA + perp * sinA;
            Vector3 desiredElbPos = shPos + desiredU1 * len1;
            Vector3 desiredU2 = reachableHandPos - desiredElbPos;
            if (desiredU2.sqrMagnitude < 1e-10f) return false;
            desiredU2.Normalize();

            Quaternion dqArm = Quaternion.FromToRotation(u1, desiredU1);
            s.Arm00.rotation = dqArm * s.Arm00.rotation;

            Vector3 u2After = s.Hand.position - s.Elbow.position;
            if (u2After.sqrMagnitude > 1e-10f)
            {
                Quaternion dqElb = Quaternion.FromToRotation(u2After.normalized, desiredU2);
                s.Elbow.rotation = dqElb * s.Elbow.rotation;
            }
            s.Hand.rotation = Quaternion.Slerp(s.Hand.rotation, targetHandRot, wRotPin);
            return true;
        }

        private static void RestoreShoulder(ArmSideMap s)
        {
            s.AxillaSkin.Release();
            s.AxillaRig.Teardown();
            LocalTrs rest;
            int revision;
            if (s.Shoulder2DWritten)
            {
                if (s.TryGetShoulderRest(false, out rest, out revision)) rest.Write(s.Shoulder2D);
                else RestoreShapeBone(s.Shapes, s.ShoulderSlot, s.Shoulder2D);
            }
            s.Shoulder2DWritten = false;
            s.ShCacheValid = false;
        }

        // EC keeps position authority separate from the pose calculations.
        private struct ShoulderPermissions
        {
            internal readonly float SurfaceGain;
            internal readonly bool SupportFold;

            internal ShoulderPermissions(bool keyed, bool axillaReady, float surfaceGain)
            {
                SurfaceGain = surfaceGain;
                SupportFold = !keyed && axillaReady;
            }

            internal float SkinFoldRelief(float relief)
            {
                return relief * SurfaceGain;
            }
        }

        private static void ApplyAxillaSkin(ArmSideMap s, HcAxillaDeltas pose, ShoulderPermissions permissions)
        {
            if (s.AxillaSkin == null) return;
            s.AxillaSkin.ApplyRamp(pose.Ramp, permissions.SkinFoldRelief(pose.FoldRelief));
            // Use the applied clavicle offset, never the absolute FK pose.
            float link = s.ClavApplied ? Mathf.Clamp01((1f - Mathf.Abs(s.ClavDeltaApplied.w)) * 80f) : 0f;
            s.AxillaSkin.Pose.Axilla(pose, permissions.SurfaceGain, link);
        }

        private static void ApplyShoulderSide(ArmSideMap s, bool fastTimelinePass = false)
        {
            LocalTrs shoulder;
            int revision;
            if (!s.TryGetShoulderRest(false, out shoulder, out revision)) return;
            Vector3 armPos = s.Arm00.localPosition;

            // Build & ABMX-sync Option A pure-bone armpit helper (KB_Axilla_L/R).
            HcAxillaRig axRig = s.AxillaRig;
            bool axReady;
            if (fastTimelinePass)
            {
                axReady = axRig != null && axRig.Built;
            }
            else
            {
                axReady = axRig != null && axRig.Build(s);
                if (axReady)
                {
                    axRig.RefreshFromAbmx(false);
                    if (s.MeshRoot != null && s.AxillaSkin != null)
                    {
                        if (!s.AxillaSkin.HasBuilt) axRig.Reset();
                        s.AxillaSkin.Ensure(s, axRig, s.MeshRoot);
                        if (axRig.HasBindArmRot && !s.RestArm00FromBind)
                        {
                            s.RestArm00Rot = axRig.RestArm00Rot;
                            s.RestArm00FromBind = true;
                            s.ShCacheValid = false;
                        }
                    }
                }
            }

            Quaternion curArm = s.Arm00.localRotation;
            Quaternion restArm = s.RestArm00Rot;
            Quaternion baseShRot = shoulder.R;
            Vector3 baseShPos = shoulder.P;
            bool keyed;
            float surfaceGain;
            baseShPos.x += s.ShoulderReachOffset(armPos, baseShPos, curArm, out keyed, out surfaceGain);
            ShoulderPermissions permissions = new ShoulderPermissions(keyed, axReady, surfaceGain);

            int axBindVer = axReady ? axRig.BindVersion : -1;
            Vector3 outPos;
            Quaternion outRot;
            HcShoulderDeltas sd;
            HcAxillaDeltas axd;
            if (s.ShCacheValid
                && s.ShCachePositionKey == keyed
                && s.ShCacheRevision == revision
                && s.ShCacheAxBindVer == axBindVer
                && curArm.x == s.ShCacheArmRot.x && curArm.y == s.ShCacheArmRot.y
                && curArm.z == s.ShCacheArmRot.z && curArm.w == s.ShCacheArmRot.w
                && armPos.x == s.ShCacheArmPos.x && armPos.y == s.ShCacheArmPos.y && armPos.z == s.ShCacheArmPos.z
                && restArm.x == s.ShCacheRestRot.x && restArm.y == s.ShCacheRestRot.y
                && restArm.z == s.ShCacheRestRot.z && restArm.w == s.ShCacheRestRot.w
                && baseShPos.x == s.ShCacheBasePos.x && baseShPos.y == s.ShCacheBasePos.y && baseShPos.z == s.ShCacheBasePos.z
                && baseShRot.x == s.ShCacheBaseRot.x && baseShRot.y == s.ShCacheBaseRot.y
                && baseShRot.z == s.ShCacheBaseRot.z && baseShRot.w == s.ShCacheBaseRot.w)
            {
                outPos = s.ShCacheOutPos;
                outRot = s.ShCacheOutRot;
                sd = s.ShCacheDeltas;
                axd = s.ShCacheAxDeltas;
            }
            else
            {
                Quaternion qArmRel = HcMath.QuatMul(HcMath.QuatInv(restArm), curArm);
                float clavScale = armPos.magnitude / HcArmMath.NormClavLen;
                if (clavScale < 0.3f) clavScale = 1f;
                bool isLeft = (s.Side == "L");
                HcArmMath.SolveShoulder(qArmRel, restArm, clavScale, axReady ? axRig.IsoMult : 1f,
                    isLeft, permissions.SupportFold, out sd, out axd);

                outPos = baseShPos + sd.LocalPosOffset;
                outRot = HcMath.QuatMul(sd.QShParent, baseShRot);
                outRot = HcMath.QuatNorm(outRot.x, outRot.y, outRot.z, outRot.w);

                s.ShCachePositionKey = keyed;
                s.ShCacheRevision = revision;
                s.ShCacheAxBindVer = axBindVer;
                s.ShCacheArmRot = curArm;
                s.ShCacheArmPos = armPos;
                s.ShCacheRestRot = restArm;
                s.ShCacheBasePos = baseShPos;
                s.ShCacheBaseRot = baseShRot;
                s.ShCacheOutPos = outPos;
                s.ShCacheOutRot = outRot;
                s.ShCacheDeltas = sd;
                s.ShCacheAxDeltas = axd;
                s.ShCacheValid = true;
            }

            s.Shoulder2D.localPosition = outPos;
            s.Shoulder2D.localRotation = outRot;
            s.Shoulder2D.localScale = shoulder.S;
            s.Shoulder2DWritten = true;

            if (axReady)
            {
                axRig.ApplyPose(axd);
                ApplyAxillaSkin(s, axd, permissions);
            }

            if (sd.ElevDeg >= 1f && !s.ShoulderLogged)
            {
                s.ShoulderLogged = true;
                KneeRigPlugin.LogRuntime(string.Format(CultureInfo.InvariantCulture,
                    "[ShoulderRig] {0} active: elev={1:F1}° sh=({2:F1}°,{3:F1}°,{4:F1}°) off=({5:F2},{6:F2},{7:F2})mm",
                    s.Side, sd.ElevDeg, sd.ShXDeg, sd.ShYDeg, sd.ShZDeg,
                    sd.LocalPosOffset.x * 1000f, sd.LocalPosOffset.y * 1000f, sd.LocalPosOffset.z * 1000f));
            }
        }

    }
}
