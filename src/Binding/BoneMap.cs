using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace KK_KneeRig
{
    internal struct LocalTrs
    {
        internal Vector3 P, S;
        internal Quaternion R;

        internal LocalTrs(Vector3 p, Quaternion r, Vector3 s)
        {
            P = p; R = r; S = s;
        }

        internal static LocalTrs Read(Transform target)
        {
            return new LocalTrs(target.localPosition, target.localRotation, target.localScale);
        }

        internal bool Finite
        {
            get
            {
                return LocalTrs.IsFinite(P) && LocalTrs.IsFinite(S) && LocalTrs.IsFinite(R.x)
                    && LocalTrs.IsFinite(R.y) && LocalTrs.IsFinite(R.z) && LocalTrs.IsFinite(R.w);
            }
        }

        internal static bool IsFinite(Vector3 v)
        {
            return IsFinite(v.x) && IsFinite(v.y) && IsFinite(v.z);
        }

        internal static bool IsFinite(float value)
        {
            return !float.IsNaN(value) && !float.IsInfinity(value);
        }

        internal void Write(Transform target)
        {
            target.localPosition = P;
            target.localRotation = R;
            target.localScale = S;
        }
    }

    [Flags]
    internal enum TrsChannels
    {
        None = 0, Px = 1, Py = 2, Pz = 4, R = 8, S = 16,
        Position = Px | Py | Pz, All = Position | R | S
    }

    internal enum ShapeSource { MissingSeed, Stock, ShapeBody, Abmx, AbmxDynamic, Kkpe }

    internal enum ShapeBone
    {
        LegL, LegR, SiriL, SiriR,
        Spine2, Spine1, Waist1, Waist2,
        ShoulderL, ShoulderR, ForearmL, ForearmR, WristL, WristR,
        Thigh1L, Thigh2L, Thigh3L, Calf2L, Calf3L,
        Thigh1R, Thigh2R, Thigh3R, Calf2R, Calf3R,
        Upper1L, Upper2L, Upper3L, HandL, Upper1R, Upper2R, Upper3R, HandR,
        KneeFrontL, KneeBackL, KneeFrontR, KneeBackR, ElbowFrontL, ElbowBackL, ElbowFrontR, ElbowBackR, Count
    }

    internal struct ShapeSlot
    {
        internal Transform Target, OriginalParent;
        internal LocalTrs Stock, Shape, Abmx, Effective;
        internal LocalTrs Dynamic;
        internal LocalTrs Editor;
        internal TrsChannels EditorChannels;
        internal TrsChannels Valid, ShapeChannels, AbmxChannels, HelperChannels;
        internal int RootGeneration, ShapeRevision, ShapeInputRevision;
        internal ShapeSource Source;
        internal bool HasDynamic;
        internal int DynamicFrame;
        internal AbmxShapeAdapter.FrameInput Animation;

        internal static LocalTrs Merge(LocalTrs basis, LocalTrs value, TrsChannels channels)
        {
            if ((channels & TrsChannels.Px) != 0) basis.P.x = value.P.x;
            if ((channels & TrsChannels.Py) != 0) basis.P.y = value.P.y;
            if ((channels & TrsChannels.Pz) != 0) basis.P.z = value.P.z;
            if ((channels & TrsChannels.R) != 0) basis.R = value.R;
            if ((channels & TrsChannels.S) != 0) basis.S = value.S;
            return basis;
        }

        internal static bool Same(LocalTrs a, LocalTrs b)
        {
            return Differences(a, b) == TrsChannels.None;
        }

        internal static TrsChannels Differences(LocalTrs before, LocalTrs after)
        {
            TrsChannels diff = TrsChannels.None;
            if (before.P.x != after.P.x) diff |= TrsChannels.Px;
            if (before.P.y != after.P.y) diff |= TrsChannels.Py;
            if (before.P.z != after.P.z) diff |= TrsChannels.Pz;
            if (before.R.x != after.R.x || before.R.y != after.R.y || before.R.z != after.R.z || before.R.w != after.R.w)
                diff |= TrsChannels.R;
            if (before.S.x != after.S.x || before.S.y != after.S.y || before.S.z != after.S.z)
                diff |= TrsChannels.S;
            return diff;
        }

        internal LocalTrs StaticEffective
        {
            get { return Merge(Shape, Abmx, AbmxChannels); }
        }

        // The helper's left rotation is included in the skin matrix. Remove only
        // its edit when reconstructing the joint's neutral angle from bindposes.
        internal Quaternion ReferenceRotation(Quaternion polar, Quaternion included)
        {
            return HcMath.QuatMul(HcMath.QuatMul(Shape.R, HcMath.QuatInv(included)), polar);
        }

        internal void PublishShape(LocalTrs value, TrsChannels channels)
        {
            LocalTrs shape = Merge(Shape, value, channels);
            if (!shape.Finite || ((ShapeChannels & channels) == channels && Same(Shape, shape))) return;
            Shape = shape;
            ShapeChannels |= channels;
            ShapeInputRevision++;
            ShapeRevision++;
            // ABMX outputs are absolute in this input revision. The next Apply
            // composes its modifier against the new Shape layer.
            AbmxChannels = TrsChannels.None;
            HasDynamic = false;
            RefreshEffective();
        }

        internal void PublishAbmx(LocalTrs value, TrsChannels channels, LocalTrs transient, bool hasDynamic)
        {
            LocalTrs before = StaticEffective;
            LocalTrs after = Merge(Shape, value, channels);
            // Managed quaternion normalization and the native Transform setter can
            // differ by a few float ULPs when dynamic ABMX effects start or stop.
            bool changed = (before.P - after.P).sqrMagnitude > 1e-14f
                || (before.S - after.S).sqrMagnitude > 1e-14f
                || RotationChanged(before.R, after.R);
            if (channels != AbmxChannels || changed)
            {
                Abmx = value;
                AbmxChannels = channels;
                ShapeRevision++;
            }
            Dynamic = transient;
            HasDynamic = hasDynamic;
            if (hasDynamic) DynamicFrame = Time.frameCount;
            RefreshEffective();
        }

        internal bool SetEditor(LocalTrs edits, TrsChannels mask)
        {
            if (EditorChannels == mask && (mask == TrsChannels.None || Same(Editor, edits))) return false;
            Editor = edits;
            EditorChannels = mask;
            HelperChannels |= mask;
            return true;
        }

        internal LocalTrs BeforeEditor
        {
            get { return HasDynamic && Time.frameCount - DynamicFrame > 2 ? StaticEffective : Effective; }
        }

        internal LocalTrs CurrentEffective
        {
            get
            {
                LocalTrs rest = BeforeEditor;
                return EditorChannels == TrsChannels.None ? rest : Merge(rest, Editor, EditorChannels);
            }
        }

        internal static bool RotationChanged(Quaternion a, Quaternion b)
        {
            if (Quaternion.Dot(a, b) < 0f) b = new Quaternion(-b.x, -b.y, -b.z, -b.w);
            const float epsilon = 2e-7f;
            return Mathf.Abs(a.x - b.x) > epsilon || Mathf.Abs(a.y - b.y) > epsilon
                || Mathf.Abs(a.z - b.z) > epsilon || Mathf.Abs(a.w - b.w) > epsilon;
        }

        internal void ResetToStock()
        {
            Animation = null;
            if (Valid != TrsChannels.All) return;
            Shape = Stock;
            EditorChannels = TrsChannels.None;
            HelperChannels = TrsChannels.None;
            ShapeChannels = TrsChannels.None;
            AbmxChannels = TrsChannels.None;
            HasDynamic = false;
            ShapeInputRevision++;
            ShapeRevision++;
            RefreshEffective();
        }

        private void RefreshEffective()
        {
            Effective = HasDynamic ? Dynamic : StaticEffective;
            Source = HasDynamic ? ShapeSource.AbmxDynamic
                : (AbmxChannels != TrsChannels.None ? ShapeSource.Abmx
                : (ShapeChannels != TrsChannels.None ? ShapeSource.ShapeBody : ShapeSource.Stock));
        }
    }

    // These three skin bones never change parent. Keep the actual input from
    // the game / bone editors, including edits made after ShapeBody ran.
    internal sealed class TorsoAdjustment
    {
        internal LocalTrs Input, Delta, Output;
        internal bool Applied;
        internal int Frame;
        internal int SomaFrame = -1;

        private LocalTrs ReadInput(Transform target)
        {
            LocalTrs live = LocalTrs.Read(target);
            if (!Applied) return live;
            // An editor may have changed only one axis since the last commit.
            if (live.P.x == Output.P.x) live.P.x = Input.P.x;
            if (live.P.z == Output.P.z) live.P.z = Input.P.z;
            if (live.S.x == Output.S.x) live.S.x = Input.S.x;
            if (live.S.z == Output.S.z) live.S.z = Input.S.z;
            // A world -> local round trip can normalize the same orientation
            // again or flip its sign. Neither is a fresh edit to compose onto.
            if (!ShapeSlot.RotationChanged(live.R, Output.R)) live.R = Input.R;
            return live;
        }

        internal void Remove(Transform target)
        {
            if (!Applied) return;
            if (target != null) ReadInput(target).Write(target);
            Applied = false;
        }

        internal void Apply(Transform target, LocalTrs delta)
        {
            if (target == null) return;
            if (delta.P == Vector3.zero && delta.S == Vector3.one &&
                delta.R.x == 0f && delta.R.y == 0f && delta.R.z == 0f)
            {
                Remove(target);
                return;
            }
            LocalTrs basis = ReadInput(target);
            if (!basis.Finite || !delta.Finite) return;
            LocalTrs result = new LocalTrs(basis.P + delta.P, basis.R * delta.R, Vector3.Scale(basis.S, delta.S));
            if (!result.Finite) return;
            Input = basis;
            Delta = delta;
            result.Write(target);
            Output = LocalTrs.Read(target);
            Frame = Time.frameCount;
            Applied = true;
        }
    }

    internal sealed class ShapeRoot
    {
        internal readonly ChaControl Character;
        internal readonly Transform Root;
        internal readonly int Generation;
        internal int ReloadGeneration;
        internal int LegRevision;
        internal List<AbmxShapeAdapter.FrameInput> Animated;

        internal void TrackAnimation(bool committed)
        {
            if (Animated == null) return;
            for (int i = Animated.Count - 1; i >= 0; i--)
            {
                AbmxShapeAdapter.FrameInput frame = Animated[i];
                // Removed modifiers may never call SetCollectPartialBaseline(0).
                if (Time.frameCount - frame.Frame > 2)
                {
                    Slots[(int)frame.Bone].Animation = null;
                    Animated.RemoveAt(i);
                    continue;
                }
                Transform t = Slots[(int)frame.Bone].Target;
                if (t == null) continue;
                if (committed) frame.Remember(t);
                else if (frame.HasLast) frame.Observe(LocalTrs.Read(t));
            }
        }
        internal readonly KkpeShapeAdapter Editor = new KkpeShapeAdapter();
        internal static bool IsLegHelper(ShapeBone bone)
        {
            return bone >= ShapeBone.Thigh1L && bone <= ShapeBone.Calf3R;
        }
        internal readonly ShapeSlot[] Slots = new ShapeSlot[(int)ShapeBone.Count];
        internal readonly TorsoAdjustment Waist = new TorsoAdjustment();
        internal readonly TorsoAdjustment Spine1 = new TorsoAdjustment();
        internal readonly TorsoAdjustment Spine2 = new TorsoAdjustment();

        internal TorsoAdjustment TorsoFor(ShapeBone bone)
        {
            if (bone == ShapeBone.Waist1) return Waist;
            if (bone == ShapeBone.Spine1) return Spine1;
            if (bone == ShapeBone.Spine2) return Spine2;
            return null;
        }

        internal ShapeRoot(ChaControl character, Transform root, int generation)
        {
            Character = character;
            Root = root;
            Generation = generation;
        }

        internal void InvalidateForBodyReload()
        {
            if (Animated != null) Animated.Clear();
            ReloadGeneration++;
            LegRevision++;
            for (int i = 0; i < Slots.Length; i++)
                Slots[i].ResetToStock();
        }

        internal bool Has(ShapeBone bone, Transform target, TrsChannels requiredShape)
        {
            ShapeSlot slot = Slots[(int)bone];
            return target != null && ReferenceEquals(slot.Target, target)
                && slot.RootGeneration == Generation && slot.Valid == TrsChannels.All
                && (slot.ShapeChannels & requiredShape) == requiredShape
                && (ReferenceEquals(slot.OriginalParent, null) || slot.OriginalParent != null);
        }
    }

    internal class SideMap
    {
        public string Side = "?";
        public string RootName = "?";
        public Transform Hip, Knee, Ankle, Foot;
        public Transform ThighD1, ThighD2, ThighD3;
        public Transform LegD2, LegD3;
        public Transform CalfS, KneeB, KneeF;
        public Transform ThighS1, ThighS2, ThighS3;
        public Transform CalfS2, CalfS3;
        public Transform SiriD;
        public Transform LegS;
        public Transform WaistS2;

        internal ShapeRoot Shapes;
        internal ShapeBone LegSlot, SiriSlot;

        // ABMX edits use the original parent. Only the two calf helpers move
        // to a parent with a translated origin. Never feed this shift back to ABMX.
        internal LocalTrs LegHelper(int offset, Transform target, LocalTrs captured, float back)
        {
            if (Shapes == null || target == null) return captured;
            int index = (int)(Side == "L" ? ShapeBone.Thigh1L : ShapeBone.Thigh1R) + offset;
            ShapeSlot slot = Shapes.Slots[index];
            if (slot.HelperChannels == TrsChannels.None || !ReferenceEquals(slot.Target, target)) return captured;
            LocalTrs value = ShapeSlot.Merge(slot.StaticEffective, slot.Editor, slot.EditorChannels);
            value.P.z += back;
            return ShapeSlot.Merge(captured, value, slot.HelperChannels);
        }

        // Pose-time input stays outside the bind cache and its revision counter.
        internal LocalTrs LegPose(int offset, LocalTrs rest, float back)
        {
            if (Shapes == null) return rest;
            int index = (int)(Side == "L" ? ShapeBone.Thigh1L : ShapeBone.Thigh1R) + offset;
            if (!Shapes.Slots[index].HasDynamic) return rest;
            ShapeSlot slot = Shapes.Slots[index];
            LocalTrs value = slot.CurrentEffective;
            TrsChannels channels = ShapeSlot.Differences(slot.StaticEffective, value) & ~slot.EditorChannels;
            value.P.z += back;
            return ShapeSlot.Merge(rest, value, channels);
        }

        internal void RestoreLegHelpers(int count)
        {
            if (Shapes == null) return;
            int start = (int)(Side == "L" ? ShapeBone.Thigh1L : ShapeBone.Thigh1R);
            for (int i = 0; i < count; i++)
            {
                ShapeSlot slot = Shapes.Slots[start + i];
                if (slot.HelperChannels == TrsChannels.None || slot.Target == null
                    || slot.Target.parent != slot.OriginalParent) continue;
                ShapeSlot.Merge(LocalTrs.Read(slot.Target), slot.CurrentEffective, slot.HelperChannels).Write(slot.Target);
            }
        }
        public bool SiriWritten;
        public bool HipCacheValid;
        public Quaternion HipCacheThighRot, HipCacheRestRot;
        public HcMath.HcHipSiriDeltas HipCacheDeltas;
        public bool HipLogged;
        internal RigDriver.HipBoneDiagnostic SiriDiagnostic, LegDiagnostic;

        public Quaternion BaseHipRot = Quaternion.identity;
        public Quaternion BaseAnkleRot = Quaternion.identity;
        public Quaternion BaseThighD1Rot = Quaternion.identity;
        public Quaternion BaseThighD2Rot = Quaternion.identity;
        public Quaternion BaseThighD3Rot = Quaternion.identity;
        public Quaternion BaseLegD2Rot = Quaternion.identity;
        public Quaternion BaseLegD3Rot = Quaternion.identity;
        public Quaternion BaseKneeFRot = Quaternion.identity;
        public Quaternion BaseKneeBRot = Quaternion.identity;
        public Vector3 BaseKneeFPos, BaseKneeBPos;
        public Vector3 BaseThighD1Pos;
        public Vector3 BaseThighD1Scale = Vector3.one;

        public bool Complete;
        public bool Logged;
        public bool ScanLogged;
        public string Missing = "";
        public Transform MeshRoot;
        public HcRig Rig = new HcRig();
        public HcSkin Skin = new HcSkin();
        public HcHipLegSkin HipLegSkin = new HcHipLegSkin();

        public void Capture()
        {
            if (Hip != null) BaseHipRot = Hip.localRotation;
            if (Ankle != null) BaseAnkleRot = Ankle.localRotation;
            if (ThighD1 != null)
            {
                BaseThighD1Rot = ThighD1.localRotation;
                BaseThighD1Pos = ThighD1.localPosition;
                BaseThighD1Scale = ThighD1.localScale;
            }
            if (ThighD2 != null) BaseThighD2Rot = ThighD2.localRotation;
            if (ThighD3 != null) BaseThighD3Rot = ThighD3.localRotation;
            if (LegD2 != null) BaseLegD2Rot = LegD2.localRotation;
            if (LegD3 != null) BaseLegD3Rot = LegD3.localRotation;
            CaptureKneeHelpers();
        }

        public void CaptureKneeHelpers()
        {
            if (KneeF != null)
            {
                BaseKneeFRot = KneeF.localRotation;
                BaseKneeFPos = KneeF.localPosition;
            }
            if (KneeB != null)
            {
                BaseKneeBRot = KneeB.localRotation;
                BaseKneeBPos = KneeB.localPosition;
            }
        }

        public bool Alive
        {
            get { return Hip != null || Knee != null || Ankle != null; }
        }
    }

    internal class ArmSideMap
    {
        public string Side = "?";
        public string RootName = "?";
        public Transform MeshRoot;
        public Transform Shoulder, Shoulder2D;
        public Transform Arm00, Elbow, Hand;
        public Transform ArmD1, ArmD2, ArmD3;
        public Transform ArmS1, ArmS2, ArmS3;
        public Transform ElboF, ElboB, ForearmS1;
        public Transform ForearmD2, ForearmS2;
        public Transform WristD, WristS, HandD, HandS;

        public Quaternion BaseArmD1Rot = Quaternion.identity;
        public Quaternion BaseArmD2Rot = Quaternion.identity;
        public Quaternion BaseArmD3Rot = Quaternion.identity;
        public Quaternion BaseHandDRot = Quaternion.identity;
        public Quaternion BaseElboFRot = Quaternion.identity;
        public Quaternion BaseElboBRot = Quaternion.identity;
        public Vector3 BaseElboFPos, BaseElboBPos;

        internal ShapeRoot Shapes;
        internal ShapeBone ShoulderSlot, ForearmSlot, WristSlot;
        public bool Shoulder2DWritten;

        // One neutral reference per character side. Both consumers keep
        // their own revision, so evaluation order cannot hide a scale change.
        private Transform _skinLeaf;
        private LocalTrs _skinRest;
        private int _sourceRevision, _bindingRevision, _reload;
        private bool _hasBinding;
        private Vector3 _anchor;
        private Matrix4x4 _shoulderBinding;
        private string _leafName;

        internal bool ReadShoulderBinding(Transform parent, ref int seen, out Matrix4x4 matrix)
        {
            LocalTrs shoulder;
            int source;
            bool valid = TryGetShoulderRest(true, out shoulder, out source) && Shoulder2D.parent == parent;
            bool refresh = _bindingRevision == 0 || valid != _hasBinding;
            if (valid)
            {
                Transform leaf = _skinLeaf;
                if (leaf == null || leaf.parent != Shoulder2D)
                {
                    if (_leafName == null) _leafName = "cf_s_shoulder02_" + Side;
                    leaf = Shoulder2D.Find(_leafName);
                }
                bool replaced = !ReferenceEquals(leaf, _skinLeaf) || _reload != Shapes.ReloadGeneration;
                refresh |= replaced || _sourceRevision != source || (_anchor - shoulder.P).sqrMagnitude > 1e-10f;
                if (leaf != null)
                {
                    Vector3 scale = leaf.localScale;
                    if (replaced || !_hasBinding) _skinRest = LocalTrs.Read(leaf);
                    else if ((scale - _skinRest.S).sqrMagnitude > 1e-10f && LocalTrs.IsFinite(scale)
                        && (Shapes.Editor.ArmChannels(leaf, TrsChannels.None) & TrsChannels.S) == 0
                        && AbmxShapeAdapter.CanSampleShoulderScale(Shapes, leaf))
                    {
                        _skinRest.S = scale;
                        refresh = true;
                    }
                }
                if (refresh)
                {
                    _skinLeaf = leaf;
                    _reload = Shapes.ReloadGeneration;
                    _anchor = shoulder.P;
                    _sourceRevision = source;
                    _shoulderBinding = HcMath.Trs(shoulder.P, shoulder.R, shoulder.S);
                    if (leaf != null)
                        _shoulderBinding *= HcMath.Trs(_skinRest.P, _skinRest.R, _skinRest.S);
                }
            }
            else if (refresh)
            {
                _skinLeaf = null;
                _shoulderBinding = Matrix4x4.identity;
            }
            if (refresh) { _hasBinding = valid; _bindingRevision++; }
            matrix = _shoulderBinding;
            if (seen == _bindingRevision) return false;
            seen = _bindingRevision;
            return true;
        }

        internal Quaternion ShoulderReferenceRotation(Matrix4x4 matrix)
        {
            Quaternion polar = HcMath.PolarRotation(matrix);
            if (Shapes == null) return polar;
            ShapeSlot slot = Shapes.Slots[(int)ShoulderSlot];
            // Shoulder2InShoulder uses the static base, before KKPE overrides.
            return (slot.AbmxChannels & TrsChannels.R) == 0 ? polar
                : slot.ReferenceRotation(polar, slot.StaticEffective.R);
        }

        internal bool TryGetShoulderRest(bool staticOnly, out LocalTrs rest, out int revision)
        {
            rest = default(LocalTrs);
            revision = 0;
            if (Shapes == null || !Shapes.Has(ShoulderSlot, Shoulder2D, TrsChannels.None)
                || Arm00 == null || Arm00.parent != Shoulder2D.parent) return false;
            ShapeSlot slot = Shapes.Slots[(int)ShoulderSlot];
            if (Shoulder2D.parent != slot.OriginalParent) return false;
            rest = staticOnly ? slot.StaticEffective : slot.CurrentEffective;
            // The native neutral pose follows arm width. Keep this anchor for
            // bind and release. Live shoulder keys already specify a position.
            if (staticOnly || !HasShoulderPositionKey(slot))
                rest.P = Arm00.localPosition + (rest.P - slot.Shape.P);
            revision = slot.ShapeRevision;
            return true;
        }

        private static bool HasShoulderPositionKey(ShapeSlot slot)
        {
            return (slot.EditorChannels & TrsChannels.Position) != 0
                || (slot.Animation != null && (slot.Animation.Channels & TrsChannels.Position) != 0);
        }

        // During forward reach a shortened upper-arm anchor drags the lower
        // shoulder into the rib cage. Recover only the lost lateral spacing,
        // independently of the shoulder's own ABMX offset. Rotation about the
        // humerus leaves its direction unchanged. Never bake this into a bind.
        internal float ShoulderReachOffset(Vector3 arm, Vector3 shoulder, Quaternion armRotation,
            out bool keyed, out float surfaceGain)
        {
            ShapeSlot slot = Shapes.Slots[(int)ShoulderSlot];
            keyed = HasShoulderPositionKey(slot);
            surfaceGain = 1f;
            if (!keyed) return ReachOffset(slot.Shape.P.x, arm.x, shoulder.x, armRotation);

            // An animation input can already be included in the dynamic layer.
            // Without a separate unkeyed reference retain EC's suppression.
            surfaceGain = 0f;
            if ((slot.EditorChannels & TrsChannels.Position) == TrsChannels.Position
                && (slot.Animation == null || (slot.Animation.Channels & TrsChannels.Position) == 0))
            {
                // Compare in the parent frame before applying the common pivot.
                // Compute the no-key reference only. Never write it to the bone.
                Vector3 reference = arm + (slot.BeforeEditor.P - slot.Shape.P);
                reference.x += ReachOffset(slot.Shape.P.x, arm.x, reference.x, armRotation);
                // The measured low-reach skin change is about 2.15 mm. Fade
                // over this local distance, independently of frame history.
                const float span = 0.0022f;
                float distanceSq = (shoulder - reference).sqrMagnitude;
                if (distanceSq < span * span)
                    surfaceGain = 1f - HcMath.Smooth01(Mathf.Sqrt(distanceSq) / span);
            }
            return 0f;
        }

        private float ReachOffset(float shapeX, float armX, float shoulderX, Quaternion armRotation)
        {
            float sign = Side == "L" ? -1f : 1f;
            float width = sign * shapeX;
            // A shortened arm anchor and a separately edited shoulder are
            // independent inputs. An inward edit must not create a new gap,
            // and any outward edit already supplies part of the support.
            float anchor = sign * armX;
            float gap = width - anchor;
            if (width <= 0f || gap <= 0f) return 0f;
            float reach = Mathf.Abs(2f * (armRotation.x * armRotation.z - armRotation.w * armRotation.y));
            float budget = Mathf.Min(gap * 0.60f, width * 0.075f)
                * HcMath.Smooth01((reach - 0.08f) / 0.72f);
            float supplied = Mathf.Max(0f, sign * shoulderX - anchor);
            return sign * Mathf.Max(0f, budget - supplied);
        }

        public Quaternion RestArm00Rot = Quaternion.identity;
        public bool RestArm00FromBind;
        public bool ShoulderLogged;

        // Idempotent Auto-Clavicle + 2-bone Hand-Pinning IK state (tracks exact base & written
        // rotations so static FK/paused Studio frames never accumulate rotation across LateUpdate).
        public bool ClavApplied;
        public bool ClavIkApplied;
        public Quaternion ClavDeltaApplied = Quaternion.identity;
        public Quaternion ClavBaseShRot = Quaternion.identity;
        public Quaternion ClavBaseArmRot = Quaternion.identity;
        public Quaternion ClavBaseElbRot = Quaternion.identity;
        public Quaternion ClavBaseHandRot = Quaternion.identity;
        public Quaternion ClavLastShWritten = Quaternion.identity;
        public Quaternion ClavLastArmWritten = Quaternion.identity;
        public Quaternion ClavLastElbWritten = Quaternion.identity;
        public Quaternion ClavLastHandWritten = Quaternion.identity;

        // Cached Studio FullBodyBipedIK reflection handles (zero per-frame alloc)
        public int NextFbbikSearchFrame;
        public Behaviour FbbikComp;
        public object FbbikEff;
        public object FbbikBend;

        public bool ShCacheValid, ShCachePositionKey;
        public int ShCacheAxBindVer = -1;
        internal int ShCacheRevision;
        public Quaternion ShCacheArmRot, ShCacheRestRot, ShCacheBaseRot, ShCacheOutRot;
        public Vector3 ShCacheArmPos, ShCacheBasePos, ShCacheOutPos;
        public HcShoulderDeltas ShCacheDeltas;
        public HcAxillaDeltas ShCacheAxDeltas;

        public bool Complete;
        public bool Logged;
        public bool ScanLogged;
        public string Missing = "";
        public HcArmRig Rig = new HcArmRig();
        public HcArmSkin Skin = new HcArmSkin();
        public HcAxillaRig AxillaRig = new HcAxillaRig();
        public HcAxillaSkin AxillaSkin = new HcAxillaSkin();

        public void Capture()
        {
            if (ArmD1 != null) BaseArmD1Rot = ArmD1.localRotation;
            if (ArmD2 != null) BaseArmD2Rot = ArmD2.localRotation;
            if (ArmD3 != null) BaseArmD3Rot = ArmD3.localRotation;
            if (HandD != null) BaseHandDRot = HandD.localRotation;
            CaptureElbowHelpers();
            ShCacheValid = false;
        }

        public void CaptureElbowHelpers()
        {
            if (ElboF != null)
            {
                Vector3 p = ElboF.localPosition;
                Quaternion r = ElboF.localRotation;
                bool sane = Mathf.Abs(p.x) < 0.08f && Mathf.Abs(p.y) < 0.08f && Mathf.Abs(p.z - KneeReference.BaseElboFZ) < 0.08f
                    && Quaternion.Angle(r, Quaternion.identity) < 2.0f;
                BaseElboFPos = sane ? p : new Vector3(0f, 0f, KneeReference.BaseElboFZ);
                BaseElboFRot = sane ? r : Quaternion.identity;
            }
            if (ElboB != null)
            {
                Vector3 p = ElboB.localPosition;
                Quaternion r = ElboB.localRotation;
                bool sane = Mathf.Abs(p.x) < 0.08f && Mathf.Abs(p.y) < 0.08f && Mathf.Abs(p.z - KneeReference.BaseElboBZ) < 0.08f
                    && Quaternion.Angle(r, Quaternion.identity) < 2.0f;
                BaseElboBPos = sane ? p : new Vector3(0f, 0f, KneeReference.BaseElboBZ);
                BaseElboBRot = sane ? r : Quaternion.identity;
            }
        }
    }

    internal class TorsoMap
    {
        public Transform Spine1J, Spine2J, Spine3J;
        public Transform WaistS1, SpineS1, SpineS2;

        internal ShapeRoot Shapes;

        public bool CacheValid;
        public Quaternion CacheQ1, CacheQ2, CacheQ3;
        public HcMath.HcWaistSpineDeltas CacheDeltas;
        public bool Logged;

        public bool Resolved
        {
            get { return (Spine1J != null || Spine2J != null) && (WaistS1 != null || SpineS1 != null || SpineS2 != null); }
        }

    }

    internal class BoneMap
    {
        public SideMap L = new SideMap();
        public SideMap R = new SideMap();
        public ArmSideMap ArmL = new ArmSideMap();
        public ArmSideMap ArmR = new ArmSideMap();
        public TorsoMap Torso = new TorsoMap();
        public GarmentAntiClip AntiClip = new GarmentAntiClip();
        public HipJcmPsd HipJcm = new HipJcmPsd();
        public bool Resolved;
        public RigRegions ActiveRegions;
        internal ShapeRoot Shapes;
        internal CharacterProfile Profile;
        internal RigRegions MissingSeeds;
        internal int KneeSharedFailFrame = -1;
        internal int ArmSharedFailFrame = -1;
        internal RigDriver.CommitDiagnostic LastCommit;
        internal RigDriver.ExpressionDiagnostic LastExpression;
        internal RigDriver.FrameState Frame;
        public Transform MeshRoot;
        public ChaControl Chara;

        // Recheck an unknown body after loading or replacing a mesh. Do not
        // allocate bone/weight arrays on every animation pass.
        private SkinnedMeshRenderer _checkedBody;
        private Mesh _checkedMesh;
        private bool _bodyReady;
        private int _retryBody;
        internal bool BodyBindingReady()
        {
            if (Chara == null || Chara.sex != 0) return true;
            SkinnedMeshRenderer body = Chara.rendBody as SkinnedMeshRenderer;
            Mesh mesh = body == null ? null : body.sharedMesh;
            if (mesh == null || !mesh.isReadable) return false;
            if (body == _checkedBody && mesh == _checkedMesh &&
                (_bodyReady ? ActiveRegions != RigRegions.None : Time.frameCount < _retryBody))
                return _bodyReady;

            HcSkin.MeshRecord rec;
            Transform[] bones;
            // Two males in a saved scene can already share the bundle mesh
            // before either passes the first ownership check.
            bool prepared = HcSkin.PrepareBodyMesh(body);
            mesh = body.sharedMesh;
            _checkedBody = body;
            _checkedMesh = mesh;
            _retryBody = Time.frameCount + 15;
            _bodyReady = prepared && mesh != null && HcSkin.TryReadBinding(body, out rec, out bones)
                && HcSkin.TryBoundPrefix(body, mesh, rec == null ? mesh.bindposes : rec.CurrentBindposes, ref bones);
            return _bodyReady;
        }

        public string GetDisplayName()
        {
            if (Chara != null)
            {
                if (Chara.fileParam != null && !string.IsNullOrEmpty(Chara.fileParam.fullname))
                    return Chara.fileParam.fullname;
                return Chara.gameObject.name;
            }
            return MeshRoot != null ? MeshRoot.root.name : "角色";
        }

        private static readonly ExpressionBone.BoneName[] KeyFkBones =
        {
            ExpressionBone.BoneName.cf_j_thigh00_L, ExpressionBone.BoneName.cf_j_thigh00_R,
            ExpressionBone.BoneName.cf_j_leg01_L, ExpressionBone.BoneName.cf_j_leg01_R,
            ExpressionBone.BoneName.cf_j_leg03_L, ExpressionBone.BoneName.cf_j_leg03_R,
            ExpressionBone.BoneName.cf_j_arm00_L, ExpressionBone.BoneName.cf_j_arm00_R,
            ExpressionBone.BoneName.cf_j_forearm01_L, ExpressionBone.BoneName.cf_j_forearm01_R,
            ExpressionBone.BoneName.cf_j_hand_L, ExpressionBone.BoneName.cf_j_hand_R,
            ExpressionBone.BoneName.cf_j_waist02, ExpressionBone.BoneName.cf_j_spine03
        };

        private Dictionary<int, Transform> _sourceBones;
        private Transform _expressionRoot;
        private Transform _meshRootParent;
        private GameObject _chaBodyBone;
        private readonly Transform[] _keyFk = new Transform[KeyFkBones.Length];

        private static Transform ReadFk(Dictionary<int, Transform> bones, ExpressionBone.BoneName key)
        {
            Transform bone;
            return bones.TryGetValue((int)key, out bone) && bone != null ? bone : null;
        }

        internal bool MatchesSkeleton(ExpressionBone eb)
        {
            if (!ReferenceEquals(_sourceBones, eb.dictBone)
                || !ReferenceEquals(_expressionRoot, eb.trfBoneRoot)
                || MeshRoot == null || !ReferenceEquals(_meshRootParent, MeshRoot.parent))
                return false;
            for (int i = 0; i < KeyFkBones.Length; i++)
                if (!ReferenceEquals(_keyFk[i], ReadFk(eb.dictBone, KeyFkBones[i]))) return false;
            return (L.Hip == null || L.Hip.IsChildOf(MeshRoot))
                && (R.Hip == null || R.Hip.IsChildOf(MeshRoot));
        }

        internal bool MatchesChaControl(ChaControl cha)
        {
            if (cha == null || !ReferenceEquals(Chara, cha)
                || !ReferenceEquals(_chaBodyBone, cha.objBodyBone)
                || MeshRoot == null || !ReferenceEquals(_meshRootParent, MeshRoot.parent))
                return false;
            return (L.Hip == null || L.Hip.IsChildOf(MeshRoot))
                && (R.Hip == null || R.Hip.IsChildOf(MeshRoot));
        }

        public static BoneMap Resolve(ExpressionBone eb)
        {
            if (eb == null || eb.dictBone == null) return new BoneMap();
            ChaControl cha = eb.GetComponentInParent<ChaControl>();
            return ResolveCore(eb.dictBone, eb.trfBoneRoot, cha);
        }

        public static BoneMap ResolveFromChaControl(ChaControl cha)
        {
            if (cha == null || cha.objBodyBone == null) return new BoneMap();
            return ResolveCore(null, cha.objBodyBone.transform, cha);
        }

        private static BoneMap ResolveCore(Dictionary<int, Transform> dict, Transform boneRoot, ChaControl cha)
        {
            BoneMap m = new BoneMap();
            if (dict == null && boneRoot == null) return m;

            Transform hipL = FindDictOrChild(dict, boneRoot, "cf_j_thigh00_L");
            Transform kneeL = FindDictOrChild(dict, boneRoot, "cf_j_leg01_L");
            Transform ankleL = FindDictOrChild(dict, boneRoot, "cf_j_leg03_L");
            Transform hipR = FindDictOrChild(dict, boneRoot, "cf_j_thigh00_R");
            Transform kneeR = FindDictOrChild(dict, boneRoot, "cf_j_leg01_R");
            Transform ankleR = FindDictOrChild(dict, boneRoot, "cf_j_leg03_R");

            m.L = Build("L", hipL, kneeL, ankleL);
            m.R = Build("R", hipR, kneeR, ankleR);
            m.Resolved = m.L.Hip != null || m.R.Hip != null;

            Transform meshRoot = FindMeshRoot(hipL != null ? hipL : hipR);
            m.MeshRoot = meshRoot;
            m.Chara = cha;
            if (m.Chara == null && meshRoot != null) m.Chara = meshRoot.GetComponentInParent<ChaControl>();
            m._sourceBones = dict;
            m._expressionRoot = boneRoot;
            m._chaBodyBone = m.Chara != null ? m.Chara.objBodyBone : null;
            m._meshRootParent = meshRoot != null ? meshRoot.parent : null;
            if (dict != null)
            {
                for (int i = 0; i < KeyFkBones.Length; i++)
                    m._keyFk[i] = ReadFk(dict, KeyFkBones[i]);
            }
            m.L.MeshRoot = meshRoot;
            m.R.MeshRoot = meshRoot;

            RootLookup lookup = new RootLookup(meshRoot);
            if (meshRoot != null)
            {
                Transform waistS2 = lookup.Find("cf_s_waist02");
                m.L.WaistS2 = waistS2;
                m.R.WaistS2 = waistS2;
                m.L.SiriD = lookup.Find("cf_d_siri_L");
                m.R.SiriD = lookup.Find("cf_d_siri_R");
                m.L.LegS = lookup.Find("cf_s_leg_L");
                m.R.LegS = lookup.Find("cf_s_leg_R");

                m.Torso = new TorsoMap();
                m.Torso.Spine1J = lookup.FindDictOrChild(dict, "cf_j_spine01");
                m.Torso.Spine2J = lookup.FindDictOrChild(dict, "cf_j_spine02");
                m.Torso.Spine3J = lookup.FindDictOrChild(dict, "cf_j_spine03");
                m.Torso.WaistS1 = lookup.Find("cf_s_waist01");
                m.Torso.SpineS1 = lookup.Find("cf_s_spine01");
                m.Torso.SpineS2 = lookup.Find("cf_s_spine02");
            }

            Transform arm00L = lookup.FindDictOrChild(dict, "cf_j_arm00_L");
            Transform elbowL = lookup.FindDictOrChild(dict, "cf_j_forearm01_L");
            Transform handL = lookup.FindDictOrChild(dict, "cf_j_hand_L");
            Transform arm00R = lookup.FindDictOrChild(dict, "cf_j_arm00_R");
            Transform elbowR = lookup.FindDictOrChild(dict, "cf_j_forearm01_R");
            Transform handR = lookup.FindDictOrChild(dict, "cf_j_hand_R");

            m.ArmL = BuildArm("L", meshRoot, arm00L, elbowL, handL, lookup);
            m.ArmR = BuildArm("R", meshRoot, arm00R, elbowR, handR, lookup);

            if (meshRoot != null && KneeRigPlugin.WillLogRuntime)
                KneeRigPlugin.LogRuntime("[Root] meshRoot=" + meshRoot.name
                    + " smr=" + SkinCandidates.Read(meshRoot).Length);

            m.Shapes = ShapeRegistry.Find(m.Chara);
            m.L.Shapes = m.R.Shapes = m.ArmL.Shapes = m.ArmR.Shapes = m.Torso.Shapes = m.Shapes;
            m.L.LegSlot = ShapeBone.LegL; m.R.LegSlot = ShapeBone.LegR;
            m.L.SiriSlot = ShapeBone.SiriL; m.R.SiriSlot = ShapeBone.SiriR;
            m.ArmL.ShoulderSlot = ShapeBone.ShoulderL; m.ArmR.ShoulderSlot = ShapeBone.ShoulderR;
            m.ArmL.ForearmSlot = ShapeBone.ForearmL; m.ArmR.ForearmSlot = ShapeBone.ForearmR;
            m.ArmL.WristSlot = ShapeBone.WristL; m.ArmR.WristSlot = ShapeBone.WristR;

            LogScan(m.L);
            LogScan(m.R);
            LogArmScan(m.ArmL);
            LogArmScan(m.ArmR);
            return m;
        }

        private static Transform FindDictOrChild(Dictionary<int, Transform> d, Transform root, string name)
        {
            Transform t = d != null ? FindDict(d, name) : null;
            return t != null ? t : FindChild(root, name);
        }

        private static ArmSideMap BuildArm(string side, Transform meshRoot,
            Transform arm00, Transform elbow, Transform hand, RootLookup lookup)
        {
            ArmSideMap s = new ArmSideMap();
            s.Side = side;
            s.MeshRoot = meshRoot;
            s.RootName = RootNameOf(arm00);
            s.Arm00 = arm00;
            s.Elbow = elbow;
            s.Hand = hand;
            if (arm00 != null)
            {
                s.Shoulder = lookup.Find("cf_j_shoulder_" + side);
                if (s.Shoulder == null) s.Shoulder = arm00.parent;
                if (s.Shoulder != null)
                    s.Shoulder2D = FindChild(s.Shoulder, "cf_d_shoulder02_" + side);
                // Prefer the actual twist parent of cf_s_arm01..03 (KK's right arm parents
                // cf_s_arm02_R under cf_dd_arm02_R rather than the unused cf_d_arm02_R sibling).
                s.ArmS1 = FindChild(arm00, "cf_s_arm01_" + side);
                s.ArmS2 = FindChild(arm00, "cf_s_arm02_" + side);
                s.ArmS3 = FindChild(arm00, "cf_s_arm03_" + side);
                s.ArmD1 = (s.ArmS1 != null && s.ArmS1.parent != null && s.ArmS1.parent != arm00)
                    ? s.ArmS1.parent : FindChild(arm00, "cf_d_arm01_" + side);
                s.ArmD2 = (s.ArmS2 != null && s.ArmS2.parent != null && s.ArmS2.parent != arm00)
                    ? s.ArmS2.parent : FindChild(arm00, "cf_d_arm02_" + side);
                s.ArmD3 = (s.ArmS3 != null && s.ArmS3.parent != null && s.ArmS3.parent != arm00)
                    ? s.ArmS3.parent : FindChild(arm00, "cf_d_arm03_" + side);
            }
            if (elbow != null)
            {
                s.ElboF = FindChild(elbow, "cf_s_elbo_" + side);
                s.ForearmS1 = FindChild(elbow, "cf_s_forearm01_" + side);
                s.ElboB = FindChild(elbow, "cf_s_elboback_" + side);
                s.ForearmS2 = FindChild(elbow, "cf_s_forearm02_" + side);
                s.ForearmD2 = (s.ForearmS2 != null && s.ForearmS2.parent != null && s.ForearmS2.parent != elbow)
                    ? s.ForearmS2.parent : FindChild(elbow, "cf_d_forearm02_" + side);
                s.WristD = FindChild(elbow, "cf_d_wrist_" + side);
                if (s.WristD != null)
                {
                    s.WristS = FindChild(s.WristD, "cf_s_wrist_" + side);
                    s.HandD = FindChild(s.WristD, "cf_d_hand_" + side);
                }
            }
            if (hand != null) s.HandS = FindChild(hand, "cf_s_hand_" + side);

            s.Complete = s.Arm00 != null && s.Elbow != null && s.ForearmS1 != null
                && s.ArmD1 != null && s.ArmD2 != null && s.ArmD3 != null;

            List<string> missing = new List<string>();
            if (s.Arm00 == null) missing.Add("cf_j_arm00_" + side);
            if (s.Elbow == null) missing.Add("cf_j_forearm01_" + side);
            if (s.ForearmS1 == null) missing.Add("cf_s_forearm01_" + side);
            if (s.ArmD1 == null) missing.Add("cf_d_arm01_" + side);
            if (s.ArmD2 == null) missing.Add("cf_d_arm02_" + side);
            if (s.ArmD3 == null) missing.Add("cf_d_arm03_" + side);
            s.Missing = missing.Count == 0 ? "-" : string.Join(", ", missing.ToArray());

            ResolveRestArm00FromBody(s, meshRoot, side, arm00);
            s.Capture();
            return s;
        }

        private static void ResolveRestArm00FromBody(ArmSideMap s, Transform meshRoot, string side, Transform arm00)
        {
            if (s == null) return;
            Quaternion qFallback = arm00 != null && Quaternion.Angle(arm00.localRotation, Quaternion.identity) <= 3.5f
                ? arm00.localRotation
                : Quaternion.identity;
            s.RestArm00Rot = qFallback;
            s.RestArm00FromBind = false;
            if (meshRoot == null) return;

            SkinnedMeshRenderer[] smrs = SkinCandidates.Read(meshRoot);
            for (int i = 0; i < smrs.Length; i++)
            {
                SkinnedMeshRenderer smr = smrs[i];
                if (smr == null || !string.Equals(smr.name, "o_body_a", StringComparison.Ordinal)) continue;
                Mesh m = smr.sharedMesh;
                Transform[] bones = smr.bones;
                if (m == null || bones == null) break;
                Matrix4x4[] bp = m.bindposes;
                if (!HcSkin.TryBoundPrefix(smr, m, bp, ref bones)) break;

                int sh2Idx = -1, armIdx = -1;
                string sh2Name = "cf_s_shoulder02_" + side;
                string a1Name = "cf_s_arm01_" + side;
                string a2Name = "cf_s_arm02_" + side;
                string a3Name = "cf_s_arm03_" + side;
                int a1 = -1, a2 = -1, a3 = -1;
                for (int b = 0; b < bones.Length; b++)
                {
                    Transform bt = bones[b];
                    if (bt == null) continue;
                    string bn = bt.name;
                    if (sh2Idx < 0 && bn == sh2Name) sh2Idx = b;
                    else if (a1 < 0 && bn == a1Name) a1 = b;
                    else if (a2 < 0 && bn == a2Name) a2 = b;
                    else if (a3 < 0 && bn == a3Name) a3 = b;
                }
                armIdx = a3 >= 0 ? a3 : (a2 >= 0 ? a2 : a1);
                if (sh2Idx >= 0 && armIdx >= 0)
                {
                    Quaternion q = HcMath.QuatMul(
                        HcMath.PolarRotation(bp[sh2Idx]),
                        HcMath.QuatInv(HcMath.PolarRotation(bp[armIdx])));
                    s.RestArm00Rot = HcMath.QuatNorm(q.x, q.y, q.z, q.w);
                    s.RestArm00FromBind = true;
                }
                break;
            }
        }

        private static void LogArmScan(ArmSideMap s)
        {
            if (s == null || s.ScanLogged || s.Arm00 == null) return;
            s.ScanLogged = true;
            KneeRigPlugin.LogRuntime(string.Format(CultureInfo.InvariantCulture,
                "[ScanArm] {0}: root={1} arm00={2} elbow={3} hand={4} armD={5}/3 faD2={6} wrD={7} faS1={8} elboF={9} elboB={10} complete={11} missing={12}",
                s.Side, s.RootName, Nm(s.Arm00), Nm(s.Elbow), Nm(s.Hand),
                Count(s.ArmD1, s.ArmD2, s.ArmD3), Nm(s.ForearmD2), Nm(s.WristD),
                Nm(s.ForearmS1), Nm(s.ElboF), Nm(s.ElboB), s.Complete, s.Missing));
        }

        /// <summary>
        /// The root that owns the body mesh.
        ///
        /// Taking the nearest ancestor that has any SkinnedMeshRenderer is wrong: the
        /// first one above cf_j_thigh00 can be a head/hair subtree, which is exactly what
        /// happened (31 meshes found, all face and hair, no body). Walk up until the
        /// subtree actually contains a mesh named like a body, and only then return.
        /// </summary>
        private static Transform FindMeshRoot(Transform from)
        {
            if (from == null) return null;

            // Contributed by T佬 (KK_BodyRigEnhance): prefer ChaControl's BodyTop / objBody
            // so accessories named "*body*" mounted under cf_j_hips never cause an early false stop.
            ChaControl cha = from.GetComponentInParent<ChaControl>();
            if (cha != null)
            {
                if (cha.objBody != null && cha.objBody.transform != null)
                {
                    Transform bodyPar = cha.objBody.transform.parent;
                    if (bodyPar != null
                        && (string.Equals(bodyPar.name, "BodyTop", StringComparison.OrdinalIgnoreCase)
                            || from.IsChildOf(bodyPar)))
                        return bodyPar;
                    if (from.IsChildOf(cha.objBody.transform))
                        return cha.objBody.transform;
                }
                Transform bodyTop = cha.transform.Find("BodyTop");
                if (bodyTop != null && from.IsChildOf(bodyTop))
                    return bodyTop;
            }

            Transform cur = from;
            for (int i = 0; i < 20 && cur != null; i++)
            {
                if (string.Equals(cur.name, "BodyTop", StringComparison.OrdinalIgnoreCase))
                    return cur;
                cur = cur.parent;
            }

            Transform t = from;
            int guard = 0;
            while (t != null && guard < 16)
            {
                if (HasBodyMesh(t)) return t;
                t = t.parent;
                guard++;
            }
            return from.root;
        }

        private static bool HasBodyMesh(Transform t)
        {
            SkinnedMeshRenderer[] all = SkinCandidates.Read(t);
            for (int i = 0; i < all.Length; i++)
            {
                if (all[i] == null) continue;
                string n = all[i].name;
                if (n == null) continue;
                if (n.IndexOf("body", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            }
            return false;
        }

        private static SideMap Build(string side, Transform hip, Transform knee, Transform ankle)
        {
            SideMap s = new SideMap();
            s.Side = side;
            s.Hip = hip;
            s.Knee = knee;
            s.Ankle = ankle;
            s.RootName = RootNameOf(hip);

            if (hip != null)
            {
                // The old plugin searched ExpressionBone.dictBone and found none of these
                // helper bones. Search the actual FK subtree instead: the correct copy of
                // cf_d_thigh01-03 lives under cf_j_thigh00, not in dictBone.
                s.ThighD1 = FindChild(hip, "cf_d_thigh01_" + side);
                s.ThighD2 = FindChild(hip, "cf_d_thigh02_" + side);
                s.ThighD3 = FindChild(hip, "cf_d_thigh03_" + side);
            }

            if (knee != null)
            {
                // cf_d_leg02/03 and cf_s_leg01 are direct children of cf_j_leg01.
                s.LegD2 = FindChild(knee, "cf_d_leg02_" + side);
                s.LegD3 = FindChild(knee, "cf_d_leg03_" + side);
                s.CalfS = FindChild(knee, "cf_s_leg01_" + side);
                s.KneeF = FindChild(knee, "cf_d_kneeF_" + side);
            }

            if (s.CalfS != null) s.KneeB = FindChild(s.CalfS, "cf_s_kneeB_" + side);
            if (ankle != null) s.Foot = FindChild(ankle, "cf_j_foot_" + side);
            if (s.ThighD1 != null) s.ThighS1 = FindChild(s.ThighD1, "cf_s_thigh01_" + side);
            if (s.ThighD2 != null) s.ThighS2 = FindChild(s.ThighD2, "cf_s_thigh02_" + side);
            if (s.ThighD3 != null) s.ThighS3 = FindChild(s.ThighD3, "cf_s_thigh03_" + side);
            if (s.LegD2 != null) s.CalfS2 = FindChild(s.LegD2, "cf_s_leg02_" + side);
            if (s.LegD3 != null) s.CalfS3 = FindChild(s.LegD3, "cf_s_leg03_" + side);

            s.Complete = s.ThighD1 != null && s.ThighD2 != null && s.ThighD3 != null
                && s.LegD2 != null && s.LegD3 != null;

            List<string> missing = new List<string>();
            if (s.Hip == null) missing.Add("cf_j_thigh00_" + side);
            if (s.Knee == null) missing.Add("cf_j_leg01_" + side);
            if (s.Ankle == null) missing.Add("cf_j_leg03_" + side);
            if (s.ThighD1 == null) missing.Add("cf_d_thigh01_" + side);
            if (s.ThighD2 == null) missing.Add("cf_d_thigh02_" + side);
            if (s.ThighD3 == null) missing.Add("cf_d_thigh03_" + side);
            if (s.LegD2 == null) missing.Add("cf_d_leg02_" + side);
            if (s.LegD3 == null) missing.Add("cf_d_leg03_" + side);
            s.Missing = missing.Count == 0 ? "-" : string.Join(", ", missing.ToArray());

            s.Capture();
            return s;
        }

                private static Transform FindDict(Dictionary<int, Transform> d, string name)
        {
            foreach (KeyValuePair<int, Transform> kv in d)
            {
                Transform t = kv.Value;
                if (t != null && t.name == name) return t;
            }
            return null;
        }

        // This index exists only while resolving one skeleton. Nested resolutions
        // cannot replace another character's root or retain its transforms.
        private sealed class RootLookup
        {
            private readonly Dictionary<string, Transform> _names;

            internal RootLookup(Transform root)
            {
                if (root == null) return;
                _names = new Dictionary<string, Transform>(256, StringComparer.Ordinal);
                List<Transform> children = new List<Transform>(256);
                root.GetComponentsInChildren<Transform>(true, children);
                for (int i = 0; i < children.Count; i++)
                {
                    Transform child = children[i];
                    if (child == null) continue;
                    string name = child.name;
                    if (!_names.ContainsKey(name)) _names.Add(name, child);
                }
            }

            internal Transform Find(string name)
            {
                Transform result;
                return _names != null && _names.TryGetValue(name, out result) ? result : null;
            }

            internal Transform FindDictOrChild(Dictionary<int, Transform> bones, string name)
            {
                Transform target = bones == null ? null : FindDict(bones, name);
                return target != null ? target : Find(name);
            }
        }

        private static Transform FindChild(Transform parent, string name)
        {
            if (parent == null) return null;
            Transform[] children = parent.GetComponentsInChildren<Transform>(true);
            for (int i = 0; i < children.Length; i++)
            {
                if (children[i] != null && children[i].name == name)
                    return children[i];
            }
            return null;
        }

        private static string RootNameOf(Transform t)
        {
            if (t == null) return "?";
            Transform p = t;
            while (p.parent != null) p = p.parent;
            return p.name;
        }

        private static void LogScan(SideMap s)
        {
            if (s == null || s.ScanLogged || s.Hip == null) return;
            s.ScanLogged = true;
            KneeRigPlugin.LogRuntime(string.Format(CultureInfo.InvariantCulture,
                "[Scan] {0}: root={1} hip={2} knee={3} ankle={4} thighD={5}/3 legD={6}/2 calfS={7} kneeB={8} kneeF={9} skinThigh={10}/3 skinCalf={11}/2 complete={12} missing={13}",
                s.Side, s.RootName, Nm(s.Hip), Nm(s.Knee), Nm(s.Ankle),
                Count(s.ThighD1, s.ThighD2, s.ThighD3), Count(s.LegD2, s.LegD3),
                Nm(s.CalfS), Nm(s.KneeB), Nm(s.KneeF),
                Count(s.ThighS1, s.ThighS2, s.ThighS3), Count(s.CalfS2, s.CalfS3),
                s.Complete, s.Missing));
        }

        private static string Nm(Transform t)
        {
            return t != null ? t.name : "-";
        }

        private static int Count(params Transform[] ts)
        {
            int n = 0;
            for (int i = 0; i < ts.Length; i++)
                if (ts[i] != null) n++;
            return n;
        }
    }
}
