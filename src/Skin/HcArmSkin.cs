using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using UnityEngine;

namespace KK_KneeRig
{
    /// <summary>
    /// Stage C pure-bone arm/elbow/sleeve/glove skin layer sharing
    /// `HcSkin.MeshRecord` ("1 working copy per mesh x N regions").
    /// Leaves `o_body_a` and bodysuit meshes completely compatible with active
    /// `KneeL` and `KneeR` edits: `ElbowL` / `ElbowR` acquire dedicated front, back and optional tip
    /// slots, blend ONLY arm ring vertices in `WorkingWeights`, and release cleanly
    /// when `EnableArms` is toggled off without disrupting knees.
    /// </summary>
    internal class HcArmSkin
    {
        internal readonly ElbowPsd Pose = new ElbowPsd();

        private sealed class BodyArmRef
        {
            public SkinnedMeshRenderer Smr;
            public Transform[] Bones;
            public int FTIdx;
            public int BTIdx;
            public bool Left;
            public Vector3[] Pts;
            public int[] VertexToPoint;
            public List<int>[] Neighbors;
            public readonly int[] Indices = new int[12];
            public readonly float[] Weights = new float[12];
            public int[] R1Idx;
            public float[] R1Wt;
        }

        private readonly List<HcSkin.Edit> _edits = new List<HcSkin.Edit>();
        private bool _logged;
        private int _loggedSig;
        private int _lastBuildFrame = -999;
        private int _builtBindVersion = -1;
        private int _lastSmrCount = -1;
        private int _lastSmrSig;
        private bool? _referenceLeft;
        // Options belong to the same binding as the reference direction.
        private bool _builtTransfer, _builtManyBones;
        private static bool TransferEnabled
        {
            get { return KneeRigPlugin.SockTransferFromBody != null && KneeRigPlugin.SockTransferFromBody.Value; }
        }
        private static bool ManyBonesEnabled
        {
            get { return KneeRigPlugin.HcSupportManyBones == null || KneeRigPlugin.HcSupportManyBones.Value; }
        }

        private bool SameBindingOptions(bool transfer, bool manyBones)
        {
            return _builtTransfer == transfer && _builtManyBones == manyBones;
        }
        private int _lastScanFrame = -999;
        private readonly List<SkinnedMeshRenderer> _transientSkips = new List<SkinnedMeshRenderer>();

        internal int EditedMeshes { get { return _edits.Count; } }
        internal int PatchedVerts { get; private set; }
        internal bool HasBuilt { get; private set; }

        private const int FailNone = 0;
        private const int FailUnreadable = 1;
        private const int FailNoBones = 2;
        private const int FailNoArmBone = 3;
        private const int FailNoRigBone = 4;
        private const int FailShared = 5;
        private const int FailNoData = 6;
        private const int FailNoVert = 7;
        private const int FailNoArmWeight = 8;

        private readonly int[] _armSrcIdx = new int[4];
        private readonly float[] _armSrcWt = new float[4];

        internal bool Ensure(ArmSideMap s, HcArmRig rig, Transform root)
        {
            if (s == null || rig == null || !rig.Built || root == null) return false;

            if (NeedsRebuild(rig))
            {
                ResetMeshes();
                HasBuilt = false;
                _lastBuildFrame = -999;
            }
            int ignored;
            if (EditsValid(root, out ignored)) return true;

            if (HcSkin.ShouldThrottleBuild(HasBuilt, _edits.Count, _lastBuildFrame))
                return false;

            _lastBuildFrame = Time.frameCount;
            Build(s, rig, root);
            return _edits.Count > 0;
        }

        internal bool ForceBuild(ArmSideMap s, HcArmRig rig, Transform root)
        {
            if (s == null || rig == null || !rig.Built || root == null) return false;
            _lastBuildFrame = Time.frameCount;
            Build(s, rig, root);
            return _edits.Count > 0;
        }

        internal bool NeedsRebuild(HcArmRig rig)
        {
            if (!HasBuilt || rig == null) return false;
            if (_builtBindVersion != rig.BindVersion) return true;
            for (int i = 0; i < _edits.Count; i++)
            {
                HcSkin.Edit e = _edits[i];
                if (e.FTBone != rig.ElboF || e.BTBone != rig.ElboB || (e.TipIdx >= 0 && e.TipBone != rig.ElboTip)
                    || (e.RidgeIdx >= 0 && e.RidgeBone != rig.ForearmRidge)
                    || (e.UpperArm != null && (e.UpperArm.Mid != rig.UpperMid || e.UpperArm.End != rig.UpperEnd))
                    || (e.UpperSlopeIdx >= 0 && e.UpperSlopeBone != rig.ElboUpper)) return true;
            }
            return false;
        }

        internal bool EditsValid(Transform root, out int observed)
        {
            return HcSkin.CheckEditsValid(HasBuilt, _edits, _lastSmrCount, ref _lastScanFrame,
                _lastSmrSig, _transientSkips, root, out observed);
        }

        internal static bool PairValid(ArmSideMap left, ArmSideMap right)
        {
            HcArmSkin a = left.Skin, b = right.Skin;
            int observed;
            if (!a.EditsValid(left.MeshRoot, out observed))
                return observed != a._lastSmrSig && KeepPair(left, right, observed);
            if (!b.EditsValid(right.MeshRoot, out observed))
                return observed != b._lastSmrSig && KeepPair(left, right, observed);
            return true;
        }

        // Only entered after both rig versions and helper identities passed.
        // Recheck the current inventory once for both sides, including hidden
        // garments. No persistent renderer snapshots or cached body references.
        private static bool KeepPair(ArmSideMap left, ArmSideMap right, int observed)
        {
            HcArmSkin a = left.Skin, b = right.Skin;
            Transform root = left.MeshRoot;
            if (root == null || root != right.MeshRoot || !a.HasBuilt || !b.HasBuilt ||
                a._edits.Count == 0 || a._edits.Count != b._edits.Count) return false;
            bool transfer = TransferEnabled, manyBones = ManyBonesEnabled;
            if (!a.SameBindingOptions(transfer, manyBones) || !b.SameBindingOptions(transfer, manyBones))
                return false;
            SkinnedMeshRenderer[] all = root.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            if (MeshSource.ComputeSmrSig(all) != observed) return false;
            HcSkin.ObserveRenderers(all);
            HcSkin.InvalidateBindings();
            if (!HcSkin.ValidateEdits(a._edits, true) || !HcSkin.ValidateEdits(b._edits, true)
                || HcSkin.HasReadyTransientSkip(a._transientSkips)
                || HcSkin.HasReadyTransientSkip(b._transientSkips)) return false;

            int owned = 0, bodies = 0;
            for (int i = 0; i < all.Length; i++)
            {
                SkinnedMeshRenderer smr = all[i];
                if (smr == null) return false;
                bool body = smr.name == "o_body_a";
                if (body) bodies++;
                if (a.ContainsRenderer(smr))
                {
                    if (!b.ContainsRenderer(smr)) return false;
                    owned++;
                    continue;
                }
                if (HcSkin.IsBodyLikeMesh(smr.name) || b.ContainsRenderer(smr)) return false;
                HcSkin.MeshRecord rec;
                Transform[] bones;
                Mesh mesh = smr.sharedMesh;
                if (mesh == null || !mesh.isReadable || !HcSkin.TryReadBinding(smr, out rec, out bones))
                {
                    // A new or changed shared garment may need its own clone.
                    if (!a._transientSkips.Contains(smr) || !b._transientSkips.Contains(smr)) return false;
                    if (mesh != null && mesh.isReadable && (CanCloneSharedArmGarment(smr, mesh, left, manyBones)
                        || CanCloneSharedArmGarment(smr, mesh, right, manyBones))) return false;
                    continue;
                }
                if (rec != null) bones = rec.StockBones;
                if (bones == null || bones.Length == 0) return false;
                BoneWeight[] weights = rec != null ? rec.StockWeights : null;
                if (PotentialSleeve(left, bones, mesh, rec, ref weights) ||
                    PotentialSleeve(right, bones, mesh, rec, ref weights)) return false;
            }
            if (bodies != 1 || owned != a._edits.Count) return false;
            // Both sides own the same renderer set. Check revisions on each
            // side but only read live rows once per mesh, after cheaper gates.
            for (int i = 0; i < owned; i++)
            {
                HcSkin.Edit l = a._edits[i], r = b._edits[i];
                if (l.BoundRevision != l.Record.ExternalRevision || r.BoundRevision != r.Record.ExternalRevision
                    || !HcSkin.MatchesWorkingRows(l.Record)) return false;
            }
            a._lastSmrSig = b._lastSmrSig = observed;
            a._lastSmrCount = b._lastSmrCount = all.Length;
            return true;
        }

        private bool ContainsRenderer(SkinnedMeshRenderer smr)
        {
            for (int i = 0; i < _edits.Count; i++)
                if (_edits[i].Smr == smr) return true;
            return false;
        }

        // No-data is inconclusive during revalidation. Binding reports the
        // same result as an unavailable input; neither path guesses a sleeve.
        private static int ArmInput(Mesh mesh, bool body, ref BoneWeight[] weights,
            int a3, int a2, int a1, int f1, int front, int back)
        {
            if (a3 < 0 && a2 < 0 && a1 < 0 && f1 < 0) return FailNoArmBone;
            if (weights == null) weights = mesh.boneWeights;
            if (weights == null || weights.Length == 0 || weights.Length != mesh.vertexCount) return FailNoData;
            if (!body && !HasArmWeight(weights, a3, a2, a1, f1, front, back)) return FailNoArmWeight;
            return FailNone;
        }

        private static bool InSleeveWindow(Vector3 p, float ratio, bool transfer, BoneWeight row,
            int a1, int a2, int a3, int front, int back, int f1, int f2)
        {
            if (Mathf.Sqrt(p.y * p.y + p.z * p.z) * ratio > SleeveRadius) return false;
            return !transfer || !(SleeveWeight(row, a1, a2, a3, front, back, f1, f2) < 0.05f);
        }

        private static bool PotentialSleeve(ArmSideMap side, Transform[] bones, Mesh mesh, HcSkin.MeshRecord rec, ref BoneWeight[] weights)
        {
            int a3, a2, a1, shoulder, f1, f2, front, back, wrist, handD, hand;
            ResolveArmKeyBones(bones, bones.Length, side, out a3, out a2, out a1, out shoulder,
                out f1, out f2, out front, out back, out wrist, out handD, out hand);
            int result = ArmInput(mesh, false, ref weights, a3, a2, a1, f1, front, back);
            if (result != FailNone) return result == FailNoData;
            // Some torso layers use upper-arm bones but have no vertices in
            // the elbow window. Without a forearm basis, defer to the full build.
            if (f1 < 0) return true;
            Matrix4x4[] poses = rec != null ? rec.CurrentBindposes : mesh.bindposes;
            Vector3[] vertices = MeshSource.GetOrigVertices(mesh);
            if (poses == null || f1 >= poses.Length || vertices == null || vertices.Length != weights.Length)
                return true;
            Vector3 neg;
            Matrix4x4 frame = ElbowFrame(poses[f1], HcMath.Inverse(poses[f1]).MultiplyPoint3x4(Vector3.zero), out neg);
            float ratio = HcArmMath.NormArmLen / ElbowLength(side.Rig);
            bool transfer = side.Skin._builtTransfer && side.Skin._referenceLeft.HasValue;
            bool left = transfer ? side.Skin._referenceLeft.Value
                : (Mathf.Abs(neg.x) > 1e-4f ? neg.x <= 0f : side.Side == "L");
            for (int i = 0; i < vertices.Length; i++)
            {
                Vector3 p = frame.MultiplyPoint3x4(vertices[i]);
                float axial = (left ? p.x : -p.x) * ratio;
                if (axial < HcArmMath.ElbCleanLo || axial > HcArmMath.ElbCleanHi) continue;
                if (InSleeveWindow(p, ratio, transfer, weights[i], a1, a2, a3, front, back, f1, f2))
                    return true;
            }
            return false;
        }

        private static float SleeveWeight(BoneWeight origW, int arm1Idx, int arm2Idx, int arm3Idx,
            int efOrigIdx, int ebOrigIdx, int fa1Idx, int fa2Idx)
        {
            return (arm1Idx >= 0 ? HcSkin.SlotWeight(origW, arm1Idx) : 0f)
                + (arm2Idx >= 0 ? HcSkin.SlotWeight(origW, arm2Idx) : 0f)
                + (arm3Idx >= 0 ? HcSkin.SlotWeight(origW, arm3Idx) : 0f)
                + (efOrigIdx >= 0 ? HcSkin.SlotWeight(origW, efOrigIdx) : 0f)
                + (ebOrigIdx >= 0 ? HcSkin.SlotWeight(origW, ebOrigIdx) : 0f)
                + (fa1Idx >= 0 ? HcSkin.SlotWeight(origW, fa1Idx) : 0f)
                + (fa2Idx >= 0 ? HcSkin.SlotWeight(origW, fa2Idx) : 0f);
        }

        private const float SleeveRadius = 0.130f;

        private static Matrix4x4 ElbowFrame(Matrix4x4 bind, Vector3 origin, out Vector3 neg)
        {
            Quaternion q = HcMath.MatrixRotation(bind);
            neg = q * origin;
            return HcMath.Trs(-neg, q, Vector3.one);
        }

        private static float ElbowLength(HcArmRig rig)
        {
            float length = rig.ElbowInArmPos.magnitude;
            return length >= 0.05f ? length : HcArmMath.NormArmLen;
        }

        private static bool HasArmWeight(BoneWeight[] bw, int arm3Idx, int arm2Idx,
            int arm1Idx, int fa1Idx, int efOrigIdx, int ebOrigIdx)
        {
            for (int v = 0; v < bw.Length; v++)
            {
                BoneWeight wv = bw[v];
                float w = (arm3Idx >= 0 ? HcSkin.SlotWeight(wv, arm3Idx) : 0f)
                    + (arm2Idx >= 0 ? HcSkin.SlotWeight(wv, arm2Idx) : 0f)
                    + (arm1Idx >= 0 ? HcSkin.SlotWeight(wv, arm1Idx) : 0f)
                    + (fa1Idx >= 0 ? HcSkin.SlotWeight(wv, fa1Idx) : 0f)
                    + (efOrigIdx >= 0 ? HcSkin.SlotWeight(wv, efOrigIdx) : 0f)
                    + (ebOrigIdx >= 0 ? HcSkin.SlotWeight(wv, ebOrigIdx) : 0f);
                if (w >= 0.05f) return true;
            }
            return false;
        }

        private void Build(ArmSideMap s, HcArmRig rig, Transform root)
        {
            ResetMeshes();
            _builtManyBones = ManyBonesEnabled;
            _builtTransfer = TransferEnabled;

            int patched = 0;
            int scanned = 0;
            int[] reasons = new int[9];

            SkinnedMeshRenderer[] all = root.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            HcSkin.ObserveRenderers(all);
            _lastSmrCount = all.Length;
            _lastSmrSig = MeshSource.ComputeSmrSig(all);
            _lastScanFrame = Time.frameCount;
            Array.Sort(all, HcSkin.CompareByName);

            BodyArmRef bodyRef = null;
            int bodyArrIdx = HcSkin.FindBodyRenderer(all);
            if (bodyArrIdx >= 0)
            {
                scanned++;
                int bReason;
                HcSkin.Edit bodyEdit = TryPatch(all[bodyArrIdx], s, rig, null, out bodyRef, out bReason);
                if (bodyEdit != null)
                {
                    _edits.Add(bodyEdit);
                    patched += bodyEdit.Patched;
                }
                else
                {
                    if (bReason == FailShared || bReason == FailUnreadable)
                        _transientSkips.Add(all[bodyArrIdx]);
                    if (bReason >= 0 && bReason < reasons.Length) reasons[bReason]++;
                }
            }

            if (bodyRef != null && bodyRef.Pts.Length != 0) _referenceLeft = bodyRef.Left;
            for (int i = 0; i < all.Length; i++)
            {
                if (i == bodyArrIdx) continue;
                SkinnedMeshRenderer smr = all[i];
                if (smr == null) continue;
                scanned++;
                int reason;
                BodyArmRef unusedRef;
                HcSkin.Edit e = TryPatch(smr, s, rig, bodyRef, out unusedRef, out reason);
                if (e != null)
                {
                    _edits.Add(e);
                    patched += e.Patched;
                }
                else
                {
                    if (reason == FailShared || reason == FailUnreadable)
                        _transientSkips.Add(smr);
                    if (reason >= 0 && reason < reasons.Length) reasons[reason]++;
                }
            }

            _lastSmrSig = MeshSource.ComputeSmrSig(all);
            PatchedVerts = patched;
            _builtBindVersion = rig.BindVersion;
            HasBuilt = true;

            if ((!_logged || _lastSmrSig != _loggedSig) && _edits.Count > 0)
            {
                _logged = true;
                _loggedSig = _lastSmrSig;
                KneeRigPlugin.LogRuntime(string.Format(CultureInfo.InvariantCulture,
                    "[HCArmSkin] {0} meshes={1}/{2} ringVerts={3} armL={4:F4} | skip unread={5} noBones={6} noArm={7} noRig={8} shared={9} noData={10} noVert={11} noWeight={12}",
                    s.Side, _edits.Count, scanned, patched, rig.ArmLen,
                    reasons[FailUnreadable], reasons[FailNoBones], reasons[FailNoArmBone],
                    reasons[FailNoRigBone], reasons[FailShared], reasons[FailNoData],
                    reasons[FailNoVert], reasons[FailNoArmWeight]));
            }
        }

        private static void ResolveArmKeyBones(Transform[] bones, int maxLen, ArmSideMap s,
            out int arm3Idx, out int arm2Idx, out int arm1Idx, out int sh2Idx,
            out int fa1Idx, out int fa2Idx, out int efOrigIdx, out int ebOrigIdx,
            out int wristIdx, out int dHandIdx, out int handIdx)
        {
            arm3Idx = -1; arm2Idx = -1; arm1Idx = -1; sh2Idx = -1;
            fa1Idx = -1; fa2Idx = -1; efOrigIdx = -1; ebOrigIdx = -1;
            wristIdx = -1; dHandIdx = -1; handIdx = -1;

            string nArmS3 = s.ArmS3 == null ? null : s.ArmS3.name;
            string nArmS2 = s.ArmS2 == null ? null : s.ArmS2.name;
            string nArmS1 = s.ArmS1 == null ? null : s.ArmS1.name;
            string nForearmS1 = s.ForearmS1 == null ? null : s.ForearmS1.name;
            string nForearmS2 = s.ForearmS2 == null ? null : s.ForearmS2.name;
            string nElboF = s.ElboF == null ? null : s.ElboF.name;
            string nElboB = s.ElboB == null ? null : s.ElboB.name;
            string nWristS = s.WristS == null ? null : s.WristS.name;
            string nHandD = s.HandD == null ? null : s.HandD.name;
            string nHandS = s.HandS == null ? null : s.HandS.name;
            string keyArm3 = "cf_s_arm03_" + s.Side;
            string keyArm2 = "cf_s_arm02_" + s.Side;
            string keyArm1 = "cf_s_arm01_" + s.Side;
            string keyShoulder2 = "cf_s_shoulder02_" + s.Side;
            string keyFore1 = "cf_s_forearm01_" + s.Side;
            string keyFore2 = "cf_s_forearm02_" + s.Side;
            string keyElbow = "cf_s_elbo_" + s.Side;
            string keyElbowBack = "cf_s_elboback_" + s.Side;
            string keyWrist = "cf_s_wrist_" + s.Side;
            string keyHandD = "cf_d_hand_" + s.Side;
            string keyHand = "cf_s_hand_" + s.Side;
            int lim = bones != null ? Math.Min(bones.Length, maxLen) : 0;
            for (int i = 0; i < lim; i++)
            {
                Transform b = bones[i];
                if (b == null) continue;
                string bn = b.name;
                if (bn == null) continue;
                if (arm3Idx < 0 && bn == nArmS3) { arm3Idx = i; continue; }
                if (arm2Idx < 0 && bn == nArmS2) { arm2Idx = i; continue; }
                if (arm1Idx < 0 && bn == nArmS1) { arm1Idx = i; continue; }
                if (fa1Idx < 0 && bn == nForearmS1) { fa1Idx = i; continue; }
                if (fa2Idx < 0 && bn == nForearmS2) { fa2Idx = i; continue; }
                if (efOrigIdx < 0 && bn == nElboF) { efOrigIdx = i; continue; }
                if (ebOrigIdx < 0 && bn == nElboB) { ebOrigIdx = i; continue; }
                if (wristIdx < 0 && bn == nWristS) { wristIdx = i; continue; }
                if (dHandIdx < 0 && bn == nHandD) { dHandIdx = i; continue; }
                if (handIdx < 0 && bn == nHandS) { handIdx = i; continue; }

                if (arm3Idx < 0 && bn == keyArm3) arm3Idx = i;
                else if (arm2Idx < 0 && bn == keyArm2) arm2Idx = i;
                else if (arm1Idx < 0 && bn == keyArm1) arm1Idx = i;
                else if (sh2Idx < 0 && bn == keyShoulder2) sh2Idx = i;
                else if (fa1Idx < 0 && bn == keyFore1) fa1Idx = i;
                else if (fa2Idx < 0 && bn == keyFore2) fa2Idx = i;
                else if (efOrigIdx < 0 && bn == keyElbow) efOrigIdx = i;
                else if (ebOrigIdx < 0 && bn == keyElbowBack) ebOrigIdx = i;
                else if (wristIdx < 0 && bn == keyWrist) wristIdx = i;
                else if (dHandIdx < 0 && bn == keyHandD) dHandIdx = i;
                else if (handIdx < 0 && bn == keyHand) handIdx = i;
            }
        }

        private static bool CanCloneSharedArmGarment(SkinnedMeshRenderer smr, Mesh src, ArmSideMap s, bool manyBones)
        {
            if (smr == null || src == null || !src.isReadable) return false;
            if (string.Equals(smr.name, "o_body_a", StringComparison.OrdinalIgnoreCase)) return false;
            Transform[] bones = smr.bones;
            if (bones == null || bones.Length == 0 || (!manyBones && bones.Length > 240)) return false;
            for (int i = 0; i < bones.Length; i++)
                if (bones[i] != null && bones[i].name.StartsWith("KB_", StringComparison.Ordinal)) return false;

            int arm3Idx, arm2Idx, arm1Idx, sh2Idx, fa1Idx, fa2Idx, efOrigIdx, ebOrigIdx, wristIdx, dHandIdx, handIdx;
            ResolveArmKeyBones(bones, bones.Length, s,
                out arm3Idx, out arm2Idx, out arm1Idx, out sh2Idx,
                out fa1Idx, out fa2Idx, out efOrigIdx, out ebOrigIdx,
                out wristIdx, out dHandIdx, out handIdx);
            if ((arm3Idx < 0 && arm2Idx < 0) || fa1Idx < 0) return false;

            BoneWeight[] bw = src.boneWeights;
            if (bw == null || bw.Length == 0) return false;
            float maxUpper = 0f, maxFore = 0f;
            for (int v = 0; v < bw.Length; v++)
            {
                float u = 0f;
                if (arm3Idx >= 0) u += HcSkin.SlotWeight(bw[v], arm3Idx);
                if (arm2Idx >= 0) u += HcSkin.SlotWeight(bw[v], arm2Idx);
                if (u > maxUpper) maxUpper = u;
                float f = HcSkin.SlotWeight(bw[v], fa1Idx);
                if (f > maxFore) maxFore = f;
                if (maxUpper > 0.05f && maxFore > 0.05f) return true;
            }
            return false;
        }

        private HcSkin.Edit TryPatch(SkinnedMeshRenderer smr, ArmSideMap s, HcArmRig rig,
            BodyArmRef bodyRef, out BodyArmRef outBodyRef, out int reason)
        {
            outBodyRef = null;
            reason = FailNone;
            Mesh src = smr.sharedMesh;
            if (src == null || !src.isReadable) { reason = FailUnreadable; return null; }

            bool manyBones = _builtManyBones;
            HcSkin.MeshRecord existingRec;
            Transform[] bones;
            if (!HcSkin.TryReadBinding(smr, out existingRec, out bones))
            {
                if (!CanCloneSharedArmGarment(smr, src, s, manyBones) || !HcSkin.EnsureExclusiveGarmentMesh(smr))
                {
                    reason = FailShared;
                    return null;
                }
                src = smr.sharedMesh;
                if (!HcSkin.TryReadBinding(smr, out existingRec, out bones))
                {
                    reason = FailShared;
                    return null;
                }
            }
            if (!manyBones && bones.Length > 240) { reason = FailNoBones; return null; }
            if (rig.ElboF == null || rig.ElboB == null) { reason = FailNoRigBone; return null; }

            // Test stock indices before obtaining vertex data or allocating a
            // writable mesh record for an unrelated garment. Other regions may
            // already have appended helpers to the live array.
            int arm3Idx, arm2Idx, arm1Idx, sh2Idx, fa1Idx, fa2Idx, efOrigIdx, ebOrigIdx, wristIdx, dHandIdx, handIdx;
            Transform[] keyBones = existingRec != null ? existingRec.StockBones : bones;
            ResolveArmKeyBones(keyBones, keyBones.Length, s, out arm3Idx, out arm2Idx, out arm1Idx, out sh2Idx,
                out fa1Idx, out fa2Idx, out efOrigIdx, out ebOrigIdx, out wristIdx, out dHandIdx, out handIdx);

            int armFallbackIdx = arm3Idx >= 0 ? arm3Idx : (arm2Idx >= 0 ? arm2Idx : arm1Idx);
            bool isBody = HcSkin.IsBodyLikeMesh(smr.name);
            BoneWeight[] bw = existingRec != null ? existingRec.StockWeights : null;
            reason = ArmInput(src, isBody, ref bw, arm3Idx, arm2Idx, arm1Idx, fa1Idx, efOrigIdx, ebOrigIdx);
            if (reason != FailNone)
            {
                if (existingRec != null && reason != FailNoData) HcSkin.DiscardEmptyMeshRecord(src);
                return null;
            }

            Matrix4x4[] bp = existingRec != null ? existingRec.CurrentBindposes : src.bindposes;
            Vector3[] origVerts = MeshSource.GetOrigVertices(src);
            Vector3[] verts = origVerts != null ? origVerts : src.vertices;
            Transform[] original;
            if (!HcSkin.TryBoundPrefix(smr, src, bp, ref bones, bw, out original)
                || verts == null || verts.Length != bw.Length) { reason = FailNoData; return null; }

            HcSkin.MeshRecord rec = HcSkin.EnsureMeshRecord(src, smr, bw, bp, bones, existingRec, original);
            if (rec == null) { reason = FailNoData; return null; }
            bw = rec.StockWeights;
            bp = rec.CurrentBindposes;
            bones = rec.CurrentBones;

            string regionKey = "Elbow" + s.Side;
            int[] avoidIdx = new int[] {
                arm3Idx, arm2Idx, arm1Idx, fa1Idx, fa2Idx, efOrigIdx, ebOrigIdx, wristIdx, dHandIdx, handIdx
            };
            int fIdx, bIdx;
            bool reusedSlots;
            HcSkin.PlanRegionSlots(rec, regionKey, manyBones, avoidIdx, out fIdx, out bIdx, out reusedSlots);

            int n = rec.CurrentBones.Length;
            int outLen = Math.Max(n, Math.Max(fIdx, bIdx) + 1);
            HcSkin.RegionSlot previous = rec.FindSlot(regionKey);
            int tipIdx = previous != null ? previous.TipIdx : -1;
            if (previous == null && rig.ElboTip != null)
            {
                // Reserve a third index without disturbing an existing bone.
                if (reusedSlots)
                {
                    int[] avoid = new int[avoidIdx.Length + 2];
                    Array.Copy(avoidIdx, avoid, avoidIdx.Length);
                    avoid[avoidIdx.Length] = fIdx;
                    avoid[avoidIdx.Length + 1] = bIdx;
                    bool recycled;
                    HcSkin.PlanSingleRegionSlot(rec, regionKey, true, avoid, out tipIdx, out recycled);
                }
                else tipIdx = outLen;
                if (tipIdx >= 255 && tipIdx >= n) tipIdx = -1;
            }
            // A shaft duplicate must share the exact source transform and bind.
            // Only append a slot. Never recycle another plugin's live bone.
            int ridgeIdx = previous != null ? previous.RidgeIdx : Math.Max(outLen, tipIdx + 1);
            if (tipIdx < 0 || ridgeIdx >= 255 || fa1Idx < 0 || rig.ForearmRidge == null
                || bones[fa1Idx] != rig.ForearmRidge.parent) ridgeIdx = -1;
            int upperIdx = previous != null ? previous.UpperSlopeIdx : ridgeIdx + 1;
            if (ridgeIdx < 0 || upperIdx >= 255 || rig.ElboUpper == null) upperIdx = -1;
            Transform[] nb = new Transform[outLen];
            Matrix4x4[] nbp = new Matrix4x4[outLen];
            for (int i = 0; i < n; i++)
            {
                nb[i] = rec.CurrentBones[i];
                nbp[i] = rec.CurrentBindposes[i];
            }
            nb[fIdx] = rig.ElboF;
            nb[bIdx] = rig.ElboB;

            Matrix4x4 armInArm00 = armFallbackIdx == arm3Idx ? rig.Arm3InArm00
                : (armFallbackIdx == arm2Idx ? rig.Arm2InArm00 : rig.Arm1InArm00);
            if (armInArm00 == Matrix4x4.identity && armFallbackIdx >= 0)
                armInArm00 = rig.Arm3InArm00;

            Matrix4x4 invPivotF = HcMath.Inverse(rig.PivotFRestInArm);
            Matrix4x4 invPivotB = HcMath.Inverse(rig.PivotBRestInArm);
            Matrix4x4 forearmRestInArm = rig.ForearmLocalInArm;
            Quaternion qElbRest = Quaternion.identity;

            if (fa1Idx >= 0 && armFallbackIdx >= 0)
            {
                Quaternion qArmBind = HcMath.PolarRotation(bp[armFallbackIdx]);
                Quaternion qFaBind = HcMath.PolarRotation(bp[fa1Idx]);
                qElbRest = HcMath.QuatMul(
                    HcMath.QuatMul(HcMath.QuatMul(HcMath.PolarRotation(armInArm00), qArmBind), HcMath.QuatInv(qFaBind)),
                    HcMath.QuatInv(HcMath.PolarRotation(rig.ForearmInElbow)));
                forearmRestInArm = rig.RestForearmInArm(qElbRest);
                nbp[fIdx] = invPivotF * forearmRestInArm * bp[fa1Idx];
                nbp[bIdx] = invPivotB * forearmRestInArm * bp[fa1Idx];
            }
            else if (fa1Idx >= 0)
            {
                nbp[fIdx] = invPivotF * forearmRestInArm * bp[fa1Idx];
                nbp[bIdx] = invPivotB * forearmRestInArm * bp[fa1Idx];
            }
            else
            {
                nbp[fIdx] = invPivotF * armInArm00 * bp[armFallbackIdx];
                nbp[bIdx] = invPivotB * armInArm00 * bp[armFallbackIdx];
            }

            if (string.Equals(smr.name, "o_body_a", StringComparison.Ordinal) && fa1Idx >= 0 && armFallbackIdx >= 0)
            {
                Matrix4x4 relInArm = (armInArm00 * bp[armFallbackIdx]) * HcMath.Inverse(forearmRestInArm * bp[fa1Idx]);
                Matrix4x4 dF = invPivotF * relInArm * rig.PivotFRestInArm;
                Matrix4x4 dB = invPivotB * relInArm * rig.PivotBRestInArm;
                Vector3 pF, pB, sF, sB;
                Quaternion qF, qB;
                HcMath.DecomposeTrs(dF, out pF, out qF, out sF);
                HcMath.DecomposeTrs(dB, out pB, out qB, out sB);
                rig.SetBridgeF(pF, qF, sF);
                rig.SetBridgeB(pB, qB, sB);

                int prevBindVer = rig.BindVersion;
                rig.SetRestElbowRot(qElbRest);
                if (sh2Idx >= 0)
                {
                    Quaternion qArm00Rest = HcMath.QuatMul(
                        HcMath.QuatMul(HcMath.QuatMul(s.ShoulderReferenceRotation(rig.Shoulder2InShoulder), HcMath.PolarRotation(bp[sh2Idx])),
                            HcMath.QuatInv(HcMath.PolarRotation(bp[armFallbackIdx]))),
                        HcMath.QuatInv(HcMath.PolarRotation(armInArm00)));
                    rig.SetRestArm00Rot(HcMath.QuatNorm(qArm00Rest.x, qArm00Rest.y, qArm00Rest.z, qArm00Rest.w));
                }
                if (handIdx >= 0)
                {
                    Quaternion qHandRest = HcMath.QuatMul(
                        HcMath.QuatMul(HcMath.QuatMul(HcMath.PolarRotation(rig.ForearmInElbow), HcMath.PolarRotation(bp[fa1Idx])),
                            HcMath.QuatInv(HcMath.PolarRotation(bp[handIdx]))),
                        HcMath.QuatInv(HcMath.PolarRotation(rig.HandSInHand)));
                    rig.SetRestHandRot(HcMath.QuatNorm(qHandRest.x, qHandRest.y, qHandRest.z, qHandRest.w));
                }
                if (rig.BindVersion != prevBindVer)
                {
                    invPivotF = HcMath.Inverse(rig.PivotFRestInArm);
                    invPivotB = HcMath.Inverse(rig.PivotBRestInArm);
                    nbp[fIdx] = invPivotF * forearmRestInArm * bp[fa1Idx];
                    nbp[bIdx] = invPivotB * forearmRestInArm * bp[fa1Idx];
                    dF = invPivotF * relInArm * rig.PivotFRestInArm;
                    dB = invPivotB * relInArm * rig.PivotBRestInArm;
                    HcMath.DecomposeTrs(dF, out pF, out qF, out sF);
                    HcMath.DecomposeTrs(dB, out pB, out qB, out sB);
                    rig.SetBridgeF(pF, qF, sF);
                    rig.SetBridgeB(pB, qB, sB);
                }
            }

            // Build elbow-local frame (origin at elbow joint, +X/-X along arm, +Z anterior).
            // Prefer cf_s_forearm01 (world T-pose un-yawed & identical on high-poly and _low LODs),
            // falling back to upper-arm only on partial garments lacking forearm01.
            int frameIdx = fa1Idx >= 0 ? fa1Idx : armFallbackIdx;
            Vector3 elbOrigin = fa1Idx >= 0
                ? HcMath.Inverse(bp[fa1Idx]).MultiplyPoint3x4(Vector3.zero)
                : HcMath.Inverse(armInArm00 * bp[armFallbackIdx]).MultiplyPoint3x4(rig.ElbowInArmPos);
            Vector3 neg;
            Matrix4x4 toFrame = ElbowFrame(bp[frameIdx], elbOrigin, out neg);

            // verts[v] are in unscaled mesh bindpose space, so normalize sVal/rCross by the
            // unscaled bindpose arm length (ElbowInArmPos.magnitude), NOT world rig.ArmLen
            // (which includes height/ABMX lossyScale and would shrink the elbow ring on scaled bodies).
            float armLen = ElbowLength(rig);
            bool geomLeft = Mathf.Abs(neg.x) > 1e-4f ? (neg.x <= 0f) : (s.Side == "L");

            bool transferFromBody = _builtTransfer
                && bodyRef != null && bodyRef.Pts != null && bodyRef.Pts.Length > 0
                && smr != bodyRef.Smr && !isBody;
            // A sleeve may have been exported with the arms down and an
            // offset mesh origin. Its absolute bind X can then have the
            // opposite sign to the matching arm. Use the source convention
            // for every axial mask, including the tip and ridge split.
            if (transferFromBody) geomLeft = bodyRef.Left;

            int clothFallback = fa1Idx >= 0 ? fa1Idx : armFallbackIdx;
            int[] bodyToCloth = transferFromBody
                ? BuildArmBoneRemap(bodyRef, nb, clothFallback, armFallbackIdx, arm2Idx, arm1Idx,
                    fa1Idx, fa2Idx, efOrigIdx, ebOrigIdx, wristIdx, handIdx, fIdx, bIdx, s.Side)
                : null;

            int[] poolBones = HcSkin.CreatePool(armFallbackIdx, arm1Idx, arm2Idx, arm3Idx,
                fa1Idx, fa2Idx, efOrigIdx, ebOrigIdx, fIdx, bIdx, tipIdx, ridgeIdx, upperIdx);
            float[] poolScratch = new float[poolBones.Length];
            List<float> poolTargets = new List<float>();
            List<int> ring = new List<int>();
            List<BoneWeight> ringOrig = new List<BoneWeight>();
            List<BoneWeight> ringFull = new List<BoneWeight>();
            int patched = 0;

            float scaleArmRatio = HcArmMath.NormArmLen / armLen;
            bool collectBodyRef = string.Equals(smr.name, "o_body_a", StringComparison.Ordinal) && fa1Idx >= 0;
            List<Vector3> bodyPts = collectBodyRef ? new List<Vector3>() : null;
            int[] bodyVertexToPoint = collectBodyRef ? new int[bw.Length] : null;
            List<BoneWeight> bodyRows = collectBodyRef ? new List<BoneWeight>() : null;
            for (int v = 0; v < bw.Length; v++)
            {
                BoneWeight origW = bw[v];
                Vector3 p = toFrame.MultiplyPoint3x4(verts[v]);
                float sVal = (geomLeft ? p.x : -p.x) * scaleArmRatio;
                // The reference window is wider than the target window. Keep
                // original rows there until a target is successfully computed.
                int bodyPoint = -1;
                if (collectBodyRef && !(sVal < -0.220f || sVal > 0.240f))
                {
                    float bodyRadius = Mathf.Sqrt(p.y * p.y + p.z * p.z) * scaleArmRatio;
                    if (!(bodyRadius >= 0.120f))
                    {
                        bodyPoint = bodyPts.Count;
                        bodyVertexToPoint[v] = bodyPoint + 1;
                        bodyPts.Add(p);
                        bodyRows.Add(origW);
                    }
                }
                if (sVal < HcArmMath.ElbCleanLo || sVal > HcArmMath.ElbCleanHi) continue;

                if (transferFromBody)
                {
                    if (!InSleeveWindow(p, scaleArmRatio, true, origW, arm1Idx, arm2Idx, arm3Idx,
                        efOrigIdx, ebOrigIdx, fa1Idx, fa2Idx)) continue;

                    int bv = HcSkin.FindNearestBodyVert(p, bodyRef.Pts, HcArmMath.GmNear * HcArmMath.GmNear);
                    if (bv < 0) continue;

                    Vector3 sample;
                    BoneWeight full = SleeveWeights(bodyRef, bv, p, bodyToCloth, clothFallback, out sample);
                    full = HcArmMath.InnerSleeveTarget(full, p, sample, armLen, geomLeft,
                        armFallbackIdx, fa1Idx, fIdx, bIdx);
                    full = RelaxSleeve(bodyRef, full, p, sample, scaleArmRatio, geomLeft,
                        armFallbackIdx, fa1Idx, bIdx);
                    ring.Add(v);
                    ringOrig.Add(origW);
                    ringFull.Add(full);
                    for (int pIdx = 0; pIdx < poolBones.Length; pIdx++)
                        poolTargets.Add(HcSkin.SlotWeight(full, poolBones[pIdx]));
                    patched++;
                    continue;
                }

                // Body (and body-like silhouettes): pure 3D weight field + stray cross-joint cleanup
                if (armFallbackIdx < 0 || fa1Idx < 0) continue;
                _armSrcIdx[0] = origW.boneIndex0; _armSrcWt[0] = origW.weight0;
                _armSrcIdx[1] = origW.boneIndex1; _armSrcWt[1] = origW.weight1;
                _armSrcIdx[2] = origW.boneIndex2; _armSrcWt[2] = origW.weight2;
                _armSrcIdx[3] = origW.boneIndex3; _armSrcWt[3] = origW.weight3;
                BoneWeight fullTarget;
                if (!HcArmMath.ComputeElbowWeightTarget(p.x, p.y, p.z, armLen, geomLeft,
                        _armSrcIdx, _armSrcWt, armFallbackIdx, arm1Idx, arm2Idx, arm3Idx,
                        fa1Idx, fa2Idx, efOrigIdx, ebOrigIdx, fIdx, bIdx, out fullTarget, poolBones, poolScratch))
                    continue;

                // Copy the packed target before SplitRidge can modify RingFullBw.
                if (bodyPoint >= 0) bodyRows[bodyPoint] = fullTarget;
                ring.Add(v);
                ringOrig.Add(origW);
                ringFull.Add(fullTarget);
                poolTargets.AddRange(poolScratch);
                patched++;
            }

            if (patched == 0)
            {
                HcSkin.DiscardEmptyMeshRecord(src);
                reason = FailNoVert;
                return null;
            }

            int[] ringArr = ring.ToArray();
            BoneWeight[] ringOrigArr = ringOrig.ToArray();
            HcSkin.Edit edit = new HcSkin.Edit();
            edit.Smr = smr;
            edit.Mesh = src;
            edit.OriginalWeights = rec.StockWeights;
            edit.RingIndices = ringArr;
            edit.RingOrigBw = ringOrigArr;
            edit.RingFullBw = ringFull.ToArray();
            edit.PoolTargets = poolTargets.ToArray();
            edit.FTIdx = fIdx;
            edit.BTIdx = bIdx;
            // Keep the stock-to-rig blend on the original four influences.
            // A fifth candidate during that blend can displace a shaft bone.
            if (tipIdx >= 0)
            {
                bool hasRidge = false;
                for (int k = 0; k < ringArr.Length; k++)
                {
                    Vector3 pos = toFrame.MultiplyPoint3x4(verts[ringArr[k]]);
                    BoneWeight split;
                    if (ridgeIdx >= 0 && HcArmMath.SplitRidge(ref edit.RingFullBw[k], pos, geomLeft,
                        armFallbackIdx, fa1Idx, fIdx, bIdx, ridgeIdx, out split))
                    {
                        hasRidge = true;
                        for (int p = 0; p < poolBones.Length; p++)
                            edit.PoolTargets[k * poolBones.Length + p] = HcSkin.SlotWeight(edit.RingFullBw[k], poolBones[p]);
                    }
                    else
                    {
                        split = HcArmMath.SplitTip(edit.RingFullBw[k], pos, geomLeft, fIdx, bIdx, tipIdx, ridgeIdx >= 0);
                        if (HcSkin.SlotWeight(split, tipIdx) <= 0f) continue;
                    }
                    if (edit.TipWeights == null) edit.TipWeights = (BoneWeight[])edit.RingFullBw.Clone();
                    edit.TipWeights[k] = split;
                }
                if (hasRidge || (previous != null && ridgeIdx >= 0))
                {
                    edit.RidgeIdx = ridgeIdx;
                    edit.RidgeSource = fa1Idx;
                    edit.RidgeBone = rig.ForearmRidge;
                    if (upperIdx >= 0 && edit.TipWeights != null)
                    {
                        // On the proximal slope only, redirect the existing F
                        // influence. Both helpers use the same bind pose. No
                        // additional weight slot or change to the stock ramp.
                        bool used = previous != null;
                        for (int k = 0; k < ringArr.Length; k++)
                        {
                            BoneWeight row = edit.TipWeights[k];
                            if (HcSkin.SlotWeight(row, fIdx) <= 0f) continue;
                            Vector3 pos = toFrame.MultiplyPoint3x4(verts[ringArr[k]]);
                            // Curve the boundary back around the sides. The
                            // lateral rows near the tip stay on the core rim.
                            float axial = geomLeft ? pos.x : -pos.x;
                            if (pos.z >= 0f || axial < 0.018f) continue;
                            float radial = Mathf.Sqrt(pos.z * pos.z + pos.y * pos.y);
                            if (axial < 0.018f + 0.019f * (1f + pos.z / radial)) continue;
                            if (row.boneIndex0 == fIdx && row.weight0 > 0f) row.boneIndex0 = upperIdx;
                            if (row.boneIndex1 == fIdx && row.weight1 > 0f) row.boneIndex1 = upperIdx;
                            if (row.boneIndex2 == fIdx && row.weight2 > 0f) row.boneIndex2 = upperIdx;
                            if (row.boneIndex3 == fIdx && row.weight3 > 0f) row.boneIndex3 = upperIdx;
                            edit.TipWeights[k] = row;
                            used = true;
                        }
                        if (used)
                        {
                            edit.UpperSlopeIdx = upperIdx;
                            edit.UpperSlopeBone = rig.ElboUpper;
                            Vector3 edge = new Vector3(geomLeft ? 0.017f : -0.017f, 0f, -0.0285f);
                            edit.UpperSlopeAnchor = (nbp[fIdx] * HcMath.Inverse(toFrame)).MultiplyPoint3x4(edge);
                        }
                    }
                }
                if (edit.TipWeights == null && previous == null) tipIdx = -1;
            }
            // Duplicate the two shaft slots only if they refer to the exact
            // mounted bones. Missing sources or a full bone table keep DN.
            int start = previous == null ? upperIdx + 1 : previous.ArmStart;
            if (edit.UpperSlopeIdx >= 0 && start >= 0 && start + 1 < 255
                && arm2Idx >= 0 && arm3Idx >= 0 && arm2Idx != arm3Idx
                && arm2Idx < rec.StockBones.Length && arm3Idx < rec.StockBones.Length
                && rig.UpperMid != null && rig.UpperEnd != null
                && bones[arm2Idx] == rig.UpperMid.parent && bones[arm3Idx] == rig.UpperEnd.parent)
            {
                // Include shaft-only rows beyond the elbow edit. They follow
                // their original owners without a hard cutoff at the last ring.
                List<int> shaft = new List<int>();
                for (int i = 0; i < bw.Length; i++)
                    if (HcSkin.SlotWeight(bw[i], arm2Idx) > 0f || HcSkin.SlotWeight(bw[i], arm3Idx) > 0f)
                        shaft.Add(i);
                edit.UpperArm = new HcSkin.ArmSkinPair { Start = start, MidSource = arm2Idx,
                    EndSource = arm3Idx, Mid = rig.UpperMid, End = rig.UpperEnd, Vertices = shaft.ToArray() };
            }
            edit.PrepareElbowTransition();
            edit.TipIdx = tipIdx;
            edit.TipBone = tipIdx < 0 ? null : rig.ElboTip;
            edit.FTBone = rig.ElboF;
            edit.BTBone = rig.ElboB;
            edit.RegionKey = regionKey;
            edit.MeshName = smr.name;
            edit.Patched = patched;
            edit.PoolBones = poolBones;
            edit.LastRamp = 0f;
            if (!HcSkin.CommitRegion(rec, edit, reusedSlots, nbp[fIdx], nbp[bIdx])) return null;
            Pose.Bind(edit, verts, toFrame, geomLeft, rig.IsLeft, smr.name == "o_body_a", transferFromBody);

            if (string.Equals(smr.name, "o_body_a", StringComparison.Ordinal))
            {
                if (fa1Idx >= 0)
                {
                    HcElbowProfile profile = new HcElbowProfile();
                    for (int v = 0; v < verts.Length; v++)
                        profile.Match(v, verts[v], toFrame.MultiplyPoint3x4(verts[v]), geomLeft);
                    if (profile.Complete())
                    {
                        profile.Arm = armFallbackIdx;
                        profile.Fore = fa1Idx;
                        profile.HasArm3 = arm3Idx >= 0;
                        edit.Fold = profile;
                        _profile = profile;
                        _profileEdit = edit;
                        _foldCached = false;
                    }
                }
                if (collectBodyRef)
                    outBodyRef = MakeArmBodyRef(smr, rec.CurrentBones, fIdx, bIdx, geomLeft,
                        bodyPts, bodyVertexToPoint, bodyRows);
            }

            return edit;
        }

        private static BodyArmRef MakeArmBodyRef(SkinnedMeshRenderer smr, Transform[] nb, int fIdx, int bIdx,
            bool geomLeft, List<Vector3> pts, int[] vertexToPoint, List<BoneWeight> rows)
        {
            BodyArmRef bref = new BodyArmRef();
            bref.Smr = smr;
            bref.Bones = nb;
            bref.FTIdx = fIdx;
            bref.BTIdx = bIdx;
            bref.Left = geomLeft;
            bref.Pts = pts.ToArray();
            bref.VertexToPoint = vertexToPoint;
            bref.R1Idx = new int[rows.Count * 4];
            bref.R1Wt = new float[rows.Count * 4];
            for (int i = 0; i < rows.Count; i++)
            {
                BoneWeight row = rows[i];
                int k = i * 4;
                bref.R1Idx[k] = row.boneIndex0; bref.R1Idx[k + 1] = row.boneIndex1;
                bref.R1Idx[k + 2] = row.boneIndex2; bref.R1Idx[k + 3] = row.boneIndex3;
                bref.R1Wt[k] = row.weight0; bref.R1Wt[k + 1] = row.weight1;
                bref.R1Wt[k + 2] = row.weight2; bref.R1Wt[k + 3] = row.weight3;
            }
            return bref;
        }

        private static int[] BuildArmBoneRemap(BodyArmRef bodyRef, Transform[] dstBones, int fallbackIdx,
            int dstArmFallback, int dstArm2, int dstArm1, int dstFa1, int dstFa2,
            int dstEf, int dstEb, int dstWrist, int dstHand, int dstFTIdx, int dstBTIdx, string side)
        {
            Transform[] srcBones = bodyRef.Bones;
            int[] map = new int[srcBones.Length];
            for (int i = 0; i < srcBones.Length; i++)
            {
                if (i == bodyRef.FTIdx) { map[i] = dstFTIdx; continue; }
                if (i == bodyRef.BTIdx) { map[i] = dstBTIdx; continue; }
                Transform sb = srcBones[i];
                int found = -1;
                if (sb != null)
                {
                    for (int j = 0; j < dstBones.Length; j++)
                    {
                        if (HcSkin.SameBone(dstBones[j], sb)) { found = j; break; }
                    }
                    if (found < 0)
                    {
                        string bn = sb.name;
                        if (bn.IndexOf("KB_ElboF", StringComparison.Ordinal) >= 0) found = dstFTIdx;
                        else if (bn.IndexOf("KB_ElboB", StringComparison.Ordinal) >= 0) found = dstBTIdx;
                        else if (bn.IndexOf("cf_s_arm03", StringComparison.Ordinal) >= 0) found = dstArmFallback;
                        else if (bn.IndexOf("cf_s_arm02", StringComparison.Ordinal) >= 0) found = dstArm2 >= 0 ? dstArm2 : dstArmFallback;
                        else if (bn.IndexOf("cf_s_arm01", StringComparison.Ordinal) >= 0) found = dstArm1 >= 0 ? dstArm1 : dstArmFallback;
                        else if (bn.IndexOf("cf_s_elbo_", StringComparison.Ordinal) >= 0) found = dstEf >= 0 ? dstEf : fallbackIdx;
                        else if (bn.IndexOf("cf_s_elboback", StringComparison.Ordinal) >= 0) found = dstEb >= 0 ? dstEb : fallbackIdx;
                        else if (bn.IndexOf("cf_s_forearm02", StringComparison.Ordinal) >= 0) found = dstFa2 >= 0 ? dstFa2 : dstFa1;
                        else if (bn.IndexOf("cf_s_forearm01", StringComparison.Ordinal) >= 0) found = dstFa1;
                        else if (bn.IndexOf("cf_s_wrist", StringComparison.Ordinal) >= 0) found = dstWrist >= 0 ? dstWrist : (dstFa2 >= 0 ? dstFa2 : (dstHand >= 0 ? dstHand : fallbackIdx));
                        else if (bn.IndexOf("cf_s_hand", StringComparison.Ordinal) >= 0) found = dstHand >= 0 ? dstHand : fallbackIdx;
                    }
                }
                map[i] = found >= 0 ? found : fallbackIdx;
            }
            return map;
        }

        // Created on the first sleeve hit and discarded with the bind pass.
        // Keep triangles local to the selected arm, including at UV seams.
        private static void IndexArmFaces(BodyArmRef body)
        {
            body.Neighbors = new List<int>[body.Pts.Length];
            Mesh mesh = body.Smr.sharedMesh;
            int[] map = body.VertexToPoint;
            if (mesh == null || !mesh.isReadable || mesh.vertexCount != map.Length) return;
            int[] faces = mesh.triangles;
            for (int i = 0; i + 2 < faces.Length; i += 3)
            {
                int a = map[faces[i]] - 1, b = map[faces[i+1]] - 1, c = map[faces[i+2]] - 1;
                if (a < 0 || b < 0 || c < 0) continue;
                for (int j = 0; j < 3; j++)
                {
                    List<int> pairs = body.Neighbors[a];
                    if (pairs == null) body.Neighbors[a] = pairs = new List<int>(12);
                    pairs.Add(b);
                    pairs.Add(c);
                    int tmp = a; a = b; b = c; c = tmp;
                }
            }
        }

        private static void AddSleeveRow(BodyArmRef body, int point, float share, int[] map, int fallback, ref int count)
        {
            if (share <= 0f) return;
            for (int k = point * 4; k < point * 4 + 4; k++)
            {
                float weight = body.R1Wt[k] * share;
                if (weight <= 0f) continue;
                int src = body.R1Idx[k];
                int dst = src >= 0 && src < map.Length ? map[src] : fallback;
                int slot = 0;
                while (slot < count && body.Indices[slot] != dst) slot++;
                if (slot == count)
                {
                    body.Indices[slot] = dst;
                    body.Weights[slot] = 0f;
                    count++;
                }
                body.Weights[slot] += weight;
            }
        }

        private static BoneWeight SleeveWeights(BodyArmRef body, int a, Vector3 p, int[] map, int fallback,
            out Vector3 sample)
        {
            Vector3 origin = body.Pts[a];
            sample = origin;
            float best = (p - origin).sqrMagnitude;
            int b = a, c = a;
            Vector3 w = Vector3.right;
            if (body.Neighbors == null) IndexArmFaces(body);
            List<int> pairs = body.Neighbors[a];
            if (pairs != null)
            {
                for (int i = 0; i < pairs.Count; i += 2)
                {
                    Vector3 q = body.Pts[pairs[i]], r = body.Pts[pairs[i+1]];
                    Vector3 v = HipJcmPsd.NearestWeights(origin, q, r, p);
                    Vector3 hit = v.x * origin + v.y * q + v.z * r;
                    float d = (hit - p).sqrMagnitude;
                    if (!(d < best)) continue;
                    best = d;
                    sample = hit;
                    w = v;
                    b = pairs[i];
                    c = pairs[i+1];
                }
            }
            float t = HcMath.Smooth01((0.035f - Mathf.Sqrt(best)) / 0.015f);
            sample = Vector3.Lerp(origin, sample, t);
            int count = 0;
            AddSleeveRow(body, a, 1f - t + t * w.x, map, fallback, ref count);
            AddSleeveRow(body, b, t * w.y, map, fallback, ref count);
            AddSleeveRow(body, c, t * w.z, map, fallback, ref count);
            return HcArmMath.PackTop4(body.Indices, body.Weights, count);
        }

        // Thick inner sleeve rows can fold back onto one another when driven
        // by the skin's crease helper. Return a bounded share to the existing
        // shafts, keeping the outer tip, thin layers and twist slots intact.
        private static BoneWeight RelaxSleeve(BodyArmRef body, BoneWeight row, Vector3 p, Vector3 sample,
            float scale, bool left, int upper, int fore, int crease)
        {
            float z = p.z * scale;
            float x = (left ? -p.x : p.x) * scale;
            if (z <= 0.001f || Mathf.Abs(x) >= 0.072f || upper < 0 || fore < 0 || crease < 0)
                return row;
            float helper = HcSkin.SlotWeight(row, crease);
            if (helper <= 0f) return row;
            float gap = (p - sample).magnitude * scale;
            // Keep skin-tight layers on the transferred weights. Once the
            // sleeve clears the skin, avoid carrying its uneven stand-off
            // across several neighboring rows as a varying crease strength.
            float mask = HcMath.Smooth01((gap - 0.0062f) / 0.0014f)
                * HcMath.Smooth01((0.035f - gap) / 0.015f)
                * HcMath.Smooth01((z - 0.001f) / 0.014f)
                * HcMath.Smooth01((0.072f - Mathf.Abs(x)) / 0.024f);
            if (mask <= 0f) return row;
            // The first forearm ring forms the lip of the contact fold.
            // Leave room there for the underlying skin as the arm closes.
            mask *= 1f - 0.60f * HcMath.Smooth01((x + 0.012f) / 0.024f)
                * HcMath.Smooth01((0.028f - x) / 0.020f) * HcMath.Smooth01((z - 0.020f) / 0.014f);
            float a = HcSkin.SlotWeight(row, upper), f = HcSkin.SlotWeight(row, fore);
            if (a + f <= 0f) return row;
            float share = f <= 0f ? 0f : a <= 0f ? 1f : HcMath.Smooth01(0.5f + x / 0.072f);
            float release = Mathf.Min(helper * 0.145f, 0.066f) * mask;
            for (int i = 0; i < 4; i++)
            {
                int bone = HcSkin.SlotBone(row, i);
                float w = HcSkin.SlotWeightAt(row, i);
                body.Indices[i] = bone;
                if (w > 0f)
                {
                    if (bone == crease) w -= release;
                    else if (bone == upper) w += release * (1f - share);
                    else if (bone == fore) w += release * share;
                }
                body.Weights[i] = w;
            }
            return HcArmMath.PackTop4(body.Indices, body.Weights, 4);
        }

        // Bind once on the body only. Clothing follows the same pivot but must
        // never become the target of the constraint. Read the current record
        // each frame since the other side can grow the bone and bind arrays.
        private HcSkin.Edit _profileEdit;
        private HcElbowProfile _profile;

        // Sample the same pending LBS rows that will be uploaded. The two
        // rest paths estimate this character's straight section independently
        // of the current pose, even if first enabled with the arm already bent.
        private bool RimSample(int index, Vector3 bind, Matrix4x4 inv, Matrix4x4 upper,
            Matrix4x4 fore, out Vector3 point, out Vector3 rest, out BoneWeight bw)
        {
            rest = (upper.MultiplyPoint3x4(bind) + fore.MultiplyPoint3x4(bind)) * 0.5f;
            return RimPoint(index, bind, inv, false, out point, out bw);
        }

        private bool RimPoint(int index, Vector3 bind, Matrix4x4 inv, bool posedArm,
            out Vector3 point, out BoneWeight bw)
        {
            point = Vector3.zero;
            bw = new BoneWeight();
            if (index < 0 || !HcSkin.TryPoseWeight(_profileEdit, index, out bw)) return false;
            HcSkin.MeshRecord rec = _profileEdit.Record;
            if (posedArm && (rec.ArmMap == null || (rec.ExternalRows != null && rec.ExternalRows[index])))
                return false;
            for (int k = 0; k < 4; k++)
            {
                float w = HcSkin.SlotWeightAt(bw, k);
                if (w <= 0f) continue;
                int j = HcSkin.SlotBone(bw, k);
                if (posedArm) j = HcSkin.ArmAlias(rec.ArmMap, j);
                if ((uint)j >= (uint)rec.CurrentBones.Length || (uint)j >= (uint)rec.CurrentBindposes.Length)
                    return false;
                Transform bone = rec.CurrentBones[j];
                if (bone == null) return false;
                Vector3 local = rec.CurrentBindposes[j].MultiplyPoint3x4(bind);
                point += (inv * bone.localToWorldMatrix).MultiplyPoint3x4(local) * w;
            }
            return true;
        }

        internal void LimitSideExpansion(HcArmRig rig, Quaternion elbow, float expansion)
        {
            if (!(expansion > 0f)) return;
            HcElbowProfile p = _profile;
            HcSkin.Edit e = _profileEdit;
            if (p == null || !p.HasArm3 || e == null || e.LastRamp <= 0f || rig.IsoArm == null
                || rig.ElboBPivot == null || rig.ElboFPivot == null || e.BTBone != rig.ElboB
                || e.FTBone != rig.ElboF || e.Record == null || !e.Record.Live) return;
            Vector3 iso = rig.IsoArm.localScale;
            if (!(iso.x > 0.05f && iso.y > 0.05f && iso.z > 0.05f)) return;
            Vector3 dir = HcElbowProfile.Direction(elbow, iso, rig.IsLeft);
            if (!(dir.z > 0f)) return;
            Matrix4x4[] bp = e.Record.CurrentBindposes;
            if ((uint)p.Arm >= (uint)bp.Length || (uint)p.Fore >= (uint)bp.Length) return;
            Matrix4x4 upper = rig.Arm3InArm00 * bp[p.Arm];
            Matrix4x4 fore = rig.ForearmLocalInArm * bp[p.Fore];
            Matrix4x4 inv = rig.IsoArm.worldToLocalMatrix;
            Vector3 point, rest;
            // Measure across the true hinge, not local Y. For oblique poses
            // the wider side can change with arm proportions and twist.
            Vector3 hinge = new Vector3(0f, dir.z, -dir.y).normalized;
            Vector3 axis = new Vector3(0f, hinge.y / iso.y, hinge.z / iso.z);
            float lo = float.MaxValue, hi = float.MinValue, lo0 = lo, hi0 = hi;
            BoneWeight row;
            for (int i = 0; i < p.RimIndex.Length; i++)
            {
                if (!RimSample(p.RimIndex[i], p.RimBind[i], inv, upper, fore, out point, out rest, out row)) return;
                float h = Vector3.Dot(point, hinge), h0 = Vector3.Dot(rest, axis);
                lo = Mathf.Min(lo, h); hi = Mathf.Max(hi, h);
                lo0 = Mathf.Min(lo0, h0); hi0 = Mathf.Max(hi0, h0);
            }
            float width = hi0 - lo0, loss = width - (hi - lo);
            if (!(width > 0.016f && width < 0.15f && loss > 0f)) return;
            // Only part of each rim is carried by the two helpers. Spend
            // the old expansion budget gradually as the deficit grows.
            float amount = Mathf.Min(expansion, loss / (0.45f * width));
            Vector3 b = rig.ElboBPivot.localScale;
            rig.ElboBPivot.localScale = new Vector3(b.x, 1f + amount, b.z);
            rig.ElboFPivot.localScale = new Vector3(1f, 1f + amount, 1f);
        }

        internal void ConstrainFold(HcArmRig rig, Quaternion elbow)
        {
            HcSkin.QueueFold(_profileEdit, SolveFold(rig, elbow));
            SupportOuter(rig, elbow);
            LimitBendWidth(rig, elbow);
        }

        // The transverse diameter misses swelling in the bend plane. Sample
        // the two opposing skin rows after the normal fold and crest solves.
        // Once the arms meet, their combined silhouette is no longer a section.
        private void LimitBendWidth(HcArmRig rig, Quaternion elbow)
        {
            HcElbowProfile p = _profile;
            HcSkin.Edit e = _profileEdit;
            if (p == null || !p.HasArm3 || p.TipIndex < 0 || e == null || e.LastRamp <= 0f
                || rig.IsoArm == null || rig.ElboBPivot == null || rig.ElboFPivot == null
                || e.BTBone != rig.ElboB || e.FTBone != rig.ElboF || e.Record == null || !e.Record.Live) return;
            Vector3 iso = rig.IsoArm.localScale;
            Vector3 d = HcElbowProfile.Direction(elbow, iso, rig.IsLeft);
            if (!(d.z > 0f)) return;
            float reach = Mathf.Sqrt(d.z * d.z + d.y * d.y);
            float angle = Mathf.Atan2(reach, d.x), degrees = angle * Mathf.Rad2Deg;
            // Follow the swing, independent of forearm roll. The sampled
            // pair ceases to represent opposing rims in a sideways bend.
            float plane = HcMath.Smooth01((d.z / reach - 0.61f) / 0.32f);
            float active = plane * HcMath.Smooth01((degrees - 7f) / 10f)
                * (1f - HcMath.Smooth01((degrees - 93f) / 27f));
            // Keep a small part of the bounded travel during closure. A
            // complete release here adds back the entire inner stroke just
            // when the outer carrier is starting to return to its rest pose.
            float closing = HcMath.Smooth01((degrees - 91f) / 19f)
                * (1f - HcMath.Smooth01((degrees - 115f) / 21f));
            // After contact the visible gap is no longer a measure of girth.
            // Keep following the same material points in the half-angle frame.
            float carry = plane * HcMath.Smooth01((degrees - 90f) / 15f)
                * HcMath.Smooth01(reach / 0.36f); // fade at a degenerate (180 degree) hinge
            if (!(active > 0f || plane * closing > 0f || carry > 0f)) return;
            Matrix4x4[] bp = e.Record.CurrentBindposes;
            if ((uint)p.Arm >= (uint)bp.Length || (uint)p.Fore >= (uint)bp.Length) return;
            Matrix4x4 upper = rig.Arm3InArm00 * bp[p.Arm];
            Matrix4x4 fore = rig.ForearmLocalInArm * bp[p.Fore];
            // Averaged upper, forearm and native elbow shares of the two
            // straight rows. Reconstruct them even when first bound in motion.
            Vector3 span = p.Bind[2] - p.TipBind;
            float width = (0.26f * upper.MultiplyVector(span).z + 0.53f * fore.MultiplyVector(span).z
                + 0.21f * (p.FoldDepth + p.TipDepth)) / iso.z;
            if (!(width > 0.016f && width < 0.15f)) return;
            Matrix4x4 inv = rig.IsoArm.worldToLocalMatrix;
            Vector3 tip, fold, rest;
            BoneWeight outer, inner;
            if (!RimSample(p.TipIndex, p.TipBind, inv, upper, fore, out tip, out rest, out outer)
                || !RimSample(p.Index[2], p.Bind[2], inv, upper, fore, out fold, out rest, out inner)) return;
            float sign = rig.IsLeft ? -1f : 1f;
            float sin = Mathf.Sin(angle * 0.5f), cos = Mathf.Cos(angle * 0.5f);
            Vector3 radial = new Vector3(0f, d.y / reach, d.z / reach);
            Vector3 normal = radial * cos - Vector3.right * (sign * sin);
            Vector3 tangent = radial * sin + Vector3.right * (sign * cos);
            float spanNow = Vector3.Dot(fold - tip, normal);
            float excess = spanNow - width * (1f + 0.024f * HcMath.Smooth01((degrees - 46f) / 44f));
            if (!(excess > 0f) && !(degrees > 78f && e.UpperArm != null)) return;
            excess = Mathf.Max(0f, excess);
            // Measure the aperture between the facing upper and forearm
            // rows along the tangent. Stockier arms close the gap earlier.
            // Fade the limit only, never push the two surfaces apart.
            if (degrees > 60f && active > 0f)
            {
                Vector3 a, bPoint;
                BoneWeight row;
                if (!RimSample(p.Index[0], p.Bind[0], inv, upper, fore, out a, out rest, out row)
                    || !RimSample(p.Index[5], p.Bind[5], inv, upper, fore, out bPoint, out rest, out row)) return;
                float opening = Vector3.Dot(bPoint - a, tangent) / width;
                float closed = 1f - HcMath.Smooth01((opening - 0.02f) / 0.34f);
                active *= 1f - closed * HcMath.Smooth01((degrees - 60f) / 18f);
            }
            active += (plane - active) * (0.39f * closing);
            float travel = HcMath.Smooth01(excess / (0.012f * width))
                * HcArmMath.SoftClampRange(excess, 0.14f * width, 0.17f * width);
            // Damped two-carrier solve. Weak weights at the start of the ramp
            // cannot produce a large correction. Protect the crest as it forms.
            float b = HcSkin.SlotWeight(inner, e.BTIdx) - HcSkin.SlotWeight(outer, e.BTIdx);
            float f = OuterShare(outer, e) - OuterShare(inner, e);
            if (!(b > 0f && f > 0f)) return;
            float mobility = 0.33f * (1f - HcMath.Smooth01((degrees - 39f) / 44f));
            float step = travel / (0.006f + b * b + mobility * f * f);
            float outStep = active * HcArmMath.SoftClampRange(mobility * f * step, 0.10f * width, 0.12f * width);
            float inStep = active * HcArmMath.SoftClampRange(b * step, 0.22f * width, 0.27f * width);
            if (outStep > 0f) rig.ElboFPivot.localPosition += normal * outStep;
            if (inStep > 0f) rig.ElboBPivot.localPosition -= normal * inStep;

            // KK moves both elbow rows together through deep flexion. Keep
            // our supported crease and let only the posterior surface follow.
            // Subtract both existing strokes before solving the residual.
            if (!(f > 0.35f)) return;
            float remaining = spanNow - f * outStep - b * inStep;
            if (carry > 0f)
                CarryOuterElbow(rig, e, elbow, normal, tangent, tip, outer, inner, f, carry, width, ref remaining);
            if (degrees > 78f && e.UpperArm != null && e.LastRamp >= 1f)
                ShapeUpperArm(rig, e, p, elbow, radial, normal, tangent, inner, width, degrees, plane, remaining, f);
        }

        // Work in the swing plane after solving the supported crease. The
        // shaft moves with flexion while the apex travels toward the ulna.
        // No lateral scale or joint motion is needed to expose the crest.
        private void ShapeUpperArm(HcArmRig rig, HcSkin.Edit e, HcElbowProfile p, Quaternion elbow,
            Vector3 radial, Vector3 normal, Vector3 tangent, BoneWeight inner, float width, float degrees, float plane,
            float remaining, float share)
        {
            HcSkin.ArmSkinPair pair = e.UpperArm;
            if (pair.Mid == null || pair.End == null || pair.Mid.parent == null || pair.End.parent == null
                || rig.ElboUpper == null || rig.ElboTip == null || rig.ForearmRidge == null
                || rig.ForearmRidge.parent == null || e.TipIdx < 0 || e.RidgeIdx < 0 || e.UpperSlopeIdx < 0) return;
            float roll = 2f * Mathf.Atan2(Mathf.Abs(elbow.x), Mathf.Abs(elbow.w)) * Mathf.Rad2Deg;
            float gain = plane * HcMath.Smooth01((degrees - 78f) / 54f)
                * (1f - HcMath.Smooth01((roll - 18f) / 54f))
                * (1f - HcMath.Smooth01((degrees - 145f) / 33f));
            float support = HcSkin.SlotWeight(inner, e.BTIdx);
            if (!(gain > 0f && support > 0.15f)) return;
            Matrix4x4 world = rig.IsoArm.localToWorldMatrix;
            Matrix4x4 end = pair.End.parent.worldToLocalMatrix * world;
            Matrix4x4 bind = e.Record.CurrentBindposes[pair.EndSource];
            Vector3 anchor = bind.MultiplyPoint3x4(p.Bind[2]);
            float front = anchor.z;
            float back = bind.MultiplyPoint3x4(p.TipBind).z;
            Vector3 axis = end.MultiplyVector(radial);
            if (!(Mathf.Abs(front - back) > 0.001f && axis.z * (front - back) > 0f)) return;
            Matrix4x4 midBind = e.Record.CurrentBindposes[pair.MidSource];
            float midFront = midBind.MultiplyPoint3x4(p.Bind[2]).z;
            float midSpan = midFront - midBind.MultiplyPoint3x4(p.TipBind).z;
            Vector3 midAxis = pair.Mid.parent.worldToLocalMatrix.MultiplyVector(world.MultiplyVector(radial));
            if (!(Mathf.Abs(midSpan) > 0.001f && midAxis.z * midSpan > 0f)) return;
            // A heavily rolled upper arm can put the local depth axis on
            // the lateral rim. Fade the whole stroke before that happens.
            float align = Mathf.Min(Mathf.Abs(axis.z) / axis.magnitude, Mathf.Abs(midAxis.z) / midAxis.magnitude);
            gain *= HcMath.Smooth01((align - 0.42f) / 0.47f);
            if (!(gain > 0f)) return;

            // The middle and distal shafts share the posterior stroke. Anchor
            // their depth changes on the facing skin, then fit one small tilt
            // to the upper lip and shaft. Pinning only the crease lets those
            // rows move past it and creates a notch before contact.
            float size = gain * width;
            float mid = 0.030f * size, inside = 0.060f * size;
            float midSqueeze = Mathf.Min(0.18f * gain, 0.172f * size * midAxis.z / midSpan);
            float squeeze = Mathf.Min(0.14f * gain, 0.121f * size * axis.z / (front - back));
            float carried = mid * HcSkin.SlotWeight(inner, pair.MidSource)
                + inside * HcSkin.SlotWeight(inner, pair.EndSource);
            float hold = Mathf.Min(carried / support, 0.085f * size);
            float numerator = 0f, denominator = 0f;
            for (int k = 0; k < 2; k++)
            {
                int i = k == 0 ? 0 : 7;
                BoneWeight row;
                if (!HcSkin.TryPoseWeight(e, p.Index[i], out row)) return;
                float m = HcSkin.SlotWeight(row, pair.MidSource);
                float d = HcSkin.SlotWeight(row, pair.EndSource);
                Vector3 offset = bind.MultiplyPoint3x4(p.Bind[i]) - anchor;
                float dz = midBind.MultiplyPoint3x4(p.Bind[i]).z - midFront;
                float motion = m * (mid - midSqueeze * dz / midAxis.z)
                    + d * (inside - squeeze * offset.z / axis.z) - hold * HcSkin.SlotWeight(row, e.BTIdx);
                // Let the shaft follow slightly. Locking both rows flat
                // makes the intervening surface kink just above the lip.
                if (i == 7) motion -= 0.014f * size;
                // First-order local Y rotation gives delta Z = -angle * X.
                float lever = d * offset.x;
                numerator += lever * motion * axis.z;
                denominator += lever * lever;
            }
            float tilt = Mathf.Clamp(numerator / (denominator + 0.01f * (front - back) * (front - back)),
                -0.095f * gain, 0.095f * gain);
            Quaternion turn = HcMath.AxisAngle(tilt * Mathf.Rad2Deg, Vector3.up);
            Vector3 endScale = new Vector3(1f, 1f, 1f - squeeze);
            pair.Mid.localPosition = midAxis * mid + Vector3.forward * (midSqueeze * midFront);
            pair.Mid.localScale = new Vector3(1f, 1f, 1f - midSqueeze);
            pair.End.localPosition = axis * inside + anchor - turn * Vector3.Scale(anchor, endScale);
            pair.End.localRotation = turn;
            pair.End.localScale = endScale;
            rig.ElboBPivot.localPosition -= radial * hold;

            // In a slender arm the existing depth limit can already be
            // saturated. Spend less on radial relief there. Keep the crest
            // travel along the forearm and never retract past its old depth.
            float surplus = Mathf.Max(0f, remaining / width - 1.091f);
            float ease = HcMath.Smooth01(surplus / 0.012f);
            float release = ease * HcArmMath.SoftClampRange(0.87f * surplus, 0.019f, 0.033f)
                / Mathf.Max(share, 0.55f);
            // Tip is a child of F. Express both siblings and the tip as
            // absolute increments so the F stroke is never counted twice.
            Vector3 core = tangent * 0.228f - normal * (0.094f - release);
            rig.ElboFPivot.localPosition += core * size;
            Vector3 slope = tangent * 0.24f - normal * (0.071f - release);
            Vector3 apex = tangent * 0.206f - normal * (0.092f - release);
            rig.ElboUpper.localPosition += rig.ElboFPivot.worldToLocalMatrix.MultiplyVector(world.MultiplyVector((slope - core) * size));
            rig.ElboTip.localPosition += rig.ElboF.worldToLocalMatrix.MultiplyVector(world.MultiplyVector((apex - core) * size));
            rig.ForearmRidge.localPosition += rig.ForearmRidge.parent.worldToLocalMatrix.MultiplyVector(
                world.MultiplyVector((tangent * 0.04f - normal * (0.085f - 0.55f * release)) * size));

            // Only unfold the upper lip if it travels past the crease in
            // the bend plane. Leave the gap between the two limbs free.
            if (degrees <= 108f || rig.ElboB == null) return;
            Matrix4x4 inv = rig.IsoArm.worldToLocalMatrix;
            Vector3 lip, crease;
            BoneWeight rowLip, rowCenter;
            if (!RimPoint(p.Index[0], p.Bind[0], inv, true, out lip, out rowLip)
                || !RimPoint(p.Index[2], p.Bind[2], inv, true, out crease, out rowCenter)) return;
            float reversal = Vector3.Dot(lip - crease, tangent);
            if (!(reversal > 0f)) return;
            Matrix4x4 bp = e.Record.CurrentBindposes[e.BTIdx];
            float centerX = bp.MultiplyPoint3x4(p.Bind[2]).x;
            float spanX = bp.MultiplyPoint3x4(p.Bind[0]).x - centerX;
            Vector3 along = inv.MultiplyVector(rig.ElboB.localToWorldMatrix.MultiplyVector(Vector3.right));
            float reach = -spanX * HcSkin.SlotWeight(rowLip, e.BTIdx) * Vector3.Dot(along, tangent);
            if (!(reach > 0.04f * width)) return;
            float blend = gain * HcMath.Smooth01((degrees - 108f) / 12f)
                * HcMath.Smooth01(reversal / (0.004f * width)) * HcMath.Smooth01((reach / width - 0.04f) / 0.06f);
            float amount = blend * HcArmMath.SoftClampRange(reversal / reach, 0.12f, 0.16f);
            // Keep the supported crease fixed as the helper length changes.
            Vector3 scale = rig.ElboB.localScale;
            float dx = scale.x * amount;
            rig.ElboB.localPosition -= rig.ElboB.localRotation * (Vector3.right * (dx * centerX));
            scale.x += dx;
            rig.ElboB.localScale = scale;
        }

        private static void CarryOuterElbow(HcArmRig rig, HcSkin.Edit e, Quaternion elbow,
            Vector3 normal, Vector3 tangent, Vector3 tip, BoneWeight outer, BoneWeight inner,
            float share, float carry, float width, ref float remaining)
        {
            // Target the measured near-contact span relative to the unbent
            // rows. Leave smaller spans alone, including natural overlap.
            float surplus = remaining - width * 1.09f;
            float band = 0.03f * width;
            if (!(surplus > -band)) return;
            if (e.RidgeIdx < 0 || rig.ForearmRidge == null || e.RidgeBone != rig.ForearmRidge
                || e.TipIdx < 0 || rig.ElboTip == null || e.TipBone != rig.ElboTip) return;
            Transform shaft = rig.ForearmRidge.parent;
            if (shaft == null) return;
            // Smooth positive part, with unit slope past the transition.
            if (surplus < band) surplus = (surplus + band) * (surplus + band) / (4f * band);
            Vector3 origin = rig.PivotFPos - Vector3.forward * (HcArmMath.PivotElbOffF * rig.IsoMult);
            float depth = Vector3.Dot(origin - tip, normal);
            float limit = Mathf.Min(0.30f * width, depth - 0.065f * width);
            if (!(limit > 0f)) return;
            float roll = 2f * Mathf.Atan2(Mathf.Abs(elbow.x), Mathf.Abs(elbow.w)) * Mathf.Rad2Deg;
            carry *= 1f - HcMath.Smooth01((roll - 18f) / 54f);
            // Keep some relief at the apex. Account for the smaller stroke
            // of the tip and the partial stroke of the ridge in the same solve.
            const float relief = 0.055f, ridge = 0.52f;
            share -= relief * (HcSkin.SlotWeight(outer, e.TipIdx) - HcSkin.SlotWeight(inner, e.TipIdx));
            share += ridge * (HcSkin.SlotWeight(outer, e.RidgeIdx) - HcSkin.SlotWeight(inner, e.RidgeIdx));
            if (!(share > 0.35f)) return;
            float motion = carry * HcArmMath.SoftClampRange(surplus, 0.78f * limit, limit) / share;
            if (!(motion > 0f)) return;
            remaining -= motion * share;
            // Slide toward the upper arm to keep the crest centered. Only
            // the radial component continues into the forearm transition.
            rig.ElboFPivot.localPosition += (normal - 0.57f * tangent) * motion;
            Vector3 stroke = rig.IsoArm.localToWorldMatrix.MultiplyVector(normal * motion);
            rig.ElboTip.localPosition -= rig.ElboF.worldToLocalMatrix.MultiplyVector(stroke * relief);
            rig.ForearmRidge.localPosition += shaft.worldToLocalMatrix.MultiplyVector(stroke * ridge);
        }

        private static float OuterShare(BoneWeight row, HcSkin.Edit e)
        {
            return HcSkin.SlotWeight(row, e.FTIdx) + HcSkin.SlotWeight(row, e.TipIdx)
                + HcSkin.SlotWeight(row, e.UpperSlopeIdx);
        }

        // Read the completed BP pose, including the solved B pivot. The rig
        // driver restores the cached F pivot before every evaluation.
        private void SupportOuter(HcArmRig rig, Quaternion elbow)
        {
            HcElbowProfile profile = _profile;
            HcSkin.Edit edit = _profileEdit;
            if (profile == null || profile.TipIndex < 0 || edit == null || rig.IsoArm == null
                || rig.ElboFPivot == null || edit.FTBone != rig.ElboF || edit.LastRamp < 0.999f) return;
            Vector3 dir = HcElbowProfile.Direction(elbow, rig.IsoArm.localScale, rig.IsLeft);
            if (dir.z <= 0f || dir.z <= 0.42f * dir.x) return;
            float crest = 0f;
            BoneWeight bw;
            if (!HcSkin.TryPoseWeight(edit, profile.TipIndex, out bw)) return;
            Vector3 point = Vector3.zero;
            float influence = 0f;
            Matrix4x4 inv = rig.IsoArm.worldToLocalMatrix;
            for (int k = 0; k < 4; k++)
            {
                float w = HcSkin.SlotWeightAt(bw, k);
                if (w <= 0f) continue;
                int j = HcSkin.SlotBone(bw, k);
                Transform bone = edit.Record.CurrentBones[j];
                if (bone == null) return;
                Vector3 bind = edit.Record.CurrentBindposes[j].MultiplyPoint3x4(profile.TipBind);
                point += (inv * bone.localToWorldMatrix).MultiplyPoint3x4(bind) * w;
                if (j == edit.FTIdx || j == edit.TipIdx) influence += w;
                if (j == edit.TipIdx) crest += w;
            }
            Vector3 shift = profile.SupportTip(point, influence, dir, rig.PivotFPos, rig.IsoMult,
                rig.IsoZ, rig.Arm3InArm00, rig.ForearmLocalInArm, rig.IsLeft);
            Vector3 offset = profile.TipCrest(point, crest, dir, rig.PivotFPos, rig.IsoMult,
                rig.IsoZ, rig.Arm3InArm00, rig.ForearmLocalInArm, rig.IsLeft, ref shift);
            if (edit.RidgeIdx >= 0 && rig.ForearmRidge != null && rig.ElboTip != null
                && influence > 0.35f && crest > 0.20f && rig.IsoZ > 0.05f)
            {
                Vector3 tip = point + shift * influence + offset * crest;
                ShapeOuter(rig, elbow, dir, tip, influence, profile, edit, ref shift, ref offset);
            }
            if (shift.sqrMagnitude > 0f) rig.ElboFPivot.localPosition += shift;
            if (offset.sqrMagnitude > 0f && rig.ElboTip != null)
                rig.ElboTip.localPosition = rig.ElboF.worldToLocalMatrix.MultiplyVector(
                    rig.IsoArm.localToWorldMatrix.MultiplyVector(offset));
        }

        // Both builds use the same underlying skin. The candidate at full
        // strength is useful when evaluating silhouettes alongside volume.
#if DH_FULL
        private const float OuterStrength = 1f;
#else
        private const float OuterStrength = 0.75f;
#endif

        private static void ShapeOuter(HcArmRig rig, Quaternion elbow, Vector3 dir, Vector3 tip,
            float influence, HcElbowProfile profile, HcSkin.Edit edit, ref Vector3 shift, ref Vector3 offset)
        {
            float angle = Mathf.Atan2(dir.z, dir.x);
            float degrees = angle * Mathf.Rad2Deg;
            float plane = 1f - HcMath.Smooth01((Mathf.Abs(dir.y) / dir.z - 0.08f) / 0.57f);
            float twist = Mathf.Atan2(Mathf.Abs(elbow.x), Mathf.Abs(elbow.w)) * Mathf.Rad2Deg * 2f;
            float bend = OuterStrength * plane * (1f - HcMath.Smooth01((twist - 12f) / 58f))
                * HcMath.Smooth01((degrees - 26f) / 63f);
            if (!(bend > 0f)) return;

            // Use the live unbent shaft depth, independent of character height.
            // Thick arms already lose more volume during flexion.
            float girth = HcMath.MatrixAxisScale(rig.ForearmLocalInArm).z / rig.IsoZ;
            float radius = profile.TipDepth * girth;
            if (!(radius > 0.009f && radius < 0.065f)) return;
            float arm = HcMath.MatrixAxisScale(rig.Arm3InArm00).z / rig.IsoZ;
            float bulk = 0.5f * (arm + girth);
            float heavy = HcMath.Smooth01((bulk - 0.90f) / 0.21f);
            float thin = HcMath.Smooth01((0.89f - bulk) / 0.18f);
            float sign = rig.IsLeft ? -1f : 1f;
            float c = Mathf.Cos(angle * 0.5f), s = Mathf.Sin(angle * 0.5f);
            Vector3 along = new Vector3(sign * c, 0f, s);
            Vector3 inward = new Vector3(-sign * s, 0f, c);
            Vector3 origin = rig.PivotFPos - Vector3.forward * (HcArmMath.PivotElbOffF * rig.IsoMult);
            float depth = Vector3.Dot(origin - tip, inward);
            float excess = (depth / radius - 0.38f) / influence;
            if (!(excess > 0f)) return;
            float pressure = bend * Mathf.Clamp01(excess / 0.87f);
            // Stagger the posterior release behind the opening constraint.
            // Releasing both at a right angle makes the two walls move apart.
            float midFlexion = HcMath.Smooth01((degrees - 71f) / 19f)
                * (1f - HcMath.Smooth01((degrees - 90f) / 18f));
            float release = HcMath.Smooth01((degrees - 96f) / 55f);
            pressure *= 1f - 0.10f * midFlexion * (1f - thin) * (1f - heavy);
            float gain = pressure * (1f - 0.51f * heavy) * (1f - release);

            // Reorient the broad posterior surface about the sampled crest.
            // Save its actual anchor, including the live upper-arm bridge.
            Transform pivot = rig.ElboFPivot, f = rig.ElboF;
            Vector3 anchor = edit.Record.CurrentBindposes[edit.FTIdx].MultiplyPoint3x4(profile.TipBind);
            Quaternion fr = f.localRotation;
            Vector3 fp = f.localPosition;
            Vector3 scale = f.localScale;
            Quaternion pr = pivot.localRotation;
            Vector3 ps = pivot.localScale;
            Vector3 before = pr * Vector3.Scale(ps, fp + fr * Vector3.Scale(scale, anchor));
            // Round the approach to the crest about its own anchor. The
            // additional rotation fades early, before deep soft-tissue contact.
            float contour = gain * HcMath.Smooth01((degrees - 35f) / 45f)
                * (1f - HcMath.Smooth01((degrees - 105f) / 38f))
                * (1f - 0.48f * heavy) * (1f - 0.24f * thin);
            pr = HcMath.AxisAngle(sign * (2.1f * gain + 13.6f * contour), Vector3.up) * pr;
            // Let soft tissue overlap at contact. Do not replace lost depth
            // with extra lateral width or inflate the posterior wall.
            scale.x *= 1f + 0.13f * gain;
            scale.z *= 1f - 0.86f * gain;
            float amount = radius * gain;
            shift += amount * (0.82f * inward - 0.27f * along);
            // Taper the broad upper margin and give back depth only to the
            // tip. All three offsets are relative to the sampled arm radius.
            float taper = radius * contour;
            shift += taper * (0.14f * inward + 0.15f * along);
            offset *= 1f - 0.56f * pressure * (1f - release);
            offset += amount * (0.075f * inward - 0.088f * along);
            offset += taper * (0.025f * along - 0.12f * inward);
            Vector3 shaft = amount * (0.285f * inward - 0.29f * along);
            shaft -= taper * (0.085f * inward + 0.04f * along);
            shaft += taper * (0.098f * inward - 0.106f * along);
            // Ease the broad surface and its forearm continuation together.
            // Reserve some depth for the tip and keep the hinge width intact.
            float settle = radius * (bend / OuterStrength) * (1f - 0.55f * heavy)
                * HcMath.Smooth01(excess / 0.34f) * HcMath.Smooth01((degrees - 92f) / 22f)
                * (1f - HcMath.Smooth01((degrees - 117f) / 33f));
            shift += settle * 0.138f * inward;
            offset -= settle * (0.032f * inward + 0.063f * along);
            shaft += settle * (0.092f * inward - 0.063f * along);
            Transform upper = rig.ElboUpper;
            if (upper != null && edit.UpperSlopeIdx >= 0 && contour > 0f)
            {
                // Rotate the proximal patch about its own distal boundary.
                float shape = HcArmMath.SoftClampRange(contour * 1.36f, 0.94f, 1f);
                float support = HcArmMath.SoftClampRange(contour * (1.36f + 1.4f * heavy), 0.94f, 1f);
                float reach = radius * shape;
                Vector3 margin = edit.UpperSlopeAnchor;
                Quaternion ur = HcMath.AxisAngle(sign * 31.5f * shape, Vector3.up) * fr;
                Vector3 us = Vector3.Scale(scale, new Vector3(1f + 0.30f * shape,
                    1f, 1f - 0.64f * shape));
                Vector3 balance = reach * (0.013f * along + 0.018f * inward);
                Vector3 align = Quaternion.Inverse(pr) * (-reach * (0.094f * inward + 0.012f * along) - balance);
                align.y /= ps.y;

                // Cancel the core scale change at the sampled tip. The
                // proximal helper shares its parent, so cancel it there too.
                Vector3 local = fp + fr * Vector3.Scale(scale, margin) - ur * Vector3.Scale(us, margin);
                Vector3 prior = fr * Vector3.Scale(scale, anchor);
                scale.x *= 1f + 0.036f * shape;
                scale.z *= 1f - 0.68f * support;
                upper.localPosition = local + align + fr * Vector3.Scale(scale, anchor) - prior;
                upper.localRotation = ur;
                upper.localScale = us;
                shift += balance;
                offset -= reach * (0.036f * along + 0.006f * inward);
                // Return a little depth off the crest as the shaft narrows.
                // Counter the broad shift on the crest itself.
                shift -= 0.031f * taper * inward;
                offset += 0.037f * taper * inward;
            }
            else if (upper != null) upper.localScale = scale;
            Vector3 after = pr * Vector3.Scale(ps, fp + fr * Vector3.Scale(scale, anchor));
            shift += before - after;
            pivot.localRotation = pr;
            f.localScale = scale;
            rig.ForearmRidge.localPosition = rig.ForearmRidge.parent.worldToLocalMatrix.MultiplyVector(
                rig.IsoArm.localToWorldMatrix.MultiplyVector(shaft));
        }

        // Cache the *inner* solve only. Before reuse, compare the actual LBS
        // inputs including pending rows and every contributing bind and pose.
        // Reading only the elbow angle misses twist, editor and parent changes.
        private readonly int[] _foldBones = new int[12];
        private readonly Matrix4x4[] _foldMatrices = new Matrix4x4[12];
        private readonly Matrix4x4[] _foldBinds = new Matrix4x4[12];
        private readonly BoneWeight[] _foldRows = new BoneWeight[HcElbowProfile.Count];
        private bool _foldCached, _foldLeft;
        private int _foldMatrixCount;
        private float _foldSize;
        private Vector3 _foldDirection, _foldShift;

        private bool SameFoldInputs(HcArmRig rig, Vector3 dir, Matrix4x4 inv)
        {
            if (!_foldCached || rig.IsoMult != _foldSize || rig.IsLeft != _foldLeft
                || dir.x != _foldDirection.x || dir.y != _foldDirection.y || dir.z != _foldDirection.z)
                return false;
            HcSkin.MeshRecord rec = _profileEdit.Record;
            if (rec == null || !rec.Live) return false;
            for (int i = 0; i < _foldMatrixCount; i++)
            {
                int j = _foldBones[i];
                if ((uint)j >= (uint)rec.CurrentBones.Length || (uint)j >= (uint)rec.CurrentBindposes.Length)
                    return false;
                Transform bone = rec.CurrentBones[j];
                if (bone == null || !HcSkin.SameBindpose(rec.CurrentBindposes[j], _foldBinds[i])
                    || !HcSkin.SameBindpose(inv * bone.localToWorldMatrix, _foldMatrices[i])) return false;
            }
            for (int i = 0; i < _profile.SampleCount; i++)
            {
                BoneWeight row;
                if (!HcSkin.TryPoseWeight(_profileEdit, _profile.Index[i], out row)
                    || !HcSkin.SameLiveRow(ref row, ref _foldRows[i])) return false;
            }
            return true;
        }

        private float SolveFold(HcArmRig rig, Quaternion elbow)
        {
            HcElbowProfile profile = _profile;
            HcSkin.Edit edit = _profileEdit;
            if (profile == null || edit == null || rig.IsoArm == null || rig.ElboBPivot == null
                || edit.BTBone != rig.ElboB || edit.LastRamp < 0.999f) return 0f;
            Vector3 dir = HcElbowProfile.Direction(elbow, rig.IsoArm.localScale, rig.IsLeft);
            if (dir.x >= 0f || dir.z <= 0f) return 0f;
            float angle = Mathf.Atan2(dir.z, dir.x) * Mathf.Rad2Deg;
            if (angle <= 110.2f || angle >= 129.8f) return 0f;
            Matrix4x4 inv = rig.IsoArm.worldToLocalMatrix;
            if (SameFoldInputs(rig, dir, inv))
            {
                // The caller has restored the base pivot even on a Timeline pass.
                // SupportOuter still runs with the newly shifted pivot.
                if (_foldShift.sqrMagnitude > 0f) rig.ElboBPivot.localPosition += _foldShift;
                return profile.Transfer;
            }
            _foldCached = false;
            bool fits = true;
            int cached = 0;
            int count = profile.SampleCount;
            for (int i = 0; i < count; i++)
            {
                BoneWeight bw;
                if (!HcSkin.TryPoseWeight(edit, profile.Index[i], out bw)) return 0f;
                _foldRows[i] = bw;
                Vector3 pos = Vector3.zero;
                Vector3 from = Vector3.zero, to = Vector3.zero;
                float donor = 0f;
                bool receiver = false;

                float influence = 0f;
                for (int k = 0; k < 4; k++)
                {
                    float w = HcSkin.SlotWeightAt(bw, k);
                    if (w <= 0f) continue;
                    int j = HcSkin.SlotBone(bw, k);
                    int slot = 0;
                    while (slot < cached && _foldBones[slot] != j) slot++;
                    Matrix4x4 local;
                    if (slot < cached) local = _foldMatrices[slot];
                    else
                    {
                        Transform bone = edit.Record.CurrentBones[j];
                        if (bone == null) return 0f;
                        local = inv * bone.localToWorldMatrix;
                        if (cached < _foldBones.Length)
                        {
                            _foldBones[cached] = j;
                            _foldBinds[cached] = edit.Record.CurrentBindposes[j];
                            _foldMatrices[cached++] = local;
                        }
                        else fits = false;
                    }
                    Vector3 bind = edit.Record.CurrentBindposes[j].MultiplyPoint3x4(profile.Bind[i]);
                    Vector3 sample = local.MultiplyPoint3x4(bind);
                    pos += sample * w;
                    if (j == profile.Arm) { from = sample; donor = w; }
                    if (j == profile.Fore) { to = sample; receiver = true; }
                    if (j == edit.BTIdx) influence += w;
                }
                profile.Point[i] = pos;
                profile.Weight[i] = influence;
                profile.SetAxis(i, receiver ? to - from : Vector3.zero, donor);
            }
            // The caller writes the cached BI pose before every evaluation,
            // including repeated timeline passes, so this never accumulates.
            Vector3 shift = profile.Solve(dir, rig.IsoMult, rig.IsLeft);
            _foldShift = shift;
            _foldMatrixCount = cached;
            _foldDirection = dir;
            _foldSize = rig.IsoMult;
            _foldLeft = rig.IsLeft;
            _foldCached = fits;
            if (shift.sqrMagnitude > 0f) rig.ElboBPivot.localPosition += shift;
            return profile.Transfer;
        }

        internal void ApplyRamp(float flexDeg)
        {
            HcSkin.QueueRamps(_edits, HcArmMath.GirthRamp(flexDeg));
        }

        internal void ResetMeshes()
        {
            _referenceLeft = null;
            Pose.Release();
            _profile = null;
            _profileEdit = null;
            _foldCached = false;
            HcSkin.InvalidateBindings();
            _transientSkips.Clear();
            for (int i = 0; i < _edits.Count; i++)
            {
                HcSkin.Edit e = _edits[i];
                HcSkin.ReleaseMeshRegion(e);
            }
            _edits.Clear();
            PatchedVerts = 0;
        }

        internal void Release()
        {
            ResetMeshes();
            HasBuilt = false;
            _logged = false;
            _loggedSig = 0;
            _lastBuildFrame = -999;
            _lastScanFrame = -999;
            _lastSmrSig = 0;
            _builtBindVersion = -1;
        }
    }

    /// <summary>
    /// Option A pure-bone armpit underside skin layer (`AxillaL` / `AxillaR`) sharing
    /// `HcSkin.MeshRecord` ("1 working copy per mesh x N regions") alongside `KneeL/R`
    /// and `ElbowL/R`.  Allocates a single bone slot (`KB_Axilla_L/R`) per side and
    /// applies the continuous analytic armpit field to `o_body_a` and upper-body garments,
    /// strictly gated on upward elevation (`elev > 2 deg`).
    /// </summary>
    internal class HcAxillaSkin
    {
        internal readonly JointPsd Pose = new JointPsd();
        private readonly List<HcSkin.Edit> _edits = new List<HcSkin.Edit>();
        private bool _logged;
        private int _loggedSig;
        private int _lastBuildFrame = -999;
        private int _builtBindVersion = -1;
        private int _lastSmrCount = -1;
        private int _lastSmrSig;
        private int _lastScanFrame = -999;
        private readonly List<SkinnedMeshRenderer> _transientSkips = new List<SkinnedMeshRenderer>();

        private readonly int[] _axSrcIdx = new int[4];
        private readonly float[] _axSrcWt = new float[4];

        internal int EditedMeshes { get { return _edits.Count; } }
        internal int PatchedVerts { get; private set; }
        internal bool HasBuilt { get; private set; }

        internal bool Ensure(ArmSideMap s, HcAxillaRig rig, Transform root)
        {
            if (s == null || rig == null || !rig.Built || root == null) return false;

            if (HasBuilt && (_builtBindVersion != rig.BindVersion || (_edits.Count > 0 && _edits[0].FTBone != rig.Axilla)))
            {
                ResetMeshes();
                HasBuilt = false;
                _lastBuildFrame = -999;
            }
            if (EditsValid(root)) return true;

            if (HcSkin.ShouldThrottleBuild(HasBuilt, _edits.Count, _lastBuildFrame))
                return false;

            _lastBuildFrame = Time.frameCount;
            Build(s, rig, root);
            return _edits.Count > 0;
        }

        internal bool EditsValid(Transform root)
        {
            return HcSkin.CheckEditsValid(HasBuilt, _edits, _lastSmrCount, ref _lastScanFrame, _lastSmrSig, _transientSkips, root);
        }

        private void Build(ArmSideMap s, HcAxillaRig rig, Transform root)
        {
            ResetMeshes();
            rig.RefreshArmForSkinBuild();

            SkinnedMeshRenderer[] all = root.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            HcSkin.ObserveRenderers(all);
            _lastSmrCount = all.Length;
            _lastSmrSig = MeshSource.ComputeSmrSig(all);
            _lastScanFrame = Time.frameCount;
            Array.Sort(all, HcSkin.CompareByName);

            int patched = 0;
            // Patch o_body_a first so RestArm00Rot is extracted from body bindposes before garments.
            int bodyArrIdx = HcSkin.FindBodyRenderer(all);
            if (bodyArrIdx >= 0)
            {
                SkinnedMeshRenderer body = all[bodyArrIdx];
                HcSkin.Edit be = TryPatch(body, s, rig);
                if (be != null) { _edits.Add(be); patched += be.Patched; }
                else
                {
                    HcSkin.MeshRecord rec;
                    Transform[] bones;
                    if (body.sharedMesh == null || !body.sharedMesh.isReadable || !HcSkin.TryReadBinding(body, out rec, out bones))
                        _transientSkips.Add(body);
                }
            }
            for (int i = 0; i < all.Length; i++)
            {
                if (i == bodyArrIdx) continue;
                SkinnedMeshRenderer smr = all[i];
                if (smr == null || smr.sharedMesh == null) continue;
                HcSkin.Edit e = TryPatch(smr, s, rig);
                if (e != null) { _edits.Add(e); patched += e.Patched; }
                else if (!smr.sharedMesh.isReadable || !HcSkin.IsExclusiveMeshOwner(smr.sharedMesh, smr))
                    _transientSkips.Add(smr);
            }

            _lastSmrSig = MeshSource.ComputeSmrSig(all);
            PatchedVerts = patched;
            HasBuilt = true;
            _builtBindVersion = rig.BindVersion;

            int sig = _edits.Count * 1000003 + patched;
            if (!_logged || sig != _loggedSig)
            {
                _logged = true;
                _loggedSig = sig;
                KneeRigPlugin.LogRuntime(string.Format(CultureInfo.InvariantCulture,
                    "[HcAxillaSkin] {0}: patched {1} meshes ({2} verts)",
                    s.Side, _edits.Count, patched));
            }
        }

        private static bool CanCloneSharedAxillaGarment(SkinnedMeshRenderer smr, Mesh src, string side, bool manyBones)
        {
            if (smr == null || src == null || !src.isReadable) return false;
            if (string.Equals(smr.name, "o_body_a", StringComparison.OrdinalIgnoreCase)) return false;
            Transform[] bones = smr.bones;
            if (bones == null || bones.Length == 0 || (!manyBones && bones.Length > 240)) return false;
            for (int i = 0; i < bones.Length; i++)
                if (bones[i] != null && bones[i].name.StartsWith("KB_", StringComparison.Ordinal)) return false;

            int arm1Idx, arm2Idx, sh2Idx, sp3Idx, sp2Idx, fa1Idx, efOrigIdx, ebOrigIdx;
            ResolveAxillaKeyBones(bones, bones.Length, side,
                out arm1Idx, out arm2Idx, out sh2Idx, out sp3Idx, out sp2Idx,
                out fa1Idx, out efOrigIdx, out ebOrigIdx);
            if (sh2Idx < 0) return false;

            BoneWeight[] bw = src.boneWeights;
            if (bw == null || bw.Length == 0) return false;
            for (int v = 0; v < bw.Length; v++)
            {
                if (HcSkin.SlotWeight(bw[v], sh2Idx) > 0.05f) return true;
            }
            return false;
        }

        private HcSkin.Edit TryPatch(SkinnedMeshRenderer smr, ArmSideMap s, HcAxillaRig rig)
        {
            Mesh src = smr.sharedMesh;
            if (src == null || !src.isReadable) return null;

            bool manyBones = KneeRigPlugin.HcSupportManyBones == null || KneeRigPlugin.HcSupportManyBones.Value;
            HcSkin.MeshRecord existingRec;
            Transform[] bones;
            if (!HcSkin.TryReadBinding(smr, out existingRec, out bones))
            {
                if (!CanCloneSharedAxillaGarment(smr, src, s.Side, manyBones) || !HcSkin.EnsureExclusiveGarmentMesh(smr))
                    return null;
                src = smr.sharedMesh;
                if (!HcSkin.TryReadBinding(smr, out existingRec, out bones))
                    return null;
            }
            if (!manyBones && bones.Length > 240) return null;
            if (rig.Axilla == null) return null;

            int arm1Idx, arm2Idx, sh2Idx, sp3Idx, sp2Idx, fa1Idx, efOrigIdx, ebOrigIdx;
            // An untracked mesh without this shoulder cannot receive an axilla slot.
            // Resolve against stock indices before fetching any full mesh arrays.
            Transform[] keyBones = existingRec != null ? existingRec.StockBones : bones;
            ResolveAxillaKeyBones(keyBones, keyBones.Length, s.Side,
                out arm1Idx, out arm2Idx, out sh2Idx, out sp3Idx, out sp2Idx,
                out fa1Idx, out efOrigIdx, out ebOrigIdx);

            if (sh2Idx < 0)
            {
                if (existingRec != null) HcSkin.DiscardEmptyMeshRecord(src);
                return null;
            }

            BoneWeight[] bw = existingRec != null ? existingRec.StockWeights : src.boneWeights;
            Matrix4x4[] bp = existingRec != null ? existingRec.CurrentBindposes : src.bindposes;
            Vector3[] origVerts = MeshSource.GetOrigVertices(src);
            Vector3[] verts = origVerts != null ? origVerts : src.vertices;
            Transform[] original;
            if (bw == null || bw.Length == 0 || !HcSkin.TryBoundPrefix(smr, src, bp, ref bones, bw, out original)
                || verts == null || verts.Length < bw.Length) return null;

            HcSkin.MeshRecord rec = HcSkin.EnsureMeshRecord(src, smr, bw, bp, bones, existingRec, original);
            if (rec == null) return null;
            bw = rec.StockWeights;
            bp = rec.CurrentBindposes;
            bones = rec.CurrentBones;

            // Extract pose-free RestArm00Rot from o_body_a bindposes when EnableArms is OFF.
            if (string.Equals(smr.name, "o_body_a", StringComparison.Ordinal) && arm1Idx >= 0 && sh2Idx >= 0)
            {
                Quaternion qArm00Rest = HcMath.QuatMul(
                    HcMath.QuatMul(HcMath.QuatMul(s.ShoulderReferenceRotation(rig.Shoulder2InShoulder), HcMath.PolarRotation(bp[sh2Idx])),
                        HcMath.QuatInv(HcMath.PolarRotation(bp[arm1Idx]))),
                    HcMath.QuatInv(HcMath.PolarRotation(rig.Arm1InArm00)));
                rig.SetRestArm00Rot(HcMath.QuatNorm(qArm00Rest.x, qArm00Rest.y, qArm00Rest.z, qArm00Rest.w));
            }

            // Build rigid world-metric cf_j_arm00 rest frame from bindposes (pose-free!).
            Matrix4x4 bpRef = arm1Idx >= 0
                ? (rig.Arm1InArm00 * bp[arm1Idx])
                : (HcMath.Inverse(HcMath.Trs(s.Arm00.localPosition, rig.RestArm00Rot, s.Arm00.localScale))
                    * rig.Shoulder2InShoulder * bp[sh2Idx]);
            Quaternion qArmFrame = HcMath.PolarRotation(bpRef);
            Matrix4x4 invBpRef = HcMath.Inverse(bpRef);
            Vector3 pArmMesh = new Vector3(invBpRef.m03, invBpRef.m13, invBpRef.m23);
            Matrix4x4 toArm00 = HcMath.Trs(-(qArmFrame * pArmMesh), qArmFrame, Vector3.one);

            string regionKey = "Axilla" + s.Side;
            int[] avoidIdx = new int[] { arm1Idx, arm2Idx, sh2Idx, sp3Idx, sp2Idx, fa1Idx, efOrigIdx, ebOrigIdx };
            int axIdx;
            bool reusedSlot;
            HcSkin.PlanSingleRegionSlot(rec, regionKey, manyBones, avoidIdx, out axIdx, out reusedSlot);

            int[] poolBones = HcSkin.CreatePool(sh2Idx, axIdx);
            List<float> foldMask = new List<float>(160);
            float[] poolScratch = new float[poolBones.Length];
            List<float> poolTargets = new List<float>(160 * poolBones.Length);
            List<int> ringIdx = new List<int>(160);
            List<BoneWeight> ringOrig = new List<BoneWeight>(160);
            List<BoneWeight> ringFull = new List<BoneWeight>(160);

            for (int v = 0; v < bw.Length; v++)
            {
                Vector3 q = toArm00.MultiplyPoint3x4(verts[v]);
                BoneWeight wv = bw[v];
                _axSrcIdx[0] = wv.boneIndex0; _axSrcWt[0] = wv.weight0;
                _axSrcIdx[1] = wv.boneIndex1; _axSrcWt[1] = wv.weight1;
                _axSrcIdx[2] = wv.boneIndex2; _axSrcWt[2] = wv.weight2;
                _axSrcIdx[3] = wv.boneIndex3; _axSrcWt[3] = wv.weight3;

                BoneWeight fullBw;
                if (!HcArmMath.ComputeAxillaWeightTarget(
                    q.x, q.y, q.z, HcArmMath.NormArmLen, rig.IsLeft,
                    _axSrcIdx, _axSrcWt,
                    arm1Idx, arm2Idx, sh2Idx, sp3Idx, sp2Idx,
                    fa1Idx, efOrigIdx, ebOrigIdx,
                    axIdx, out fullBw, poolBones, poolScratch))
                {
                    continue;
                }
                foldMask.Add(HcArmMath.AxillaFoldMask(q.x, q.y, rig.IsLeft));
                ringIdx.Add(v);
                ringOrig.Add(wv);
                ringFull.Add(fullBw);
                poolTargets.AddRange(poolScratch);
            }

            if (ringIdx.Count == 0)
            {
                HcSkin.DiscardEmptyMeshRecord(src);
                return null;
            }

            // Exact bindpose match to cf_s_shoulder02 so splitting sh2 -> KB_Deltoid is 0.000mm identity at rest!
            Matrix4x4 bpAx = HcMath.Inverse(rig.AxillaRestInShoulder) * rig.Shoulder2InShoulder * bp[sh2Idx];

            int[] rIdxArr = ringIdx.ToArray();
            BoneWeight[] rOrigArr = ringOrig.ToArray();
            BoneWeight[] rFullArr = ringFull.ToArray();
            HcSkin.Edit edit = new HcSkin.Edit();
            edit.AxillaMask = foldMask.ToArray();
            edit.AxillaShoulder = sh2Idx;
            edit.Smr = smr;
            edit.Mesh = src;
            edit.OriginalWeights = rec.StockWeights;
            edit.RingIndices = rIdxArr;
            edit.RingOrigBw = rOrigArr;
            edit.RingFullBw = rFullArr;
            edit.FTIdx = axIdx;
            edit.IndexReliefVertices();
            edit.BTIdx = -1;
            edit.FTBone = rig.Axilla;
            edit.BTBone = null;
            edit.RegionKey = regionKey;
            edit.MeshName = smr.name;
            edit.Patched = rIdxArr.Length;
            edit.PoolBones = poolBones;
            edit.PoolTargets = poolTargets.ToArray();
            edit.LastRamp = 0f;
            if (!HcSkin.CommitRegion(rec, edit, reusedSlot, bpAx, Matrix4x4.identity)) return null;
            bool isBodyMesh = smr.name == "o_body_a";
            float anchor = 0f;
            if (!isBodyMesh && arm1Idx >= 0)
            {
                Vector3 socket = HcMath.Inverse(bp[sh2Idx]).MultiplyPoint3x4(Vector3.zero);
                anchor = toArm00.MultiplyPoint3x4(socket).x * (rig.IsLeft ? 1f : -1f);
            }
            Pose.Bind(edit, verts, toArm00, rig.IsLeft, false, isBodyMesh, true, anchor);
            return edit;
        }

        private static void ResolveAxillaKeyBones(Transform[] bones, int stockLen, string side,
            out int arm1Idx, out int arm2Idx, out int sh2Idx, out int sp3Idx, out int sp2Idx,
            out int fa1Idx, out int efOrigIdx, out int ebOrigIdx)
        {
            arm1Idx = -1; arm2Idx = -1; sh2Idx = -1; sp3Idx = -1; sp2Idx = -1;
            fa1Idx = -1; efOrigIdx = -1; ebOrigIdx = -1;

            string suf = "_" + side;
            int lim = bones != null ? Math.Min(bones.Length, stockLen) : 0;
            for (int i = 0; i < lim; i++)
            {
                Transform t = bones[i];
                if (t == null) continue;
                string bn = t.name;
                if (string.Equals(bn, "cf_s_spine03", StringComparison.Ordinal)) { if (sp3Idx < 0) sp3Idx = i; }
                else if (string.Equals(bn, "cf_s_spine02", StringComparison.Ordinal)) { if (sp2Idx < 0) sp2Idx = i; }
                else if (bn.EndsWith(suf, StringComparison.Ordinal))
                {
                    if (bn.StartsWith("cf_s_arm01", StringComparison.Ordinal)) { if (arm1Idx < 0) arm1Idx = i; }
                    else if (bn.StartsWith("cf_s_arm02", StringComparison.Ordinal)) { if (arm2Idx < 0) arm2Idx = i; }
                    else if (bn.StartsWith("cf_s_shoulder02", StringComparison.Ordinal)) { if (sh2Idx < 0) sh2Idx = i; }
                    else if (bn.StartsWith("cf_s_forearm01", StringComparison.Ordinal)) { if (fa1Idx < 0) fa1Idx = i; }
                    else if (bn.StartsWith("cf_s_elbo_", StringComparison.Ordinal)) { if (efOrigIdx < 0) efOrigIdx = i; }
                    else if (bn.StartsWith("cf_s_elboback", StringComparison.Ordinal)) { if (ebOrigIdx < 0) ebOrigIdx = i; }
                }
            }
        }

        internal void ApplyRamp(float ramp, float relief)
        {
            HcSkin.QueueRamps(_edits, ramp, relief);
        }

        internal void ResetMeshes()
        {
            Pose.Release();
            HcSkin.InvalidateBindings();
            _transientSkips.Clear();
            for (int i = 0; i < _edits.Count; i++)
            {
                HcSkin.Edit e = _edits[i];
                HcSkin.ReleaseMeshRegion(e);
            }
            _edits.Clear();
            PatchedVerts = 0;
        }

        internal void Release()
        {
            ResetMeshes();
            HasBuilt = false;
            _logged = false;
            _loggedSig = 0;
            _lastBuildFrame = -999;
            _lastScanFrame = -999;
            _lastSmrSig = 0;
            _builtBindVersion = -1;
        }
    }
}
