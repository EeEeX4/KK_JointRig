using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace KK_KneeRig
{
    internal partial class HcSkin
    {
        private readonly List<Edit> _edits = new List<Edit>();
        private bool _logged;
        private int _loggedSig;
        private int _lastBuildFrame = -999;
        internal KneeEnvelope Envelope;
        private int _builtBindVersion = -1;
        // Snapshot the selected knee fit once for body and garments.
        internal float RearGain = -1f;
        private readonly JointPsd _kneePose = new JointPsd();
        internal bool CreaseFit { get; private set; }
        private bool RearContour;
        private static float RequestedRearGain
        {
            get
            {
                if (!KneeRigPlugin.KneeRearFit.Value) return -1f;
                return Mathf.Clamp01(KneeRigPlugin.KneeFoldGain.Value);
            }
        }

        internal int EditedMeshes { get { return _edits.Count; } }
        internal int PatchedVerts { get; private set; }
        internal int SqueezedVerts { get; private set; }

        internal bool HasBuilt { get; private set; }

        private int _lastSmrCount = -1;
        private int _lastSmrSig;
        private int _lastScanFrame = -999;
        private readonly List<SkinnedMeshRenderer> _transientSkips = new List<SkinnedMeshRenderer>();

        // A garment can be ready while the renderer for the body is still shared.
        // HasBuilt describes a build attempt, never coverage of the body itself.
        private Edit _bodyEdit;
        private SkinnedMeshRenderer _body;
        private string _bodyFailure;
        private int _bodyMeshId, _bodyReason;
        private string _lastFailure;
        private int _lastFailureFrame, _lastFailureMeshId;
        private int _waitingEpoch, _waitingMeshId, _waitingVertices;
        private bool BodyBound { get { return _bodyEdit != null && OwnsSlot(_bodyEdit); } }

        // ------------------------------------------------------------------
        // lifecycle
        // ------------------------------------------------------------------
        internal bool Ensure(SideMap s, HcRig rig, Transform root)
        {
            // Weights are edited IN PLACE on the mesh the renderer already uses. Copying
            // the mesh is not an option: Object.Instantiate(Mesh) drops blendShapes on
            // Unity 5.6, which made the body vanish and broke HSPE's BlendShapesEditor.
            if (s == null || rig == null || !rig.Built || root == null) return false;

            // A live ABMX slider moved the isotropic frame: the bindposes and the 3-D
            // bridge are derived from PivotFRestInHip, so they must be rebuilt immediately.
            if (NeedsRebuild(rig))
            {
                ResetMeshes();
                HasBuilt = false;
                _lastBuildFrame = -999;
            }
            if (CanReuseBuild(root)) return HasUsableSkin;

            // Studio swaps some meshes at runtime; rebuilding every frame would allocate
            // without bound, so a revert is repaired after a brief throttle.
            if (ShouldThrottleBuild(HasBuilt, _edits.Count, _lastBuildFrame))
                return false;

            _lastBuildFrame = Time.frameCount;
            Build(s, rig, root);
            return HasUsableSkin;
        }

        internal bool ForceBuild(SideMap s, HcRig rig, Transform root)
        {
            if (s == null || rig == null || !rig.Built || root == null) return false;
            _lastBuildFrame = Time.frameCount;
            Build(s, rig, root);
            return HasUsableSkin;
        }

        private bool HasUsableSkin
        {
            get { return ReferenceEquals(_body, null) ? _edits.Count > 0 : BodyBound; }
        }

        internal bool NeedsRebuild(HcRig rig)
        {
            if (!HasBuilt || rig == null) return false;
            if (_builtBindVersion != rig.BindVersion || RearGain != RequestedRearGain) return true;
            if (RearContour != (CreaseFit && KneeRigPlugin.KneeSmoothMotion.Value && KneeRigPlugin.KneeRearContour.Value)) return true;
            if (RearGain > 0f && CreaseFit != KneeRigPlugin.KneeCreaseFit.Value) return true;
            for (int i = 0; i < _edits.Count; i++)
            {
                Edit e = _edits[i];
                if (e.FTBone != rig.KneeF || e.BTBone != rig.KneeB) return true;
            }
            return false;
        }

        // A pending body may keep its garment edits while it is unsafe to write.
        // Do not tear down both legs on every frame just to poll for ownership.
        internal bool CanReuseBuild(Transform root)
        {
            if (_bodyEdit != null && !BodyBound) return false;
            if (_bodyReason != FailNone && Time.frameCount - _lastScanFrame >= SceneScanIntervalFrames)
            {
                if (_body == null) return false;
                Mesh m = _body.sharedMesh;
                if ((m != null ? m.GetInstanceID() : 0) != _bodyMeshId) return false;
                // Some loaders populate the same mesh in place. Its ID and the
                // renderer signature do not change when the data arrives.
                if (_bodyReason == FailNoData && m != null && m.isReadable)
                {
                    MeshRecord rec;
                    Transform[] bones;
                    if (TryReadBinding(_body, out rec, out bones))
                    {
                        m.GetBindposes(_bindposeScratch);
                        m.GetBoneWeights(_liveRows);
                        if (_bindposeScratch.Count == bones.Length && _liveRows.Count > 0
                            && _liveRows.Count == m.vertexCount) return false;
                    }
                }
            }
            return CheckEditsValid(HasBuilt, _edits, _lastSmrCount, ref _lastScanFrame, _lastSmrSig, _transientSkips, root);
        }

        internal string BodyBindingState()
        {
            if (!HasBuilt) return "Inactive";
            if (ReferenceEquals(_body, null)) return "NoNamedBody";
            if (_body == null) return "Removed";
            if (BodyBound) return _body.sharedMesh == _bodyEdit.Mesh ? "Bound" : "Mismatch";
            return _transientSkips.Contains(_body) || _bodyReason == FailNoData ? "Waiting" : "Unbound";
        }

        internal void AppendBodyDiagnostic(StringBuilder sb, string side)
        {
            // Read only. A dump must never refresh ownership or repair a binding.
            string state = BodyBindingState();
            if (state == "Bound")
            {
                Transform[] live = _body.bones;
                if (live == null
                    || (uint)_bodyEdit.FTIdx >= (uint)live.Length || (uint)_bodyEdit.BTIdx >= (uint)live.Length
                    || live[_bodyEdit.FTIdx] != _bodyEdit.FTBone || live[_bodyEdit.BTIdx] != _bodyEdit.BTBone)
                    state = "Mismatch";
            }
            int users;
            _sceneMeshRefCount.TryGetValue(_bodyMeshId, out users);
            sb.AppendFormat(CultureInfo.InvariantCulture,
                "RIG_KNEE_BIND side={0} state={1} smrId={2} meshId={3} cachedUsers={4} reason={5} code={6} buildFrame={7} ring={8} ramp={9:F5} lastFailure={10} lastFailureFrame={11} lastFailureMeshId={12}",
                side, state, _body != null ? _body.GetInstanceID() : 0, _bodyMeshId, users,
                _bodyFailure ?? "None", _bodyReason, _lastBuildFrame, _bodyEdit != null ? _bodyEdit.Patched : 0,
                _bodyEdit != null ? _bodyEdit.LastRamp : -1f, _lastFailure ?? "None", _lastFailureFrame,
                _lastFailureMeshId).AppendLine();
        }

        // ------------------------------------------------------------------
        // build
        // ------------------------------------------------------------------
        private void Build(SideMap s, HcRig rig, Transform root)
        {
            ResetMeshes();

            // An outfit can lack a body envelope. A rebuild must still evict
            // the old pose when the taper and calf depth switch together.
            rig.InvalidatePoseCache();
            RearGain = RequestedRearGain;
            CreaseFit = RearGain > 0f && KneeRigPlugin.KneeCreaseFit.Value;
            RearContour = CreaseFit && KneeRigPlugin.KneeSmoothMotion.Value && KneeRigPlugin.KneeRearContour.Value;
            int patched = 0;
            int fixedVerts = 0;
            int scanned = 0;
            int[] reasons = new int[10];
            StringBuilder fails = new StringBuilder();

            SkinnedMeshRenderer[] all = root.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            HcSkin.ObserveRenderers(all);
            _lastSmrCount = all.Length;
            _lastSmrSig = MeshSource.ComputeSmrSig(all);
            _lastScanFrame = Time.frameCount;
            Array.Sort(all, CompareByName);

            // Patch o_body_a first: it is the geometric ground truth of the ring field, it
            // resolves the 3-D bridge, and the garments align to its ramp-1 weights.
            BodyKneeRef bodyRef = null;
            int bodyArrIdx = FindBodyRenderer(all);
            if (bodyArrIdx >= 0)
            {
                scanned++;
                _body = all[bodyArrIdx];
                Mesh mesh = _body.sharedMesh;
                _bodyMeshId = mesh == null ? 0 : mesh.GetInstanceID();
                int bReason;
                Edit bodyEdit = TryPatch(_body, s, rig, null, out bodyRef, out bReason);
                if (bodyEdit != null)
                {
                    _bodyEdit = bodyEdit;
                    if (DumpHistory.Enabled && _waitingEpoch == DumpHistory.Epoch)
                        DumpHistory.Record("BodyBinding", _body, mesh, "Bound", _waitingMeshId, _waitingVertices, s.Side);
                    _waitingEpoch = 0;
                    _edits.Add(bodyEdit);
                    patched += bodyEdit.Patched;
                    fixedVerts += bodyEdit.FixedVerts;
                }
                else
                {
                    C2 = null;
                    _bodyReason = bReason;
                    if (bReason == FailShared || bReason == FailUnreadable || bReason == FailCommit)
                        _transientSkips.Add(_body);
                    if (_bodyFailure == null)
                        _bodyFailure = mesh == null ? "NoMesh" : FailureName(bReason);
                    _lastFailure = _bodyFailure;
                    _lastFailureFrame = Time.frameCount;
                    _lastFailureMeshId = _bodyMeshId;
                    if (DumpHistory.Enabled)
                    {
                        DumpHistory.Record("BodyBinding", _body, mesh, _bodyFailure, side: s.Side, code: bReason);
                        _waitingEpoch = DumpHistory.Epoch;
                        _waitingMeshId = _bodyMeshId;
                        _waitingVertices = mesh == null ? -1 : mesh.vertexCount;
                    }
                    if (bReason >= 0 && bReason < reasons.Length) reasons[bReason]++;
                    if (fails.Length < 700)
                    {
                        bool rd = all[bodyArrIdx].sharedMesh != null && all[bodyArrIdx].sharedMesh.isReadable;
                        fails.Append(' ').Append(all[bodyArrIdx].name).Append(':')
                             .Append(bReason).Append(rd ? "R" : "U");
                    }
                }
            }

            for (int i = 0; i < all.Length; i++)
            {
                if (i == bodyArrIdx) continue;
                SkinnedMeshRenderer smr = all[i];
                if (smr == null) continue;
                scanned++;
                int reason;
                BodyKneeRef unusedRef;
                Edit e = TryPatch(smr, s, rig, bodyRef, out unusedRef, out reason);
                if (e == null)
                {
                    if (reason == FailShared || reason == FailUnreadable)
                        _transientSkips.Add(smr);
                    if (reason >= 0 && reason < reasons.Length) reasons[reason]++;
                    if (fails.Length < 700)
                    {
                        bool rd = smr.sharedMesh != null && smr.sharedMesh.isReadable;
                        fails.Append(' ').Append(smr.name).Append(':')
                             .Append(reason).Append(rd ? "R" : "U");
                    }
                    continue;
                }
                _edits.Add(e);
                patched += e.Patched;
                fixedVerts += e.FixedVerts;
            }

            _lastSmrSig = MeshSource.ComputeSmrSig(all);
            PatchedVerts = patched;
            SqueezedVerts = fixedVerts;
            _builtBindVersion = rig.BindVersion;

            HasBuilt = true;
            if ((!_logged || _lastSmrSig != _loggedSig) && _edits.Count > 0)
            {
                _logged = true;
                _loggedSig = _lastSmrSig;
                float topF = 0f;
                float topB = 0f;
                for (int i = 0; i < _edits.Count; i++)
                {
                    if (_edits[i].MaxFT > topF) topF = _edits[i].MaxFT;
                    if (_edits[i].MaxFB > topB) topB = _edits[i].MaxFB;
                }
                KneeRigPlugin.LogRuntime(string.Format(CultureInfo.InvariantCulture,
                    "[HCSkin] {0} HC-Conserved meshes={1}/{2} ringVerts={3} fixedVerts={4} maxF={5:F3} maxB={6:F3} thighL={7:F4} girth={8:F5} rzHip={9:F5} | skip unreadable={10} noBones={11} noThigh={12} noRigBone={13} shared={14} noData={15} noVert={16} calfOnlySock={17}",
                    s.Side, _edits.Count, scanned, patched, fixedVerts, topF, topB,
                    rig.ThighLen, rig.GirthRatio, rig.RzHip,
                    reasons[FailUnreadable], reasons[FailNoBones], reasons[FailNoKneeBone],
                    reasons[FailNoRigBone], reasons[FailShared], reasons[FailNoData],
                    reasons[FailNoVert], reasons[FailCalfOnlySock]));
                if (fails.Length > 0)
                    KneeRigPlugin.LogRuntime("[HCSkin] " + s.Side + " skipped:" + fails.ToString()
                        + "   (码 1=不可读 2=骨数限制 3=缺大腿骨 4=缺rig骨 5=绑定不可用 6=无数据 7=无可转顶点 8=提交失败 9=权重不足; R=可读 U=不可读)");
                for (int i = 0; i < _edits.Count; i++)
                {
                    Edit e = _edits[i];
                    KneeRigPlugin.LogRuntime(string.Format(CultureInfo.InvariantCulture,
                        "[HCSkin] {0}   mesh={1} ring={2} fixed={3} preMaxThigh={4:F4} ft={5} bt={6} | calf {7:F3}->{8:F3} thigh {9:F3}->{10:F3} F={11:F3} B={12:F3}",
                        s.Side, e.MeshName, e.Patched, e.FixedVerts, e.PreMaxThigh,
                        e.FTIdx, e.BTIdx, e.PreCalf, e.PostCalf, e.PreThigh, e.PostThigh,
                        e.PostF, e.PostB));
                }
            }

            // Contributed by T佬 (KK_BodyRigEnhance): fallback calibration for custom-named bodies
            // (when no "o_body_a" mesh was patched) so BridgeF/B and RestHip/Knee/AnkleRot still calibrate.
            if (!BodyBound && s != null && rig != null && root != null)
                CalibrateRigFromCustomBody(rig, s.Side, root);
        }

        // Contributed by T佬 (KK_BodyRigEnhance): calibrate HcRig rest rotations and 3-D bridges
        // from the largest readable non-shadow/non-silhouette body SMR containing cf_s_thigh03 + cf_s_leg01.
        private static void CalibrateRigFromCustomBody(HcRig rig, string side, Transform root)
        {
            if (rig == null || string.IsNullOrEmpty(side) || root == null) return;
            string thighName = "cf_s_thigh03_" + side;
            string calfName = "cf_s_leg01_" + side;
            string footName = "cf_j_foot_" + side;

            SkinnedMeshRenderer bestSmr = null;
            int bestVerts = 0;
            SkinnedMeshRenderer[] all = root.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            for (int i = 0; i < all.Length; i++)
            {
                SkinnedMeshRenderer smr = all[i];
                if (smr == null || smr.sharedMesh == null || !smr.sharedMesh.isReadable) continue;
                string n = smr.name ?? "";
                if (n.IndexOf("silhouette", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                if (n.IndexOf("shadow", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                int vc = smr.sharedMesh.vertexCount;
                if (vc <= bestVerts) continue;
                Transform[] bones = smr.bones;
                if (bones == null || bones.Length == 0) continue;
                if (FindBoneExact(bones, thighName) < 0 || FindBoneExact(bones, calfName) < 0) continue;
                bestSmr = smr;
                bestVerts = vc;
            }
            if (bestSmr == null) return;

            Transform[] b = bestSmr.bones;
            Matrix4x4[] bp = bestSmr.sharedMesh.bindposes;
            if (b == null || bp == null || bp.Length != b.Length) return;

            int thighIdx = FindBoneExact(b, thighName);
            int calfIdx = FindBoneExact(b, calfName);
            int waist2Idx = FindBoneExact(b, "cf_s_waist02");
            int footIdx = FindBoneExact(b, footName);
            if (thighIdx < 0 || calfIdx < 0) return;

            Matrix4x4 calfInKnee = rig.CalfInKnee;
            Matrix4x4 thighInHip = rig.Thigh3LocalInHip;
            Matrix4x4 footInAnkle = rig.FootInAnkle;

            Quaternion qThighBind = HcMath.PolarRotation(bp[thighIdx]);
            Quaternion qCalfBind = HcMath.PolarRotation(bp[calfIdx]);
            Quaternion qKneeRest = HcMath.QuatMul(
                HcMath.QuatMul(qThighBind, HcMath.QuatInv(qCalfBind)),
                HcMath.QuatInv(HcMath.PolarRotation(calfInKnee)));
            qKneeRest = HcMath.QuatNorm(qKneeRest.x, qKneeRest.y, qKneeRest.z, qKneeRest.w);
            rig.SetRestKneeRot(qKneeRest);

            if (waist2Idx >= 0)
            {
                Quaternion qWaistBind = HcMath.PolarRotation(bp[waist2Idx]);
                Quaternion qHipRest = HcMath.QuatMul(
                    HcMath.QuatMul(qWaistBind, HcMath.QuatInv(qThighBind)),
                    HcMath.QuatInv(rig.ThighReferenceRotation(thighInHip, false)));
                rig.SetRestHipRot(HcMath.QuatNorm(qHipRest.x, qHipRest.y, qHipRest.z, qHipRest.w));
            }
            if (footIdx >= 0 && footInAnkle != Matrix4x4.identity)
            {
                Quaternion qFootBind = HcMath.PolarRotation(bp[footIdx]);
                Quaternion qRel = HcMath.QuatMul(qCalfBind, HcMath.QuatInv(qFootBind));
                Quaternion qAnkRest = HcMath.QuatMul(
                    HcMath.PolarRotation(calfInKnee),
                    HcMath.QuatMul(qRel, HcMath.QuatInv(HcMath.PolarRotation(footInAnkle))));
                rig.SetRestAnkleRot(HcMath.QuatNorm(qAnkRest.x, qAnkRest.y, qAnkRest.z, qAnkRest.w));
            }

            Matrix4x4 calfRestInHip = rig.RestCalfInHip(qKneeRest);
            Matrix4x4 relInHip = (thighInHip * bp[thighIdx]) * HcMath.Inverse(calfRestInHip * bp[calfIdx]);
            Matrix4x4 dF = HcMath.Inverse(rig.PivotFRestInHip) * relInHip * rig.PivotFRestInHip;
            Matrix4x4 dB = HcMath.Inverse(rig.PivotBRestInHip) * relInHip * rig.PivotBRestInHip;
            Vector3 pF, pB, sF, sB;
            Quaternion qF, qB;
            HcMath.DecomposeTrs(dF, out pF, out qF, out sF);
            HcMath.DecomposeTrs(dB, out pB, out qB, out sB);
            rig.SetBridgeF(pF, qF, sF);
            rig.SetBridgeB(pB, qB, sB);
        }

        private static int FindBoneExact(Transform[] bones, string exactName)
        {
            for (int i = 0; i < bones.Length; i++)
                if (bones[i] != null && string.Equals(bones[i].name, exactName, StringComparison.Ordinal))
                    return i;
            return -1;
        }

        internal static int CompareByName(SkinnedMeshRenderer a, SkinnedMeshRenderer b)
        {
            if (a == null) return b == null ? 0 : 1;
            if (b == null) return -1;
            return string.Compare(a.name, b.name, StringComparison.Ordinal);
        }

        private const int FailNone = 0;
        private const int FailUnreadable = 1;
        private const int FailNoBones = 2;
        private const int FailNoKneeBone = 3;
        private const int FailNoRigBone = 4;
        private const int FailShared = 5;
        private const int FailNoData = 6;
        private const int FailNoVert = 7;
        private const int FailCommit = 8;
        private const int FailCalfOnlySock = 9;

        private static string FailureName(int reason)
        {
            switch (reason)
            {
                case FailUnreadable: return "Unreadable";
                case FailNoBones: return "BoneLimit";
                case FailNoKneeBone: return "MissingThigh";
                case FailNoRigBone: return "MissingRig";
                case FailShared: return "BindingUnavailable";
                case FailNoData: return "IncompleteData";
                case FailNoVert: return "EmptyRing";
                case FailCommit: return "CommitRejected";
                case FailCalfOnlySock: return "InsufficientWeights";
                default: return "Unknown";
            }
        }

        /// <summary>
        /// Resolve the pool bones.  `cf_s_leg02` / `cf_s_thigh02` are part of the pool even
        /// though they receive no helper rotation: they are what the stage-2a audit found
        /// pinning the Koikatsu knee ring.
        /// </summary>
        private static void ResolveKeyBones(Transform[] bones, int maxLen, SideMap s,
            out int calfIdx, out int thighIdx, out int thigh1Idx, out int kneeFIdx, out int kneeBIdx,
            out int leg2Idx, out int thigh2Idx)
        {
            calfIdx = -1;
            thighIdx = -1;
            thigh1Idx = -1;
            kneeFIdx = -1;
            kneeBIdx = -1;
            leg2Idx = -1;
            thigh2Idx = -1;
            int lim = bones != null ? Math.Min(bones.Length, maxLen) : 0;
            for (int i = 0; i < lim; i++)
            {
                Transform b = bones[i];
                if (b == null) continue;
                // Reference equality is the normal case, but a character can be rebuilt
                // from a different transform instance than the one
                // ExpressionBone.dictBone hands us. Bone names are unique inside a
                // character, so a name match is a safe fallback. Guard each slot with
                // `< 0` and cap at stock length so trailing/released helper slots can
                // never overwrite a stock key bone index.
                if (calfIdx < 0 && SameBone(b, s.CalfS)) { calfIdx = i; continue; }
                if (thigh1Idx < 0 && SameBone(b, s.ThighS1)) { thigh1Idx = i; continue; }
                if (thighIdx < 0 && SameBone(b, s.ThighS3)) { thighIdx = i; continue; }
                if (thigh2Idx < 0 && SameBone(b, s.ThighS2)) { thigh2Idx = i; continue; }
                if (leg2Idx < 0 && SameBone(b, s.CalfS2)) { leg2Idx = i; continue; }
                if (kneeFIdx < 0 && SameBone(b, s.KneeF)) { kneeFIdx = i; continue; }
                if (kneeBIdx < 0 && SameBone(b, s.KneeB)) { kneeBIdx = i; continue; }

                string bn = b.name;
                if (bn == null) continue;
                if (calfIdx < 0 && bn == "cf_s_leg01_" + s.Side) calfIdx = i;
                else if (thighIdx < 0 && bn == "cf_s_thigh03_" + s.Side) thighIdx = i;
                else if (thigh2Idx < 0 && bn == "cf_s_thigh02_" + s.Side) thigh2Idx = i;
                else if (leg2Idx < 0 && bn == "cf_s_leg02_" + s.Side) leg2Idx = i;
                else if (kneeFIdx < 0 && bn == "cf_d_kneeF_" + s.Side) kneeFIdx = i;
                else if (kneeBIdx < 0 && bn == "cf_s_kneeB_" + s.Side) kneeBIdx = i;
            }
        }

        private readonly KneePacker _packer = new KneePacker();

        private static bool CanCloneSharedLegGarment(SkinnedMeshRenderer smr, Mesh src, SideMap s, bool manyBones)
        {
            if (smr == null || src == null || !src.isReadable) return false;
            if (string.Equals(smr.name, "o_body_a", StringComparison.OrdinalIgnoreCase)) return false;
            Transform[] bones = smr.bones;
            if (bones == null || bones.Length == 0 || (!manyBones && bones.Length > 240)) return false;
            for (int i = 0; i < bones.Length; i++)
                if (bones[i] != null && bones[i].name.StartsWith("KB_", StringComparison.Ordinal)) return false;

            int calfIdx, thighIdx, thigh1Idx, kneeFIdx, kneeBIdx, leg2Idx, thigh2Idx;
            ResolveKeyBones(bones, bones.Length, s, out calfIdx, out thighIdx, out thigh1Idx,
                out kneeFIdx, out kneeBIdx, out leg2Idx, out thigh2Idx);
            if (thighIdx < 0 && thigh2Idx >= 0) thighIdx = thigh2Idx;
            if (thigh2Idx == thighIdx) thigh2Idx = -1;
            if (thighIdx < 0) return false;
            if (calfIdx < 0 && !manyBones) return false;

            BoneWeight[] bw = src.boneWeights;
            if (bw == null || bw.Length == 0) return false;
            if (calfIdx >= 0)
            {
                float preMaxThigh = 0f;
                float preMaxCalf = 0f;
                for (int v = 0; v < bw.Length; v++)
                {
                    float t = SlotWeight(bw[v], thighIdx);
                    if (thigh2Idx >= 0) t += SlotWeight(bw[v], thigh2Idx);
                    if (t > preMaxThigh) preMaxThigh = t;
                    float cf = SlotWeight(bw[v], calfIdx);
                    if (cf > preMaxCalf) preMaxCalf = cf;
                }
                if (HcMath.GarmentVerdict(preMaxThigh, preMaxCalf) == HcMath.GarmentSkipFar) return false;
            }
            return true;
        }

        // ------------------------------------------------------------------
        // the patch of ONE mesh
        // ------------------------------------------------------------------
        private Edit TryPatch(SkinnedMeshRenderer smr, SideMap s, HcRig rig,
            BodyKneeRef bodyRef, out BodyKneeRef outBodyRef, out int reason)
        {
            outBodyRef = null;
            reason = FailNone;
            Mesh src = smr.sharedMesh;
            if (src == null) { reason = FailUnreadable; return null; }
            if (!src.isReadable) { reason = FailUnreadable; return null; }

            // ICE can own an exclusive temporary copy before the first knee
            // build. Its handoff hook releases that copy at garment selection.
            // Re-read the renderer before taking any bone or weight snapshot.
            if (smr != _body && !_meshRecords.ContainsKey(src.GetInstanceID()) && IsHosiery(smr)
                && IsExclusiveMeshOwner(src, smr) && DisplayMesh(smr) == src)
            {
                if (!EnsureExclusiveGarmentMesh(smr)) { reason = FailShared; return null; }
                src = smr.sharedMesh;
                if (src == null || !src.isReadable) { reason = FailUnreadable; return null; }
            }

            bool manyBones = KneeRigPlugin.HcSupportManyBones == null || KneeRigPlugin.HcSupportManyBones.Value;
            MeshRecord existingRec;
            Transform[] bones;
            string blocked;
            if (!TryReadBinding(smr, out existingRec, out bones, out blocked))
            {
                if (smr == _body) _bodyFailure = blocked;
                if (!CanCloneSharedLegGarment(smr, src, s, manyBones) || !EnsureExclusiveGarmentMesh(smr))
                {
                    reason = FailShared;
                    return null;
                }
                src = smr.sharedMesh;
                if (!TryReadBinding(smr, out existingRec, out bones))
                {
                    reason = FailShared;
                    return null;
                }
            }
            if (!manyBones && bones.Length > 240) { reason = FailNoBones; return null; }

            Transform[] keyBones = (existingRec != null && existingRec.StockBones != null)
                ? existingRec.StockBones : bones;
            int calfIdx, thighIdx, thigh1Idx, kneeFIdx, kneeBIdx, leg2Idx, thigh2Idx;
            ResolveKeyBones(keyBones, keyBones.Length, s, out calfIdx, out thighIdx, out thigh1Idx,
                out kneeFIdx, out kneeBIdx, out leg2Idx, out thigh2Idx);

            // --- which kind of sleeve is this --------------------------------
            // thighOnly: no cf_s_leg01 slot at all (`o_socks_thighs`,
            // `o_thsocks02_thigh_L/R`).  Such a mesh must still be patched -- the two knee
            // helpers are what keep its cuff glued to the femur -- and every later step
            // has to survive calfIdx < 0.
            bool thighOnly = false;
            bool thighIsS2 = false;
            if (thighIdx < 0 && thigh2Idx >= 0)      // low-poly bodies only carry thigh02
            {
                thighIdx = thigh2Idx;
                thighIsS2 = true;
            }
            if (thigh2Idx == thighIdx) thigh2Idx = -1;
            if (thighIdx < 0) { reason = FailNoKneeBone; return null; }
            if (calfIdx < 0)
            {
                if (!manyBones) { reason = FailNoKneeBone; return null; }
                thighOnly = true;
            }

            if (rig.KneeF == null || rig.KneeB == null) { reason = FailNoRigBone; return null; }

            BoneWeight[] bw = existingRec != null ? existingRec.StockWeights : src.boneWeights;
            Matrix4x4[] bp = existingRec != null ? existingRec.CurrentBindposes : src.bindposes;
            Transform[] padded;
            if (!TryBoundPrefix(smr, src, bp, ref bones, bw, out padded)
                && existingRec == null && bp != null && bp.Length != bones.Length && smr != _body
                && HasEmptyHosieryTail(smr, bones, bp.Length, bw, src))
            {
                padded = bones;
                Array.Resize(ref bones, bp.Length);
            }
            Vector3[] origVerts = MeshSource.GetOrigVertices(src);
            Vector3[] verts = origVerts != null ? origVerts : src.vertices;
            if (bw == null || bw.Length == 0 || bp == null || bp.Length != bones.Length
                || verts == null || verts.Length < bw.Length)
            {
                reason = FailNoData;
                return null;
            }

            // ---- garment verdict (FIX 2): skip_far / sock_band / knee_garment -------
            // 1:1 with `hc_v10_clean.garment_verdict`.  A bra / a top / a skirt carries
            // no thigh weight at all -> `skip_far`.  A *high calf sock* such as the live
            // `o_socks_high01` (preMaxThigh 0.0269, preMaxCalf 0.7211) carries plenty of
            // calf weight and its cuff sits at y_std = -108.8 mm, i.e. INSIDE the knee
            // ring (-155 .. +130 mm): it must borrow the body's band weights
            // (`sock_band`), otherwise it keeps its stock skin while the body under it is
            // rebuilt and the two surfaces cross (87 / 74 / 27 / 28 triangle pairs at
            // 60 / 91.2 / 120 / 150 deg).  An over-knee sock / tight keeps its full
            // analytic field (`knee_garment`).
            //
            // A calf-less thigh sleeve (calfIdx < 0) has no calf weight to measure and
            // keeps the v1.0.0 `knee_garment` treatment unchanged.
            BoneWeight[] verdictBw = (existingRec != null && existingRec.StockWeights != null
                && existingRec.StockWeights.Length == bw.Length)
                ? existingRec.StockWeights : bw;
            float preMaxThigh = 0f;
            float preMaxCalf = 0f;
            bool sockBand = false;
            if (calfIdx >= 0)
            {
                for (int v = 0; v < verdictBw.Length; v++)
                {
                    float t = SlotWeight(verdictBw[v], thighIdx);
                    if (thigh2Idx >= 0) t += SlotWeight(verdictBw[v], thigh2Idx);
                    if (t > preMaxThigh) preMaxThigh = t;
                    float cf = SlotWeight(verdictBw[v], calfIdx);
                    if (cf > preMaxCalf) preMaxCalf = cf;
                }
                int verdict = HcMath.GarmentVerdict(preMaxThigh, preMaxCalf);
                if (verdict == HcMath.GarmentSkipFar)
                {
                    reason = FailCalfOnlySock;
                    return null;
                }
                sockBand = (verdict == HcMath.GarmentSockBand);
            }

            // Authoritative per-mesh coordinator shared by KneeL, KneeR, ElbowL, ElbowR:
            // captures authored StockWeights/StockBindposes once before any region edits.
            MeshRecord rec = EnsureMeshRecord(src, smr, bw, bp, bones, existingRec, padded);
            if (rec == null) { reason = FailNoData; return null; }
            bw = rec.StockWeights;
            bp = rec.CurrentBindposes;
            bones = rec.CurrentBones;

            // Resolve key bone indices cleanly against CurrentBones (reuses/matches Stock).
            string regionKey = "Knee" + s.Side;
            int[] avoidIdx = new int[] { calfIdx, thighIdx, thigh2Idx, leg2Idx, kneeFIdx, kneeBIdx };
            int fIdx, bIdx;
            bool reusedSlots;
            PlanRegionSlots(rec, regionKey, manyBones, avoidIdx, out fIdx, out bIdx, out reusedSlots);

            int n = rec.CurrentBones.Length;
            int outLen = Math.Max(n, Math.Max(fIdx, bIdx) + 1);
            Transform[] nb = new Transform[outLen];
            Matrix4x4[] nbp = new Matrix4x4[outLen];
            for (int i = 0; i < n; i++)
            {
                nb[i] = rec.CurrentBones[i];
                nbp[i] = rec.CurrentBindposes[i];
            }
            nb[fIdx] = rig.KneeF;
            nb[bIdx] = rig.KneeB;

            // ---- bindposes: exact, pose-free, and NOT inv(W) -------------------------
            // KB_KneeF rides KB_KneeFPivot, so its rest world is
            //     HipWorld * PivotFRestInHip       (PivotFRestInHip = isoScale * pivotPos)
            // and the inverse bindpose of a helper riding the calf bone S is
            //     inv(PivotFRestInHip) * (S's REST local in the hip) * bp[S]
            // which makes the helper's skin matrix at 0 deg EXACTLY M_S(0):
            //     HipWorld * PivotRest * inv(PivotRest) * SLocalInHip * bp[S] == W_S(0) * bp[S].
            // The calf side uses the REST calf-in-hip recovered from the renderer's own
            // (authored, pose-free) bindposes:
            //     R(bp[thigh])^-1 * R(bp[calf]) == R(kneeRest) * R(calfInKnee),
            // so a scene loaded at 150 deg cannot bake the bend into the bindpose.
            Matrix4x4 invPivotF = HcMath.Inverse(rig.PivotFRestInHip);
            Matrix4x4 invPivotB = HcMath.Inverse(rig.PivotBRestInHip);
            Matrix4x4 thighInHip = thighIsS2 ? rig.Thigh2LocalInHip : rig.Thigh3LocalInHip;
            if (thighInHip == Matrix4x4.identity)
            {
                thighIsS2 = !thighIsS2;
                thighInHip = thighIsS2 ? rig.Thigh2LocalInHip : rig.Thigh3LocalInHip;
            }
            if (thighInHip == Matrix4x4.identity) { reason = FailNoRigBone; return null; }

            Matrix4x4 calfRestInHip = rig.CalfLocalInHip;
            Quaternion qKneeRest = Quaternion.identity;
            if (calfIdx >= 0)
            {
                // PolarRotation, not MatrixRotation: a bind chain with ABMX scale is
                // SHEARED, and the plain column Gram-Schmidt answer is off by up to
                // 0.7 deg there.
                Quaternion qThighBind = HcMath.PolarRotation(bp[thighIdx]);
                Quaternion qCalfBind = HcMath.PolarRotation(bp[calfIdx]);
                qKneeRest = qThighBind * HcMath.QuatInv(qCalfBind)
                    * HcMath.QuatInv(HcMath.PolarRotation(rig.CalfInKnee));
                calfRestInHip = rig.RestCalfInHip(qKneeRest);
                nbp[fIdx] = invPivotF * calfRestInHip * bp[calfIdx];
                nbp[bIdx] = invPivotB * calfRestInHip * bp[calfIdx];
            }
            else
            {
                // A calf-less thigh sleeve has no calf source bone: both helpers carry the
                // thigh bind (`thighInHip * bp[thigh]`), exactly what `hc_v10_clean` does
                // for `o_thsocks02_thigh_L`, and the mesh needs no bridge offset.
                nbp[fIdx] = invPivotF * thighInHip * bp[thighIdx];
                nbp[bIdx] = invPivotB * thighInHip * bp[thighIdx];
            }

            // ---- UPGRADE 5: resolve the 3-D bridge from the BODY mesh ----------------
            // relInHip = (thighInHip * bp[thigh]) * inv(calfRestInHip * bp[calf]) is the
            // exact rest relation thigh03 -> leg01 in the hip's own space, so the two
            // pivot frames cancel out (left W_hip drops out completely) and the result is
            // identical whether the scene loaded straight or at 150 deg.
            if (smr == _body && calfIdx >= 0)
            {
                Matrix4x4 relInHip = (thighInHip * bp[thighIdx])
                    * HcMath.Inverse(calfRestInHip * bp[calfIdx]);
                Matrix4x4 dF = invPivotF * relInHip * rig.PivotFRestInHip;
                Matrix4x4 dB = invPivotB * relInHip * rig.PivotBRestInHip;
                Vector3 pF, pB, sF, sB;
                Quaternion qF, qB;
                HcMath.DecomposeTrs(dF, out pF, out qF, out sF);
                HcMath.DecomposeTrs(dB, out pB, out qB, out sB);
                rig.SetBridgeF(pF, qF, sF);
                rig.SetBridgeB(pB, qB, sB);

                // Pose-free rest hip & ankle local rotations from authored bindposes:
                //   R_bind_local(cf_j_thigh00) = Polar(bp[waist02]) * inv(Polar(bp[thigh])) * inv(Polar(thighInHip))
                //   R_bind_local(cf_j_leg03)   = Polar(CalfInKnee)  * (Polar(bp[calf]) * inv(Polar(bp[foot]))) * inv(Polar(FootInAnkle))
                // On a straight/neutral load HcRig keeps the live rest rotation (bit-exact
                // 0 deg identity); on a visibly posed load (> 0.5 deg) it switches to these.
                int waist2Idx = -1;
                int footIdx = -1;
                string footName = "cf_j_foot_" + s.Side;
                for (int i = 0; i < bones.Length; i++)
                {
                    if (bones[i] == null) continue;
                    string bn = bones[i].name;
                    if (waist2Idx < 0 && bn == "cf_s_waist02") waist2Idx = i;
                    else if (footIdx < 0 && bn == footName) footIdx = i;
                }
                int prevBindVer = rig.BindVersion;
                rig.SetRestKneeRot(qKneeRest);
                if (waist2Idx >= 0)
                {
                    Quaternion qWaistBind = HcMath.PolarRotation(bp[waist2Idx]);
                    Quaternion qThighBind = HcMath.PolarRotation(bp[thighIdx]);
                    Quaternion qHipRest = HcMath.QuatMul(
                        HcMath.QuatMul(qWaistBind, HcMath.QuatInv(qThighBind)),
                        HcMath.QuatInv(rig.ThighReferenceRotation(thighInHip, thighIsS2)));
                    rig.SetRestHipRot(HcMath.QuatNorm(qHipRest.x, qHipRest.y, qHipRest.z, qHipRest.w));
                }
                if (footIdx >= 0 && rig.FootInAnkle != Matrix4x4.identity)
                {
                    Quaternion qCalfBind = HcMath.PolarRotation(bp[calfIdx]);
                    Quaternion qFootBind = HcMath.PolarRotation(bp[footIdx]);
                    Quaternion qRel = HcMath.QuatMul(qCalfBind, HcMath.QuatInv(qFootBind));
                    Quaternion qAnkRest = HcMath.QuatMul(
                        HcMath.PolarRotation(rig.CalfInKnee),
                        HcMath.QuatMul(qRel, HcMath.QuatInv(HcMath.PolarRotation(rig.FootInAnkle))));
                    rig.SetRestAnkleRot(HcMath.QuatNorm(qAnkRest.x, qAnkRest.y, qAnkRest.z, qAnkRest.w));
                }
                if (rig.BindVersion != prevBindVer)
                {
                    invPivotF = HcMath.Inverse(rig.PivotFRestInHip);
                    invPivotB = HcMath.Inverse(rig.PivotBRestInHip);
                    nbp[fIdx] = invPivotF * calfRestInHip * bp[calfIdx];
                    nbp[bIdx] = invPivotB * calfRestInHip * bp[calfIdx];
                    dF = invPivotF * relInHip * rig.PivotFRestInHip;
                    dB = invPivotB * relInHip * rig.PivotBRestInHip;
                    HcMath.DecomposeTrs(dF, out pF, out qF, out sF);
                    HcMath.DecomposeTrs(dB, out pB, out qB, out sB);
                    rig.SetBridgeF(pF, qF, sF);
                    rig.SetBridgeB(pB, qB, sB);
                }
            }

            // ---- knee-local measuring frame ------------------------------------------
            // origin = knee joint, +Y proximal, +Z anterior.  The rotation comes from the
            // JOINT bone's twin (cf_s_thigh03 carries no twist -- cf_s_thigh01 is the
            // distorted one), which is exactly the frame hc_v10_clean.Body uses.  Because
            // bindposes are renderer-local, this mapping strips a rotated renderer
            // transform on its own -- o_snocks' -90 deg X bindpose needs no fudge.
            int frameIdx = thighIdx >= 0 ? thighIdx : calfIdx;
            Quaternion qFrame = HcMath.MatrixRotation(bp[frameIdx]);
            Vector3 kneeOrigin;
            if (thighOnly)
            {
                // No calf bone to read the joint off, so map the known knee point (which
                // lives in the hip frame) into this renderer's vertex space through the
                // thigh bone: inv(thighInHip * bp[thigh]) * kneeInHip.
                kneeOrigin = HcMath.Inverse(thighInHip * bp[thighIdx])
                    .MultiplyPoint3x4(rig.KneeInHipPos);
            }
            else
            {
                kneeOrigin = HcMath.Inverse(bp[calfIdx]).MultiplyPoint3x4(Vector3.zero);
            }
            Vector3 neg = qFrame * kneeOrigin;
            Matrix4x4 toFrame = HcMath.Trs(-neg, qFrame, Vector3.one);

            float tlen = rig.ThighLen;
            if (tlen < 0.05f) tlen = HcMath.NormThighLen;
            bool geomLeft = Mathf.Abs(neg.x) > 1e-4f ? (neg.x <= 0f) : (s.Side == "L");
            float xMid, xHw;
            HcMath.LatBounds(geomLeft, tlen, out xMid, out xHw);

            // Snapshot the peak weight per key bone before redistribution, so the log can
            // show whether the calf/thigh concentration actually dropped.
            KneeEnvelope profile = smr == _body ? new KneeEnvelope() : null;
            float preCalf = 0f;
            float preThigh = 0f;
            for (int v = 0; v < bw.Length; v++)
            {
                float c = SlotWeight(bw[v], calfIdx);
                if (c > preCalf) preCalf = c;
                float t = SlotWeight(bw[v], thighIdx);
                if (t > preThigh) preThigh = t;
                if (profile != null && CreaseFit)
                {
                    Vector3 point = toFrame.MultiplyPoint3x4(verts[v]);
                    profile.MeasureSection(point, HcMath.StdY(point.y, tlen),
                        t + c + (kneeBIdx >= 0 ? SlotWeight(bw[v], kneeBIdx) : 0f));
                }
            }

            if (profile != null && CreaseFit) profile.SealSection(rig.CalfDepthRatio);
            KneeEnvelope section = profile ?? Envelope;

            // Band nearest-vertex transfer is ONLY for `sockBand` garments (high-calf socks
            // whose cuff lacks thigh weight and needs to borrow the body's knee-ring weights).
            // Full knee garments (`!sockBand`, e.g. high-res `Tights`, `o_snocks`, `o_thsocks02`)
            // already carry their own smooth authored `cf_s_leg02` / `cf_s_thigh02` weights;
            // running 1-NN body copy on them overwrites those weights with o_body_a's coarse
            // 41 mm rings down to y=-190 mm, causing 2-3 mm medial/lateral calf clipping under
            // ABMX scale differences (`cf_s_leg01` vs `cf_s_leg02`).  They instead use the exact
            // same continuous C2 `PoolTargetV102` field as `o_body_a`, preserving 100% of their
            // authored non-pool calf/thigh weights.
            bool transferFromBody = sockBand
                && KneeRigPlugin.SockTransferFromBody != null
                && KneeRigPlugin.SockTransferFromBody.Value
                && bodyRef != null && bodyRef.Pts != null && bodyRef.Pts.Length > 0
                && smr != bodyRef.Smr && !IsBodyLikeMesh(smr.name);
            int fallbackIdx = calfIdx >= 0 ? calfIdx : thighIdx;
            int[] bodyToCloth = transferFromBody
                ? BuildBoneRemap(bodyRef, nb, fallbackIdx, thighIdx, thigh2Idx, leg2Idx,
                    kneeBIdx, kneeFIdx, fIdx, bIdx)
                : null;

            // A `sock_band` garment can ONLY be built from the body's band weights; with
            // the transfer disabled (config) or without a resolved body ref there is no
            // safe edit, so the sock keeps 100 % of its stock skin instead of being
            // half-rebuilt (a half-patched sock is what crosses the body).
            if (sockBand && !transferFromBody)
            {
                reason = FailCalfOnlySock;
                return null;
            }

            List<int> ring = new List<int>();
            List<BoneWeight> ringOrig = new List<BoneWeight>();
            List<BoneWeight> ringFull = new List<BoneWeight>();
            List<KneeRow> kneeRows = new List<KneeRow>();
            List<float> ringT3 = new List<float>();
            List<float> ringL1 = new List<float>();
            List<float> ringKf = new List<float>();
            List<float> ringKb = new List<float>();
            // Collect the body reference alongside the identical packed target.
            List<Vector3> bodyPts = smr == _body ? new List<Vector3>() : null;
            List<int> bodyR1Idx = smr == _body ? new List<int>() : null;
            List<float> bodyR1Wt = smr == _body ? new List<float>() : null;
            int patched = 0;
            int fixedVerts = 0;
            float maxFT = 0f;
            float maxFB = 0f;
            C2Field c2 = PrepareC2(s, rig, smr, src, bones, bp, bw, verts, thighIdx, sockBand);
            List<float> ringC2 = c2 != null && !thighIsS2 ? new List<float>() : null;
            bool hasC2 = false;

            for (int v = 0; v < bw.Length; v++)
            {
                BoneWeight origW = bw[v];
                Vector3 p = toFrame.MultiplyPoint3x4(verts[v]);
                float yStd = HcMath.StdY(p.y, tlen);
                float zStd = p.z;

                float wClothLeg = SlotWeight(origW, calfIdx)
                    + SlotWeight(origW, thighIdx)
                    + (kneeBIdx >= 0 ? SlotWeight(origW, kneeBIdx) : 0f);
                if (profile != null) profile.Sample(p.x - xMid, yStd, zStd, wClothLeg);
                if (transferFromBody
                    && HcMath.GarmentBandHit(yStd, p.x, p.z, wClothLeg))
                {
                    int bv = FindNearestBodyVert(p, bodyRef.Pts,
                        HcMath.GmNear * HcMath.GmNear);
                    if (bv >= 0)
                    {
                        BoneWeight full = RemapBoneWeight(bv, bodyRef.R1Idx,
                            bodyRef.R1Wt, bodyToCloth, fallbackIdx);
                        ring.Add(v);
                        ringOrig.Add(origW);
                        ringFull.Add(full);
                        kneeRows.Add(KneeRow.Transferred);
                        if (ringC2 != null) ringC2.Add(0f);
                        ringT3.Add(0f);
                        ringL1.Add(0f);
                        ringKf.Add(0f);
                        ringKb.Add(0f);
                        patched++;
                        float mf = SlotWeight(full, fIdx);
                        float mb = SlotWeight(full, bIdx);
                        if (mf > maxFT) maxFT = mf;
                        if (mb > maxFB) maxFB = mb;
                        continue;
                    }
                }

                // FIX 2: a `sock_band` garment is edited ONLY inside the band.  Its
                // ankle, its lower calf and its cuff outside the corridor come back
                // bit-identical to their stock weights, exactly like
                // `GarmentKneeRef.transfer` (the foot weld is untouched by construction).
                if (sockBand) continue;

                // ---- v1.0.2 3-D pool recycling: targets once, packing per ramp ---------
                float wT3 = SlotWeight(origW, thighIdx);
                float wL1 = SlotWeight(origW, calfIdx);
                float wKf0 = SlotWeight(origW, kneeFIdx);
                float wKb0 = SlotWeight(origW, kneeBIdx);
                float t3, l1, kf, kb;
                if (!HcMath.PoolTargetV102(p.x, yStd, zStd, xMid, xHw,
                        wT3, wL1, wKf0, wKb0, rig.BridgeFScale.y, rig.RzHip,
                        out t3, out l1, out kf, out kb))
                    continue;

                if (RearGain > 0f)
                    HcMath.RearTaper(yStd, zStd, rig.RzHip, ref t3, ref l1, RearGain, CreaseFit, RearContour);
                // Resolve the four available slots first. A missing thigh
                // slot may not displace an unrelated leg or garment influence.
                int cnt = _packer.PackOne(origW, t3, l1, kf, kb, 1f,
                    thighIdx, calfIdx, kneeFIdx, kneeBIdx, fIdx, bIdx);
                Vector2 move;
                if (CreaseFit && section != null && cnt > 0 && section.TransferAt(p, yStd, RearGain, out move))
                {
                    BoneWeight baseline = _packer.PackedWeight(cnt);
                    float thigh = SlotWeight(baseline, thighIdx);
                    float calf = SlotWeight(baseline, calfIdx);
                    float back = SlotWeight(baseline, bIdx);
                    if (calf > 0f && back > 0f)
                    {
                        float budget = thigh + calf + back;
                        kf = SlotWeight(baseline, fIdx);
                        float pool = budget + kf;
                        t3 = thigh > 0f || cnt < 4 ? Mathf.Clamp(thigh + move.x * pool, 0f, budget) : 0f;
                        l1 = Mathf.Clamp(calf + move.y * pool, 0f, budget - t3);
                        kb = budget - t3 - l1;
                        cnt = _packer.PackOne(baseline, t3, l1, kf, kb, 1f,
                            thighIdx, calfIdx, fIdx, bIdx, fIdx, bIdx);
                    }
                }
                ring.Add(v);
                ringOrig.Add(origW);
                // SlotWeight sums repeated source slots in PackOne order.
                // A constant row must have no old or new knee share and zero
                // thigh/calf delta. Equal packed endpoints alone are insufficient.
                bool invariant = thighIdx != calfIdx && kf == 0f && kb == 0f
                    && wKf0 == 0f && wKb0 == 0f && t3 == wT3 && l1 == wL1;
                kneeRows.Add(invariant ? KneeRow.Constant : KneeRow.Analytic);
                ringT3.Add(t3);
                ringL1.Add(l1);
                ringKf.Add(kf);
                ringKb.Add(kb);
                patched++;
                if (HasFixedSlot(origW, thigh2Idx, leg2Idx, kneeFIdx, thighIdx, calfIdx, kneeBIdx))
                    fixedVerts++;

                // Share the exact ramp-1 result with the single-region composer.
                BoneWeight fullBw1 = _packer.PackedWeight(cnt);
                if (cnt != 0 && ringC2 != null)
                {
                    float gain = c2.Gain(v);
                    if (C2Transfer.Apply(ref fullBw1, fIdx, thighIdx, gain) > 0f)
                    {
                        ringC2.Add(gain);
                        hasC2 = true;
                    }
                    else ringC2.Add(0f);
                }
                else if (ringC2 != null) ringC2.Add(0f);
                BoneWeight target = cnt == 0 ? origW : fullBw1;
                float fT = SlotWeight(target, fIdx), fB = SlotWeight(target, bIdx);
                if (fT > maxFT) maxFT = fT;
                if (fB > maxFB) maxFB = fB;
                ringFull.Add(target);
                // This is the same GM corridor used by the body lookup.
                // Keep fullBw1 (including its zero row when cnt == 0), since
                // the old reference stored the packed row even in that case.
                if (bodyPts != null && !(yStd < HcMath.GmBodyLo || yStd > HcMath.GmBodyHi
                    || p.x * p.x + p.z * p.z >= HcMath.GmBandR2))
                {
                    float wk = SlotWeight(origW, calfIdx) + SlotWeight(origW, thighIdx)
                        + (kneeBIdx >= 0 ? SlotWeight(origW, kneeBIdx) : 0f)
                        + SlotWeight(origW, fIdx) + SlotWeight(origW, bIdx);
                    if (!(wk < HcMath.GmLegW))
                    {
                        bodyPts.Add(p);
                        for (int k = 0; k < 4; k++)
                        {
                            bodyR1Idx.Add(k < cnt ? SlotBone(fullBw1, k) : 0);
                            bodyR1Wt.Add(k < cnt ? SlotWeightAt(fullBw1, k) : 0f);
                        }
                    }
                }
            }

            if (patched == 0)
            {
                DiscardEmptyMeshRecord(src);
                reason = FailNoVert;
                return null;
            }

            int[] ringArr = ring.ToArray();
            BoneWeight[] ringOrigArr = ringOrig.ToArray();
            Edit edit = new Edit();
            edit.Smr = smr;
            edit.Mesh = src;
            edit.OriginalWeights = rec.StockWeights;
            edit.RingIndices = ringArr;
            edit.RingOrigBw = ringOrigArr;
            edit.RingFullBw = ringFull.ToArray();
            edit.Packer = _packer;
            edit.KneeRows = kneeRows.ToArray();
            if (hasC2) edit.C2Gain = ringC2.ToArray();
            edit.RingT3 = ringT3.ToArray();
            edit.RingL1 = ringL1.ToArray();
            edit.RingKf = ringKf.ToArray();
            edit.RingKb = ringKb.ToArray();
            edit.FTIdx = fIdx;
            edit.BTIdx = bIdx;
            edit.FTBone = rig.KneeF;
            edit.BTBone = rig.KneeB;
            edit.ThighIdx = thighIdx;
            edit.CalfIdx = calfIdx;
            edit.KneeFIdx = kneeFIdx;
            edit.KneeBIdx = kneeBIdx;
            edit.RegionKey = regionKey;
            edit.MeshName = smr.name;
            edit.Patched = patched;
            edit.FixedVerts = fixedVerts;
            edit.PreCalf = preCalf;
            edit.PreThigh = preThigh;
            edit.PostCalf = preCalf;
            edit.PostThigh = preThigh;
            edit.PostF = maxFT;
            edit.PostB = maxFB;
            edit.MaxFT = maxFT;
            edit.MaxFB = maxFB;
            edit.PreMaxThigh = preMaxThigh;
            edit.PoolBones = CreatePool(thighIdx, calfIdx, kneeFIdx, kneeBIdx, fIdx, bIdx);
            edit.LastRamp = 0f;
            if (!CommitRegion(rec, edit, reusedSlots, nbp[fIdx], nbp[bIdx]))
            {
                reason = FailCommit;
                return null;
            }

            if (RearContour)
                _kneePose.Bind(edit, verts, toFrame, s.Side == "L", true, smr == _body,
                    bodyRef != null && (transferFromBody || !sockBand));

            if (profile != null)
            {
                profile.Finish();
                Envelope = profile;
            }
            if (bodyPts != null)
            {
                BodyKneeRef bref = new BodyKneeRef();
                bref.Smr = smr;
                bref.Bones = rec.CurrentBones;
                bref.FTIdx = fIdx;
                bref.BTIdx = bIdx;
                bref.Pts = bodyPts.ToArray();
                bref.R1Idx = bodyR1Idx.ToArray();
                bref.R1Wt = bodyR1Wt.ToArray();
                outBodyRef = bref;
            }
            return edit;
        }

        /// <summary>Does this vertex carry a slot that the packer must not drop?</summary>
        private static bool HasFixedSlot(BoneWeight w, int thigh2Idx, int leg2Idx, int kneeFIdx,
            int thighIdx, int calfIdx, int kneeBIdx)
        {
            if (thigh2Idx >= 0 && SlotWeight(w, thigh2Idx) > 1e-6f) return true;
            if (leg2Idx >= 0 && SlotWeight(w, leg2Idx) > 1e-6f) return true;
            if (kneeFIdx >= 0 && SlotWeight(w, kneeFIdx) > 1e-6f) return true;
            for (int sl = 0; sl < 4; sl++)
            {
                int bi = SlotBone(w, sl);
                float wt = SlotWeightAt(w, sl);
                if (wt <= 0f) continue;
                if (bi == thighIdx || (calfIdx >= 0 && bi == calfIdx)
                    || (thigh2Idx >= 0 && bi == thigh2Idx) || (leg2Idx >= 0 && bi == leg2Idx)
                    || (kneeFIdx >= 0 && bi == kneeFIdx) || (kneeBIdx >= 0 && bi == kneeBIdx))
                    continue;
                return true;
            }
            return false;
        }

        internal static bool IsBodyLikeMesh(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            return string.Equals(name, "o_body_a", StringComparison.Ordinal)
                || string.Equals(name, "n_body_silhouette", StringComparison.Ordinal)
                || string.Equals(name, "o_shadowcaster", StringComparison.Ordinal);
        }

        /// <summary>
        /// body-mesh slot -> garment slot.  Name matching covers the four stock bones
        /// (thigh02 / thigh03 / leg01 / leg02) and both helpers; the keyword fallback folds
        /// cf_d_kneeF / cf_s_kneeB onto the slots this garment actually carries, so
        /// `o_snocks` (tights) and `o_thsocks02` (over-knee socks) get the same girth
        /// conservation as the body.
        /// </summary>
        private static int[] BuildBoneRemap(BodyKneeRef bodyRef, Transform[] dstBones,
            int dstCalfIdx, int dstThighIdx, int dstThigh2Idx, int dstLeg2Idx,
            int dstKneeBIdx, int dstKneeFIdx, int dstFTIdx, int dstBTIdx)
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
                        if (SameBone(dstBones[j], sb)) { found = j; break; }
                    }
                    if (found < 0)
                    {
                        string bn = sb.name;
                        if (bn.IndexOf("KB_KneeF", StringComparison.Ordinal) >= 0) found = dstFTIdx;
                        else if (bn.IndexOf("KB_KneeB", StringComparison.Ordinal) >= 0) found = dstBTIdx;
                        else if (bn.IndexOf("cf_s_kneeB", StringComparison.Ordinal) >= 0) found = dstKneeBIdx;
                        else if (bn.IndexOf("cf_d_kneeF", StringComparison.Ordinal) >= 0) found = dstKneeFIdx;
                        else if (bn.IndexOf("cf_s_thigh02", StringComparison.Ordinal) >= 0) found = dstThigh2Idx;
                        else if (bn.IndexOf("cf_s_leg02", StringComparison.Ordinal) >= 0) found = dstLeg2Idx;
                        else if (bn.IndexOf("cf_s_thigh0", StringComparison.Ordinal) >= 0) found = dstThighIdx;
                        else if (bn.IndexOf("cf_s_leg0", StringComparison.Ordinal) >= 0) found = dstCalfIdx;
                    }
                }
                map[i] = found >= 0 ? found : dstCalfIdx;
            }
            return map;
        }

        internal static int FindNearestBodyVert(Vector3 p, Vector3[] pts, float maxDistSq)
        {
            int best = -1;
            float bestD2 = maxDistSq;
            for (int i = 0; i < pts.Length; i++)
            {
                Vector3 d = pts[i] - p;
                float d2 = d.x * d.x + d.y * d.y + d.z * d.z;
                if (d2 < bestD2)
                {
                    bestD2 = d2;
                    best = i;
                }
            }
            return best;
        }

        private static BoneWeight RemapBoneWeight(int bv,
            int[] srcIdx, float[] srcWt, int[] map, int fallbackIdx)
        {
            int[] idx = new int[4];
            float[] wt = new float[4];
            int count = 0;
            for (int s = 0; s < 4; s++)
            {
                float w = srcWt[bv * 4 + s];
                if (w <= 0f) continue;
                int bi = srcIdx[bv * 4 + s];
                int mapped = (bi >= 0 && bi < map.Length) ? map[bi] : fallbackIdx;
                int existing = -1;
                for (int k = 0; k < count; k++)
                {
                    if (idx[k] == mapped) { existing = k; break; }
                }
                if (existing >= 0)
                {
                    wt[existing] += w;
                }
                else if (count < 4)
                {
                    idx[count] = mapped;
                    wt[count] = w;
                    count++;
                }
                else
                {
                    wt[0] += w;
                }
            }
            BoneWeight res = new BoneWeight();
            if (count > 0) { res.boneIndex0 = idx[0]; res.weight0 = wt[0]; }
            if (count > 1) { res.boneIndex1 = idx[1]; res.weight1 = wt[1]; }
            if (count > 2) { res.boneIndex2 = idx[2]; res.weight2 = wt[2]; }
            if (count > 3) { res.boneIndex3 = idx[3]; res.weight3 = wt[3]; }
            Normalize(ref res);
            return res;
        }

        // ------------------------------------------------------------------
        // per-frame ramp application (L/R shared-mesh safe)
        // ------------------------------------------------------------------

        /// <summary>
        /// Write this side's ring vertices for the given flexion angle.
        ///
        /// The gate is the whole point of v1.0's cost model: for `flex &lt;= 2 deg` and
        /// `flex &gt;= 18 deg` the ramp is constant, so the difference to the last applied
        /// one is 0 and NOTHING happens -- no loop, no allocation, no mesh upload.
        /// </summary>
        internal void ApplyRamp(float flex)
        {
            QueueRamps(_edits, HcMath.GirthRamp(flex));
            _kneePose.Knee(flex, RearGain);
        }

        internal static int[] CreatePool(params int[] bones)
        {
            int count = 0;
            for (int i = 0; i < bones.Length; i++)
            {
                int bone = bones[i];
                if (bone < 0) continue;
                int j = 0;
                while (j < count && bones[j] != bone) j++;
                if (j == count) bones[count++] = bone;
            }
            Array.Resize(ref bones, count);
            return bones;
        }


        internal void ResetMeshes()
        {
            C2 = null;
            _kneePose.Release();
            InvalidateBindings();
            Envelope = null;
            _body = null;
            _bodyEdit = null;
            _bodyMeshId = _bodyReason = 0;
            _bodyFailure = null;
            _transientSkips.Clear();
            for (int i = 0; i < _edits.Count; i++)
                ReleaseMeshRegion(_edits[i]);
            _edits.Clear();
            PatchedVerts = 0;
            SqueezedVerts = 0;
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
            _lastFailure = null;
            _lastFailureFrame = _lastFailureMeshId = 0;
        }

    }

    // Posterior volume is carried by the existing glute/thigh pair.
    // Neither contact nor stretch adds an influence to a four-slot row.
    internal sealed class HcHipLegSkin
    {
        private readonly List<HcSkin.Edit> _edits = new List<HcSkin.Edit>();
        private bool _logged;
        private int _loggedSig;
        private int _lastBuildFrame = -999;
        private int _lastSmrCount = -1;
        private int _lastSmrSig;
        private int _lastScanFrame = -999;
        private readonly List<SkinnedMeshRenderer> _transientSkips = new List<SkinnedMeshRenderer>();

        internal bool HasBuilt { get; private set; }

        private bool _extension;
        private bool _foldActive;
        private HcSkin.Edit _volumeBody;
        private float _contactLoad;

        // Compression and stretch have disjoint activation ranges. End the
        // previous ramp before changing targets, even on a timeline seek.
        internal void ApplyPosterior(SideMap side, ref HcMath.HcHipSiriDeltas pose, bool fastPass)
        {
            float spread = HcMath.Smooth01((pose.RawAbdDeg - 52f) / 32f);
            float flex = HcMath.Smooth01((pose.FlexDeg - 94f) / 26f);
            float ext = HcMath.Smooth01((pose.ExtDeg - 15f) / 16f)
                * (1f - HcMath.Smooth01((pose.RawAbdDeg - 26f) / 26f));
            bool compression = ext > 0f;
            float ramp = compression ? ext : spread + (1f - spread) * flex;
            if (ramp <= 0f)
            {
                if (_foldActive) HcSkin.QueueRamps(_edits, 0f);
                _foldActive = false;
                return;
            }
            if (side.MeshRoot == null || (!fastPass && !Ensure(side, side.MeshRoot))) return;
            if (!HasBuilt) return;
            if (_extension != compression)
            {
                if (_foldActive) HcSkin.QueueRamps(_edits, 0f);
                for (int i = 0; i < _edits.Count; i++)
                {
                    HcSkin.Edit edit = _edits[i];
                    BoneWeight[] tmp = edit.RingFullBw;
                    edit.RingFullBw = edit.OtherHipWeights;
                    edit.OtherHipWeights = tmp;
                }
                _extension = compression;
            }
            HcSkin.QueueRamps(_edits, ramp);
            _foldActive = true;
            // Work on the pose copy only. A garment alone must never drive
            // the skeleton, including while a replacement body is loading.
            if (compression && _volumeBody != null && _volumeBody.Record != null && _volumeBody.Record.Live
                && _volumeBody.Smr != null && _volumeBody.Mesh != null
                && _volumeBody.Smr.sharedMesh == _volumeBody.Mesh && side.ThighD1 != null)
                HcMath.PreserveHipContact(ref pose, _contactLoad, ramp);
        }

        // Both influences already exist on the original row. Keep its other
        // two slots and their budget intact, including third-party bones.
        private static BoneWeight Exchange(BoneWeight row, int glute, int thigh, float amount)
        {
            float g = HcSkin.SlotWeight(row, glute);
            float t = HcSkin.SlotWeight(row, thigh);
            amount = Mathf.Clamp(amount, -Mathf.Min(0.155f, 0.9f * t), Mathf.Min(0.155f, 0.9f * g));
            // Some importers repeat an index. Split the transfer across its slots.
            float gs = 1f - amount / g;
            float ts = 1f + amount / t;
            if (row.boneIndex0 == glute) row.weight0 *= gs;
            else if (row.boneIndex0 == thigh) row.weight0 *= ts;
            if (row.boneIndex1 == glute) row.weight1 *= gs;
            else if (row.boneIndex1 == thigh) row.weight1 *= ts;
            if (row.boneIndex2 == glute) row.weight2 *= gs;
            else if (row.boneIndex2 == thigh) row.weight2 *= ts;
            if (row.boneIndex3 == glute) row.weight3 *= gs;
            else if (row.boneIndex3 == thigh) row.weight3 *= ts;
            return row;
        }

        private HcSkin.Edit TryPosterior(SkinnedMeshRenderer smr, SideMap side)
        {
            Mesh src = smr.sharedMesh;
            Transform[] bones;
            HcSkin.MeshRecord rec;
            if (src == null || !src.isReadable || !HcSkin.TryReadBinding(smr, out rec, out bones)) return null;
            Transform[] stock = rec == null ? bones : rec.StockBones;
            int glute = -1, thigh = -1;
            string suffix = "_" + side.Side;
            // Keep the first prefix match and reject ambiguous custom names below.
            for (int i = 0; i < stock.Length && (glute < 0 || thigh < 0); i++)
            {
                if (stock[i] == null) continue;
                string name = stock[i].name;
                if (!name.EndsWith(suffix, StringComparison.Ordinal)) continue;
                if (glute < 0 && name.StartsWith("cf_s_siri", StringComparison.Ordinal)) glute = i;
                else if (thigh < 0 && name.StartsWith("cf_s_thigh01", StringComparison.Ordinal)) thigh = i;
            }
            if (glute < 0 || thigh < 0 || stock[glute].name != "cf_s_siri_" + side.Side
                || stock[thigh].name != "cf_s_thigh01_" + side.Side) return null;
            Matrix4x4[] bp = rec == null ? src.bindposes : rec.StockBindposes;
            BoneWeight[] bw = rec == null ? src.boneWeights : rec.StockWeights;
            Transform[] original;
            if (bw == null || bw.Length != src.vertexCount
                || !HcSkin.TryBoundPrefix(smr, src, bp, ref stock, bw, out original)
                || glute >= stock.Length || thigh >= stock.Length) return null;
            Vector3[] verts = MeshSource.GetOrigVertices(src);
            if (verts == null || verts.Length != bw.Length) verts = src.vertices;
            Matrix4x4 bind = bp[thigh];
            bool left = side.Side == "L";
            List<int> indices = new List<int>(96);
            List<BoneWeight> orig = new List<BoneWeight>(96);
            List<BoneWeight> stretch = new List<BoneWeight>(96);
            List<BoneWeight> contact = new List<BoneWeight>(96);
            bool body = smr.name == "o_body_a";
            float gluteMass = 0f;
            for (int i = 0; i < bw.Length; i++)
            {
                BoneWeight row = bw[i];
                float g = HcSkin.SlotWeight(row, glute);
                if (g <= 0.0001f) continue;
                gluteMass += g;
                float t = HcSkin.SlotWeight(row, thigh);
                if (t <= 0.0001f || g + t <= 0.14f) continue;
                Vector3 q = bind.MultiplyPoint3x4(verts[i]);
                float open, closed;
                HcMath.PosteriorTransfer(q, left, g, t, out open, out closed);
                if (Mathf.Abs(open) + Mathf.Abs(closed) < 0.00001f) continue;
                indices.Add(i);
                orig.Add(row);
                stretch.Add(Exchange(row, glute, thigh, open));
                contact.Add(Exchange(row, glute, thigh, closed));
            }
            if (indices.Count == 0) return null;
            if (rec == null) rec = HcSkin.EnsureMeshRecord(src, smr, bw, bp, stock, null, original);
            if (rec == null) return null;
            HcSkin.Edit e = new HcSkin.Edit();
            e.Smr = smr;
            e.Mesh = src;
            e.OriginalWeights = rec.StockWeights;
            e.RingIndices = indices.ToArray();
            e.RingOrigBw = orig.ToArray();
            e.RingFullBw = stretch.ToArray();
            e.OtherHipWeights = contact.ToArray();
            e.FTIdx = e.BTIdx = -1;
            e.RegionKey = "Posterior" + side.Side;
            e.MeshName = smr.name;
            e.Patched = indices.Count;
            e.PoolBones = new int[] { glute, thigh };
            e.LastRamp = 0f;
            if (HcSkin.CommitRegion(rec, e, false, Matrix4x4.identity, Matrix4x4.identity))
            {
                // Measure the actual exchange after donor caps, once per bind.
                if (body && gluteMass > 0f)
                {
                    float closed = 0f;
                    for (int i = 0; i < orig.Count; i++)
                    {
                        float before = HcSkin.SlotWeight(orig[i], glute);
                        closed += Mathf.Abs(HcSkin.SlotWeight(contact[i], glute) - before);
                    }
                    _contactLoad = closed / gluteMass;
                    _volumeBody = e;
                }
                return e;
            }
            HcSkin.DiscardEmptyMeshRecord(src);
            return null;
        }

        private bool Ensure(SideMap s, Transform root)
        {
            if (HcSkin.CheckEditsValid(HasBuilt, _edits, _lastSmrCount, ref _lastScanFrame,
                _lastSmrSig, _transientSkips, root)) return true;
            if (HcSkin.ShouldThrottleBuild(HasBuilt, _edits.Count, _lastBuildFrame))
                return false;

            _lastBuildFrame = Time.frameCount;
            Build(s, root);
            return _edits.Count > 0;
        }

        private void Build(SideMap s, Transform root)
        {
            ResetMeshes();

            SkinnedMeshRenderer[] all = root.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            HcSkin.ObserveRenderers(all);
            _lastSmrCount = all.Length;
            _lastScanFrame = Time.frameCount;
            Array.Sort(all, HcSkin.CompareByName);

            int patched = 0;
            for (int i = 0; i < all.Length; i++)
            {
                SkinnedMeshRenderer smr = all[i];
                if (smr == null || smr.sharedMesh == null) continue;
                HcSkin.Edit e = TryPosterior(smr, s);
                if (e != null) { _edits.Add(e); patched += e.Patched; }
                else if (!smr.sharedMesh.isReadable || !HcSkin.IsExclusiveMeshOwner(smr.sharedMesh, smr))
                    _transientSkips.Add(smr);
            }

            _lastSmrSig = MeshSource.ComputeSmrSig(all);
            // No matching pair is a valid empty build on replacement meshes.
            // Keep normal periodic signature and transient-owner checks alive.
            if (_edits.Count == 0) _lastSmrCount = 0;
            HasBuilt = true;

            int sig = _edits.Count * 1000003 + patched;
            if (!_logged || sig != _loggedSig)
            {
                _logged = true;
                _loggedSig = sig;
                KneeRigPlugin.LogRuntime(string.Format(CultureInfo.InvariantCulture,
                    "[HcHipLegSkin] {0}: patched {1} meshes ({2} verts)",
                    s.Side, _edits.Count, patched));
            }
        }

        private void ResetMeshes()
        {
            HcSkin.InvalidateBindings();
            _transientSkips.Clear();
            for (int i = 0; i < _edits.Count; i++)
            {
                HcSkin.Edit e = _edits[i];
                HcSkin.ReleaseMeshRegion(e);
            }
            _volumeBody = null;
            _contactLoad = 0f;
            _extension = _foldActive = false;
            _edits.Clear();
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
        }
    }
}
