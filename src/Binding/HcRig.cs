using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using UnityEngine;

namespace KK_KneeRig
{
    /// <summary>
    /// v1.0 "Clean" leg rig -- pure bone transforms only, no vertex is ever moved.
    /// 1:1 with `hc_v10_clean.HarnessV10.build_rig` (Step-1c final).
    ///
    /// HoneyCome stacks a helper layer between the FK bones and the skinned bones.
    /// Koikatsu has none, so it is rebuilt as generated transforms:
    ///
    ///   KB_IsoHip_L        under cf_j_thigh00, scale = hip axis scale made isotropic
    ///     KB_KneeFPivot_L  eccentric patellar pivot (+up_f, +front_f) * L_iso, scale 1
    ///       KB_KneeF_L     the ONE front skin node; its local TRS carries the ramped
    ///                      3-D bridge D_F (identity at 0 deg)
    ///     KB_KneeBPivot_L  eccentric popliteal pivot (+up_b, -back_b) * L_iso, scale 1
    ///       KB_KneeB_L     the ONE rear skin node; carries D_B * ALPHA_DB
    ///   KB_KneeRoot_L      copies cf_j_leg01 every frame (native cf_d_kneeF control ball)
    ///     KB_Leg00_L       at -calfLen, PURE rotation about the ankle (+qDrop)
    ///       KB_Leg01_L     at (+calfLen, -leg01Back), rot = -qDrop
    ///         KB_Leg01Mount_L at (0, 0, +leg01Back) -> cf_s_leg01 (keeps cf_s_leg01 local == cf_j_leg01 local)
    ///       KB_LegD0_L     at (+calfLen, -leg01Back) -> cf_d_leg02/03, rot = identity
    ///   KB_Thigh00_L       under cf_j_thigh00 -> cf_d_thigh01/02/03
    ///
    /// v1.0 goes back to the v0.8.0 single pair (`KB_KneeF` + `KB_KneeB`): the dual-bind
    /// T/C split of v0.9.0 is gone, and with it the fixed `cf_d_kneeF` slot that made the
    /// live mesh push 187 vertices' knee budget back onto `cf_s_leg01` (the 22 mm cliff).
    ///
    /// UPGRADE 2 -- the isotropic hip frame kills the DX4 `S R S^-1` rotational squash
    /// (16.8 %) and keeps the thigh->knee junction full at 90/150 deg.
    ///
    /// UPGRADE 3 -- the genuine HoneyCome three-node calf chain: `+qDrop` at the ankle,
    /// `-qDrop` on leg01, identity on the leg02/leg03 pivot, so the calf segment sinks
    /// parallel while the ankle (r ~ 0 about KB_Leg00) cannot move and the foot weld
    /// cannot break.
    ///
    /// UPGRADE 5 -- the inner skin nodes carry the full 3-D bridge matrix
    /// `D = inv(pivot0) * M_thigh03(rest) * inv(M_calf(rest)) * pivot0`, whose three
    /// parameters are resolved by HcSkin from the renderer's own (authored, pose-free)
    /// bindposes.  All three axes (x 1.081, y 0.726, z 1.137 on DX4) plus the centre
    /// shift are needed: dropping Y leaves the -15.2 mm dent above the knee.
    ///
    /// Every capture below is deliberately POSE-FREE (the bone chain above the knee does
    /// not bend, and the calf relation is rebuilt from the bindposes), so a Studio scene
    /// that loads already flexed 150 deg builds exactly the same rig as a straight one.
    /// </summary>
    internal class HcRig
    {
        private class Mount
        {
            public Transform Child;
            public string Name;
            public Transform Parent;
            public Vector3 Pos;
            public Quaternion Rot;
            public Vector3 Scale;
            public float Delta;
        }

        private readonly List<Mount> _mounts = new List<Mount>();
        private readonly List<Transform> _created = new List<Transform>();
        private Transform _hip;
        private Transform _knee;
        private Transform _calfS;
        private Transform _nativeKneeF;
        private bool _logged;
        private float _buildDelta;
        private float _calfPivot = 0.435f;
        private float _leg01Back;
        private float _scaleL = 1f;
        private Matrix4x4 _calfInKnee = Matrix4x4.identity;
        private Vector3 _kneeLocalScale = Vector3.one;
        private Quaternion _kneeRotRaw = Quaternion.identity;
        private Quaternion _restKneeRot = Quaternion.identity;
        private bool _bendEvident;
        // Per-side, per-character measurement. Survives helper teardown on
        // enable/disable, never crosses to a replacement skeleton.
        private Transform _neutralHip, _neutralKnee, _neutralCalf;
        private Vector3 _neutralKneePosition, _neutralKneeScale;
        private Quaternion _neutralKneeRotation;
        private bool _useBindForKnee;
        private bool _hasBindKneeRot;
        private Vector3 _isoScale = Vector3.one;
        private float _isoMult = 1f;
        private float _lIso = HcMath.NormThighLen;
        private float _girthRatio = 1f;
        private float _rzHip = 1f;
        private float _rxHip = 1f;
        private float _szThigh03 = HcMath.T3SzRef;

        internal string Side = "?";

        // ---- generated transforms -------------------------------------------
        internal Transform Thigh00 { get; private set; }
        internal Transform IsoHip { get; private set; }
        internal Transform KneeFPivot { get; private set; }
        internal Transform KneeBPivot { get; private set; }

        /// <summary>The ONE front skin node (`KB_KneeF_` + Side).</summary>
        internal Transform KneeF { get; private set; }

        /// <summary>The ONE rear skin node (`KB_KneeB_` + Side).</summary>
        internal Transform KneeB { get; private set; }

        internal Transform KneeRoot { get; private set; }
        internal Transform Leg00 { get; private set; }
        internal Transform Leg01 { get; private set; }
        internal Transform Leg01Mount { get; private set; }
        internal Transform LegD0 { get; private set; }

        // ---- rig geometry ---------------------------------------------------
        /// <summary>Knee centre in cf_j_thigh00 space (metres).</summary>
        internal Vector3 KneeInHipPos { get; private set; }

        /// <summary>Eccentric front pivot in KB_IsoHip space (= KB_KneeFPivot.localPosition).</summary>
        internal Vector3 PivotFPos { get; private set; }

        /// <summary>Eccentric rear pivot in KB_IsoHip space.</summary>
        internal Vector3 PivotBPos { get; private set; }

        /// <summary>L_iso / 0.4513 -- the lever scale of the isotropic frame.</summary>
        internal float IsoMult { get { return _isoMult; } }

        /// <summary>ABMX girth ratio: raw `(0.60*sz_t3 + 0.40*sz_l1)/sy_hip`, clamped
        /// to [0.85, 1.65] -- the very number `calf_drop()` consumes.</summary>
        internal float GirthRatio { get { return _girthRatio; } }

        /// <summary>`sz(thigh03) / sz(thigh00)` -- the card's own front-flesh ratio.</summary>
        internal float RzHip { get { return _rzHip; } }

        /// <summary>`sx(thigh03) / sx(thigh00)` -- the card's own lateral-flesh ratio.</summary>
        internal float RxHip { get { return _rxHip; } }

        /// <summary>
        /// World `sz(cf_s_thigh03)` -- the *absolute* thigh-socket thickness, 1:1 with
        /// `hc_v10_clean.HarnessV10.sz_t3 = float(t3[2])`.  `girth_ratio` and `rz_hip`
        /// are ratios and cannot tell a 1.3395 socket on a 1.000 hip (the live
        /// 2026-11-17 card) from a 1.3395 socket on a 1.0 hip of DX4 V1.5, so the
        /// front thigh push scales by `(szT3 / T3_SZ_REF) ** T3_KSZ`.
        /// </summary>
        internal float SzThigh03 { get { return _szThigh03; } }

        /// <summary>Pivot rest matrix inside cf_j_thigh00: scale(iso) * translate(pivot).</summary>
        internal Matrix4x4 PivotFRestInHip { get; private set; }
        internal Matrix4x4 PivotBRestInHip { get; private set; }

        /// <summary>Calibrated posterior lever of the calf (metres, &gt; 0 = behind).</summary>
        internal float Leg01Back { get { return _leg01Back; } }

        /// <summary>Knee-to-ankle length used for KB_Leg00 / KB_Leg01 / KB_LegD0.</summary>
        internal float CalfPivot { get { return _calfPivot; } }

        /// <summary>Thigh length / 0.4513 -- the HC-to-Koikatsu metric scale of all curves.</summary>
        internal float ScaleL { get { return _scaleL; } }

        internal float ThighLen { get; private set; }

        /// <summary>
        /// cf_s_leg01's local matrix inside cf_j_leg01, captured BEFORE any Attach.
        /// Pose-free by construction: a knee bend rotates cf_j_leg01 and every bone below
        /// it as one rigid unit, so this is identical whether the scene loaded straight,
        /// at 90 deg or at 155 deg.
        /// </summary>
        internal Matrix4x4 CalfInKnee { get { return _calfInKnee; } }

        /// <summary>cf_s_thigh03's local matrix inside cf_j_thigh00, captured before
        /// Attach (a chain that does not pass through the knee).</summary>
        internal Matrix4x4 Thigh3LocalInHip { get; private set; }

        /// <summary>cf_s_thigh02's local matrix inside cf_j_thigh00 (low-poly bodies).</summary>
        internal Matrix4x4 Thigh2LocalInHip { get; private set; }

        /// <summary>
        /// cf_s_leg01's REST local matrix inside cf_j_thigh00, for a given knee rest
        /// rotation:
        ///
        ///     RestCalfInHip(q) = TRS(kneeInThigh, q, kneeScale) * CalfInKnee
        ///
        /// HcSkin derives the helper's inverse bindpose as
        /// `inv(PivotFRestInHip) * RestCalfInHip(q) * bp[calf]` and the 3-D bridge as
        /// `inv(PivotRest) * (thighInHip * bp[thigh]) * inv(calfRestInHip * bp[calf]) *
        /// PivotRest`, so this matrix is the only carrier of the skeleton's rest state:
        /// with a pose-polluted value the helper would be rotated by the whole knee bend.
        ///
        /// On a STRAIGHT build the live knee rotation is the rest rotation, so the
        /// caller's bindpose-derived rotation is replaced by it (that keeps every normal
        /// scene load bit-identical). A bent build uses the authored bind rotation
        /// unless this same skeleton has already supplied a neutral measurement.
        /// </summary>
        internal Matrix4x4 RestCalfInHip(Quaternion qKneeRestFromBind)
        {
            Quaternion q = _useBindForKnee ? qKneeRestFromBind : _restKneeRot;
            return HcMath.Trs(KneeInHipPos, q, _kneeLocalScale) * _calfInKnee;
        }

        /// <summary>Best-effort rest relation, used for the girth ratio (pose-free).</summary>
        internal Matrix4x4 CalfLocalInHip { get; private set; }

        // ---- UPGRADE 5: the ramped 3-D bridge of the two skin nodes ----------
        private Vector3 _bridgeFPos = Vector3.zero;
        private Quaternion _bridgeFRot = Quaternion.identity;
        private Vector3 _bridgeFScale = Vector3.one;
        private Vector3 _bridgeBPos = Vector3.zero;
        private Quaternion _bridgeBRot = Quaternion.identity;
        private Vector3 _bridgeBScale = Vector3.one;

        // ---- Batch 2 & 3: post-attach rest locals & pose-free joint bases ----
        private Transform _thighD1, _thighD2, _thighD3, _legD2, _legD3;
        private SideMap _legSide;
        private int _legRevision;
        private Transform _thighS2, _thighS3;
        internal Vector3 D1Pos0 { get; private set; }
        internal Quaternion D1Rot0 { get; private set; }
        internal Vector3 D1Scale0 { get; private set; }
        internal Vector3 D2Pos0 { get; private set; }
        internal Quaternion D2Rot0 { get; private set; }
        internal Vector3 D2Scale0 { get; private set; }
        internal Vector3 D3Pos0 { get; private set; }
        internal Quaternion D3Rot0 { get; private set; }
        internal Vector3 D3Scale0 { get; private set; }
        internal Vector3 LegD2Pos0 { get; private set; }
        internal Quaternion LegD2Rot0 { get; private set; }
        internal Vector3 LegD2Scale0 { get; private set; }
        internal Vector3 LegD3Pos0 { get; private set; }
        internal Quaternion LegD3Rot0 { get; private set; }
        internal Vector3 LegD3Scale0 { get; private set; }
        internal Quaternion RestHipRot { get; private set; }
        internal Quaternion RestAnkleRot { get; private set; }
        internal Matrix4x4 FootInAnkle { get; private set; }
        private bool _hasBindHipRot;
        private bool _hasBindAnkleRot;

        // ---- Performance caches: ABMX fast-stamp & idle-pose math cache -----
        private bool _hasFastAbmxStamp;
        private Vector3 _fastHipParScl = Vector3.one;
        private Vector3 _fastHipScl = Vector3.one;
        private Vector3 _fastKneePos = Vector3.zero;
        private Vector3 _fastKneeScl = Vector3.one;
        private Vector3 _fastCalfScl = Vector3.one;
        private Vector3 _fastT3Scl = Vector3.one;
        private Vector3 _fastT2Scl = Vector3.one;

        internal KneeEnvelope CachedEnvelope;
        internal float CachedFoldGain;
        internal bool CachedSmoothMotion;
        internal KneeFrontGains CachedFront;
        internal float CalfDepthRatio { get; private set; }
        private bool _poseCacheValid;
        private bool _hasTwUnwrap;
        private float _twUnwrapped;
        private int _poseBindVer = -1;
        private float _poseFlex;
        private Quaternion _poseHip = Quaternion.identity;
        private Quaternion _poseKnee = Quaternion.identity;
        private Vector3 _poseKneePos = Vector3.zero;
        private Quaternion _poseAnk = Quaternion.identity;
        private Vector3 _poseAnkPos = Vector3.zero;
        private HcDeltasV10 _poseD;
        private HcCompoundDeltas _poseComp;
        private float _poseGRamp;
        private Quaternion _poseQF = Quaternion.identity;
        private Quaternion _poseQB = Quaternion.identity;
        private Quaternion _poseQDrop = Quaternion.identity;
        private Quaternion _poseQUnDrop = Quaternion.identity;
        private Vector3 _posePF = Vector3.zero;
        private Quaternion _poseRF = Quaternion.identity;
        private Vector3 _poseSF = Vector3.one;
        private Vector3 _posePB = Vector3.zero;
        private Quaternion _poseRB = Quaternion.identity;
        private Vector3 _poseSB = Vector3.one;
        private Quaternion _poseR1 = Quaternion.identity;
        private Quaternion _poseR2 = Quaternion.identity;
        private Quaternion _poseR3 = Quaternion.identity;
        private Quaternion _poseRL2 = Quaternion.identity;
        private Quaternion _poseRL3 = Quaternion.identity;

        internal void SetRestHipRot(Quaternion qFromBind)
        {
            // Keep the live rest rotation on a straight/neutral load (bit-exact 0 deg
            // identity), and only switch to the bindpose-derived rest when the scene
            // loaded with a visibly posed hip (> 0.5 deg).
            if (Quaternion.Angle(RestHipRot, qFromBind) > 0.5f)
            {
                RestHipRot = qFromBind;
                _hasBindHipRot = true;
                RefreshFromAbmx(true);
            }
        }

        internal void SetRestAnkleRot(Quaternion qFromBind)
        {
            if (Quaternion.Angle(RestAnkleRot, qFromBind) > 0.5f)
            {
                RestAnkleRot = qFromBind;
                _hasBindAnkleRot = true;
                InvalidatePoseCache();
            }
        }

        internal void SetRestKneeRot(Quaternion qFromBind)
        {
            if (!_useBindForKnee) return;
            if (!_hasBindKneeRot || Quaternion.Angle(_restKneeRot, qFromBind) > 0.5f)
            {
                _restKneeRot = qFromBind;
                _hasBindKneeRot = true;
                RefreshFromAbmx(true);
            }
        }

        internal Vector3 BridgeFPos { get { return _bridgeFPos; } }
        internal Quaternion BridgeFRot { get { return _bridgeFRot; } }
        internal Vector3 BridgeFScale { get { return _bridgeFScale; } }
        internal Vector3 BridgeBPos { get { return _bridgeBPos; } }
        internal Quaternion BridgeBRot { get { return _bridgeBRot; } }
        internal Vector3 BridgeBScale { get { return _bridgeBScale; } }

        /// <summary>
        /// Publish the decomposed `D_F` of the body mesh (HcSkin computes it from the
        /// renderer bindposes; identity until then, which makes the bridge a no-op).
        /// </summary>
        internal void SetBridgeF(Vector3 pos, Quaternion rot, Vector3 scale)
        {
            _bridgeFPos = pos;
            _bridgeFRot = rot;
            _bridgeFScale = scale;
            InvalidatePoseCache();
        }

        internal void SetBridgeB(Vector3 pos, Quaternion rot, Vector3 scale)
        {
            _bridgeBPos = pos;
            _bridgeBRot = rot;
            _bridgeBScale = scale;
            InvalidatePoseCache();
        }

        /// <summary>
        /// Incremented whenever the isotropic frame changes (a live ABMX scale slider),
        /// so HcSkin knows its bindposes and bridge parameters are stale.
        /// </summary>
        internal int BindVersion { get; private set; }

        internal bool Built
        {
            get
            {
                return Thigh00 != null && IsoHip != null && KneeFPivot != null && KneeBPivot != null
                    && KneeF != null && KneeB != null && KneeRoot != null
                    && Leg00 != null && Leg01 != null && Leg01Mount != null && LegD0 != null;
            }
        }

        internal int MountCount { get { return _mounts.Count; } }

        internal bool Build(SideMap s)
        {
            if (s == null || s.Hip == null || s.Knee == null || s.CalfS == null) return false;

            if (Built)
            {
                // A character swap leaves the generated transforms behind; rebuild.
                if (Thigh00.parent == s.Hip && IsoHip.parent == s.Hip
                    && KneeFPivot.parent == IsoHip && KneeBPivot.parent == IsoHip
                    && KneeF.parent == KneeFPivot && KneeB.parent == KneeBPivot
                    && KneeRoot.parent == s.Hip
                    && Leg00.parent == KneeRoot && Leg01.parent == Leg00
                    && Leg01Mount.parent == Leg01 && LegD0.parent == Leg00
                    && KneeRoot.childCount >= 0)
                {
                    if (_hip == s.Hip && _knee == s.Knee && _calfS == s.CalfS
                        && _thighS3 == s.ThighS3 && _thighS2 == s.ThighS2)
                        return true;
                }
                Teardown();
            }
            else if (_created.Count != 0 || _mounts.Count != 0)
            {
                // Partial helper destruction left Built == false while old helpers/mounts still exist.
                Teardown();
            }

            Side = s.Side;
            // Contributed by T佬 (KK_BodyRigEnhance): on pre-posed scene loads, vanilla ExpressionBone
            // may have already twisted cf_d_thigh01..03 / cf_d_leg02..03 before first HcRig.Build;
            // zero dirty helper rotations (> 0.25 deg) so D1..D3Rot0 / LegD2..D3Rot0 capture clean rest baselines.
            ResetDirtyHelperRot(s.ThighD1, ref s.BaseThighD1Rot);
            ResetDirtyHelperRot(s.ThighD2, ref s.BaseThighD2Rot);
            ResetDirtyHelperRot(s.ThighD3, ref s.BaseThighD3Rot);
            ResetDirtyHelperRot(s.LegD2, ref s.BaseLegD2Rot);
            ResetDirtyHelperRot(s.LegD3, ref s.BaseLegD3Rot);

            _hip = s.Hip;
            _knee = s.Knee;
            _calfS = s.CalfS;
            _nativeKneeF = s.KneeF;
            _thighS2 = s.ThighS2;
            _thighS3 = s.ThighS3;
            _buildDelta = 0f;

            if (!_hasBindHipRot) RestHipRot = s.BaseHipRot;
            if (!_hasBindAnkleRot) RestAnkleRot = s.BaseAnkleRot;

            // Real thigh length of THIS character -> every HC ratio is rescaled by it.
            Vector3 kneeInThigh = s.Knee.parent == s.Hip
                ? s.Knee.localPosition
                : s.Hip.InverseTransformPoint(s.Knee.position);
            KneeInHipPos = kneeInThigh;
            float legLen = Mathf.Abs(kneeInThigh.y);
            if (legLen < 0.05f) legLen = HcMath.NormThighLen;
            ThighLen = legLen;
            _scaleL = legLen / HcMath.StdThighLen;
            _leg01Back = legLen * HcMath.Leg01BackRatio;

            // ---- rest capture, BEFORE any Attach ------------------------------------
            // 1) the calf inside the knee: pose-free by construction (the bend rotates
            //    both bones together).  Captured as a MATRIX, not from localPosition /
            //    localRotation, so an ABMX shear survives.
            _calfInKnee = s.Knee.worldToLocalMatrix * s.CalfS.localToWorldMatrix;
            _kneeLocalScale = s.Knee.localScale;

            // 2) the knee's rest rotation: `s.Knee.localRotation` is the *pose* and must
            //    never be baked into a bindpose.  A visibly bent first frame (a scene
            //    saved at 150 deg) therefore takes the pose-free rotation from the
            //    renderer bindposes -- HcSkin supplies it through RestCalfInHip -- while
            //    a straight frame keeps the live rotation, which IS the rest rotation.
            _kneeRotRaw = s.Knee.localRotation;
            float bend = KneeBendDeg(s);
            _bendEvident = bend > HcMath.StraightBendDeg;
            // Only remember an actual straight frame. The looser threshold for
            // cold builds also accepts slightly posed legs, unsuitable for reuse.
            if (_neutralHip != _hip || _neutralKnee != _knee || _neutralCalf != _calfS
                || (_neutralKneePosition - KneeInHipPos).sqrMagnitude > 1e-10f
                || (_neutralKneeScale - _kneeLocalScale).sqrMagnitude > 1e-10f)
                _neutralHip = _neutralKnee = _neutralCalf = null;
            if (bend <= 0.05f && s.Ankle != null && _knee.parent == _hip
                && Quaternion.Angle(_kneeRotRaw, Quaternion.identity) <= 0.05f)
            {
                _neutralHip = _hip;
                _neutralKnee = _knee;
                _neutralCalf = _calfS;
                _neutralKneePosition = KneeInHipPos;
                _neutralKneeScale = _kneeLocalScale;
                _neutralKneeRotation = _kneeRotRaw;
            }
            _useBindForKnee = _bendEvident && (_neutralKnee == null || _knee.parent != _hip);
            _restKneeRot = !_bendEvident ? _kneeRotRaw
                : (_useBindForKnee ? KneeRestRotation(s) : _neutralKneeRotation);
            _hasBindKneeRot = false;
            CalfLocalInHip = RestCalfInHip(_restKneeRot);

            // 3) the thigh helpers' rest relation to the hip -- the exact bindpose source
            //    for calf-less thigh sleeves (`calfIdx < 0`) and for the bridge.
            Thigh3LocalInHip = s.ThighS3 != null
                ? (s.Hip.worldToLocalMatrix * s.ThighS3.localToWorldMatrix)
                : Matrix4x4.identity;
            Thigh2LocalInHip = s.ThighS2 != null
                ? (s.Hip.worldToLocalMatrix * s.ThighS2.localToWorldMatrix)
                : Matrix4x4.identity;

            // 4) knee-to-ankle length (a joint-to-joint DISTANCE, so the loaded pose
            //    cannot bias it), plus the foot's pose-free matrix inside the ankle.
            _calfPivot = 0.435f;
            if (s.Ankle != null)
            {
                float dp = s.Knee.InverseTransformPoint(s.Ankle.position).magnitude;
                if (dp > 0.20f && dp < 0.70f) _calfPivot = dp;
            }
            FootInAnkle = (s.Ankle != null && s.Foot != null)
                ? (s.Ankle.worldToLocalMatrix * s.Foot.localToWorldMatrix)
                : Matrix4x4.identity;

            // ---- isotropic hip frame + eccentric pivots ------------------------------
            Matrix4x4 hipBind = RestHipMatrix(HcArmRig.BindAxisScale(_hip.parent), _hip.localScale);
            Vector3 h = HcMath.MatrixAxisScale(hipBind);
            float hIso = Mathf.Pow(Mathf.Max(h.x, 1e-9f) * Mathf.Max(h.y, 1e-9f)
                * Mathf.Max(h.z, 1e-9f), 1f / 3f);
            if (hIso < 1e-6f) hIso = 1f;
            _isoScale = new Vector3(hIso / Mathf.Max(h.x, 1e-9f),
                hIso / Mathf.Max(h.y, 1e-9f), hIso / Mathf.Max(h.z, 1e-9f));
            ComputePivots(hipBind);
            RefreshGirth(hipBind);

            BindVersion++;
            _bridgeFPos = Vector3.zero;
            _bridgeFRot = Quaternion.identity;
            _bridgeFScale = Vector3.one;
            _bridgeBPos = Vector3.zero;
            _bridgeBRot = Quaternion.identity;
            _bridgeBScale = Vector3.one;

            // thigh helper: cf_d_thigh01-03 are currently direct children of
            // cf_j_thigh00. Local identity means the helper shares its parent's world
            // matrix exactly, so reparenting with the local TRS preserved is a no-op.
            Thigh00 = Make("KB_Thigh00_" + s.Side, s.Hip, Vector3.zero,
                Quaternion.identity, Vector3.one);

            IsoHip = Make("KB_IsoHip_" + s.Side, s.Hip, Vector3.zero,
                Quaternion.identity, _isoScale);

            // Eccentric pivots, expressed in the isotropic frame: the front pivot sits
            // 64.3 mm above / 72.5 mm in front of the joint (ratios of L_iso), the rear
            // pivot 74.7 mm above / 66.5 mm behind it.
            KneeFPivot = Make("KB_KneeFPivot_" + s.Side, IsoHip, PivotFPos,
                Quaternion.identity, Vector3.one);
            KneeBPivot = Make("KB_KneeBPivot_" + s.Side, IsoHip, PivotBPos,
                Quaternion.identity, Vector3.one);

            // The two skin nodes: rigidly co-moving with their pivot at rest (zero
            // offset, identity rotation, unit scale), so their skin matrix at 0 deg is
            // exactly their own bindpose.  Their local TRS is overwritten every bent
            // frame by the ramped bridge.
            KneeF = Make("KB_KneeF_" + s.Side, KneeFPivot, Vector3.zero,
                Quaternion.identity, Vector3.one);
            KneeB = Make("KB_KneeB_" + s.Side, KneeBPivot, Vector3.zero,
                Quaternion.identity, Vector3.one);

            // knee root: copies cf_j_leg01's local transform every frame, so cf_d_kneeF
            // keeps its pose exactly (B9 == 0.000 mm) and the native control ball never
            // moves.
            KneeRoot = Make("KB_KneeRoot_" + s.Side, s.Hip,
                s.Knee.localPosition, s.Knee.localRotation, s.Knee.localScale);

            // Ankle pivot: KB_Leg00 sits -calfPivot down the calf and is never
            // translated -- only rotated.  KB_Leg01 / KB_LegD0 are NOT un-spun.
            Leg00 = Make("KB_Leg00_" + s.Side, KneeRoot, new Vector3(0f, -_calfPivot, 0f),
                Quaternion.identity, Vector3.one);
            Leg01 = Make("KB_Leg01_" + s.Side, Leg00,
                new Vector3(0f, _calfPivot, -_leg01Back), Quaternion.identity, Vector3.one);
            Leg01Mount = Make("KB_Leg01Mount_" + s.Side, Leg01,
                new Vector3(0f, 0f, _leg01Back), Quaternion.identity, Vector3.one);
            LegD0 = Make("KB_LegD0_" + s.Side, Leg00,
                new Vector3(0f, _calfPivot, -_leg01Back), Quaternion.identity, Vector3.one);

            Attach(s.ThighD1, Thigh00);
            Attach(s.ThighD2, Thigh00);
            Attach(s.ThighD3, Thigh00);

            Attach(s.KneeF, KneeRoot);
            Attach(s.LegD2, LegD0);
            Attach(s.LegD3, LegD0);

            // cf_s_kneeB rides along as a child of cf_s_leg01; mounting cf_s_leg01 under
            // Leg01Mount preserves cf_j_leg01's exact rest local origin so late KK/ABMX
            // updates to cf_s_leg01.localPosition never re-introduce a -leg01Back shift.
            Attach(s.CalfS, Leg01Mount);

            _thighD1 = s.ThighD1;
            _thighD2 = s.ThighD2;
            _thighD3 = s.ThighD3;
            _legD2 = s.LegD2;
            _legD3 = s.LegD3;
            if (_thighD1 != null) { D1Pos0 = _thighD1.localPosition; D1Rot0 = _thighD1.localRotation; D1Scale0 = _thighD1.localScale; }
            if (_thighD2 != null) { D2Pos0 = _thighD2.localPosition; D2Rot0 = _thighD2.localRotation; D2Scale0 = _thighD2.localScale; }
            if (_thighD3 != null) { D3Pos0 = _thighD3.localPosition; D3Rot0 = _thighD3.localRotation; D3Scale0 = _thighD3.localScale; }
            if (_legD2 != null) { LegD2Pos0 = _legD2.localPosition; LegD2Rot0 = _legD2.localRotation; LegD2Scale0 = _legD2.localScale; }
            if (_legD3 != null) { LegD3Pos0 = _legD3.localPosition; LegD3Rot0 = _legD3.localRotation; LegD3Scale0 = _legD3.localScale; }
            _legSide = s;
            _legRevision = -1;
            RefreshLegHelpers();

            Thigh3LocalInHip = ThighLocalInHip(_thighS3, _thighD3, D3Pos0, D3Rot0, D3Scale0);
            Thigh2LocalInHip = ThighLocalInHip(_thighS2, _thighD2, D2Pos0, D2Rot0, D2Scale0);
            if (_calfS != null && _calfS.parent == Leg01Mount)
                _calfInKnee = HcMath.Trs(_calfS.localPosition, _calfS.localRotation, _calfS.localScale);
            CalfLocalInHip = RestCalfInHip(_restKneeRot);
            RefreshGirth(hipBind);

            if (!_logged)
            {
                _logged = true;
                StringBuilder sb = new StringBuilder();
                for (int i = 0; i < _mounts.Count; i++)
                {
                    Mount m = _mounts[i];
                    if (i > 0) sb.Append(' ');
                    sb.Append(m.Name).Append('=')
                      .Append(m.Delta.ToString("0.0E+0", CultureInfo.InvariantCulture));
                }
                KneeRigPlugin.LogRuntime(string.Format(CultureInfo.InvariantCulture,
                    "[HCRig] {0} HC-Conserved built: thigh={1:0.0000}m scaleL={2:0.00000} calf={3:0.0000}m back={4:0.0000}m | L_iso={5:0.0}mm isoMult={6:0.00000} isoScale=({7:0.0000},{8:0.0000},{9:0.0000}) girth={10:0.00000} rzHip={11:0.00000} rxHip={12:0.00000} szT3={23:0.00000} | pivotF=({13:0.0},{14:0.0},{15:0.0})mm pivotB=({16:0.0},{17:0.0},{18:0.0})mm bendEvident={19} mounts={20} maxDelta={21:0.0E+0} | {22}",
                    s.Side, legLen, _scaleL, _calfPivot, _leg01Back,
                    _lIso * 1000f, _isoMult, _isoScale.x, _isoScale.y, _isoScale.z, _girthRatio,
                    _rzHip, _rxHip,
                    PivotFPos.x * 1000f, PivotFPos.y * 1000f, PivotFPos.z * 1000f,
                    PivotBPos.x * 1000f, PivotBPos.y * 1000f, PivotBPos.z * 1000f,
                    _bendEvident, _mounts.Count, _buildDelta, sb.ToString(),
                    _szThigh03));
            }
            return true;
        }

        private static void ResetDirtyHelperRot(Transform t, ref Quaternion baseRot)
        {
            if (t == null) return;
            if (Quaternion.Angle(t.localRotation, Quaternion.identity) > 0.25f)
            {
                t.localRotation = Quaternion.identity;
                baseRot = Quaternion.identity;
            }
        }

        // KK waist bind axes are aligned. A rotated waist02 underneath a
        // non-uniform waist01 makes the posed world scale vary every frame.
        // Use the same neutral scale chain for the stamp and all bind math.
        // Translation cancels in the knee offset and has no effect on girth.
        private Matrix4x4 RestHipMatrix(Vector3 parentScale, Vector3 hipScale)
        {
            return Matrix4x4.Scale(parentScale) * HcMath.Trs(Vector3.zero, RestHipRot, hipScale);
        }

        /// <summary>
        /// Knee centre / L_iso / both eccentric pivot positions, all in KB_IsoHip space,
        /// derived from the pose-free hip->knee offset and the current isotropic scale.
        /// </summary>
        private void ComputePivots(Matrix4x4 hipW)
        {
            Matrix4x4 iso0 = hipW * HcMath.Trs(Vector3.zero, Quaternion.identity, _isoScale);
            Vector3 kneeWorld = hipW.MultiplyPoint3x4(KneeInHipPos);
            Vector3 p = HcMath.Inverse(iso0).MultiplyPoint3x4(kneeWorld);
            float lIso = Mathf.Abs(p.y);
            if (lIso < 0.05f) lIso = HcMath.NormThighLen;
            _lIso = lIso;
            _isoMult = _lIso / HcMath.StdThighLen;
            PivotFPos = p + new Vector3(0f, HcMath.UpF * _lIso, HcMath.FrontF * _lIso);
            PivotBPos = p + new Vector3(0f, HcMath.UpB * _lIso, -HcMath.BackB * _lIso);
            PivotFRestInHip = HcMath.Trs(Vector3.zero, Quaternion.identity, _isoScale)
                * HcMath.Trs(PivotFPos, Quaternion.identity, Vector3.one);
            PivotBRestInHip = HcMath.Trs(Vector3.zero, Quaternion.identity, _isoScale)
                * HcMath.Trs(PivotBPos, Quaternion.identity, Vector3.one);
        }

        /// <summary>
        /// ABMX girth ratio + the card's own front/lateral flesh ratios, 1:1 with
        /// `hc_v10_clean.girth_ratio`:
        /// `raw = (0.60*sz(thigh03) + 0.40*sz(leg01)) / sy(thigh00)` (raw, no legacy map),
        /// `rz_hip = sz(thigh03)/sz(thigh00)`, `rx_hip = sx(thigh03)/sx(thigh00)`.
        ///
        /// Both the hip bind matrix and the calf relation
        /// (`CalfLocalInHip`) are pose-free by construction, so a pre-bent or pre-seated
        /// scene load produces the exact same girth / flesh ratios as a straight load.
        /// </summary>
        private void RefreshGirth(Matrix4x4 hipWorld)
        {
            Matrix4x4 calfRest = CalfLocalInHip;
            if (calfRest == Matrix4x4.identity) calfRest = _calfInKnee;
            Vector3 szT3 = HcMath.MatrixAxisScale(hipWorld * Thigh3LocalInHip);
            Vector3 szL1 = HcMath.MatrixAxisScale(hipWorld * calfRest);
            Vector3 szHip = HcMath.MatrixAxisScale(hipWorld);
            _girthRatio = HcMath.GirthRatioV10(szT3.z, szL1.z, szHip.y);
            // UPGRADE 6a: how much fuller the ABMX thigh socket is than the hip bone
            // that carries cf_d_thigh03 (DX4: 1.3395 / 1.5411; girth-1.0: 1.0026 / 0.9863).
            CalfDepthRatio = szL1.z / Mathf.Max(szHip.z, 1e-9f);
            _rzHip = szT3.z / Mathf.Max(szHip.z, 1e-9f);
            _rxHip = szT3.x / Mathf.Max(szHip.x, 1e-9f);
            // Step 5b: the absolute world thickness of the thigh socket, i.e. the number
            // `girth_ratio` and `rz_hip` cannot see on their own.
            _szThigh03 = szT3.z;
        }

        internal Quaternion ThighReferenceRotation(Matrix4x4 matrix, bool second)
        {
            Quaternion polar = HcMath.PolarRotation(matrix);
            if (_legSide == null || _legSide.Shapes == null) return polar;
            int first = (int)(_legSide.Side == "L" ? ShapeBone.Thigh1L : ShapeBone.Thigh1R);
            ShapeSlot slot = _legSide.Shapes.Slots[first + (second ? 1 : 2)];
            return ((slot.AbmxChannels | slot.EditorChannels) & TrsChannels.R) == 0 ? polar
                : slot.ReferenceRotation(polar, second ? D2Rot0 : D3Rot0);
        }

        private static Matrix4x4 ThighLocalInHip(Transform thighS, Transform thighD,
            Vector3 dPos0, Quaternion dRot0, Vector3 dScale0)
        {
            if (thighS == null || thighD == null) return Matrix4x4.identity;
            return HcMath.Trs(dPos0, dRot0, dScale0)
                * HcMath.Trs(thighS.localPosition, thighS.localRotation, thighS.localScale);
        }

        private static float MatrixMaxAbsDiff(Matrix4x4 a, Matrix4x4 b)
        {
            float m = Mathf.Abs(a.m00 - b.m00);
            float v;
            if ((v = Mathf.Abs(a.m01 - b.m01)) > m) m = v;
            if ((v = Mathf.Abs(a.m02 - b.m02)) > m) m = v;
            if ((v = Mathf.Abs(a.m03 - b.m03)) > m) m = v;
            if ((v = Mathf.Abs(a.m10 - b.m10)) > m) m = v;
            if ((v = Mathf.Abs(a.m11 - b.m11)) > m) m = v;
            if ((v = Mathf.Abs(a.m12 - b.m12)) > m) m = v;
            if ((v = Mathf.Abs(a.m13 - b.m13)) > m) m = v;
            if ((v = Mathf.Abs(a.m20 - b.m20)) > m) m = v;
            if ((v = Mathf.Abs(a.m21 - b.m21)) > m) m = v;
            if ((v = Mathf.Abs(a.m22 - b.m22)) > m) m = v;
            if ((v = Mathf.Abs(a.m23 - b.m23)) > m) m = v;
            if ((v = Mathf.Abs(a.m30 - b.m30)) > m) m = v;
            if ((v = Mathf.Abs(a.m31 - b.m31)) > m) m = v;
            if ((v = Mathf.Abs(a.m32 - b.m32)) > m) m = v;
            if ((v = Mathf.Abs(a.m33 - b.m33)) > m) m = v;
            return m;
        }

        /// <summary>
        /// Re-read ALL ABMX sliders (hip, knee, calf, thigh02/03) in pose-free local
        /// frames, updating cached rest matrices and incrementing BindVersion whenever
        /// delayed ABMX / ShapeBodyInfo updates alter rest geometry or bridges.
        /// </summary>
        internal void RefreshFromAbmx()
        {
            RefreshFromAbmx(false);
        }

        // D-bones used to freeze at Attach. Refresh their original-frame edits
        // before the fast stamp check, even if none of the S-bones moved.
        private void RefreshLegHelpers()
        {
            SideMap s = _legSide;
            if (s == null || s.Shapes == null || _legRevision == s.Shapes.LegRevision) return;
            _legRevision = s.Shapes.LegRevision;
            if (_legRevision == 0) return;
            LocalTrs t = s.LegHelper(0, _thighD1, new LocalTrs(D1Pos0, D1Rot0, D1Scale0), 0f);
            D1Pos0 = t.P; D1Rot0 = t.R; D1Scale0 = t.S;
            t = s.LegHelper(1, _thighD2, new LocalTrs(D2Pos0, D2Rot0, D2Scale0), 0f);
            D2Pos0 = t.P; D2Rot0 = t.R; D2Scale0 = t.S;
            t = s.LegHelper(2, _thighD3, new LocalTrs(D3Pos0, D3Rot0, D3Scale0), 0f);
            D3Pos0 = t.P; D3Rot0 = t.R; D3Scale0 = t.S;
            t = s.LegHelper(3, _legD2, new LocalTrs(LegD2Pos0, LegD2Rot0, LegD2Scale0), _leg01Back);
            LegD2Pos0 = t.P; LegD2Rot0 = t.R; LegD2Scale0 = t.S;
            t = s.LegHelper(4, _legD3, new LocalTrs(LegD3Pos0, LegD3Rot0, LegD3Scale0), _leg01Back);
            LegD3Pos0 = t.P; LegD3Rot0 = t.R; LegD3Scale0 = t.S;
            _hasFastAbmxStamp = false;
            InvalidatePoseCache();
        }

        internal void RefreshFromAbmx(bool force)
        {
            if (_hip == null || _knee == null) return;
            RefreshLegHelpers();

            Vector3 hipParScl = HcArmRig.BindAxisScale(_hip.parent);
            Vector3 hipScl = _hip.localScale;
            Vector3 kneePos = _knee.parent == _hip ? _knee.localPosition : KneeInHipPos;
            Vector3 kneeScl = _knee.localScale;
            Vector3 calfScl = _calfS != null ? _calfS.localScale : Vector3.one;
            Vector3 t3Scl = _thighS3 != null ? _thighS3.localScale : Vector3.one;
            Vector3 t2Scl = _thighS2 != null ? _thighS2.localScale : Vector3.one;

            // Contributed by T佬 (KK_BodyRigEnhance): do NOT expire the fast ABMX stamp every 15 frames.
            // Expiring every 15 frames forces the slow path ~4x/sec; physics plugins (e.g. ThighPhysicsController)
            // jittering cf_s_thigh02/03 localPosition/Rotation then trigger BindVersion++ mesh rebuild storms.
            if (!force && Built && _hasFastAbmxStamp
                && (hipParScl - _fastHipParScl).sqrMagnitude <= 1e-10f
                && (hipScl - _fastHipScl).sqrMagnitude <= 1e-10f
                && (kneePos - _fastKneePos).sqrMagnitude <= 1e-10f
                && (kneeScl - _fastKneeScl).sqrMagnitude <= 1e-10f
                && (calfScl - _fastCalfScl).sqrMagnitude <= 1e-10f
                && (t3Scl - _fastT3Scl).sqrMagnitude <= 1e-10f
                && (t2Scl - _fastT2Scl).sqrMagnitude <= 1e-10f)
            {
                return;
            }

            _hasFastAbmxStamp = true;
            _fastHipParScl = hipParScl;
            _fastHipScl = hipScl;
            _fastKneePos = kneePos;
            _fastKneeScl = kneeScl;
            _fastCalfScl = calfScl;
            _fastT3Scl = t3Scl;
            _fastT2Scl = t2Scl;

            Vector3 prevKneeInHip = KneeInHipPos;
            Vector3 prevKneeScale = _kneeLocalScale;
            Matrix4x4 prevCalfInHip = CalfLocalInHip;
            Matrix4x4 prevT3InHip = Thigh3LocalInHip;
            Matrix4x4 prevT2InHip = Thigh2LocalInHip;

            if (_knee.parent == _hip)
                KneeInHipPos = _knee.localPosition;
            float legLen = Mathf.Abs(KneeInHipPos.y);
            if (legLen < 0.05f) legLen = HcMath.NormThighLen;
            ThighLen = legLen;
            _scaleL = legLen / HcMath.StdThighLen;
            float oldBack = _leg01Back;
            _leg01Back = legLen * HcMath.Leg01BackRatio;
            float dBack = _leg01Back - oldBack;
            if (Mathf.Abs(dBack) > 1e-6f)
            {
                if (_legD2 != null) LegD2Pos0 = new Vector3(LegD2Pos0.x, LegD2Pos0.y, LegD2Pos0.z + dBack);
                if (_legD3 != null) LegD3Pos0 = new Vector3(LegD3Pos0.x, LegD3Pos0.y, LegD3Pos0.z + dBack);
            }

            _kneeLocalScale = _knee.localScale;
            if (_calfS != null)
            {
                if (Leg01Mount != null && _calfS.parent == Leg01Mount)
                    _calfInKnee = HcMath.Trs(_calfS.localPosition, _calfS.localRotation, _calfS.localScale);
                else if (!Built)
                    _calfInKnee = _knee.worldToLocalMatrix * _calfS.localToWorldMatrix;
            }
            CalfLocalInHip = RestCalfInHip(_restKneeRot);

            if (Built)
            {
                if (_thighS3 != null && _thighD3 != null)
                    Thigh3LocalInHip = ThighLocalInHip(_thighS3, _thighD3, D3Pos0, D3Rot0, D3Scale0);
                if (_thighS2 != null && _thighD2 != null)
                    Thigh2LocalInHip = ThighLocalInHip(_thighS2, _thighD2, D2Pos0, D2Rot0, D2Scale0);
            }

            Matrix4x4 hipBind = RestHipMatrix(hipParScl, hipScl);
            Vector3 h = HcMath.MatrixAxisScale(hipBind);
            float hIso = Mathf.Pow(Mathf.Max(h.x, 1e-9f) * Mathf.Max(h.y, 1e-9f)
                * Mathf.Max(h.z, 1e-9f), 1f / 3f);
            if (hIso < 1e-6f) return;
            Vector3 iso = new Vector3(hIso / Mathf.Max(h.x, 1e-9f),
                hIso / Mathf.Max(h.y, 1e-9f), hIso / Mathf.Max(h.z, 1e-9f));

            RefreshGirth(hipBind);

            float dIso = Mathf.Abs(iso.x - _isoScale.x) + Mathf.Abs(iso.y - _isoScale.y)
                + Mathf.Abs(iso.z - _isoScale.z);
            bool changed = dIso > 1e-4f
                || (KneeInHipPos - prevKneeInHip).sqrMagnitude > 1e-8f
                || (_kneeLocalScale - prevKneeScale).sqrMagnitude > 1e-8f
                || MatrixMaxAbsDiff(CalfLocalInHip, prevCalfInHip) > 1e-4f
                || MatrixMaxAbsDiff(Thigh3LocalInHip, prevT3InHip) > 1e-4f
                || MatrixMaxAbsDiff(Thigh2LocalInHip, prevT2InHip) > 1e-4f;

            if (changed)
            {
                _isoScale = iso;
                if (IsoHip != null) IsoHip.localScale = _isoScale;
                if (Leg01Mount != null) Leg01Mount.localPosition = new Vector3(0f, 0f, _leg01Back);
                ComputePivots(hipBind);
                BindVersion++;
                InvalidatePoseCache();
                if (Built && _logged)
                {
                    KneeRigPlugin.LogRuntime(string.Format(CultureInfo.InvariantCulture,
                        "[HCRig] {0} ABMX synced: BindVersion={1} L_iso={2:0.0}mm isoScale=({3:0.0000},{4:0.0000},{5:0.0000}) girth={6:0.00000} rzHip={7:0.00000} szT3={8:0.00000} kneeSc=({9:0.0000},{10:0.0000},{11:0.0000})",
                        Side, BindVersion, _lIso * 1000f, _isoScale.x, _isoScale.y, _isoScale.z,
                        _girthRatio, _rzHip, _szThigh03,
                        _kneeLocalScale.x, _kneeLocalScale.y, _kneeLocalScale.z));
                }
            }
        }

        /// <summary>
        /// The geometric knee bend of the CURRENT pose, in degrees -- the same quantity
        /// RigDriver drives the whole rig from.  It reaches ~1 deg on a straight leg (the
        /// skeleton's own rest tilt), so it is only a "the scene really is bent" test.
        /// </summary>
        private static float KneeBendDeg(SideMap s)
        {
            if (s.Ankle == null || s.Hip == null) return 0f;
            Vector3 uThigh = s.Hip.position - s.Knee.position;
            Vector3 calf = s.Ankle.position - s.Knee.position;
            if (uThigh.sqrMagnitude < 1e-10f || calf.sqrMagnitude < 1e-10f) return 0f;
            return Mathf.Clamp(180f - Vector3.Angle(uThigh, calf), 0f, 175f);
        }

        /// <summary>
        /// The knee's rest local rotation, best effort, with the CURRENT knee bend
        /// removed.  The bend is applied inside the knee's own frame, so the delta is
        /// right-multiplied: pose = rest * R(bend)  =&gt;  rest = pose * inv(R(bend)).
        /// </summary>
        private static Quaternion KneeRestRotation(SideMap s)
        {
            Quaternion qLocal = s.Knee.localRotation;
            if (s.Ankle == null || s.Hip == null) return qLocal;
            Vector3 hipPos = s.Hip.position;
            Vector3 kneePos = s.Knee.position;
            Vector3 anklePos = s.Ankle.position;
            Vector3 uThigh = hipPos - kneePos;
            Vector3 calf = anklePos - kneePos;
            if (uThigh.sqrMagnitude < 1e-10f || calf.sqrMagnitude < 1e-10f) return qLocal;

            float flex = Mathf.Clamp(180f - Vector3.Angle(uThigh, calf), 0f, 175f);
            if (flex < 0.05f) return qLocal;

            Transform parent = s.Knee.parent;
            Quaternion qParent = parent != null ? parent.rotation : s.Hip.rotation;
            Vector3 axisParent;
            if (!HcMath.BendAxisLocal(hipPos, kneePos, anklePos, qParent, out axisParent))
                return qLocal;
            Vector3 axisLocal = HcMath.QuatInv(qLocal) * axisParent;
            if (axisLocal.sqrMagnitude < 1e-8f) return qLocal;
            axisLocal.Normalize();
            return qLocal * HcMath.QuatInv(HcMath.AxisAngle(flex, axisLocal));
        }

        private Transform Make(string name, Transform parent, Vector3 pos, Quaternion rot, Vector3 scale)
        {
            GameObject go = new GameObject(name);
            Transform t = go.transform;
            t.SetParent(parent, false);
            t.localPosition = pos;
            t.localRotation = rot;
            t.localScale = scale;
            _created.Add(t);
            return t;
        }

        /// <summary>
        /// Reparent keeping the local TRS. The world matrix must not change; the delta is
        /// recorded so the [HCRig] line can prove the bind pose was preserved.
        /// </summary>
        private static bool IsKbHelperName(Transform t)
        {
            return t != null && t.name != null
                && (t.name.StartsWith("KB_", StringComparison.Ordinal)
                    || t.name.StartsWith("__dead_KB_", StringComparison.Ordinal));
        }

        private void Attach(Transform child, Transform newParent)
        {
            if (child == null || newParent == null) return;
            if (child.parent == newParent) return;
            if (IsKbHelperName(child.parent)) return;
            for (int i = 0; i < _mounts.Count; i++)
                if (_mounts[i].Child == child) return;

            Vector3 worldPos = child.position;
            Quaternion worldRot = child.rotation;
            Vector3 worldScale = child.lossyScale;

            Mount m = new Mount();
            m.Child = child;
            m.Name = child.name;
            m.Parent = child.parent;
            m.Pos = child.localPosition;
            m.Rot = child.localRotation;
            m.Scale = child.localScale;
            _mounts.Add(m);

            child.SetParent(newParent, false);
            child.localPosition = newParent.InverseTransformPoint(worldPos);
            child.localRotation = Quaternion.Inverse(newParent.rotation) * worldRot;
            child.localScale = m.Scale;

            float dp = (child.position - worldPos).magnitude;
            float dr = Quaternion.Angle(child.rotation, worldRot);
            float ds = (child.lossyScale - worldScale).magnitude;
            float d = Mathf.Max(dp, Mathf.Max(dr * 0.001f, ds));
            m.Delta = d;
            if (d > _buildDelta) _buildDelta = d;
        }

        private static void RescueNativeChildren(Transform helper, Transform fallbackParent)
        {
            if (helper == null || helper.childCount == 0) return;
            Transform safeParent = fallbackParent;
            while (IsKbHelperName(safeParent)) safeParent = safeParent.parent;
            for (int c = helper.childCount - 1; c >= 0; c--)
            {
                Transform ch = helper.GetChild(c);
                if (ch == null || IsKbHelperName(ch)) continue;
                ch.SetParent(safeParent, true);
            }
        }

        internal void Teardown()
        {
            for (int i = _mounts.Count - 1; i >= 0; i--)
            {
                Mount m = _mounts[i];
                if (m.Child == null) continue;
                if (m.Parent != null && !IsKbHelperName(m.Parent))
                    m.Child.SetParent(m.Parent, false);
                if (m.Child != _calfS)
                {
                    m.Child.localPosition = m.Pos;
                    m.Child.localRotation = m.Rot;
                    // Only the native knee's parent and pose are owned here.
                    if (m.Child != _nativeKneeF) m.Child.localScale = m.Scale;
                }
            }
            _mounts.Clear();

            for (int i = _created.Count - 1; i >= 0; i--)
            {
                Transform ct = _created[i];
                if (ct != null)
                {
                    RescueNativeChildren(ct, ct.parent);
                    ct.SetParent(null, false);
                    ct.name = "__dead_" + ct.name;
                    UnityEngine.Object.Destroy(ct.gameObject);
                }
            }
            _created.Clear();

            Thigh00 = null;
            IsoHip = null;
            KneeFPivot = null;
            KneeBPivot = null;
            KneeF = null;
            KneeB = null;
            KneeRoot = null;
            Leg00 = null;
            Leg01 = null;
            Leg01Mount = null;
            LegD0 = null;
            _hip = null;
            _knee = null;
            _calfS = null;
            _nativeKneeF = null;
            _thighD1 = null;
            _legSide = null;
            _thighD2 = null;
            _thighD3 = null;
            _thighS2 = null;
            _thighS3 = null;
            _legD2 = null;
            _legD3 = null;
            _hasBindHipRot = false;
            _hasBindAnkleRot = false;
            _hasBindKneeRot = false;
            RestHipRot = Quaternion.identity;
            RestAnkleRot = Quaternion.identity;
            _restKneeRot = Quaternion.identity;
            FootInAnkle = Matrix4x4.identity;
            KneeInHipPos = Vector3.zero;
            PivotFPos = Vector3.zero;
            PivotBPos = Vector3.zero;
            _isoScale = Vector3.one;
            _isoMult = 1f;
            _lIso = HcMath.NormThighLen;
            _girthRatio = 1f;
            _rzHip = 1f;
            _rxHip = 1f;
            _szThigh03 = HcMath.T3SzRef;
            PivotFRestInHip = Matrix4x4.identity;
            PivotBRestInHip = Matrix4x4.identity;
            CalfLocalInHip = Matrix4x4.identity;
            _calfInKnee = Matrix4x4.identity;
            _kneeLocalScale = Vector3.one;
            Thigh3LocalInHip = Matrix4x4.identity;
            Thigh2LocalInHip = Matrix4x4.identity;
            _leg01Back = 0f;
            _scaleL = 1f;
            ThighLen = 0f;
            _logged = false;
            _buildDelta = 0f;
            BindVersion++;
            _hasFastAbmxStamp = false;
            InvalidatePoseCache();
            _bridgeFPos = Vector3.zero;
            _bridgeFRot = Quaternion.identity;
            _bridgeFScale = Vector3.one;
            _bridgeBPos = Vector3.zero;
            _bridgeBRot = Quaternion.identity;
            _bridgeBScale = Vector3.one;
        }

        internal void InvalidatePoseCache()
        {
            _poseCacheValid = false;
        }

        internal bool TryGetPoseCache(
            float flex, Quaternion curHip, Quaternion curKnee, Vector3 kneePos,
            Quaternion curAnk, Vector3 ankPos,
            out float gRamp, out HcDeltasV10 d, out HcCompoundDeltas comp,
            out Quaternion qF, out Quaternion qB, out Quaternion qDrop, out Quaternion qUnDrop,
            out Vector3 pF, out Quaternion rF, out Vector3 sF,
            out Vector3 pB, out Quaternion rB, out Vector3 sB,
            out Quaternion r1, out Quaternion r2, out Quaternion r3, out Quaternion rl2, out Quaternion rl3)
        {
            if (_poseCacheValid
                && _poseBindVer == BindVersion
                && _poseFlex == flex
                && SameQuat(_poseHip, curHip)
                && SameQuat(_poseKnee, curKnee)
                && SameVec3(_poseKneePos, kneePos)
                && SameQuat(_poseAnk, curAnk)
                && SameVec3(_poseAnkPos, ankPos))
            {
                gRamp = _poseGRamp;
                d = _poseD;
                comp = _poseComp;
                qF = _poseQF;
                qB = _poseQB;
                qDrop = _poseQDrop;
                qUnDrop = _poseQUnDrop;
                pF = _posePF;
                rF = _poseRF;
                sF = _poseSF;
                pB = _posePB;
                rB = _poseRB;
                sB = _poseSB;
                r1 = _poseR1;
                r2 = _poseR2;
                r3 = _poseR3;
                rl2 = _poseRL2;
                rl3 = _poseRL3;
                return true;
            }

            gRamp = 0f;
            d = new HcDeltasV10();
            comp = new HcCompoundDeltas();
            qF = Quaternion.identity;
            qB = Quaternion.identity;
            qDrop = Quaternion.identity;
            qUnDrop = Quaternion.identity;
            pF = Vector3.zero;
            rF = Quaternion.identity;
            sF = Vector3.one;
            pB = Vector3.zero;
            rB = Quaternion.identity;
            sB = Vector3.one;
            r1 = Quaternion.identity;
            r2 = Quaternion.identity;
            r3 = Quaternion.identity;
            rl2 = Quaternion.identity;
            rl3 = Quaternion.identity;
            return false;
        }

        internal void StorePoseCache(
            float flex, Quaternion curHip, Quaternion curKnee, Vector3 kneePos,
            Quaternion curAnk, Vector3 ankPos,
            float gRamp, HcDeltasV10 d, HcCompoundDeltas comp,
            Quaternion qF, Quaternion qB, Quaternion qDrop, Quaternion qUnDrop,
            Vector3 pF, Quaternion rF, Vector3 sF,
            Vector3 pB, Quaternion rB, Vector3 sB,
            Quaternion r1, Quaternion r2, Quaternion r3, Quaternion rl2, Quaternion rl3)
        {
            _poseCacheValid = true;
            _poseBindVer = BindVersion;
            _poseFlex = flex;
            _poseHip = curHip;
            _poseKnee = curKnee;
            _poseKneePos = kneePos;
            _poseAnk = curAnk;
            _poseAnkPos = ankPos;
            _poseGRamp = gRamp;
            _poseD = d;
            _poseComp = comp;
            _poseQF = qF;
            _poseQB = qB;
            _poseQDrop = qDrop;
            _poseQUnDrop = qUnDrop;
            _posePF = pF;
            _poseRF = rF;
            _poseSF = sF;
            _posePB = pB;
            _poseRB = rB;
            _poseSB = sB;
            _poseR1 = r1;
            _poseR2 = r2;
            _poseR3 = r3;
            _poseRL2 = rl2;
            _poseRL3 = rl3;
        }

        /// <summary>
        /// Continuous ±180 deg thigh-twist unwrapper with anatomical abduction sign bias.
        /// Eliminates 250+ deg branch-cut snaps when wide-abduction lotus poses cross ±180 deg
        /// (e.g. +166.9 deg -> -179.8 deg unwraps smoothly to +180.2 deg), both during
        /// continuous Studio dragging and on single-frame pose-preset loads.
        /// </summary>
        internal float UnwrapThighTwist(float twRaw, Quaternion qHipRel, bool isLeft)
        {
            Quaternion qn = HcMath.QuatNorm(qHipRel.x, qHipRel.y, qHipRel.z, qHipRel.w);
            float dtX = -(2f * (qn.x * qn.y - qn.z * qn.w));
            float side = isLeft ? -1f : 1f;
            float lat = side * dtX;

            float delta = twRaw - _twUnwrapped;
            while (delta > 180f) delta -= 360f;
            while (delta < -180f) delta += 360f;

            float twNew;
            if (!_hasTwUnwrap || Mathf.Abs(delta) > 90f)
            {
                twNew = (lat > 0.35f && side * twRaw < -120f)
                    ? (twRaw + side * 360f)
                    : twRaw;
            }
            else
            {
                twNew = _twUnwrapped + delta;
                if (twNew > 230f) twNew = 230f;
                else if (twNew < -230f) twNew = -230f;
            }
            _hasTwUnwrap = true;
            _twUnwrapped = twNew;
            return twNew;
        }

        private static bool SameQuat(Quaternion a, Quaternion b)
        {
            return a.x == b.x && a.y == b.y && a.z == b.z && a.w == b.w;
        }

        private static bool SameVec3(Vector3 a, Vector3 b)
        {
            return a.x == b.x && a.y == b.y && a.z == b.z;
        }

        /// <summary>Fast per-frame carrier sync (IsoHip, KneeRoot, Leg01Mount) used when
        /// the skin is already built and every driven bone will be overwritten immediately.</summary>
        internal void SyncMounts()
        {
            ApplyMountLocals();
        }

        private void ApplyMountLocals()
        {
            if (IsoHip != null)
            {
                IsoHip.localPosition = Vector3.zero;
                IsoHip.localRotation = Quaternion.identity;
                IsoHip.localScale = _isoScale;
            }
            if (KneeRoot != null && _knee != null)
            {
                // Synced to cf_j_leg01 EVERY frame: this is what makes the calf chain
                // follow the knee bend, and what parks the native cf_d_kneeF control ball
                // exactly where the game put it (B9 == 0.000 mm).
                KneeRoot.localPosition = _knee.localPosition;
                KneeRoot.localRotation = _knee.localRotation;
                KneeRoot.localScale = _knee.localScale;
            }
            if (Leg01Mount != null)
            {
                Leg01Mount.localPosition = new Vector3(0f, 0f, _leg01Back);
                Leg01Mount.localRotation = Quaternion.identity;
                Leg01Mount.localScale = Vector3.one;
            }
        }

        /// <summary>Neutral state: every generated helper and mounted segment sits on its
        /// post-attach rest frame, so every frame begins from an exact 0-deg baseline.</summary>
        internal void Reset()
        {
            Reset(true);
        }

        internal void Reset(bool refreshAbmx)
        {
            InvalidatePoseCache();
            _hasTwUnwrap = false;
            _twUnwrapped = 0f;
            if (Thigh00 != null)
            {
                Thigh00.localPosition = Vector3.zero;
                Thigh00.localRotation = Quaternion.identity;
                Thigh00.localScale = Vector3.one;
            }
            if (_thighD1 != null)
            {
                _thighD1.localPosition = D1Pos0;
                _thighD1.localRotation = D1Rot0;
                _thighD1.localScale = D1Scale0;
            }
            if (_thighD2 != null)
            {
                _thighD2.localPosition = D2Pos0;
                _thighD2.localRotation = D2Rot0;
                _thighD2.localScale = D2Scale0;
            }
            if (_thighD3 != null)
            {
                _thighD3.localPosition = D3Pos0;
                _thighD3.localRotation = D3Rot0;
                _thighD3.localScale = D3Scale0;
            }
            if (_legD2 != null)
            {
                _legD2.localPosition = LegD2Pos0;
                _legD2.localRotation = LegD2Rot0;
                _legD2.localScale = LegD2Scale0;
            }
            if (_legD3 != null)
            {
                _legD3.localPosition = LegD3Pos0;
                _legD3.localRotation = LegD3Rot0;
                _legD3.localScale = LegD3Scale0;
            }
            if (refreshAbmx)
                RefreshFromAbmx(false);
            ApplyMountLocals();
            if (KneeFPivot != null)
            {
                KneeFPivot.localPosition = PivotFPos;
                KneeFPivot.localRotation = Quaternion.identity;
                KneeFPivot.localScale = Vector3.one;
            }
            if (KneeBPivot != null)
            {
                KneeBPivot.localPosition = PivotBPos;
                KneeBPivot.localRotation = Quaternion.identity;
                KneeBPivot.localScale = Vector3.one;
            }
            ResetHelper(KneeF);
            ResetHelper(KneeB);
            if (Leg00 != null)
            {
                Leg00.localPosition = new Vector3(0f, -_calfPivot, 0f);
                Leg00.localRotation = Quaternion.identity;
                Leg00.localScale = Vector3.one;
            }
            if (Leg01 != null)
            {
                Leg01.localPosition = new Vector3(0f, _calfPivot, -_leg01Back);
                Leg01.localRotation = Quaternion.identity;
                Leg01.localScale = Vector3.one;
            }
            if (LegD0 != null)
            {
                LegD0.localPosition = new Vector3(0f, _calfPivot, -_leg01Back);
                LegD0.localRotation = Quaternion.identity;
                LegD0.localScale = Vector3.one;
            }
        }

        private static void ResetHelper(Transform t)
        {
            if (t == null) return;
            t.localPosition = Vector3.zero;
            t.localRotation = Quaternion.identity;
            t.localScale = Vector3.one;
        }
    }
}
