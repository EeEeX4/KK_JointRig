using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace KK_KneeRig
{
    // Only channels sampled into a rest matrix can leave it stale on reset.
    // Timeline changes to the value of a still-keyed channel do not rebind.
    internal struct ArmSkinBinding
    {
        private TrsChannels _keyed;

        private LocalTrs _rest, _candidate, _neutral;
        private bool _hasNeutral;
        private int _positionFrames, _scaleFrames, _rotationFrames, _frame;

        private static TrsChannels Axes(LocalTrs a, LocalTrs b)
        {
            TrsChannels diff = TrsChannels.None;
            if ((a.P - b.P).sqrMagnitude > 1e-10f) diff |= TrsChannels.Position;
            if ((a.S - b.S).sqrMagnitude > 1e-10f) diff |= TrsChannels.S;
            float sign = Quaternion.Dot(a.R, b.R) < 0f ? -1f : 1f;
            float x = a.R.x - sign*b.R.x, y = a.R.y - sign*b.R.y;
            float z = a.R.z - sign*b.R.z, w = a.R.w - sign*b.R.w;
            if (x*x + y*y + z*z + w*w > 1e-10f) diff |= TrsChannels.R;
            return diff;
        }

        // Require three observations per channel. If an unconfirmed value
        // persists (e.g. an additive pose), throttle the next adapter lookup.
        private static TrsChannels Settled(ref int frames, TrsChannels axis,
            TrsChannels changed, TrsChannels moving)
        {
            if ((changed & axis) == 0) { frames = 0; return TrsChannels.None; }
            if ((moving & axis) != 0) frames = 0;
            if (++frames < 3) return TrsChannels.None;
            frames = 3 - 30;
            return axis;
        }

        // Both consumers keep independent snapshots. KKPE may deliver its
        // first key after scene construction. A value change within an
        // existing key is still a pose edit and must not invalidate skin.
        internal bool RefreshUpper(ShapeRoot shapes, Transform leaf, Transform parent,
            Vector3 p, Quaternion r, Vector3 s, ref Matrix4x4 matrix)
        {
            if (shapes == null || leaf == null || parent == null || leaf == parent || leaf.parent != parent)
                return false;
            TrsChannels keyed = shapes.Editor.ArmChannels(leaf, _keyed);
            if (keyed != _keyed)
            {
                matrix = Capture(shapes, leaf, parent, p, r, s, true);
                return true;
            }
            int frame = Time.frameCount;
            if (_frame == frame) return false;
            bool continuous = frame == _frame + 1;
            _frame = frame;
            LocalTrs live = LocalTrs.Read(leaf);
            TrsChannels diff = Axes(_rest, live) & ~keyed;
            if (diff == 0 || !live.Finite)
            {
                _positionFrames = _scaleFrames = _rotationFrames = 0;
                return false;
            }
            TrsChannels moving = continuous ? Axes(_candidate, live) : TrsChannels.All;
            _candidate = live;
            diff = Settled(ref _positionFrames, TrsChannels.Position, diff, moving)
                | Settled(ref _scaleFrames, TrsChannels.S, diff, moving)
                | Settled(ref _rotationFrames, TrsChannels.R, diff, moving);
            if (diff == 0) return false;
            LocalTrs expected;
            diff &= AbmxShapeAdapter.ReadArmAxes(shapes, leaf, ref _neutral, ref _hasNeutral, out expected);
            if (diff == 0) return false;
            LocalTrs rest = SomaArmPose.ReadRest(leaf, parent);
            diff &= ~Axes(expected, rest);
            if (diff == 0 || !rest.Finite) return false;
            _rest = ShapeSlot.Merge(_rest, rest, diff);
            matrix = HcMath.Trs(p, r, s) * HcMath.Trs(_rest.P, _rest.R, _rest.S);
            return true;
        }

        internal Matrix4x4 Capture(ShapeRoot shapes, Transform leaf, Transform parent,
            Vector3 p, Quaternion r, Vector3 s, bool upper = false)
        {
            _positionFrames = _scaleFrames = _rotationFrames = 0;
            _hasNeutral = false;
            _keyed = TrsChannels.None;
            if (leaf == null || parent == null) return Matrix4x4.identity;
            Matrix4x4 driver = HcMath.Trs(p, r, s);
            if (leaf == parent) return driver;
            if (shapes != null) _keyed = shapes.Editor.ArmChannels(leaf, TrsChannels.None);
            LocalTrs rest = SomaArmPose.ReadRest(leaf, parent);
            if (upper)
            {
                _rest = rest;
                LocalTrs ignored;
                AbmxShapeAdapter.ReadArmAxes(shapes, leaf, ref _neutral, ref _hasNeutral, out ignored);
            }
            return driver * HcMath.Trs(rest.P, rest.R, rest.S);
        }

        internal bool HasEditorInput { get { return _keyed != TrsChannels.None; } }

        internal bool Released(ShapeRoot shapes, Transform leaf)
        {
            return _keyed != TrsChannels.None && shapes != null
                && (shapes.Editor.ArmChannels(leaf, _keyed) & _keyed) != _keyed;
        }
    }

    /// <summary>
    /// Stage C pure-bone Arm / Elbow / Forearm / Wrist helper tree (mirrors `HcRig.cs`).
    /// Does NOT touch `cf_j_shoulder*` (Phase 2).
    ///
    /// Hierarchy:
    ///   Arm00 (cf_j_arm00_{L,R})
    ///     └── KB_IsoArm              (localScale = _isoScale; strips non-uniform ABMX scale)
    ///           ├── KB_ElboFPivot  ->  KB_ElboF -> KB_ElboTip (outer ridge)
    ///           │                 ->  KB_ElboUpper (proximal slope)
    ///           └── KB_ElboBPivot  ->  KB_ElboB   (cubital +Z pivot)
    ///   Elbow (cf_j_forearm01_{L,R})
    ///     └── KB_ElboRoot
    ///           └── KB_Forearm00   (wrist-pivoted distal crease sink past 90 deg -> 0.000mm weld)
    ///                 └── KB_ForearmMount -> (cf_s_forearm01, cf_d_forearm02, cf_d_wrist)
    /// </summary>
    internal class HcArmRig
    {
        private struct Mount
        {
            public Transform Child, OriginalParent;
            public ShapeRoot Shapes;
            public ShapeBone ShapeSlot;
            public LocalTrs MountedRest;
            public Matrix4x4 ParentToMount;
            public Quaternion ParentToMountRotation;

            public LocalTrs ToMounted(LocalTrs clean)
            {
                return new LocalTrs(ParentToMount.MultiplyPoint3x4(clean.P), ParentToMountRotation * clean.R, clean.S);
            }

            public LocalTrs ReadPose()
            {
                if (Shapes == null) return MountedRest;
                ShapeSlot slot = Shapes.Slots[(int)ShapeSlot];
                return ReferenceEquals(slot.Target, Child) ? ToMounted(slot.CurrentEffective) : MountedRest;
            }
        }

        internal Transform IsoArm;
        internal Transform ElboFPivot;
        internal Transform ElboBPivot;
        internal Transform ElboF;
        internal Transform ElboTip;
        internal Transform ElboUpper;
        internal Transform ForearmRidge;
        internal Transform UpperMid, UpperEnd;
        internal Transform ElboB;
        internal Transform ElboRoot;
        internal Transform Forearm00;
        internal Transform ForearmMount;

        private readonly List<Transform> _created = new List<Transform>(10);
        private readonly List<Mount> _mounts = new List<Mount>(4);
        private bool _logged;
        private float _buildDelta;
        private ArmSideMap _side;
        private ArmSkinBinding _skin1, _skin2, _skin3;
        private int _forearmShapeRevision, _wristShapeRevision;
        private int _shoulderShapeRevision;

        internal bool IsLeft { get; private set; }
        internal string Side { get; private set; }

        internal float ArmLen { get; private set; }
        internal float ForearmLen { get; private set; }
        internal float ScaleArm { get; private set; }
        internal float IsoMult { get { return _isoMult; } }
        internal float IsoZ { get { return _isoScale.z; } }

        internal Vector3 ElbowInArmPos { get; private set; }
        internal Vector3 HandInElbowPos { get; private set; }
        internal Vector3 PivotFPos { get; private set; }
        internal Vector3 PivotBPos { get; private set; }
        internal Matrix4x4 PivotFRestInArm { get; private set; }
        internal Matrix4x4 PivotBRestInArm { get; private set; }
        internal Matrix4x4 ForearmInElbow { get { return _forearmInElbow; } }
        internal Matrix4x4 Arm3InArm00 { get; private set; }
        internal Matrix4x4 Arm2InArm00 { get; private set; }
        internal Matrix4x4 Arm1InArm00 { get; private set; }
        internal Matrix4x4 HandSInHand { get; private set; }
        internal Matrix4x4 Shoulder2InShoulder { get; private set; }
        internal Matrix4x4 ForearmLocalInArm { get; private set; }

        internal Vector3 ArmD1Pos0, ArmD2Pos0, ArmD3Pos0, HandDPos0;
        internal Quaternion ArmD1Rot0, ArmD2Rot0, ArmD3Rot0, HandDRot0;
        internal Vector3 ArmD1Scale0, ArmD2Scale0, ArmD3Scale0, HandDScale0;

        internal Quaternion RestArm00Rot { get; private set; }
        internal Quaternion RestHandRot { get; private set; }
        internal Quaternion RestElbRot { get { return _restElbRot; } }

        private Vector3 _isoScale = Vector3.one;
        private Vector3 _elbowLocalScale = Vector3.one;
        private float _lIso;
        private float _isoMult = 1f;
        private Matrix4x4 _forearmInElbow = Matrix4x4.identity;

        private bool _bendEvident;
        private bool _hasBindElbRot;
        private Quaternion _restElbRot = Quaternion.identity;
        private Quaternion _elbRotRaw = Quaternion.identity;
        private bool _hasBindArmRot;
        private bool _hasBindHandRot;

        private Vector3 _bridgeFPos = Vector3.zero;
        private Quaternion _bridgeFRot = Quaternion.identity;
        private Vector3 _bridgeFScale = Vector3.one;
        private Vector3 _bridgeBPos = Vector3.zero;
        private Quaternion _bridgeBRot = Quaternion.identity;
        private Vector3 _bridgeBScale = Vector3.one;

        internal Vector3 BridgeFPos { get { return _bridgeFPos; } }
        internal Quaternion BridgeFRot { get { return _bridgeFRot; } }
        internal Vector3 BridgeFScale { get { return _bridgeFScale; } }
        internal Vector3 BridgeBPos { get { return _bridgeBPos; } }
        internal Quaternion BridgeBRot { get { return _bridgeBRot; } }
        internal Vector3 BridgeBScale { get { return _bridgeBScale; } }

        private Transform _arm00, _shoulder, _elbow, _hand;
        private Transform _armD1, _armD2, _armD3, _armS1, _armS2, _armS3;
        private Transform _forearmS1, _forearmD2, _wristD, _handS;

        // Fast-stamp & pose math cache (zero alloc on idle studio frames)
        private Vector3 _lastStampShScale;
        private Vector3 _lastStampArmScale;
        private Vector3 _lastStampElbPos;
        private Vector3 _lastStampElbScale;
        private Vector3 _lastStampHandPos;
        private Vector3 _lastUpperSkinScale, _lastForearmSkinScale;
        private bool _hasStamp;

        private bool _hasPoseCache;
        private float _poseFlex = float.NaN;
        private Quaternion _poseArm, _poseElb, _poseHand;
        private HcArmDeltas _poseDeltas;
        private Vector3 _posePF, _posePB, _poseSF, _poseSB;
        private Quaternion _poseRF, _poseRB;

        internal int BindVersion { get; private set; }
        internal int MountCount { get { return _mounts.Count; } }
        internal bool HasBindArmRot { get { return _hasBindArmRot; } }

        internal bool Built
        {
            get
            {
                return IsoArm != null && ElboFPivot != null && ElboBPivot != null
                    && ElboF != null && ElboTip != null && ElboUpper != null && ElboB != null && ElboRoot != null
                    && Forearm00 != null && ForearmMount != null && ForearmRidge != null;
            }
        }

        internal void SetBridgeF(Vector3 pos, Quaternion rot, Vector3 scale)
        {
            _bridgeFPos = pos; _bridgeFRot = rot; _bridgeFScale = scale;
            InvalidatePoseCache();
        }

        internal void SetBridgeB(Vector3 pos, Quaternion rot, Vector3 scale)
        {
            _bridgeBPos = pos; _bridgeBRot = rot; _bridgeBScale = scale;
            InvalidatePoseCache();
        }

        internal void SetRestArm00Rot(Quaternion qFromBind)
        {
            _hasBindArmRot = true;
            if (Quaternion.Angle(RestArm00Rot, qFromBind) > 0.5f)
            {
                RestArm00Rot = qFromBind;
                RefreshFromAbmx(true);
            }
        }

        internal void SetRestHandRot(Quaternion qFromBind)
        {
            if (Quaternion.Angle(RestHandRot, qFromBind) > 0.5f)
            {
                RestHandRot = qFromBind;
                _hasBindHandRot = true;
                InvalidatePoseCache();
            }
        }

        internal void SetRestElbowRot(Quaternion qFromBind)
        {
            if (!_hasBindElbRot || Quaternion.Angle(_restElbRot, qFromBind) > 0.5f)
            {
                _restElbRot = qFromBind;
                _hasBindElbRot = true;
                RefreshFromAbmx(true);
            }
        }

        internal Matrix4x4 RestForearmInArm(Quaternion qElbRestFromBind)
        {
            // FK zero and the mesh bind pose differ slightly in Studio.
            // Always use the same bind transform regardless of activation pose.
            return HcMath.Trs(ElbowInArmPos, qElbRestFromBind, _elbowLocalScale) * _forearmInElbow;
        }

        internal void InvalidatePoseCache()
        {
            _hasPoseCache = false;
            _poseFlex = float.NaN;
        }

        internal bool TryGetPoseCache(float flexDeg, Quaternion curArm, Quaternion curElb, Quaternion curHand,
            out HcArmDeltas d,
            out Vector3 pF, out Quaternion rF, out Vector3 sF,
            out Vector3 pB, out Quaternion rB, out Vector3 sB)
        {
            if (_hasPoseCache && Mathf.Abs(flexDeg - _poseFlex) <= 1e-5f
                && QuatBitEq(curArm, _poseArm) && QuatBitEq(curElb, _poseElb) && QuatBitEq(curHand, _poseHand))
            {
                d = _poseDeltas;
                pF = _posePF; rF = _poseRF; sF = _poseSF;
                pB = _posePB; rB = _poseRB; sB = _poseSB;
                return true;
            }
            d = default(HcArmDeltas);
            pF = Vector3.zero; rF = Quaternion.identity; sF = Vector3.one;
            pB = Vector3.zero; rB = Quaternion.identity; sB = Vector3.one;
            return false;
        }

        internal void StorePoseCache(float flexDeg, Quaternion curArm, Quaternion curElb, Quaternion curHand,
            HcArmDeltas d,
            Vector3 pF, Quaternion rF, Vector3 sF,
            Vector3 pB, Quaternion rB, Vector3 sB)
        {
            _poseFlex = flexDeg;
            _poseArm = curArm;
            _poseElb = curElb;
            _poseHand = curHand;
            _poseDeltas = d;
            _posePF = pF; _poseRF = rF; _poseSF = sF;
            _posePB = pB; _poseRB = rB; _poseSB = sB;
            _hasPoseCache = true;
        }

        private static bool QuatBitEq(Quaternion a, Quaternion b)
        {
            return a.x == b.x && a.y == b.y && a.z == b.z && a.w == b.w;
        }

        internal bool Build(ArmSideMap s)
        {
            if (s == null || s.Arm00 == null || s.Elbow == null || s.ForearmS1 == null) return false;

            if (Built)
            {
                if (IsoArm.parent == s.Arm00 && ElboRoot.parent == s.Elbow) return true;
                Teardown();
            }
            else if (_created.Count != 0 || _mounts.Count != 0)
            {
                Teardown();
            }

            IsLeft = (s.Side == "L");
            Side = s.Side;
            _side = s;
            _arm00 = s.Arm00;
            _shoulder = s.Shoulder != null ? s.Shoulder : s.Arm00.parent;
            _elbow = s.Elbow;
            _hand = s.Hand;
            _armD1 = s.ArmD1; _armD2 = s.ArmD2; _armD3 = s.ArmD3;
            _armS1 = s.ArmS1; _armS2 = s.ArmS2; _armS3 = s.ArmS3;
            _forearmS1 = s.ForearmS1;
            _forearmD2 = s.ForearmD2;
            _wristD = s.WristD;
            _handS = s.HandS;

            // Capture pose-free local rest transforms BEFORE parenting anything
            CaptureChildRest(s.ArmD1, out ArmD1Pos0, out ArmD1Rot0, out ArmD1Scale0, Matrix4x4.identity);
            CaptureChildRest(s.ArmD2, out ArmD2Pos0, out ArmD2Rot0, out ArmD2Scale0, Matrix4x4.identity);
            CaptureChildRest(s.ArmD3, out ArmD3Pos0, out ArmD3Rot0, out ArmD3Scale0, Matrix4x4.identity);
            CaptureChildRest(s.HandD, out HandDPos0, out HandDRot0, out HandDScale0, Matrix4x4.identity);

            Arm3InArm00 = _skin3.Capture(_side.Shapes, _armS3, _armD3, ArmD3Pos0, ArmD3Rot0, ArmD3Scale0);
            Arm2InArm00 = _skin2.Capture(_side.Shapes, _armS2, _armD2, ArmD2Pos0, ArmD2Rot0, ArmD2Scale0);
            Arm1InArm00 = _skin1.Capture(_side.Shapes, _armS1, _armD1, ArmD1Pos0, ArmD1Rot0, ArmD1Scale0, true);

            HandSInHand = Matrix4x4.identity;
            if (_hand != null && _handS != null)
                HandSInHand = _hand.worldToLocalMatrix * _handS.localToWorldMatrix;

            _elbowLocalScale = _elbow.localScale;
            _elbRotRaw = _elbow.localRotation;
            ElbowInArmPos = _elbow.localPosition;
            _forearmInElbow = _elbow.worldToLocalMatrix * _forearmS1.localToWorldMatrix;
            _lastUpperSkinScale = _armS3 != null ? _armS3.localScale : Vector3.one;
            _lastForearmSkinScale = _forearmS1.localScale;

            float rawFlex = HcArmMath.ComputeElbowFlexDeg(_elbRotRaw, IsLeft);
            _bendEvident = Mathf.Abs(rawFlex) > 0.5f;
            if (!_hasBindArmRot) RestArm00Rot = s.RestArm00FromBind ? s.RestArm00Rot : _arm00.localRotation;
            if (!_hasBindHandRot && _hand != null) RestHandRot = _hand.localRotation;
            if (!_hasBindElbRot) _restElbRot = _bendEvident ? Quaternion.identity : _elbRotRaw;

            HandInElbowPos = _hand != null ? _hand.localPosition : new Vector3(IsLeft ? -0.25f : 0.25f, 0f, 0f);
            float faLen = HandInElbowPos.magnitude;
            ForearmLen = faLen >= 0.05f ? faLen : 0.25f;

            ArmLen = Vector3.Distance(_arm00.position, _elbow.position);
            if (ArmLen < 0.05f) ArmLen = HcArmMath.NormArmLen;
            ScaleArm = ArmLen / HcArmMath.NormArmLen;

            ForearmLocalInArm = RestForearmInArm(_restElbRot);

            RefreshFromAbmx(true);

            IsoArm = Make("KB_IsoArm_" + s.Side, _arm00, Vector3.zero, Quaternion.identity, _isoScale);
            ElboFPivot = Make("KB_ElboFPivot_" + s.Side, IsoArm, PivotFPos, Quaternion.identity, Vector3.one);
            ElboBPivot = Make("KB_ElboBPivot_" + s.Side, IsoArm, PivotBPos, Quaternion.identity, Vector3.one);
            ElboF = Make("KB_ElboF_" + s.Side, ElboFPivot, Vector3.zero, Quaternion.identity, Vector3.one);
            ElboTip = Make("KB_ElboTip_" + s.Side, ElboF, Vector3.zero, Quaternion.identity, Vector3.one);
            ElboUpper = Make("KB_ElboUpper_" + s.Side, ElboFPivot, Vector3.zero, Quaternion.identity, Vector3.one);
            ElboB = Make("KB_ElboB_" + s.Side, ElboBPivot, Vector3.zero, Quaternion.identity, Vector3.one);

            ElboRoot = Make("KB_ElboRoot_" + s.Side, _elbow, Vector3.zero, Quaternion.identity, Vector3.one);
            Forearm00 = Make("KB_Forearm00_" + s.Side, ElboRoot, HandInElbowPos, Quaternion.identity, Vector3.one);
            ForearmMount = Make("KB_ForearmMount_" + s.Side, Forearm00, -HandInElbowPos, Quaternion.identity, Vector3.one);

            _buildDelta = 0f;
            Attach(_forearmS1, ForearmMount, null, ShapeBone.Count);
            // Same bind as the forearm skin. At zero offset every split row
            // follows the original bone, including external edits and twist.
            ForearmRidge = Make("KB_ForearmRidge_" + s.Side, _forearmS1, Vector3.zero, Quaternion.identity, Vector3.one);
            // Keep the authored twist and any edits/physics on both skin bones.
            // Only their skin copies take part in the deep-flexion stroke.
            if (_armS2 != null && _armS3 != null)
            {
                UpperMid = Make("KB_ArmMid_" + s.Side, _armS2, Vector3.zero, Quaternion.identity, Vector3.one);
                UpperEnd = Make("KB_ArmEnd_" + s.Side, _armS3, Vector3.zero, Quaternion.identity, Vector3.one);
            }
            Attach(_forearmD2, ForearmMount, s.Shapes, s.ForearmSlot);
            Attach(_wristD, ForearmMount, s.Shapes, s.WristSlot);
            RefreshShapeRest(true);

            if (!_logged)
            {
                _logged = true;
                KneeRigPlugin.LogRuntime(string.Format(CultureInfo.InvariantCulture,
                    "[HCArmRig] {0} built: armLen={1:0.0000}m faLen={2:0.0000}m scaleArm={3:0.00000} L_iso={4:0.0}mm isoMult={5:0.00000} isoScale=({6:0.0000},{7:0.0000},{8:0.0000}) pivF={9:0.0}mm pivB={10:0.0}mm bendEv={11} mounts={12} maxDelta={13:0.0E+0}",
                    s.Side, ArmLen, ForearmLen, ScaleArm, _lIso * 1000f, _isoMult,
                    _isoScale.x, _isoScale.y, _isoScale.z, PivotFPos.z * 1000f, PivotBPos.z * 1000f,
                    _bendEvident, _mounts.Count, _buildDelta));
            }
            return true;
        }

        // KK's torso and shoulder bind axes are aligned. A rotation below a
        // non-uniformly scaled spine changes the *posed* world axis lengths,
        // even though no body scale changed. Compose the local scales in the
        // neutral frame for both the change check and the bind calculation.
        // Read the live chain so edits and reparenting don't need a cache flush.
        internal static Vector3 BindAxisScale(Transform bone)
        {
            Vector3 scale = Vector3.one;
            for (Transform node = bone; node != null; node = node.parent)
                scale = Vector3.Scale(scale, node.localScale);
            return new Vector3(Mathf.Abs(scale.x), Mathf.Abs(scale.y), Mathf.Abs(scale.z));
        }

        internal void RefreshFromAbmx(bool force = false)
        {
            if (_arm00 == null || _elbow == null) return;
            if (Built) RefreshShapeRest(false);
            Vector3 shScl = BindAxisScale(_arm00.parent);
            Vector3 armScl = _arm00.localScale;
            Vector3 elbPos = _elbow.localPosition;
            Vector3 elbScl = _elbow.localScale;
            Vector3 handPos = _hand != null ? _hand.localPosition : HandInElbowPos;

            if (!force && _hasStamp
                && (shScl - _lastStampShScale).sqrMagnitude <= 1e-10f
                && (armScl - _lastStampArmScale).sqrMagnitude <= 1e-10f
                && (elbPos - _lastStampElbPos).sqrMagnitude <= 1e-10f
                && (elbScl - _lastStampElbScale).sqrMagnitude <= 1e-10f
                && (handPos - _lastStampHandPos).sqrMagnitude <= 1e-10f)
                return;

            _lastStampShScale = shScl;
            _lastStampArmScale = armScl;
            _lastStampElbPos = elbPos;
            _lastStampElbScale = elbScl;
            _lastStampHandPos = handPos;
            _hasStamp = true;

            Vector3 prevIso = _isoScale;
            Vector3 prevElbPos = ElbowInArmPos;
            Vector3 prevElbScl = _elbowLocalScale;
            Vector3 prevHandPos = HandInElbowPos;

            ElbowInArmPos = elbPos;
            _elbowLocalScale = elbScl;
            HandInElbowPos = handPos;
            float faLen = HandInElbowPos.magnitude;
            ForearmLen = faLen >= 0.05f ? faLen : 0.25f;

            Matrix4x4 armW = Matrix4x4.Scale(shScl) * HcMath.Trs(Vector3.zero, RestArm00Rot, armScl);
            ArmLen = armW.MultiplyVector(ElbowInArmPos).magnitude;
            if (ArmLen < 0.05f) ArmLen = HcArmMath.NormArmLen;
            ScaleArm = ArmLen / HcArmMath.NormArmLen;
            ForearmLocalInArm = RestForearmInArm(_restElbRot);

            Vector3 h = HcMath.MatrixAxisScale(armW);
            float hIso = Mathf.Pow(Mathf.Max(h.x, 1e-9f) * Mathf.Max(h.y, 1e-9f) * Mathf.Max(h.z, 1e-9f), 1f / 3f);
            if (hIso < 1e-6f) return;
            Vector3 iso = new Vector3(
                hIso / Mathf.Max(h.x, 1e-9f),
                hIso / Mathf.Max(h.y, 1e-9f),
                hIso / Mathf.Max(h.z, 1e-9f));

            float dIso = Mathf.Abs(iso.x - prevIso.x) + Mathf.Abs(iso.y - prevIso.y) + Mathf.Abs(iso.z - prevIso.z);
            bool changed = force || dIso > 1e-4f
                || (ElbowInArmPos - prevElbPos).sqrMagnitude > 1e-8f
                || (_elbowLocalScale - prevElbScl).sqrMagnitude > 1e-8f
                || (HandInElbowPos - prevHandPos).sqrMagnitude > 1e-8f;

            if (changed)
            {
                _isoScale = iso;
                if (IsoArm != null) IsoArm.localScale = _isoScale;
                ComputePivotsFromLivePose(armW);
                BindVersion++;
                InvalidatePoseCache();
            }
        }

        private void ComputePivotsFromLivePose(Matrix4x4 armW)
        {
            Matrix4x4 iso0 = armW * HcMath.Trs(Vector3.zero, Quaternion.identity, _isoScale);
            Vector3 elbWorld = armW.MultiplyPoint3x4(ElbowInArmPos);
            Vector3 p = HcMath.Inverse(iso0).MultiplyPoint3x4(elbWorld);
            float lIso = p.magnitude;
            if (lIso < 0.05f) lIso = HcArmMath.NormArmLen;
            _lIso = lIso;
            _isoMult = _lIso / HcArmMath.NormArmLen;
            PivotFPos = p + new Vector3(0f, 0f, HcArmMath.PivotElbOffF * _isoMult);
            PivotBPos = p + new Vector3(0f, 0f, HcArmMath.PivotElbOffB * _isoMult);
            PivotFRestInArm = HcMath.Trs(Vector3.zero, Quaternion.identity, _isoScale)
                * HcMath.Trs(PivotFPos, Quaternion.identity, Vector3.one);
            PivotBRestInArm = HcMath.Trs(Vector3.zero, Quaternion.identity, _isoScale)
                * HcMath.Trs(PivotBPos, Quaternion.identity, Vector3.one);
        }

        internal void SyncMounts()
        {
            if (IsoArm != null) IsoArm.localScale = _isoScale;
            if (ElboRoot != null)
            {
                ElboRoot.localPosition = Vector3.zero;
                ElboRoot.localRotation = Quaternion.identity;
                ElboRoot.localScale = Vector3.one;
            }
            for (int i = 0; i < _mounts.Count; i++)
            {
                Mount m = _mounts[i];
                if (m.Child == null) continue;
                if (m.Child != _forearmS1) m.ReadPose().Write(m.Child);
            }
        }

        internal LocalTrs ReadMountedPose(Transform target)
        {
            for (int i = 0; i < _mounts.Count; i++)
                if (ReferenceEquals(_mounts[i].Child, target)) return _mounts[i].ReadPose();
            return new LocalTrs(Vector3.zero, Quaternion.identity, Vector3.one);
        }

        // External position/scale edits survive a toggle. Keep the bind chain
        // in step on edits AND resets, never sampling our own twist as rest.
        internal static bool RefreshNativeTrs(Transform bone, ref Vector3 pos, ref Vector3 scale)
        {
            if (bone == null) return false;
            Vector3 p = bone.localPosition, s = bone.localScale;
            if ((p - pos).sqrMagnitude <= 1e-10f && (s - scale).sqrMagnitude <= 1e-10f) return false;
            pos = p;
            scale = s;
            return true;
        }

        private void RefreshShapeRest(bool force)
        {
            bool changed = force;
            if (RefreshNativeTrs(_armD1, ref ArmD1Pos0, ref ArmD1Scale0))
            {
                Arm1InArm00 = _skin1.Capture(_side.Shapes, _armS1, _armD1, ArmD1Pos0, ArmD1Rot0, ArmD1Scale0, true);
                changed = true;
            }
            else
            {
                Matrix4x4 rest = Arm1InArm00;
                if (_skin1.RefreshUpper(_side.Shapes, _armS1, _armD1,
                    ArmD1Pos0, ArmD1Rot0, ArmD1Scale0, ref rest))
                {
                    Arm1InArm00 = rest;
                    changed = true;
                }
            }
            if (RefreshNativeTrs(_armD2, ref ArmD2Pos0, ref ArmD2Scale0)
                || _skin2.Released(_side.Shapes, _armS2))
            {
                Arm2InArm00 = _skin2.Capture(_side.Shapes, _armS2, _armD2, ArmD2Pos0, ArmD2Rot0, ArmD2Scale0);
                changed = true;
            }
            if (RefreshNativeTrs(_armD3, ref ArmD3Pos0, ref ArmD3Scale0)
                || _skin3.Released(_side.Shapes, _armS3)
                || (_armS3 != null && (_armS3.localScale - _lastUpperSkinScale).sqrMagnitude > 1e-9f))
            {
                if (_armS3 != null) _lastUpperSkinScale = _armS3.localScale;
                Arm3InArm00 = _skin3.Capture(_side.Shapes, _armS3, _armD3, ArmD3Pos0, ArmD3Rot0, ArmD3Scale0);
                changed = true;
            }
            if (_forearmS1 != null && _forearmS1.parent == ForearmMount
                && (_forearmS1.localScale - _lastForearmSkinScale).sqrMagnitude > 1e-9f)
            {
                _lastForearmSkinScale = _forearmS1.localScale;
                _forearmInElbow = HcMath.Trs(_forearmS1.localPosition, _forearmS1.localRotation, _lastForearmSkinScale);
                ForearmLocalInArm = RestForearmInArm(_restElbRot);
                changed = true;
            }
            Matrix4x4 shoulder;
            if (_side.ReadShoulderBinding(_shoulder, ref _shoulderShapeRevision, out shoulder) || force)
            {
                Shoulder2InShoulder = shoulder;
                changed = true;
            }
            for (int i = 0; i < _mounts.Count; i++)
            {
                Mount m = _mounts[i];
                if (m.Shapes == null || m.Child == null) continue;
                ShapeSlot slot = m.Shapes.Slots[(int)m.ShapeSlot];
                bool forearm = m.Child == _forearmD2;
                int previous = forearm ? _forearmShapeRevision : _wristShapeRevision;
                if (!ReferenceEquals(slot.Target, m.Child) || (!force && previous == slot.ShapeRevision)) continue;
                m.MountedRest = m.ToMounted(slot.StaticEffective);
                _mounts[i] = m;
                if (forearm) _forearmShapeRevision = slot.ShapeRevision;
                else _wristShapeRevision = slot.ShapeRevision;
                changed = true;
            }
            if (changed)
            {
                BindVersion++;
                InvalidatePoseCache();
            }
        }

        internal void ResetUpperContour()
        {
            if (UpperMid != null) { UpperMid.localPosition = Vector3.zero; UpperMid.localScale = Vector3.one; }
            if (UpperEnd != null)
            {
                UpperEnd.localPosition = Vector3.zero;
                UpperEnd.localRotation = Quaternion.identity;
                UpperEnd.localScale = Vector3.one;
            }
        }

        internal void Reset()
        {
            ResetUpperContour();
            if (ElboFPivot != null) { ElboFPivot.localPosition = PivotFPos; ElboFPivot.localRotation = Quaternion.identity; ElboFPivot.localScale = Vector3.one; }
            if (ElboBPivot != null) { ElboBPivot.localPosition = PivotBPos; ElboBPivot.localRotation = Quaternion.identity; ElboBPivot.localScale = Vector3.one; }
            if (ElboTip != null) ElboTip.localPosition = Vector3.zero;
            if (ElboUpper != null) { ElboUpper.localPosition = Vector3.zero; ElboUpper.localRotation = Quaternion.identity; ElboUpper.localScale = Vector3.one; }
            if (ForearmRidge != null) { ForearmRidge.localPosition = Vector3.zero; ForearmRidge.localScale = Vector3.one; }
            if (ElboF != null) { ElboF.localPosition = Vector3.zero; ElboF.localRotation = Quaternion.identity; ElboF.localScale = Vector3.one; }
            if (ElboB != null) { ElboB.localPosition = Vector3.zero; ElboB.localRotation = Quaternion.identity; ElboB.localScale = Vector3.one; }
            if (Forearm00 != null) { Forearm00.localPosition = HandInElbowPos; Forearm00.localRotation = Quaternion.identity; Forearm00.localScale = Vector3.one; }
            if (ForearmMount != null) { ForearmMount.localPosition = -HandInElbowPos; ForearmMount.localRotation = Quaternion.identity; ForearmMount.localScale = Vector3.one; }
            SyncMounts();
        }

        private static bool IsKbHelperName(Transform t)
        {
            return t != null && t.name != null
                && (t.name.StartsWith("KB_", StringComparison.Ordinal)
                    || t.name.StartsWith("__dead_KB_", StringComparison.Ordinal));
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
                if (m.OriginalParent != null && !IsKbHelperName(m.OriginalParent))
                    m.Child.SetParent(m.OriginalParent, false);
                if (m.Shapes != null)
                {
                    ShapeSlot slot = m.Shapes.Slots[(int)m.ShapeSlot];
                    if (slot.RootGeneration == m.Shapes.Generation && ReferenceEquals(slot.Target, m.Child))
                        slot.CurrentEffective.Write(m.Child);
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

            IsoArm = null; ElboFPivot = null; ElboBPivot = null; ElboF = null; ElboTip = null; ElboB = null;
            ForearmRidge = null; ElboUpper = null;
            UpperMid = null; UpperEnd = null;
            ElboRoot = null; Forearm00 = null; ForearmMount = null;
            _side = null;
            _arm00 = null; _shoulder = null; _elbow = null; _hand = null;
            _armD1 = null; _armD2 = null; _armD3 = null;
            _armS1 = null; _armS2 = null; _armS3 = null;
            _forearmS1 = null; _forearmD2 = null; _wristD = null; _handS = null;
            _hasStamp = false;
            _hasPoseCache = false;
            _hasBindArmRot = false;
            _hasBindElbRot = false;
            _hasBindHandRot = false;
            _bendEvident = false;
            _restElbRot = Quaternion.identity;
            _elbRotRaw = Quaternion.identity;
            RestArm00Rot = Quaternion.identity;
            RestHandRot = Quaternion.identity;
            _bridgeFPos = Vector3.zero;
            _bridgeFRot = Quaternion.identity;
            _bridgeFScale = Vector3.one;
            _bridgeBPos = Vector3.zero;
            _bridgeBRot = Quaternion.identity;
            _bridgeBScale = Vector3.one;
            _isoScale = Vector3.one;
            _elbowLocalScale = Vector3.one;
            _forearmInElbow = Matrix4x4.identity;
            ForearmLocalInArm = Matrix4x4.identity;
            PivotFPos = Vector3.zero;
            PivotBPos = Vector3.zero;
            PivotFRestInArm = Matrix4x4.identity;
            PivotBRestInArm = Matrix4x4.identity;
            BindVersion++;
            _logged = false;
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

        private void Attach(Transform child, Transform newParent, ShapeRoot shapes, ShapeBone index)
        {
            if (child == null || newParent == null || child.parent == newParent) return;
            if (IsKbHelperName(child.parent)) return;
            for (int i = 0; i < _mounts.Count; i++)
                if (_mounts[i].Child == child) return;
            LocalTrs clean = shapes != null ? shapes.Slots[(int)index].Effective : LocalTrs.Read(child);
            Transform original = child.parent;
            Mount m = new Mount
            {
                Child = child, OriginalParent = original, Shapes = shapes, ShapeSlot = index,
                ParentToMount = original == _elbow ? Matrix4x4.identity
                    : newParent.worldToLocalMatrix * (original != null ? original.localToWorldMatrix : Matrix4x4.identity),
                ParentToMountRotation = original == _elbow ? Quaternion.identity
                    : Quaternion.Inverse(newParent.rotation) * (original != null ? original.rotation : Quaternion.identity)
            };
            m.MountedRest = m.ToMounted(clean);
            Matrix4x4 parentWorld = original != null ? original.localToWorldMatrix : Matrix4x4.identity;
            Vector3 expectedWorld = parentWorld.MultiplyPoint3x4(clean.P);
            child.SetParent(newParent, false);
            m.MountedRest.Write(child);
            _mounts.Add(m);
            _buildDelta = Mathf.Max(_buildDelta, (child.position - expectedWorld).magnitude);
        }

        private static void CaptureChildRest(Transform t, out Vector3 p, out Quaternion r, out Vector3 s, Matrix4x4 defM)
        {
            if (t != null)
            {
                p = t.localPosition;
                // Stock KK cf_d_arm01..03 / cf_d_forearm02 / cf_d_wrist / cf_d_hand always
                // have identity localRotation at T-pose; strip live ExpressionBone twist on
                // pre-posed Studio characters so bindpose RestArm00Rot is never poisoned.
                r = Quaternion.Angle(t.localRotation, Quaternion.identity) > 1.0f
                    ? Quaternion.identity : t.localRotation;
                s = t.localScale;
            }
            else { p = Vector3.zero; r = Quaternion.identity; s = Vector3.one; }
        }

    }

    /// <summary>
    /// Option A pure-bone armpit underside helper (`KB_Axilla_L/R`), owned by Shoulders
    /// (works independently of `EnableArms`).
    ///
    /// Hierarchy:
    ///   Shoulder (cf_j_shoulder_{L,R})
    ///     └── KB_IsoAx_{L,R}      (localPos = Arm00.localPos, localScale = _isoAxScale; strips ABMX shear)
    ///           └── KB_Axilla_{L,R} (swing-only half-angle + gentle upward arc when elev > 2 deg)
    /// </summary>
    internal class HcAxillaRig
    {
        internal Transform IsoAx;
        internal Transform Axilla;

        private readonly List<Transform> _created = new List<Transform>(2);
        private Transform _shoulder, _arm00, _elbow, _armD1, _armS1;
        private Vector3 _armD1Pos0 = Vector3.zero;
        private Quaternion _armD1Rot0 = Quaternion.identity;
        private Vector3 _armD1Scale0 = Vector3.one;

        internal bool IsLeft { get; private set; }
        internal string Side { get; private set; }
        internal float ArmLen { get; private set; }
        internal float IsoMult { get { return _isoMult; } }
        internal Quaternion RestArm00Rot { get; private set; }
        internal bool HasBindArmRot { get; private set; }
        internal Vector3 AxPivPos { get; private set; }
        internal Matrix4x4 Arm1InArm00 { get; private set; }
        internal Matrix4x4 Shoulder2InShoulder { get; private set; }
        internal Matrix4x4 AxillaRestInShoulder { get; private set; }
        internal int BindVersion { get; private set; }

        private Vector3 _isoAxScale = Vector3.one;
        private float _isoMult = 1f;
        private Vector3 _lastShScl, _lastArmPos, _lastArmScl, _lastElbPos;
        private bool _hasStamp;
        private bool _logged;

        internal bool Built
        {
            get { return IsoAx != null && Axilla != null; }
        }

        internal void SetRestArm00Rot(Quaternion qFromBind)
        {
            HasBindArmRot = true;
            if (Quaternion.Angle(RestArm00Rot, qFromBind) > 0.5f)
            {
                RestArm00Rot = qFromBind;
                RefreshFromAbmx(true);
            }
        }

        internal bool Build(ArmSideMap s)
        {
            if (s == null || s.Arm00 == null) return false;
            Transform sh = s.Shoulder != null ? s.Shoulder : s.Arm00.parent;
            if (sh == null) return false;

            if (Built)
            {
                if (IsoAx.parent == sh) return true;
                Teardown();
            }

            IsLeft = (s.Side == "L");
            Side = s.Side;
            _side = s;
            _shoulder = sh;
            _arm00 = s.Arm00;
            _elbow = s.Elbow;
            _armD1 = s.ArmD1;
            _armS1 = s.ArmS1;

            if (_armD1 != null)
            {
                _armD1Pos0 = _armD1.localPosition;
                // Arms run before shoulders. Their output already includes pose twist.
                // Use the same neutral driver when available, including at re-enable.
                _armD1Rot0 = s.Rig != null && s.Rig.Built ? s.Rig.ArmD1Rot0
                    : (Quaternion.Angle(_armD1.localRotation, Quaternion.identity) > 1.0f
                        ? Quaternion.identity : _armD1.localRotation);
                _armD1Scale0 = _armD1.localScale;
            }
            else
            {
                _armD1Pos0 = Vector3.zero;
                _armD1Rot0 = Quaternion.identity;
                _armD1Scale0 = Vector3.one;
            }

            Arm1InArm00 = _skin1.Capture(_side.Shapes, _armS1, _armD1, _armD1Pos0, _armD1Rot0, _armD1Scale0, true);

            if (!HasBindArmRot)
                RestArm00Rot = s.RestArm00FromBind ? s.RestArm00Rot : _arm00.localRotation;

            RefreshFromAbmx(true);

            IsoAx = Make("KB_IsoAx_" + s.Side, _shoulder, _arm00.localPosition, Quaternion.identity, _isoAxScale);
            Axilla = Make("KB_Deltoid_" + s.Side, IsoAx, RestArm00Rot * AxPivPos, RestArm00Rot, Vector3.one);

            if (!_logged)
            {
                _logged = true;
                KneeRigPlugin.LogRuntime(string.Format(CultureInfo.InvariantCulture,
                    "[HcDeltoidRig] {0} built: armLen={1:0.0000}m isoMult={2:0.00000} isoAx=({3:0.0000},{4:0.0000},{5:0.0000}) piv=({6:F1},{7:F1})mm",
                    s.Side, ArmLen, _isoMult, _isoAxScale.x, _isoAxScale.y, _isoAxScale.z,
                    AxPivPos.x * 1000f, AxPivPos.y * 1000f));
            }
            return true;
        }

        private ArmSideMap _side;
        private ArmSkinBinding _skin1;
        private int _shoulderRevision;

        private bool RefreshShoulderRest(bool force)
        {
            Matrix4x4 shoulder;
            if (!_side.ReadShoulderBinding(_shoulder, ref _shoulderRevision, out shoulder) && !force) return false;
            Shoulder2InShoulder = shoulder;
            return true;
        }

        // A character swap may reuse the driver transform and finish updating
        // cf_s_arm01 after the rig was built. Recheck only at skin rebuild,
        // after the old edits were released, never during ordinary playback.
        internal void RefreshArmForSkinBuild()
        {
            if (_armS1 == null || _armD1 == null || _armS1.parent != _armD1
                || _skin1.HasEditorInput) return;
            ArmSkinBinding next = new ArmSkinBinding();
            Matrix4x4 rest = next.Capture(_side.Shapes, _armS1, _armD1,
                _armD1Pos0, _armD1Rot0, _armD1Scale0, true);
            if (next.HasEditorInput) return;
            Vector3 delta = rest.MultiplyPoint3x4(Vector3.zero)
                - Arm1InArm00.MultiplyPoint3x4(Vector3.zero);
            // A late child scale changes the inverse bind origin even when
            // the child pivot did not move. Ignore temporary ABMX resets.
            Vector3 scaleDelta = HcMath.ColumnNorms(rest) - HcMath.ColumnNorms(Arm1InArm00);
            if (!LocalTrs.IsFinite(delta) || !LocalTrs.IsFinite(scaleDelta)) return;
            if (delta.sqrMagnitude <= 1e-10f && (scaleDelta.sqrMagnitude <= 1e-10f
                || !AbmxShapeAdapter.CanSampleShoulderScale(_side.Shapes, _armS1))) return;
            _skin1 = next;
            Arm1InArm00 = rest;
            RefreshFromAbmx(true);
        }

        internal void RefreshFromAbmx(bool force = false)
        {
            if (_shoulder == null || _arm00 == null) return;
            bool shoulderChanged = RefreshShoulderRest(force);
            if (HcArmRig.RefreshNativeTrs(_armD1, ref _armD1Pos0, ref _armD1Scale0))
            {
                Arm1InArm00 = _skin1.Capture(_side.Shapes, _armS1, _armD1, _armD1Pos0, _armD1Rot0, _armD1Scale0, true);
                shoulderChanged = true;
            }
            else
            {
                Matrix4x4 rest = Arm1InArm00;
                if (_skin1.RefreshUpper(_side.Shapes, _armS1, _armD1,
                    _armD1Pos0, _armD1Rot0, _armD1Scale0, ref rest))
                {
                    Arm1InArm00 = rest;
                    shoulderChanged = true;
                }
            }
            Vector3 shScl = HcArmRig.BindAxisScale(_shoulder);
            Vector3 armPos = _arm00.localPosition;
            Vector3 armScl = _arm00.localScale;
            Vector3 elbPos = _elbow != null ? _elbow.localPosition : new Vector3(IsLeft ? -HcArmMath.NormArmLen : HcArmMath.NormArmLen, 0f, 0f);

            if (!force && !shoulderChanged && _hasStamp
                && (shScl - _lastShScl).sqrMagnitude <= 1e-10f
                && (armPos - _lastArmPos).sqrMagnitude <= 1e-10f
                && (armScl - _lastArmScl).sqrMagnitude <= 1e-10f
                && (elbPos - _lastElbPos).sqrMagnitude <= 1e-10f)
                return;

            _lastShScl = shScl;
            _lastArmPos = armPos;
            _lastArmScl = armScl;
            _lastElbPos = elbPos;
            _hasStamp = true;

            float shIso = Mathf.Pow(Mathf.Max(shScl.x, 1e-9f) * Mathf.Max(shScl.y, 1e-9f) * Mathf.Max(shScl.z, 1e-9f), 1f / 3f);
            if (shIso < 1e-6f) shIso = 1f;
            Vector3 iso = new Vector3(
                shIso / Mathf.Max(shScl.x, 1e-9f),
                shIso / Mathf.Max(shScl.y, 1e-9f),
                shIso / Mathf.Max(shScl.z, 1e-9f));

            Matrix4x4 armW = Matrix4x4.Scale(shScl) * HcMath.Trs(Vector3.zero, RestArm00Rot, armScl);
            float al = armW.MultiplyVector(elbPos).magnitude;
            if (al < 0.05f) al = HcArmMath.NormArmLen;
            ArmLen = al;
            _isoMult = (al / HcArmMath.NormArmLen) / shIso;

            _isoAxScale = iso;
            float sideSign = IsLeft ? -1f : 1f;
            AxPivPos = new Vector3(sideSign * HcArmMath.DeltPivMed * _isoMult, HcArmMath.DeltPivY * _isoMult, 0f);

            if (IsoAx != null)
            {
                IsoAx.localPosition = armPos;
                IsoAx.localRotation = Quaternion.identity;
                IsoAx.localScale = _isoAxScale;
            }

            AxillaRestInShoulder = HcMath.Trs(armPos, Quaternion.identity, _isoAxScale)
                * HcMath.Trs(RestArm00Rot * AxPivPos, RestArm00Rot, Vector3.one);
            BindVersion++;
        }

        internal void ApplyPose(HcAxillaDeltas d)
        {
            if (Axilla == null) return;
            Axilla.localPosition = RestArm00Rot * (AxPivPos + d.PushLoc);
            Quaternion r = HcMath.QuatMul(RestArm00Rot, d.QAxLoc);
            Axilla.localRotation = HcMath.QuatNorm(r.x, r.y, r.z, r.w);
            Axilla.localScale = d.ScaleLoc;
        }

        internal void Reset()
        {
            if (Axilla == null) return;
            Axilla.localPosition = RestArm00Rot * AxPivPos;
            Axilla.localRotation = RestArm00Rot;
            Axilla.localScale = Vector3.one;
        }

        internal void Teardown()
        {
            for (int i = _created.Count - 1; i >= 0; i--)
            {
                Transform ct = _created[i];
                if (ct != null)
                {
                    ct.SetParent(null, false);
                    ct.name = "__dead_" + ct.name;
                    UnityEngine.Object.Destroy(ct.gameObject);
                }
            }
            _created.Clear();
            _side = null;
            IsoAx = null;
            Axilla = null;
            _shoulder = null;
            _arm00 = null;
            _elbow = null;
            _armD1 = null;
            _armS1 = null;
            _hasStamp = false;
            HasBindArmRot = false;
            BindVersion++;
            _logged = false;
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
    }
}
