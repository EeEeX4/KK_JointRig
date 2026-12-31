using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace KK_KneeRig
{
    /// <summary>
    /// v1.0 "Clean" skin layer -- the pool-recycling, 4-slot source-preserving knee budget
    /// of `hc_v10_clean.HarnessV10.compute_weights` / `pack`, applied to the renderer's own
    /// mesh, ported 1:1 with `HcSkin.TryPatch`.
    ///
    /// Why the stock Koikatsu weights are not enough: cf_s_leg01 carries up to 0.881 of
    /// the knee ring, cf_s_kneeB / cf_d_kneeF are painted 10-18 cm above the joint, and
    /// neither bone has a helper parent, so the ring cannot roll.
    ///
    /// v1.0 spends the whole pool on the single knee pair:
    ///
    ///     pool = w_thigh03 + w_leg01 + w_kneeF0 + w_kneeB0      (100 % recyclable)
    ///     keep = w_thigh02, w_leg02, w_thigh01, ...             (100 % untouched)
    ///     share: kf / kb / l1 = SharesV10(y_std, z_std)         (front/rear blended)
    ///     pack : top-4 over (fixed non-pool slots + 4 pool outputs), the 5th tail folded
    ///            into the largest POOL slot, then rescaled to the vertex's own weight sum.
    ///
    /// Two slots are added: `fIdx -> rig.KneeF` and `bIdx -> rig.KneeB`.  A 552-slot
    /// over-knee sock reuses two of its own unused slots instead of growing the array.
    ///
    /// Weights are edited IN PLACE on the mesh the renderer already uses (boneWeights /
    /// bindposes live beside m_Shapes, so every blendShape survives), and only when that
    /// mesh has exactly one user inside this character.  No vertex is displaced: the
    /// runtime is pure LBS.
    ///
    /// A mesh record owns one stock snapshot and combines changes from all active regions.
    /// Only dirty ring vertices are repacked; unchanged ramps do not upload weights.
    /// </summary>
    internal partial class HcSkin
    {
        internal enum KneeRow : byte { Transferred, Analytic, Constant }

        internal partial class Edit
        {
            public SkinnedMeshRenderer Smr;
            public Mesh Mesh;
            public BoneWeight[] OriginalWeights;
            internal MeshRecord Record;
            internal int BoundRevision;
            internal RegionSlot Slot;
            internal int[] PoolBones;
            internal float[] PoolTargets;
            internal HcElbowProfile Fold;
            internal float FoldAmount;
            internal BoneWeight[] ElbowCommon;
            internal BoneWeight[] ElbowIncoming;
            internal ElbowMix[] ElbowMixes;
            internal float TwoStepAmount, ThreeStepAmount;

            // Each cross-fade depends on the ramp alone, not on the vertex.
            // Compute both parameters once when this binding changes ramp.
            internal void UpdateElbowAmounts(float ramp)
            {
                const float split = ElbowMix.Split, edge = ElbowMix.Edge;
                TwoStepAmount = ramp < split
                    ? HcMath.Smooth01(ramp / split)
                    : ElbowCrossfade((ramp - split) / (1f - split));
                if (ElbowIncoming == null) return;
                ThreeStepAmount = ramp < edge ? ElbowCrossfade(ramp / edge)
                    : ramp > 1f - edge ? ElbowCrossfade((ramp - (1f - edge)) / edge)
                    : ElbowCrossfade((ramp - edge) / (1f - 2f * edge));
            }

            internal BoneWeight[] OtherHipWeights;
            internal float[] AxillaMask;
            // A change in fold relief cannot affect a zero-mask row, even
            // where the shoulder overlaps another active region.
            internal int[] ReliefVertices;
            // RingFullBw is an input to the blend. Its packed endpoint can have
            // a different slot order or normalization. Keep both until release.
            private struct AxillaEndpoint
            {
                internal BoneWeight Row;
                internal float Retreat;
                internal bool Transfer;
            }
            private AxillaEndpoint[] _axillaEndpoints;

            // Called only for a single active region, before arm aliases and
            // third-party callbacks. Overlapping regions still compose live.
            internal BoneWeight AxillaWeight(BoneWeight stock, int k)
            {
                if (AxillaRelief > 0f && AxillaMask[k] > 0f)
                {
                    float retreat = _axillaEndpoints[k].Retreat;
                    if (retreat > 0f && stock.weight3 > 0f)
                    {
                        // Recover the rib-side slot before the final transfer.
                        // Keep both factors in the original expression. Storing their
                        // product as float changes the packed result on Mono.
                        float ramp = LastRamp * (1f - retreat * AxillaMask[k] * AxillaRelief);
                        return RelieveAxilla(AxillaTransition(stock, RingFullBw[k], ramp, k), k);
                    }
                    if (LastRamp != 1f) return RelieveAxilla(SingleRegionWeight(k), k);
                    if (_axillaEndpoints[k].Transfer)
                        return TransferToShoulder(_axillaEndpoints[k].Row, AxillaMask[k] * AxillaRelief);
                }
                return LastRamp == 1f ? _axillaEndpoints[k].Row : SingleRegionWeight(k);
            }

            private bool CanRelieve(BoneWeight row)
            {
                if (SlotWeight(row, FTIdx) <= 0f) return false;
                if (row.weight3 > 0f && SlotWeight(row, AxillaShoulder) <= 0f) return false;
                return true;
            }

            internal void IndexReliefVertices()
            {
                int count = 0;
                _axillaEndpoints = new AxillaEndpoint[AxillaMask.Length];
                for (int k = 0; k < AxillaMask.Length; k++)
                {
                    BoneWeight full = RingFullBw[k];
                    BoneWeight row = BlendWeights(RingOrigBw[k], full, 1f);
                    _axillaEndpoints[k].Row = row;
                    float mask = AxillaMask[k];
                    if (mask <= 0f) continue;
                    count++;
                    _axillaEndpoints[k].Transfer = CanRelieve(row);
                    if (SlotWeight(full, FTIdx) > 0f && SlotWeight(full, AxillaShoulder) > 0f)
                        _axillaEndpoints[k].Retreat = HcMath.Smooth01((mask - 0.62f) / 0.16f);
                }
                if (count == RingIndices.Length) { ReliefVertices = RingIndices; return; }
                ReliefVertices = new int[count];
                int next = 0;
                for (int k = 0; k < AxillaMask.Length; k++)
                    if (AxillaMask[k] > 0f) ReliefVertices[next++] = RingIndices[k];
            }

            internal float AxillaRelief;
            internal int AxillaShoulder;

            // These plans belong to this immutable binding. Posterior edits
            // exchange their target arrays at runtime and do not use them.
            internal ushort[] BlendPlans;
            private struct AxillaBlendPlan
            {
                internal BoneWeight Common;
                internal ushort First, Last;
                internal bool Prepared, UseCommon;
            }
            private AxillaBlendPlan[] _axillaPlans;

            internal void PrepareBlends()
            {
                if (OtherHipWeights != null || ElbowMixes != null) return;
                for (int k = 0; k < RingOrigBw.Length; k++)
                {
                    if (KneeRows != null && KneeRows[k] != KneeRow.Transferred) continue;
                    BoneWeight stock = RingOrigBw[k], full = RingFullBw[k];
                    ushort direct = PlanBlend(stock, full, true);
                    if (direct != 0)
                    {
                        if (BlendPlans == null) BlendPlans = new ushort[RingOrigBw.Length];
                        BlendPlans[k] = direct;
                    }
                    if (AxillaMask == null || AxillaMask[k] <= 0f || stock.weight3 <= 0f) continue;
                    if (_axillaPlans == null) _axillaPlans = new AxillaBlendPlan[RingOrigBw.Length];
                    AxillaBlendPlan plan = new AxillaBlendPlan();
                    plan.Prepared = true;
                    BoneWeight common;
                    float sum = CommonRow(stock, full, out common);
                    if (float.IsNaN(sum)) continue;
                    if (sum >= 0.5f && sum < 0.999999f)
                    {
                        Normalize(ref common);
                        plan.Common = common;
                        plan.First = PlanBlend(stock, common, true);
                        plan.Last = PlanBlend(common, full, true);
                        plan.UseCommon = true;
                    }
                    _axillaPlans[k] = plan;
                }
            }

            // A four-influence row cannot cross-fade directly into a row
            // containing a fifth bone. Find shared slots before interpolation.
            private static float CommonRow(BoneWeight stock, BoneWeight full, out BoneWeight common)
            {
                common = stock;
                if (SlotWeight(full, stock.boneIndex0) == 0f) common.weight0 = 0f;
                if (SlotWeight(full, stock.boneIndex1) == 0f) common.weight1 = 0f;
                if (SlotWeight(full, stock.boneIndex2) == 0f) common.weight2 = 0f;
                if (SlotWeight(full, stock.boneIndex3) == 0f) common.weight3 = 0f;
                return common.weight0 + common.weight1 + common.weight2 + common.weight3;
            }

            // Only elbow edits request this at bind time. In particular, keep
            // a small shared arm02 influence throughout the helper handover.
            private static BoneWeight KeepPrimary(BoneWeight row, BoneWeight other, int primary)
            {
                BoneWeight result;
                CommonRow(row, other, out result);
                if (primary == 0) result.weight0 = row.weight0;
                if (primary == 1) result.weight1 = row.weight1;
                if (primary == 2) result.weight2 = row.weight2;
                if (primary == 3) result.weight3 = row.weight3;
                Normalize(ref result);
                return result;
            }

            internal void PrepareElbowTransition()
            {
                // SplitRidge has already finalized the target. Keep plans on
                // this binding so a replacement mesh never inherits old slots.
                ElbowMixes = new ElbowMix[RingOrigBw.Length];
                for (int k = 0; k < RingOrigBw.Length; k++)
                {
                    BoneWeight stock = RingOrigBw[k], full = RingFullBw[k];
                    int count = 0, shared = 0, outgoing = -1, incoming = -1;
                    for (int i = 0; i < 4; i++)
                    {
                        float a = SlotWeightAt(stock, i), b = SlotWeightAt(full, i);
                        if (a > 0f)
                        {
                            count++;
                            if (SlotWeight(full, SlotBone(stock, i)) > 0f) shared++;
                            else if (a > SlotWeightAt(stock, outgoing)) outgoing = i;
                        }
                        if (b > 0f && SlotWeight(stock, SlotBone(full, i)) == 0f)
                        {
                            count++;
                            if (b > SlotWeightAt(full, incoming)) incoming = i;
                        }
                    }
                    if (count <= 4)
                    {
                        ElbowMixes[k].First = PlanBlend(stock, full);
                        continue;
                    }
                    BoneWeight common;
                    if (CommonRow(stock, full, out common) < 0.5f) continue;
                    if (ElbowCommon == null) ElbowCommon = new BoneWeight[RingOrigBw.Length];
                    // With two shared bones, the strongest old and new slots
                    // fit together. Cross-fade them directly so the native
                    // olecranon never disappears before F can carry its load.
                    if (shared <= 2 && outgoing >= 0 && incoming >= 0)
                    {
                        if (ElbowIncoming == null) ElbowIncoming = new BoneWeight[RingOrigBw.Length];
                        ElbowCommon[k] = KeepPrimary(stock, full, outgoing);
                        ElbowIncoming[k] = KeepPrimary(full, stock, incoming);
                        if (!ElbowMix.HasWeights(ElbowCommon[k])) continue;
                        ElbowMixes[k].First = PlanBlend(stock, ElbowCommon[k]);
                        if (!ElbowMix.HasWeights(ElbowIncoming[k]))
                        {
                            ElbowMixes[k].Steps = 2;
                            ElbowMixes[k].Last = PlanBlend(ElbowCommon[k], full);
                            continue;
                        }
                        ElbowMixes[k].Steps = 3;
                        ElbowMixes[k].Middle = PlanBlend(ElbowCommon[k], ElbowIncoming[k]);
                        ElbowMixes[k].Last = PlanBlend(ElbowIncoming[k], full);
                    }
                    else
                    {
                        Normalize(ref common);
                        ElbowCommon[k] = common;
                        if (!ElbowMix.HasWeights(common)) continue;
                        ElbowMixes[k].Steps = 2;
                        ElbowMixes[k].First = PlanBlend(stock, common);
                        ElbowMixes[k].Last = PlanBlend(common, full);
                    }
                }
            }

            internal BoneWeight AxillaTransition(BoneWeight stock, BoneWeight full, float ramp, int k)
            {
                // The live stock row may have been replaced by another editor.
                // Only use the binding plan while its original row still matches.
                if (_axillaPlans != null && _axillaPlans[k].Prepared && SameLiveRow(ref stock, ref RingOrigBw[k]))
                {
                    AxillaBlendPlan plan = _axillaPlans[k];
                    if (!plan.UseCommon)
                        return BlendPlanned(stock, full, ramp, BlendPlans == null ? (ushort)0 : BlendPlans[k]);
                    return ramp < 0.5f
                        ? BlendPlanned(stock, plan.Common, HcMath.Smooth01(ramp * 2f), plan.First)
                        : BlendPlanned(plan.Common, full, HcMath.Smooth01(ramp * 2f - 1f), plan.Last);
                }
                BoneWeight common;
                float sum = CommonRow(stock, full, out common);
                if (sum < 0.5f || sum >= 0.999999f) return BlendWeights(stock, full, ramp);
                Normalize(ref common);
                return ramp < 0.5f
                    ? BlendWeights(stock, common, HcMath.Smooth01(ramp * 2f))
                    : BlendWeights(common, full, HcMath.Smooth01(ramp * 2f - 1f));
            }

            // Transfer within the composed row. Blending a second time from
            // stock would introduce a fifth influence and switch torso bones
            // abruptly as the arm twists.
            internal BoneWeight RelieveAxilla(BoneWeight row, int k)
            {
                float amount = AxillaMask[k] * AxillaRelief;
                if (!CanRelieve(row)) return row;
                return TransferToShoulder(row, amount);
            }

            private BoneWeight TransferToShoulder(BoneWeight row, float amount)
            {
                if (amount <= 0f) return row;
                BoneWeight shoulder = row;
                if (row.boneIndex0 == FTIdx) shoulder.boneIndex0 = AxillaShoulder;
                if (row.boneIndex1 == FTIdx) shoulder.boneIndex1 = AxillaShoulder;
                if (row.boneIndex2 == FTIdx) shoulder.boneIndex2 = AxillaShoulder;
                if (row.boneIndex3 == FTIdx) shoulder.boneIndex3 = AxillaShoulder;
                return BlendWeights(row, shoulder, amount);
            }

            /// <summary>Affected vertex indices in ascending order.</summary>
            public int[] RingIndices;

            /// <summary>Stock weights of exactly those vertices (ramp == 0 restores them).</summary>
            public BoneWeight[] RingOrigBw;

            /// <summary>Exact ramp-1 weights, including analytic knee rows.</summary>
            public BoneWeight[] RingFullBw;
            internal KneePacker Packer;
            public KneeRow[] KneeRows;
            // Present only for rows whose packed full target has both C2S influences.
            internal float[] C2Gain;

            /// <summary>Analytic targets of the body path (t3, l1, kf, kb).</summary>
            public float[] RingT3;
            public float[] RingL1;
            public float[] RingKf;
            public float[] RingKb;

            public int FTIdx;
            public int BTIdx;
            public BoneWeight[] TipWeights;
            public int TipIdx = -1;
            public Transform TipBone;
            public int RidgeIdx = -1;
            public int RidgeSource = -1;
            public Transform RidgeBone;
            public int UpperSlopeIdx = -1;
            public Transform UpperSlopeBone;
            public Vector3 UpperSlopeAnchor;
            internal ArmSkinPair UpperArm;
            public Transform FTBone;
            public Transform BTBone;

            public int ThighIdx;
            public int CalfIdx;
            public int KneeFIdx;
            public int KneeBIdx;

            public string RegionKey;
            public string MeshName;
            public int Patched;
            public int FixedVerts;

            /// <summary>Last ramp written for THIS side (-1 = nothing yet, stock state).</summary>
            public float LastRamp = -1f;

            public float PreCalf, PreThigh, PostCalf, PostThigh, PostF, PostB;
            public float MaxFT, MaxFB;
            public float PreMaxThigh;
        }

        private sealed class BodyKneeRef
        {
            public SkinnedMeshRenderer Smr;
            public Transform[] Bones;
            public int FTIdx;
            public int BTIdx;
            public Vector3[] Pts;      // knee-frame positions of the band vertices
            public int[] R1Idx;        // 4 bone ids of the ramp-1 packed weights
            public float[] R1Wt;       // 4 weights of the ramp-1 packed weights
        }

        // Aliases are applied after the existing fold/shoulder composition.
        // The input weights, including the four-slot budget, remain identical.
        internal sealed class ArmSkinPair
        {
            internal int Start, MidSource, EndSource;
            internal Transform Mid, End;
            internal int[] Vertices;

            internal bool Valid(Transform[] bones)
            {
                return bones != null && Start + 1 < bones.Length && Mid != null && End != null
                    && SameObject(bones[Start], Mid) && SameObject(bones[Start + 1], End)
                    && SameObject(bones[MidSource], Mid.parent) && SameObject(bones[EndSource], End.parent);
            }

            private int Source(int i)
            {
                return i == Start ? MidSource : i == Start + 1 ? EndSource : i;
            }

            internal void RestoreSources(ref BoneWeight row)
            {
                if (row.weight0 > 0f) row.boneIndex0 = Source(row.boneIndex0);
                if (row.weight1 > 0f) row.boneIndex1 = Source(row.boneIndex1);
                if (row.weight2 > 0f) row.boneIndex2 = Source(row.boneIndex2);
                if (row.weight3 > 0f) row.boneIndex3 = Source(row.boneIndex3);
            }
        }

        internal sealed class RegionSlot
        {
            internal string Key;
            internal int FIdx;
            internal int BIdx;
            internal bool ReusedSlots;
            internal int TipIdx = -1;
            internal Transform TipBone;
            internal int RidgeIdx = -1;
            internal Transform RidgeBone;
            internal int UpperSlopeIdx = -1;
            internal Transform UpperSlopeBone;
            internal int ArmStart = -1;
            internal Transform FtBone;
            internal Transform BtBone;
            // Each edit is the current generation of its slot lease.
            internal Edit Edit;
        }

        // Index by vertex, not by the currently active ramp. Store only integers:
        // mesh replacement and slot release must not keep any Edit or Transform alive.
        internal struct RingLink
        {
            internal int Slot, Ring, Next;
        }

        internal sealed class MeshRecord
        {
            internal Mesh Mesh;
            internal int MeshId;
            internal int HandedOffTo;
            internal SkinnedMeshRenderer Smr;
            internal Transform[] StockBones;
            // Some renderers retain an unused suffix outside the bind pose table.
            // Preserve that exact renderer array separately from the bound prefix.
            internal Transform[] PaddedBones;
            internal Matrix4x4[] StockBindposes;
            internal BoneWeight[] StockWeights;
            internal BoneWeight[] WorkingWeights;
            internal bool[] ExternalRows;
            internal int ExternalRevision;
            internal StockSkinSnapshot Snapshot;
            internal int[] ArmMap;
            internal bool HasArmAliases;
            internal bool Live;
            internal long CheckedScope;
            internal int ValidatedPass;
            internal readonly int ValidationPhase = AllocatePhase(ref _bindingPhase);
            internal int NextValidationFrame;
            internal bool Queued;
            internal int DirtyCount;
            internal bool RingsValid;
            internal int[] RingHead;
            internal RingLink[] RingLinks;
            internal OverlapComposer Overlap;

            // RingIndices are immutable after CommitRegion. Prepending slots in
            // reverse keeps the same sorted-key order as the original composer.
            internal void IndexRings()
            {
                int size = 1;
                for (int i = 0; i < Slots.Count; i++)
                {
                    Edit edit = Slots[i].Edit;
                    if (edit != null) size += edit.RingIndices.Length;
                }
                if (RingHead == null) RingHead = new int[StockWeights.Length];
                else Array.Clear(RingHead, 0, RingHead.Length);
                if (RingLinks == null || RingLinks.Length < size) RingLinks = new RingLink[size];
                int next = 1;
                for (int i = Slots.Count - 1; i >= 0; i--)
                {
                    Edit edit = Slots[i].Edit;
                    if (edit == null) continue;
                    int[] ring = edit.RingIndices;
                    for (int k = 0; k < ring.Length; k++)
                    {
                        int v = ring[k];
                        if ((uint)v >= (uint)RingHead.Length || (k > 0 && ring[k - 1] == v)) continue;
                        // Match BinarySearch's choice if an imported ring contains duplicates.
                        int r = k + 1 < ring.Length && ring[k + 1] == v ? Array.BinarySearch<int>(ring, v) : k;
                        RingLinks[next] = new RingLink { Slot = i, Ring = r, Next = RingHead[v] };
                        RingHead[v] = next++;
                    }
                }
                RingsValid = true;
            }
            internal int[] DirtyVertices;
            internal bool[] Dirty;
            internal Transform[] CurrentBones;
            internal Matrix4x4[] CurrentBindposes;
            internal readonly List<RegionSlot> Slots = new List<RegionSlot>(4);

            internal RegionSlot FindSlot(string regionKey)
            {
                for (int i = 0; i < Slots.Count; i++)
                {
                    if (string.Equals(Slots[i].Key, regionKey, StringComparison.Ordinal))
                        return Slots[i];
                }
                return null;
            }

            internal bool IsIndexReservedByOther(int idx, string selfKey)
            {
                for (int i = 0; i < Slots.Count; i++)
                {
                    RegionSlot s = Slots[i];
                    if (string.Equals(s.Key, selfKey, StringComparison.Ordinal)) continue;
                if (s.FIdx == idx || s.BIdx == idx || s.TipIdx == idx || s.RidgeIdx == idx || s.UpperSlopeIdx == idx
                    || (s.ArmStart >= 0 && (idx == s.ArmStart || idx == s.ArmStart + 1))) return true;
                }
                return false;
            }

            internal bool AnyActive()
            {
                for (int i = 0; i < Slots.Count; i++)
                    if (Slots[i].Edit != null) return true;
                return false;
            }
        }

        // A record object's identity is the ownership generation of this Mesh instance.
        private static readonly Dictionary<int, MeshRecord> _meshRecords = new Dictionary<int, MeshRecord>();
        private static readonly List<MeshRecord> _retiredRecords = new List<MeshRecord>(16);
        private static readonly List<Matrix4x4> _bindposeScratch = new List<Matrix4x4>(128);

        private static bool SameBoneOrder(Transform[] expected, Transform[] live)
        {
            if (live == null || live.Length != expected.Length) return false;
            for (int i = 0; i < expected.Length; i++)
                if (!ReferenceEquals(expected[i], live[i]) && expected[i] != live[i]) return false;
            return true;
        }

        private static bool RestoreRevertedBones(MeshRecord rec, Transform[] live)
        {
            if (rec.Smr.sharedMesh != rec.Mesh || !MatchesKnownBoneOrder(rec, live)) return false;
            rec.Smr.bones = rec.CurrentBones;
            Changed(rec, SkinChanges.Layout);
            return true;
        }

        private static bool MatchesKnownBoneOrder(MeshRecord rec, Transform[] live)
        {
            if (rec.PaddedBones != null && SameBoneOrder(rec.PaddedBones, live)) return true;
            // A slot may revert from its generated bone to the stock bone at that
            // index. A reordered slot, unexplained suffix or foreign reference fails.
            if (live == null || (live.Length != rec.StockBones.Length && live.Length != rec.CurrentBones.Length))
                return false;
            for (int i = 0; i < live.Length; i++)
                if (live[i] != rec.CurrentBones[i] && (i >= rec.StockBones.Length || live[i] != rec.StockBones[i]))
                    return false;
            return true;
        }

        private static bool BindposesMatch(Matrix4x4[] expected)
        {
            if (_bindposeScratch.Count != expected.Length) return false;
            for (int i = 0; i < expected.Length; i++)
                if (!SameBindpose(_bindposeScratch[i], expected[i])) return false;
            return true;
        }

        internal static bool SameBindpose(Matrix4x4 a, Matrix4x4 b)
        {
            // Exact equality as before, without the Matrix4x4 indexer on Mono.
            return a.m00 == b.m00 && a.m10 == b.m10 && a.m20 == b.m20 && a.m30 == b.m30
                && a.m01 == b.m01 && a.m11 == b.m11 && a.m21 == b.m21 && a.m31 == b.m31
                && a.m02 == b.m02 && a.m12 == b.m12 && a.m22 == b.m22 && a.m32 == b.m32
                && a.m03 == b.m03 && a.m13 == b.m13 && a.m23 == b.m23 && a.m33 == b.m33;
        }

        // Retain Unity identity semantics for distinct wrappers. Actual lifetime
        // checks (including destroyed helpers) still go through Unity's null test.
        private static bool SameObject(UnityEngine.Object a, UnityEngine.Object b)
        {
            return ReferenceEquals(a, b) || a == b;
        }

        private static bool HasDeadHelpers(MeshRecord rec)
        {
            for (int i = 0; i < rec.Slots.Count; i++)
            {
                RegionSlot slot = rec.Slots[i];
                if (slot.Edit != null)
                {
                    if (slot.Edit.OtherHipWeights != null) continue;
                    if (slot.Edit.UpperArm != null && !slot.Edit.UpperArm.Valid(rec.CurrentBones)) return true;
                    if (slot.UpperSlopeIdx >= 0 && (slot.UpperSlopeBone == null || rec.CurrentBones == null
                        || slot.UpperSlopeIdx >= rec.CurrentBones.Length || !SameObject(rec.CurrentBones[slot.UpperSlopeIdx], slot.UpperSlopeBone)))
                        return true;
                    if (slot.RidgeIdx >= 0 && (slot.RidgeBone == null || rec.CurrentBones == null
                        || slot.RidgeIdx >= rec.CurrentBones.Length || !SameObject(rec.CurrentBones[slot.RidgeIdx], slot.RidgeBone)))
                        return true;
                    if (slot.TipIdx >= 0 && (slot.TipBone == null || rec.CurrentBones == null
                        || slot.TipIdx >= rec.CurrentBones.Length || !SameObject(rec.CurrentBones[slot.TipIdx], slot.TipBone)))
                        return true;
                    if (slot.FtBone == null || (slot.BIdx >= 0 && slot.BtBone == null))
                        return true;
                    if (rec.CurrentBones != null)
                    {
                        if ((uint)slot.FIdx >= (uint)rec.CurrentBones.Length || !SameObject(rec.CurrentBones[slot.FIdx], slot.FtBone))
                            return true;
                        if (slot.BIdx >= 0 && (slot.BIdx >= rec.CurrentBones.Length || !SameObject(rec.CurrentBones[slot.BIdx], slot.BtBone)))
                            return true;
                    }
                }
            }
            return false;
        }

        private static bool WeightsInBounds(BoneWeight[] weights, int maxCount)
        {
            if (weights == null || maxCount <= 0) return false;
            for (int i = 0; i < weights.Length; i++)
            {
                BoneWeight bw = weights[i];
                if (bw.weight0 > 0f && (bw.boneIndex0 < 0 || bw.boneIndex0 >= maxCount)) return false;
                if (bw.weight1 > 0f && (bw.boneIndex1 < 0 || bw.boneIndex1 >= maxCount)) return false;
                if (bw.weight2 > 0f && (bw.boneIndex2 < 0 || bw.boneIndex2 >= maxCount)) return false;
                if (bw.weight3 > 0f && (bw.boneIndex3 < 0 || bw.boneIndex3 >= maxCount)) return false;
            }
            return true;
        }

        private static Transform FindFallbackBone(MeshRecord rec, int preferredIdx, Transform[] live)
        {
            if (rec != null && rec.StockBones != null && rec.StockBones.Length > 0)
            {
                if (preferredIdx >= 0 && preferredIdx < rec.StockBones.Length && rec.StockBones[preferredIdx] != null)
                    return rec.StockBones[preferredIdx];
                for (int i = 0; i < rec.StockBones.Length; i++)
                    if (rec.StockBones[i] != null) return rec.StockBones[i];
            }
            if (live != null)
            {
                for (int i = 0; i < live.Length; i++)
                    if (live[i] != null && !live[i].name.StartsWith("KB_", StringComparison.Ordinal))
                        return live[i];
            }
            return null;
        }

        // Only a previous live lease on this renderer can identify a garment
        // copy. Never infer ownership from KB names or vertex count alone.
        private static bool HasLimbLease(MeshRecord rec, string leftKey, string rightKey)
        {
            RegionSlot left = rec.FindSlot(leftKey);
            RegionSlot right = rec.FindSlot(rightKey);
            return (left != null && left.Edit != null) || (right != null && right.Edit != null);
        }

        private static bool HasHosieryLease(MeshRecord rec)
        {
            return HasLimbLease(rec, "KneeL", "KneeR")
                && (IsHosiery(rec.Smr) || IsCustomHosiery(rec.Smr, rec.StockBones, rec.StockWeights));
        }

        // An editor may copy the live skin, including our generated slots.
        // Undo only the copied edits while the old record can still identify
        // them. The new mesh must get its own calibrated edits and slot leases.
        private static void RestoreSkinCopy(MeshRecord rec, Mesh copy)
        {
            SkinnedMeshRenderer smr = rec.Smr;
            if (copy == null || !copy.isReadable || copy.vertexCount == 0
                || _meshRecords.ContainsKey(copy.GetInstanceID()) || !rec.AnyActive()
                || DisplayMesh(smr) != copy || HasDeadHelpers(rec)
                || !SameBoneOrder(rec.CurrentBones, smr.bones)) return;

            bool body = string.Equals(smr.name, "o_body_a", StringComparison.OrdinalIgnoreCase);
            bool hosiery = !body && HasHosieryLease(rec);
            if (!body && (copy.vertexCount != rec.StockWeights.Length
                || (!hosiery && !HasLimbLease(rec, "ElbowL", "ElbowR")))) return;
            copy.GetBindposes(_bindposeScratch);
            if (ReadNativeRows(copy) != copy.vertexCount) return;
            BoneWeight[] restore = null;
            if (BindposesMatch(rec.CurrentBindposes))
            {
                restore = RecoverCopiedRows(rec);
                if (restore == null) return;
            }
            else
            {
                // Swapping back to the original hosiery mesh leaves our appended
                // slots on the renderer. Require the old stock rows in this case.
                // Only the body can change topology. Never copy weights by index.
                if (!body && !hosiery) return;
                if (rec.CurrentBones.Length <= rec.StockBones.Length
                    || !BindposesMatch(rec.StockBindposes)) return;
                for (int i = 0; i < rec.StockBones.Length; i++)
                    if (rec.CurrentBones[i] != rec.StockBones[i]) return;
                if (!AreReadRowsStock(rec)) return;
                if (hosiery)
                    for (int i = 0; i < _liveRows.Count; i++)
                        if (!SameRow(_liveRows[i], rec.StockWeights[i])) return;
            }

            // A new, even inactive, renderer may also have acquired this copy.
            // Do not re-enter ScanMeshOwners while it drains _retiredRecords.
            StartAudit(true);
            ScanScene();
            if (!IsExclusiveInSnapshot(copy, smr) || DisplayMesh(smr) != copy || !NoFilterUsers(copy)) return;
            if (restore != null)
            {
                WriteNativeWeights(copy, restore);
                copy.bindposes = rec.StockBindposes;
            }
            smr.bones = rec.PaddedBones ?? rec.StockBones;
            JointRigInterop.Queue(smr, copy, SkinChanges.BonesRestored, -1);
            WatchReturn(smr, copy);
        }

        private static void RestoreAndDropRecord(MeshRecord rec)
        {
            if (!IsCurrentRecord(rec)) return;
            if (MustDefer(rec)) { DeferReturn(rec); return; }
            Mesh mesh = rec.Mesh;
            bool hasSmr = rec.Smr != null && rec.Smr.sharedMesh == mesh;
            if (!hasSmr && rec.Smr != null)
            {
                Mesh replacement = rec.Smr.sharedMesh;
                if (DumpHistory.Enabled)
                    DumpHistory.Record("MeshChange", rec.Smr, replacement, "RendererReplacedMesh",
                        rec.MeshId, rec.StockWeights.Length);
                RestoreSkinCopy(rec, replacement);
                RememberLoan(rec, replacement);
            }
            else if (hasSmr && DumpHistory.Enabled && mesh != null && mesh.vertexCount != rec.StockWeights.Length)
                DumpHistory.Record("MeshChange", rec.Smr, mesh, "VertexCountMismatch", rec.MeshId, rec.StockWeights.Length);
            if (mesh != null && mesh.isReadable && mesh.vertexCount == rec.StockWeights.Length)
            {
                mesh.GetBindposes(_bindposeScratch);
                Transform[] live = hasSmr ? rec.Smr.bones : null;
                bool canRestoreBones = !hasSmr || MatchesKnownBoneOrder(rec, live);
                if (canRestoreBones) MergeExternalRows(rec);
                if (canRestoreBones && (BindposesMatch(rec.CurrentBindposes) || BindposesMatch(rec.StockBindposes)))
                {
                    // FleshFit mirrors this setter to the display mesh before removing helpers.
                    mesh.boneWeights = rec.StockWeights;
                    mesh.bindposes = rec.StockBindposes;
                    if (hasSmr)
                    {
                        rec.Smr.bones = rec.PaddedBones ?? rec.StockBones;
                        Changed(rec, SkinChanges.BonesRestored);
                    }
                }
                else if (rec.Slots.Count > 0)
                {
                    // External plugin altered bindposes or reordered smr.bones: only restore
                    // StockWeights if all positive-weight indices fit the live bone/bindpose table,
                    // and clear any KB_* bone slots we own so destroyed helpers never pull vertices to (0,0,0).
                    int maxValid = _bindposeScratch.Count;
                    if (live != null && live.Length < maxValid) maxValid = live.Length;
                    if (WeightsInBounds(rec.StockWeights, maxValid))
                    {
                        mesh.boneWeights = rec.StockWeights;
                    }
                    if (hasSmr && live != null && live.Length > 0)
                    {
                        bool changed = false;
                        for (int i = 0; i < rec.Slots.Count; i++)
                        {
                            RegionSlot sl = rec.Slots[i];
                            ArmSkinPair pair = sl.Edit == null ? null : sl.Edit.UpperArm;
                            if (pair != null)
                            {
                                for (int k = pair.Start; k <= pair.Start + 1 && k < live.Length; k++)
                                {
                                    if (live[k] != null && live[k] != (k == pair.Start ? pair.Mid : pair.End)) continue;
                                    Transform fb = FindFallbackBone(rec, k, live);
                                    if (fb != null) { live[k] = fb; changed = true; }
                                }
                            }
                            if (sl.FIdx >= 0 && sl.FIdx < live.Length
                                && (live[sl.FIdx] == null || live[sl.FIdx] == sl.FtBone))
                            {
                                Transform fb = FindFallbackBone(rec, sl.FIdx, live);
                                if (fb != null) { live[sl.FIdx] = fb; changed = true; }
                            }
                            if (sl.UpperSlopeIdx >= 0 && sl.UpperSlopeIdx < live.Length
                                && (live[sl.UpperSlopeIdx] == null || live[sl.UpperSlopeIdx] == sl.UpperSlopeBone))
                            {
                                Transform fb = FindFallbackBone(rec, sl.UpperSlopeIdx, live);
                                if (fb != null) { live[sl.UpperSlopeIdx] = fb; changed = true; }
                            }
                            if (sl.RidgeIdx >= 0 && sl.RidgeIdx < live.Length
                                && (live[sl.RidgeIdx] == null || live[sl.RidgeIdx] == sl.RidgeBone))
                            {
                                Transform fb = FindFallbackBone(rec, sl.RidgeIdx, live);
                                if (fb != null) { live[sl.RidgeIdx] = fb; changed = true; }
                            }
                            if (sl.TipIdx >= 0 && sl.TipIdx < live.Length
                                && (live[sl.TipIdx] == null || live[sl.TipIdx] == sl.TipBone))
                            {
                                Transform fb = FindFallbackBone(rec, sl.TipIdx, live);
                                if (fb != null) { live[sl.TipIdx] = fb; changed = true; }
                            }
                            if (sl.BIdx >= 0 && sl.BIdx < live.Length
                                && (live[sl.BIdx] == null || live[sl.BIdx] == sl.BtBone))
                            {
                                Transform fb = FindFallbackBone(rec, sl.BIdx, live);
                                if (fb != null) { live[sl.BIdx] = fb; changed = true; }
                            }
                            for (int k = 0; k < live.Length; k++)
                            {
                                Transform bt = live[k];
                                if (bt != null && (bt == sl.FtBone || bt == sl.BtBone || bt == sl.TipBone || bt == sl.RidgeBone || bt == sl.UpperSlopeBone
                                    || (pair != null && (bt == pair.Mid || bt == pair.End))))
                                {
                                    Transform fb = FindFallbackBone(rec, k, live);
                                    if (fb != null) { live[k] = fb; changed = true; }
                                }
                            }
                        }
                        if (changed)
                        {
                            rec.Smr.bones = live;
                        }
                    }
                }
            }
            rec.Live = false;
            _meshRecords.Remove(rec.MeshId);
            Changed(rec, SkinChanges.Dropped);
        }

        private static bool IsCurrentRecord(MeshRecord rec)
        {
            MeshRecord current;
            return rec != null && rec.Live && _meshRecords.TryGetValue(rec.MeshId, out current)
                && ReferenceEquals(current, rec);
        }

        internal static void PurgeDeadMeshRecords()
        {
            // Character reload hooks can register renderers even with correction off.
            // Active passes already prune in ScanScene. Cover idle intervals without
            // enumerating the scene or treating hidden renderers as dead.
            if (_knownRenderers.Count > 0 && Time.frameCount - _lastSceneScanFrame >= SceneScanIntervalFrames)
            {
                _deadRenderers.Clear();
                foreach (KeyValuePair<int, SkinnedMeshRenderer> pair in _knownRenderers)
                    if (pair.Value == null) _deadRenderers.Add(pair.Key);
                if (_deadRenderers.Count > 0)
                {
                    for (int i = 0; i < _deadRenderers.Count; i++) _knownRenderers.Remove(_deadRenderers[i]);
                    _deadRenderers.Clear();
                    _sceneMeshOwner.Clear();
                    _sceneMeshRefCount.Clear();
                    InvalidateBindings();
                }
            }

            _retiredRecords.Clear();
            foreach (MeshRecord rec in _meshRecords.Values)
                if (rec.Mesh == null || rec.Smr == null || IsAccessoryRenderer(rec.Smr)
                    || rec.Smr.sharedMesh != rec.Mesh || HasDeadHelpers(rec))
                    _retiredRecords.Add(rec);
            for (int i = 0; i < _retiredRecords.Count; i++)
                RestoreAndDropRecord(_retiredRecords[i]);
            _retiredRecords.Clear();
            MeshSource.PurgeDeadMeshCache();

            // Studio changes characters without a Unity scene unload. A live
            // owner may have loaned its mesh to a preview or a costume cache.
            // Don't schedule disposal until Unity has destroyed that owner.
            int frame = Time.frameCount;
            int kept = 0;
            for (int i = 0; i < _ownedClones.Count; i++)
            {
                OwnedCloneRecord c = _ownedClones[i];
                if (c.CloneMesh == null) continue;
                if (c.Smr == null)
                {
                    _retiredClones[c.CloneMesh.GetInstanceID()] = c.CloneMesh;
                    _checkClonesAt = frame + 2 * SceneScanIntervalFrames;
                    continue;
                }
                if (kept != i) _ownedClones[kept] = c;
                kept++;
            }
            if (kept < _ownedClones.Count) _ownedClones.RemoveRange(kept, _ownedClones.Count - kept);

            if (_checkClonesAt >= 0 && frame >= _checkClonesAt)
            {
                // Batch global checks only after owner loss. The incremental
                // inventory can miss hidden renderers or a just-transferred mesh.
                // FleshFit redirects sharedMesh here. Protect both source and display.
                _protectedClones.Clear();
                foreach (SkinnedMeshRenderer smr in Resources.FindObjectsOfTypeAll<SkinnedMeshRenderer>())
                {
                    if (smr == null) continue;
                    ProtectClone(smr.sharedMesh);
                    ProtectClone(DisplayMesh(smr));
                }
                ReleaseUnusedClones();
            }
        }

        private static bool IsLeavingKbBone(Transform bt, RigRegions leaving)
        {
            if (bt == null) return false;
            string n = bt.name;
            if (string.IsNullOrEmpty(n) || !n.StartsWith("KB_", StringComparison.Ordinal)) return false;
            if ((leaving & RigRegions.KneeL) != 0 && (n == "KB_KneeF_L" || n == "KB_KneeB_L")) return true;
            if ((leaving & RigRegions.KneeR) != 0 && (n == "KB_KneeF_R" || n == "KB_KneeB_R")) return true;
            if ((leaving & RigRegions.ArmL) != 0 && (n == "KB_ElboF_L" || n == "KB_ElboB_L" || n == "KB_ElboTip_L" || n == "KB_ElboUpper_L" || n == "KB_ForearmRidge_L" || n == "KB_ArmMid_L" || n == "KB_ArmEnd_L")) return true;
            if ((leaving & RigRegions.ArmR) != 0 && (n == "KB_ElboF_R" || n == "KB_ElboB_R" || n == "KB_ElboTip_R" || n == "KB_ElboUpper_R" || n == "KB_ForearmRidge_R" || n == "KB_ArmMid_R" || n == "KB_ArmEnd_R")) return true;
            if ((leaving & RigRegions.ShoulderL) != 0 && n == "KB_Deltoid_L") return true;
            if ((leaving & RigRegions.ShoulderR) != 0 && n == "KB_Deltoid_R") return true;
            if ((leaving & RigRegions.HipL) != 0 && n == "KB_HipLeg_L") return true;
            if ((leaving & RigRegions.HipR) != 0 && n == "KB_HipLeg_R") return true;
            return false;
        }

        /// <summary>
        /// Defense-in-depth: if an external plugin (e.g. KK_SliderHighlight / MaterialEditor)
        /// cloned a skinned mesh while KK_KneeRig was active, that clone carries KB_* bone
        /// references without a MeshRecord. Sanitize any such untracked SMRs before Teardown()
        /// destroys the KB_* transforms so no vertices ever collapse to (0,0,0) on toggle-OFF.
        /// </summary>
        internal static void SanitizeOrphanedKbMeshes(Transform meshRoot, RigRegions leaving)
        {
            if (meshRoot == null) return;
            if ((leaving & (RigRegions.Knees | RigRegions.Arms | RigRegions.ShoulderL | RigRegions.ShoulderR
                | RigRegions.HipL | RigRegions.HipR)) == 0)
                return;

            SkinnedMeshRenderer[] smrs = SkinCandidates.Read(meshRoot);
            if (smrs == null) return;
            // Keep siblings stable while resolving the body's prior lease first.
            int bodyIndex = FindBodyRenderer(smrs);
            if (bodyIndex > 0)
            {
                SkinnedMeshRenderer primary = smrs[bodyIndex];
                Array.Copy(smrs, 0, smrs, 1, bodyIndex);
                smrs[0] = primary;
            }

            for (int si = 0; si < smrs.Length; si++)
            {
                SkinnedMeshRenderer smr = smrs[si];
                if (smr == null) continue;
                Mesh mesh = smr.sharedMesh;
                if (mesh == null || IsPending(mesh) || _meshRecords.ContainsKey(mesh.GetInstanceID())) continue;

                // An immediate toggle can precede even the first ownership scan.
                // Retire the previous lease before the lossy orphan fallback.
                MeshRecord previous = null;
                foreach (MeshRecord record in _meshRecords.Values)
                {
                    if (record.Smr != smr || record.Mesh == mesh) continue;
                    if (HasLimbLease(record, "ElbowL", "ElbowR") || HasHosieryLease(record)
                        || string.Equals(smr.name, "o_body_a", StringComparison.OrdinalIgnoreCase))
                        previous = record;
                    break;
                }
                if (previous != null) RestoreAndDropRecord(previous);
                if (LoanFor(smr) != null || IsPending(mesh)) continue;

                Transform[] bones = smr.bones;
                if (bones == null || bones.Length == 0) continue;

                int bLen = bones.Length;
                bool[] bad = null;
                int badCount = 0;
                for (int i = 0; i < bLen; i++)
                {
                    if (IsLeavingKbBone(bones[i], leaving))
                    {
                        if (bad == null) bad = new bool[bLen];
                        bad[i] = true;
                        badCount++;
                    }
                }
                if (badCount == 0) continue;

                int fallbackIdx = -1;
                for (int i = 0; i < bLen; i++)
                {
                    if (!bad[i] && bones[i] != null) { fallbackIdx = i; break; }
                }
                if (fallbackIdx < 0) continue;

                int[] parentIdx = new int[bLen];
                for (int i = 0; i < bLen; i++)
                {
                    if (!bad[i]) { parentIdx[i] = i; continue; }
                    int mapped = fallbackIdx;
                    Transform p = bones[i] != null ? bones[i].parent : null;
                    while (p != null && p.name != null && p.name.StartsWith("KB_", StringComparison.Ordinal))
                        p = p.parent;
                    if (p != null)
                    {
                        for (int j = 0; j < bLen; j++)
                        {
                            if (!bad[j] && bones[j] == p) { mapped = j; break; }
                        }
                    }
                    parentIdx[i] = mapped;
                }

                bool canMutateMesh = mesh.isReadable && IsExclusiveMeshOwner(mesh, smr);
                int trimLen = bLen;
                while (trimLen > 1 && bad[trimLen - 1]) trimLen--;

                Matrix4x4[] bp = null;
                bool canTrim = canMutateMesh && trimLen < bLen;
                if (canTrim)
                {
                    bp = mesh.bindposes;
                    if (bp == null || bp.Length != bLen) canTrim = false;
                }
                int limitLen = canTrim ? trimLen : bLen;

                if (canMutateMesh)
                {
                    BoneWeight[] bw = mesh.boneWeights;
                    if (bw != null && bw.Length > 0)
                    {
                        bool bwChanged = false;
                        for (int v = 0; v < bw.Length; v++)
                        {
                            BoneWeight w = bw[v];
                            bool b0 = w.weight0 > 0f && w.boneIndex0 >= 0 && w.boneIndex0 < bLen && bad[w.boneIndex0];
                            bool b1 = w.weight1 > 0f && w.boneIndex1 >= 0 && w.boneIndex1 < bLen && bad[w.boneIndex1];
                            bool b2 = w.weight2 > 0f && w.boneIndex2 >= 0 && w.boneIndex2 < bLen && bad[w.boneIndex2];
                            bool b3 = w.weight3 > 0f && w.boneIndex3 >= 0 && w.boneIndex3 < bLen && bad[w.boneIndex3];
                            bool z0 = !b0 && (w.boneIndex0 >= limitLen || (w.boneIndex0 >= 0 && w.boneIndex0 < bLen && bad[w.boneIndex0]));
                            bool z1 = !b1 && (w.boneIndex1 >= limitLen || (w.boneIndex1 >= 0 && w.boneIndex1 < bLen && bad[w.boneIndex1]));
                            bool z2 = !b2 && (w.boneIndex2 >= limitLen || (w.boneIndex2 >= 0 && w.boneIndex2 < bLen && bad[w.boneIndex2]));
                            bool z3 = !b3 && (w.boneIndex3 >= limitLen || (w.boneIndex3 >= 0 && w.boneIndex3 < bLen && bad[w.boneIndex3]));
                            if (!b0 && !b1 && !b2 && !b3 && !z0 && !z1 && !z2 && !z3) continue;

                            if (z0) { w.weight0 = 0f; w.boneIndex0 = fallbackIdx; }
                            if (z1) { w.weight1 = 0f; w.boneIndex1 = fallbackIdx; }
                            if (z2) { w.weight2 = 0f; w.boneIndex2 = fallbackIdx; }
                            if (z3) { w.weight3 = 0f; w.boneIndex3 = fallbackIdx; }

                            if (b0 || b1 || b2 || b3)
                            {
                                int firstBad = b0 ? w.boneIndex0 : (b1 ? w.boneIndex1 : (b2 ? w.boneIndex2 : w.boneIndex3));
                                if (b0) { w.weight0 = 0f; w.boneIndex0 = fallbackIdx; }
                                if (b1) { w.weight1 = 0f; w.boneIndex1 = fallbackIdx; }
                                if (b2) { w.weight2 = 0f; w.boneIndex2 = fallbackIdx; }
                                if (b3) { w.weight3 = 0f; w.boneIndex3 = fallbackIdx; }

                                float sum = w.weight0 + w.weight1 + w.weight2 + w.weight3;
                                if (sum > 1e-5f)
                                {
                                    float inv = 1f / sum;
                                    w.weight0 *= inv; w.weight1 *= inv; w.weight2 *= inv; w.weight3 *= inv;
                                }
                                else
                                {
                                    int mapped = parentIdx[firstBad];
                                    if (mapped >= limitLen) mapped = fallbackIdx;
                                    w.boneIndex0 = mapped; w.weight0 = 1f;
                                    w.boneIndex1 = 0; w.weight1 = 0f;
                                    w.boneIndex2 = 0; w.weight2 = 0f;
                                    w.boneIndex3 = 0; w.weight3 = 0f;
                                }
                            }
                            bw[v] = w;
                            bwChanged = true;
                        }
                        if (bwChanged) mesh.boneWeights = bw;
                    }
                }

                if (canTrim)
                {
                    Matrix4x4[] newBp = new Matrix4x4[trimLen];
                    Transform[] newBones = new Transform[trimLen];
                    for (int i = 0; i < trimLen; i++)
                    {
                        newBp[i] = bp[i];
                        newBones[i] = bad[i] ? bones[parentIdx[i]] : bones[i];
                    }
                    mesh.bindposes = newBp;
                    smr.bones = newBones;
                }
                else
                {
                    for (int i = 0; i < bLen; i++)
                        if (bad[i]) bones[i] = bones[parentIdx[i]];
                    smr.bones = bones;
                }
            }
        }

        // A scope is one character application, never a frame. Timeline and
        // nested re-entry must see a fresh set of ownership and helper checks.
        private static long _nextScope, _rigScope;
        internal static void BeginRigChecks() { _rigScope = ++_nextScope; }
        internal static void EndRigChecks() { _rigScope = 0; }

        private static bool ValidateRecord(MeshRecord rec, bool forceFull = false)
        {
            // A prior validation in this same synchronous character pass has
            // checked the ownership generation. Retired records lose Live first.
            if (!forceFull && _rigScope != 0 && rec != null && rec.Live && rec.CheckedScope == _rigScope
                && !_forceNextSceneScan && rec.Smr != null && rec.Mesh != null
                && rec.Smr.sharedMesh == rec.Mesh && rec.Mesh.vertexCount == rec.StockWeights.Length)
                return true;

            if (!IsCurrentRecord(rec)) return false;
            bool valid = ValidateBinding(rec, forceFull);
            if (valid) rec.CheckedScope = _rigScope;
            return valid;
        }

        private static bool ValidateBinding(MeshRecord rec, bool forceFull)
        {
            if (!IsExclusiveMeshOwner(rec.Mesh, rec.Smr) || rec.Mesh.vertexCount != rec.StockWeights.Length
                || HasDeadHelpers(rec))
            {
                if (DumpHistory.Enabled && rec.Live && rec.Smr != null && rec.Mesh != null &&
                    rec.Smr.sharedMesh == rec.Mesh && rec.Mesh.vertexCount == rec.StockWeights.Length)
                    DumpHistory.Record("BindingLost", rec.Smr, rec.Mesh, HasDeadHelpers(rec) ? "DeadHelpers" :
                        (!rec.Mesh.isReadable ? "Unreadable" : "OwnerMismatch"));
                RestoreAndDropRecord(rec);
                return false;
            }
            if (!rec.Live) return false; // The ownership scan may have retired this record.
            if (!forceFull && rec.ValidatedPass == _meshPass) return true;

            int frame = Time.frameCount;
            if (!forceFull && !_forceNextSceneScan && frame < rec.NextValidationFrame)
            {
                rec.ValidatedPass = _meshPass;
                return true;
            }

            rec.Mesh.GetBindposes(_bindposeScratch);
            bool posesMatch = BindposesMatch(rec.CurrentBindposes);
            if (posesMatch)
            {
                Transform[] live = rec.Smr.bones;
                if (SameBoneOrder(rec.CurrentBones, live)
                    || (rec.Slots.Count == 0 && rec.PaddedBones != null && SameBoneOrder(rec.PaddedBones, live))
                    || RestoreRevertedBones(rec, live))
                {
                    rec.ValidatedPass = _meshPass;
                    rec.NextValidationFrame = NextCheckFrame(frame, rec.ValidationPhase);
                    return true;
                }
            }
            if (DumpHistory.Enabled)
                DumpHistory.Record("BindingLost", rec.Smr, rec.Mesh, posesMatch ? "BoneOrderMismatch" : "BindposeMismatch");
            RestoreAndDropRecord(rec);
            return false;
        }

        internal static bool TryReadBinding(SkinnedMeshRenderer smr, out MeshRecord rec, out Transform[] bones)
        {
            string ignored;
            return TryReadBinding(smr, out rec, out bones, out ignored);
        }

        // Report the actual gate that refused the binding. In particular, an
        // unknown set of helper bones is not proof that a mesh is shared.
        private static bool TryReadBinding(SkinnedMeshRenderer smr, out MeshRecord rec, out Transform[] bones, out string blocked)
        {
            blocked = null;
            bones = null;
            rec = null;
            Mesh mesh = smr != null ? smr.sharedMesh : null;
            if (mesh == null) { blocked = "NoMesh"; return false; }
            if (_meshRecords.TryGetValue(mesh.GetInstanceID(), out rec) && !ValidateRecord(rec))
                rec = null;
            if (!IsExclusiveMeshOwner(mesh, smr) || (rec != null && rec.Smr != smr))
            {
                int users;
                _sceneMeshRefCount.TryGetValue(mesh.GetInstanceID(), out users);
                blocked = users > 1 ? "Shared" : "OwnerMismatch";
                return false;
            }

            bones = rec != null ? rec.CurrentBones : smr.bones;
            if (bones == null || bones.Length == 0) { blocked = "NoBones"; return false; }
            if (rec != null) return true;
            // Without a matching record there is no proof of what any KB slot replaced.
            for (int i = 0; i < bones.Length; i++)
                if (bones[i] != null && bones[i].name.StartsWith("KB_", StringComparison.Ordinal))
                {
                    blocked = "UntrackedHelper";
                    if (DumpHistory.Enabled) DumpHistory.Record("BindingRejected", smr, mesh, blocked);
                    return false;
                }
            return true;
        }

        // During replacement the visible mesh is already the successor.
        // Classify only from the original record, never its bent helper rows.
        private static bool IsCustomHosiery(SkinnedMeshRenderer smr, Transform[] bones, BoneWeight[] rows)
        {
            Transform slot = smr.transform;
            while (slot != null && !string.Equals(slot.name, "ct_socks", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(slot.name, "ct_panst", StringComparison.OrdinalIgnoreCase)) slot = slot.parent;
            if (slot == null || bones == null || rows == null) return false;
            int[] tags = new int[bones.Length];
            for (int i = 0; i < bones.Length; i++)
            {
                if (bones[i] == null) continue;
                string n = bones[i].name;
                if (!n.StartsWith("cf_s_", StringComparison.OrdinalIgnoreCase)
                    && !n.StartsWith("cf_j_", StringComparison.OrdinalIgnoreCase)
                    && !n.StartsWith("cf_d_", StringComparison.OrdinalIgnoreCase)) continue;
                int side = n.EndsWith("_L", StringComparison.OrdinalIgnoreCase) ? 0 :
                    n.EndsWith("_R", StringComparison.OrdinalIgnoreCase) ? 2 : -1;
                if (side < 0) continue;
                if (n.IndexOf("thigh", 5, StringComparison.OrdinalIgnoreCase) == 5) tags[i] = 1 << side;
                if (n.IndexOf("leg", 5, StringComparison.OrdinalIgnoreCase) == 5) tags[i] = 2 << side;
            }
            int span = 0;
            for (int i = 0; i < rows.Length; i++)
                for (int k = 0; k < 4; k++)
                {
                    int b = SlotBone(rows[i], k);
                    if ((uint)b >= (uint)tags.Length || SlotWeightAt(rows[i], k) <= 0.01f) continue;
                    span |= tags[b];
                    if ((span & 3) == 3 || (span & 12) == 12) return true;
                }
            return false;
        }

        private static bool IsHosiery(SkinnedMeshRenderer smr)
        {
            string name = smr.name;
            return !string.IsNullOrEmpty(name) && (name.StartsWith("o_panst", StringComparison.OrdinalIgnoreCase)
                || name.StartsWith("o_socks", StringComparison.OrdinalIgnoreCase));
        }

        // KK male bodies and some garments expose a 101st transform without a
        // corresponding bind pose. A 101/101 renderer (e.g. shadow caster) is
        // already complete. Never remove a weighted slot or change the asset.
        private static bool HasUnusedBodyTail(SkinnedMeshRenderer smr, Mesh mesh,
            Transform[] bones, int bound, BoneWeight[] weights)
        {
            if (bound != 100 || bones.Length != 101 || bones[bound] == null
                || bones[bound].name != "cf_d_bust00" || !mesh.isReadable) return false;
            ChaControl owner = smr.GetComponentInParent<ChaControl>();
            if (owner == null || owner.sex != 0 || !bones[bound].IsChildOf(owner.transform)) return false;
            for (int i = 0; i < bound; i++)
                if (bones[i] == null) return false;
            if (weights == null) weights = mesh.boneWeights;
            if (weights == null || weights.Length == 0 || weights.Length != mesh.vertexCount) return false;
            for (int i = 0; i < weights.Length; i++)
            {
                BoneWeight w = weights[i];
                if (!(w.weight0 >= 0f && w.weight1 >= 0f && w.weight2 >= 0f && w.weight3 >= 0f)
                    || float.IsInfinity(w.weight0 + w.weight1 + w.weight2 + w.weight3)) return false;
            }
            return WeightsInBounds(weights, bound);
        }

        internal static bool TryBoundPrefix(SkinnedMeshRenderer smr, Mesh mesh,
            Matrix4x4[] poses, ref Transform[] bones)
        {
            Transform[] ignored;
            return TryBoundPrefix(smr, mesh, poses, ref bones, null, out ignored);
        }

        internal static bool TryBoundPrefix(SkinnedMeshRenderer smr, Mesh mesh,
            Matrix4x4[] poses, ref Transform[] bones, BoneWeight[] weights, out Transform[] original)
        {
            original = null;
            if (bones == null || poses == null || poses.Length == 0) return false;
            if (bones.Length == poses.Length) return true;
            if (!HasUnusedBodyTail(smr, mesh, bones, poses.Length, weights)) return false;
            original = bones;
            Array.Resize(ref bones, poses.Length);
            return true;
        }

        // Only tolerate a provably unused suffix on hosiery. Never compact holes,
        // move live transforms, invent bind matrices, or mutate a shared asset.
        private static bool HasEmptyHosieryTail(SkinnedMeshRenderer smr, Transform[] bones,
            int bound, BoneWeight[] weights, Mesh mesh)
        {
            if (bound <= 0 || bound >= bones.Length || weights == null || weights.Length != mesh.vertexCount)
                return false;
            if (!IsHosiery(smr) && !IsCustomHosiery(smr, bones, weights)) return false;
            for (int i = bound; i < bones.Length; i++)
                if (bones[i] != null) return false;
            for (int i = 0; i < bound; i++)
                if (bones[i] == null) return false;
            return WeightsInBounds(weights, bound);
        }

        internal static MeshRecord EnsureMeshRecord(Mesh mesh, SkinnedMeshRenderer smr,
            BoneWeight[] liveBw, Matrix4x4[] liveBp, Transform[] liveBones, MeshRecord source, Transform[] original)
        {
            if (IsAccessoryRenderer(smr)) return null;
            if (!IsExclusiveMeshOwner(mesh, smr) || liveBw == null || liveBp == null || liveBones == null)
                return null;
            int mid = mesh.GetInstanceID();
            MeshRecord rec;
            _meshRecords.TryGetValue(mid, out rec);
            // Never adopt arrays borrowed from a retired or replaced record.
            if (rec != source) return null;
            if (rec != null)
                return rec.Mesh == mesh && rec.Smr == smr && ValidateRecord(rec) ? rec : null;

            // With no source, all callers transfer fresh Unity getter arrays
            // (or the trimmed bone array). Only the working copies can be shared
            // by active regions. Keep the stock arrays separate for release.
            rec = new MeshRecord();
            rec.Mesh = mesh;
            rec.MeshId = mid;
            rec.Smr = smr;
            rec.StockBones = liveBones;
            rec.PaddedBones = original;
            rec.StockBindposes = liveBp;
            rec.StockWeights = liveBw;
            rec.WorkingWeights = (BoneWeight[])liveBw.Clone();
            rec.CurrentBones = (Transform[])liveBones.Clone();
            rec.CurrentBindposes = (Matrix4x4[])liveBp.Clone();
            rec.Live = true;
            rec.ValidatedPass = _meshPass;
            rec.NextValidationFrame = NextCheckFrame(Time.frameCount, rec.ValidationPhase);
            rec.DirtyVertices = new int[liveBw.Length];
            rec.Dirty = new bool[liveBw.Length];
            _meshRecords[mid] = rec;
            return rec;
        }

        private static bool IsReservedAnatomicalBone(Transform bt)
        {
            if (bt == null) return false;
            string n = bt.name;
            if (string.IsNullOrEmpty(n)) return false;
            return n.StartsWith("KB_", StringComparison.Ordinal)
                || n.StartsWith("cf_j_", StringComparison.Ordinal)
                || n.StartsWith("cf_s_", StringComparison.Ordinal)
                || n.StartsWith("cf_d_", StringComparison.Ordinal)
                || n.StartsWith("cf_dd_", StringComparison.Ordinal);
        }

        // A pair is all-or-nothing. The elbow tip may use a third free slot
        // or be appended after the pair. Never renumber an existing lease.
        internal static RegionSlot PlanSlots(MeshRecord rec, string regionKey, bool allowReuse,
            int[] avoidIndices, int requested, out int first, out int second, out int tip, out bool reused)
        {
            RegionSlot existing = rec.FindSlot(regionKey);
            if (existing != null)
            {
                first = existing.FIdx;
                second = existing.BIdx;
                tip = existing.TipIdx;
                reused = existing.ReusedSlots;
                return existing;
            }

            int n = rec.CurrentBones.Length;
            first = second = tip = -1;
            if (allowReuse && rec.StockBones.Length > 200)
            {
                bool[] used = new bool[n];
                for (int v = 0; v < rec.StockWeights.Length; v++)
                {
                    MarkUsedSlots(ref rec.StockWeights[v], used, n);
                    MarkUsedSlots(ref rec.WorkingWeights[v], used, n);
                }
                if (avoidIndices != null)
                    foreach (int i in avoidIndices)
                        if ((uint)i < (uint)n) used[i] = true;

                int found = 0;
                for (int i = 0; i < n && found < requested; i++)
                {
                    if (used[i] || rec.IsIndexReservedByOther(i, regionKey)
                        || IsReservedAnatomicalBone(rec.CurrentBones[i])) continue;
                    if (found == 0) first = i;
                    else if (found == 1) second = i;
                    else tip = i;
                    found++;
                }
            }

            reused = requested == 1 ? first >= 0 : second >= 0;
            if (!reused)
            {
                first = n;
                if (requested >= 2) second = n + 1;
            }
            if (requested == 3 && tip < 0)
            {
                int append = reused ? n : n + 2;
                if (append < 255) tip = append;
            }
            return null;
        }

        internal static void PlanRegionSlots(MeshRecord rec, string key, bool allowReuse,
            int[] avoid, out int first, out int second, out bool reused)
        {
            int unused;
            PlanSlots(rec, key, allowReuse, avoid, 2, out first, out second, out unused, out reused);
        }

        internal static void PlanSingleRegionSlot(MeshRecord rec, string key, bool allowReuse,
            int[] avoid, out int first, out bool reused)
        {
            int second, tip;
            PlanSlots(rec, key, allowReuse, avoid, 1, out first, out second, out tip, out reused);
        }

        private static void MarkUsedSlots(ref BoneWeight wv, bool[] used, int n)
        {
            if (wv.weight0 > 0f && wv.boneIndex0 >= 0 && wv.boneIndex0 < n) used[wv.boneIndex0] = true;
            if (wv.weight1 > 0f && wv.boneIndex1 >= 0 && wv.boneIndex1 < n) used[wv.boneIndex1] = true;
            if (wv.weight2 > 0f && wv.boneIndex2 >= 0 && wv.boneIndex2 < n) used[wv.boneIndex2] = true;
            if (wv.weight3 > 0f && wv.boneIndex3 >= 0 && wv.boneIndex3 < n) used[wv.boneIndex3] = true;
        }

        internal static bool CommitRegion(MeshRecord rec, Edit edit, bool reusedSlots, Matrix4x4 bpF, Matrix4x4 bpB)
        {
            if (!ValidateRecord(rec, true) || edit.Smr != rec.Smr || edit.Mesh != rec.Mesh) return false;
            int fIdx = edit.FTIdx, bIdx = edit.BTIdx;
            RegionSlot slot = rec.FindSlot(edit.RegionKey);
            if (slot != null && slot.Edit != null) return false;
            edit.PrepareBlends();
            if (slot == null)
            {
                slot = new RegionSlot();
                slot.Key = edit.RegionKey;
                slot.FIdx = fIdx;
                slot.BIdx = bIdx;
                slot.ReusedSlots = reusedSlots;
                int insert = 0;
                while (insert < rec.Slots.Count && string.CompareOrdinal(rec.Slots[insert].Key, slot.Key) < 0) insert++;
                rec.Slots.Insert(insert, slot);
            }
            slot.TipIdx = edit.TipIdx;
            slot.TipBone = edit.TipBone;
            slot.RidgeIdx = edit.RidgeIdx;
            slot.RidgeBone = edit.RidgeBone;
            slot.UpperSlopeIdx = edit.UpperSlopeIdx;
            slot.UpperSlopeBone = edit.UpperSlopeBone;
            slot.FtBone = edit.FTBone;
            slot.BtBone = edit.BTBone;
            rec.CheckedScope = 0;
            rec.RingsValid = false;
            slot.Edit = edit;
            edit.Record = rec;
            edit.BoundRevision = rec.ExternalRevision;
            edit.Slot = slot;

            // A weight-only region never reserves or rewrites bind slots.
            if (edit.OtherHipWeights != null) { Changed(rec, SkinChanges.Layout); return true; }
            int needLen = Math.Max(edit.UpperSlopeIdx, Math.Max(Math.Max(edit.TipIdx, edit.RidgeIdx), Math.Max(fIdx, bIdx))) + 1;
            ArmSkinPair pair = edit.UpperArm;
            if (pair != null)
            {
                slot.ArmStart = pair.Start;
                needLen = Math.Max(needLen, pair.Start + 2);
                if (rec.ArmMap == null) rec.ArmMap = new int[rec.StockBones.Length];
            }
            if (rec.CurrentBones.Length < needLen)
            {
                Array.Resize(ref rec.CurrentBones, needLen);
                Array.Resize(ref rec.CurrentBindposes, needLen);
            }
            if (edit.TipIdx >= 0)
            {
                rec.CurrentBones[edit.TipIdx] = edit.TipBone;
                rec.CurrentBindposes[edit.TipIdx] = bpF;
            }
            if (edit.RidgeIdx >= 0)
            {
                rec.CurrentBones[edit.RidgeIdx] = edit.RidgeBone;
                rec.CurrentBindposes[edit.RidgeIdx] = rec.CurrentBindposes[edit.RidgeSource];
            }
            if (edit.UpperSlopeIdx >= 0)
            {
                rec.CurrentBones[edit.UpperSlopeIdx] = edit.UpperSlopeBone;
                rec.CurrentBindposes[edit.UpperSlopeIdx] = bpF;
            }
            if (pair != null)
            {
                rec.CurrentBones[pair.Start] = pair.Mid;
                rec.CurrentBones[pair.Start + 1] = pair.End;
                rec.CurrentBindposes[pair.Start] = rec.CurrentBindposes[pair.MidSource];
                rec.CurrentBindposes[pair.Start + 1] = rec.CurrentBindposes[pair.EndSource];
            }
            rec.CurrentBones[fIdx] = edit.FTBone;
            rec.CurrentBindposes[fIdx] = bpF;
            if (bIdx >= 0)
            {
                rec.CurrentBones[bIdx] = edit.BTBone;
                rec.CurrentBindposes[bIdx] = bpB;
            }
            rec.Mesh.bindposes = rec.CurrentBindposes;
            rec.Smr.bones = rec.CurrentBones;
            Changed(rec, SkinChanges.Layout);
            return true;
        }

        private static bool OwnsSlot(Edit edit)
        {
            MeshRecord rec = edit.Record;
            return rec != null && rec.Live
                && SameObject(rec.Smr, edit.Smr)
                && SameObject(rec.Mesh, edit.Mesh)
                && edit.Slot != null && ReferenceEquals(edit.Slot.Edit, edit);
        }

        internal static bool ValidateEdits(List<Edit> edits, bool full = false)
        {
            bool valid = true;
            for (int i = 0; i < edits.Count; i++)
            {
                Edit edit = edits[i];
                if (!OwnsSlot(edit) || !ValidateRecord(edit.Record, full)) valid = false;
            }
            return valid;
        }

        internal static void ReleaseMeshRegion(Edit edit)
        {
            if (!OwnsSlot(edit) || !ValidateRecord(edit.Record, true)) return;
            MeshRecord rec = edit.Record;
            RegionSlot slot = edit.Slot;
            rec.CheckedScope = 0;
            // Release never removes or reorders the slot. Its old integer links
            // are inert while Edit is null, including during a partial restore.
            slot.Edit = null;
            if (!rec.AnyActive())
            {
                RestoreAndDropRecord(rec);
                return;
            }

            if (edit.RingIndices != null && edit.RingIndices.Length > 0)
            {
                MarkDirty(rec, edit.RingIndices);
                if (edit.UpperArm != null) MarkDirty(rec, edit.UpperArm.Vertices);
                try { SubmitWeights(rec); }
                catch
                {
                    rec.RingsValid = false;
                    slot.Edit = edit;
                    throw;
                }
                if (!rec.Live) return;
            }
            if (edit.OtherHipWeights != null) return;
            if (slot.TipIdx >= 0) RestoreSlot(rec, slot.TipIdx);
            if (slot.RidgeIdx >= 0) RestoreSlot(rec, slot.RidgeIdx);
            if (slot.UpperSlopeIdx >= 0) RestoreSlot(rec, slot.UpperSlopeIdx);
            if (edit.UpperArm != null)
            {
                RestoreSlot(rec, slot.ArmStart);
                RestoreSlot(rec, slot.ArmStart + 1);
            }
            RestoreSlot(rec, slot.FIdx);
            if (slot.BIdx >= 0) RestoreSlot(rec, slot.BIdx);
            rec.Mesh.bindposes = rec.CurrentBindposes;
            rec.Smr.bones = rec.CurrentBones;
            Changed(rec, SkinChanges.Layout);
        }

        private static void RestoreSlot(MeshRecord rec, int index)
        {
            int stock = index < rec.StockBones.Length ? index : 0;
            rec.CurrentBones[index] = rec.StockBones[stock];
            rec.CurrentBindposes[index] = rec.StockBindposes[stock];
        }

        internal static void DiscardEmptyMeshRecord(Mesh m)
        {
            if (m == null) return;
            int mid = m.GetInstanceID();
            MeshRecord rec;
            if (_meshRecords.TryGetValue(mid, out rec) && rec.Slots.Count == 0)
            {
                rec.Live = false;
                _meshRecords.Remove(mid);
            }
        }

        // Sharing is a scene-wide fact. Keep the owner snapshot atomic even when
        // the individual binding and garment checks run on different frames.
        private static int _meshPass;
        private static bool _sceneScanned;
        private static Scene _pluginScene;
        private static readonly Dictionary<int, int> _sceneMeshRefCount = new Dictionary<int, int>();
        private static readonly Dictionary<int, SkinnedMeshRenderer> _sceneMeshOwner = new Dictionary<int, SkinnedMeshRenderer>();
        private sealed class OwnedCloneRecord
        {
            public SkinnedMeshRenderer Smr;
            public Mesh OriginalMesh;
            public Mesh CloneMesh;
            public Transform[] OriginalBones;
            public Transform OriginalRootBone;
            public Bounds OriginalBounds;
        }

        private static readonly List<OwnedCloneRecord> _ownedClones = new List<OwnedCloneRecord>();
        private static readonly List<GameObject> _sceneRoots = new List<GameObject>(32);
        private static readonly List<SkinnedMeshRenderer> _sceneRenderers = new List<SkinnedMeshRenderer>(64);
        private static readonly List<SkinnedMeshRenderer> _smrScratch = new List<SkinnedMeshRenderer>(64);
        internal static void SetPluginScene(Scene scene)
        {
            _pluginScene = scene;
        }

        // Scene-owner scan throttling (contributed by T佬 / KK_BodyRigEnhance):
        // Avoid full-scene GetComponentsInChildren<SkinnedMeshRenderer> every frame;
        // re-scan when topology changes (scene load/unload, Build/Reset, new garments)
        // or after SceneScanIntervalFrames frames.
        private const int SceneScanIntervalFrames = 30;
        private static int _bindingPhase;

        // Separate sequences for meshes and characters. Step 11 visits all 30
        // slots and spreads small groups even when constructed in a single frame.
        internal static int AllocatePhase(ref int cursor)
        {
            cursor = (cursor + 11) % SceneScanIntervalFrames;
            return cursor;
        }

        internal static int NextCheckFrame(int frame, int phase)
        {
            int delta = phase - frame % SceneScanIntervalFrames;
            return frame + (delta > 0 ? delta : delta + SceneScanIntervalFrames);
        }

        private static int _lastSceneScanFrame = -9999;
        private static int _lastMeshPassFrame = -9999;
        private static bool _forceNextSceneScan = true;

        private struct SmrSignature
        {
            internal WeakReference Root;
            internal int Frame, Value;
        }

        // Keep the previous signature for change detection without retaining
        // character roots after their Unity objects are destroyed.
        private static readonly Dictionary<int, SmrSignature> _smrSignatures =
            new Dictionary<int, SmrSignature>();

        internal static void NotifySceneTopologyChanged()
        {
            _rigScope = 0;
            _forceNextSceneScan = true;
            _audit.Clear();
            _sceneScanned = false;
            _smrSignatures.Clear();
        }

        internal static void BeginMeshPass()
        {
            int frame = Time.frameCount;
            if (_forceNextSceneScan || frame != _lastMeshPassFrame)
            {
                _lastMeshPassFrame = frame;
                _meshPass++;
            }
            if (_forceNextSceneScan || frame != _auditFrame)
                _sceneScanned = false;
        }

        // Index renderer identities, never a partial set of mesh users. Keep inactive
        // and temporarily unbound renderers as well. A moved renderer remains indexed
        // until Unity actually destroys it, even if its old character was removed.
        private static readonly Dictionary<int, SkinnedMeshRenderer> _knownRenderers =
            new Dictionary<int, SkinnedMeshRenderer>(256);
        private static readonly List<int> _deadRenderers = new List<int>(32);
        private static bool _bindingsDirty;

        internal static void InvalidateBindings()
        {
            _rigScope = 0;
            _bindingsDirty = true;
            _sceneScanned = false;
        }

        internal static void ObserveRenderer(SkinnedMeshRenderer smr)
        {
            if (smr == null) return;
            int id = smr.GetInstanceID();
            SkinnedMeshRenderer previous;
            if (_knownRenderers.TryGetValue(id, out previous) && ReferenceEquals(smr, previous)) return;
            _knownRenderers[id] = smr;
            InvalidateBindings();
        }

        internal static void ObserveRenderers(IList<SkinnedMeshRenderer> renderers)
        {
            for (int i = 0; i < renderers.Count; i++) ObserveRenderer(renderers[i]);
        }

        internal static void CharacterChanged(Transform root)
        {
            InvalidateBindings();
            _smrSignatures.Clear();
            if (root == null) return;
            root.GetComponentsInChildren<SkinnedMeshRenderer>(true, _sceneRenderers);
            ObserveRenderers(_sceneRenderers);
            _sceneRenderers.Clear();
        }

        private struct AuditNode
        {
            internal Transform Node;
            internal int Child;
            internal AuditNode(Transform node) { Node = node; Child = -1; }
        }

        private const int AuditInterval = 120;
        private static readonly List<AuditNode> _audit = new List<AuditNode>(128);
        private static int _auditFrame = -1, _nextAudit;
        private static readonly long AuditBudget = System.Diagnostics.Stopwatch.Frequency / 4000;

        private static void AddSceneRoots(Scene scene, bool immediate)
        {
            if (!scene.IsValid() || !scene.isLoaded) return;
            scene.GetRootGameObjects(_sceneRoots);
            for (int i = 0; i < _sceneRoots.Count; i++)
            {
                GameObject root = _sceneRoots[i];
                if (root == null) continue;
                if (!immediate) _audit.Add(new AuditNode(root.transform));
                else
                {
                    root.GetComponentsInChildren<SkinnedMeshRenderer>(true, _sceneRenderers);
                    ObserveRenderers(_sceneRenderers);
                }
            }
            _sceneRoots.Clear();
            _sceneRenderers.Clear();
        }

        private static void StartAudit(bool immediate)
        {
            _audit.Clear();
            bool pluginSceneScanned = false;
            int sceneCount = SceneManager.sceneCount;
            for (int i = 0; i < sceneCount; i++)
            {
                Scene scene = SceneManager.GetSceneAt(i);
                AddSceneRoots(scene, immediate);
                if (scene == _pluginScene) pluginSceneScanned = true;
            }
            if (!pluginSceneScanned) AddSceneRoots(_pluginScene, immediate);
            _nextAudit = Time.frameCount + AuditInterval;
        }

        // A single UI root can cost several milliseconds to walk recursively.
        // Visit individual transforms, including hidden branches, under a soft
        // time budget. This pass can only ADD live users. Never infer exclusivity
        // from a subtree or from mesh assignments read on different frames.
        private static void AuditSlice(int frame)
        {
            if (_audit.Count == 0 && frame < _nextAudit) return;
            long deadline = System.Diagnostics.Stopwatch.GetTimestamp() + AuditBudget;
            if (_audit.Count == 0) StartAudit(false);
            int steps = 0;
            while (_audit.Count > 0)
            {
                int last = _audit.Count - 1;
                AuditNode cursor = _audit[last];
                Transform node = cursor.Node;
                if (node != null && cursor.Child < 0)
                {
                    node.GetComponents<SkinnedMeshRenderer>(_sceneRenderers);
                    ObserveRenderers(_sceneRenderers);
                    cursor.Child = 0;
                }
                if (node != null && cursor.Child < node.childCount)
                {
                    Transform child = node.GetChild(cursor.Child++);
                    _audit[last] = cursor;
                    _audit.Add(new AuditNode(child));
                }
                else _audit.RemoveAt(last);
                if ((++steps & 31) == 0 && System.Diagnostics.Stopwatch.GetTimestamp() >= deadline) break;
            }
            _sceneRenderers.Clear();
            if (_audit.Count == 0) InvalidateBindings();
        }

        // Some preview plugins virtualize sharedMesh in discovery code. The
        // renderer still addresses blend shapes on its displayed mesh. Keep
        // this getter separate from the source-mesh hooks, even after JIT.
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        internal static Mesh DisplayMesh(SkinnedMeshRenderer smr)
        {
            return smr != null ? smr.sharedMesh : null;
        }

        // StudioFleshFit 1.8.x redirects the sharedMesh getter here to the
        // source mesh while a preview owns the rendered copy. Keep it hookable.
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static void ScanScene()
        {
            _sceneMeshRefCount.Clear();
            _sceneMeshOwner.Clear();
            _deadRenderers.Clear();
            foreach (KeyValuePair<int, SkinnedMeshRenderer> pair in _knownRenderers)
            {
                SkinnedMeshRenderer smr = pair.Value;
                if (smr == null) { _deadRenderers.Add(pair.Key); continue; }
                Mesh mesh = smr.sharedMesh;
                if (mesh == null) continue;
                int id = mesh.GetInstanceID();
                int count;
                _sceneMeshRefCount.TryGetValue(id, out count);
                _sceneMeshRefCount[id] = count + 1;
                if (count == 0) _sceneMeshOwner[id] = smr;
            }
            for (int i = 0; i < _deadRenderers.Count; i++) _knownRenderers.Remove(_deadRenderers[i]);
        }

        private static void ScanMeshOwners()
        {
            if (_sceneScanned) return;
            int frame = Time.frameCount;
            if (_auditFrame != frame)
            {
                _auditFrame = frame;
                if (!_forceNextSceneScan) AuditSlice(frame);
            }
            if (!_forceNextSceneScan && !_bindingsDirty && frame - _lastSceneScanFrame < SceneScanIntervalFrames)
            {
                _sceneScanned = true;
                return;
            }

            // New scene, explicit invalidation or teardown: never trust an old
            // inventory. All other refreshes read the current bindings in one pass.
            _rigScope = 0;
            if (_forceNextSceneScan)
            {
                _knownRenderers.Clear();
                StartAudit(true);
            }
            ScanScene();
            _lastSceneScanFrame = frame;
            _forceNextSceneScan = false;
            _bindingsDirty = false;
            _sceneScanned = true;

            _retiredRecords.Clear();
            foreach (MeshRecord rec in _meshRecords.Values)
                if (!IsExclusiveInSnapshot(rec.Mesh, rec.Smr)) _retiredRecords.Add(rec);
            for (int i = 0; i < _retiredRecords.Count; i++)
                RestoreAndDropRecord(_retiredRecords[i]);
            _retiredRecords.Clear();
            MeshSource.PurgeDeadMeshCache();
        }

        // FleshFit redirects this getter and ScanScene to the same source mesh.
        // Keep the getter here and never start another scan inside ScanMeshOwners.
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static bool IsExclusiveInSnapshot(Mesh mesh, SkinnedMeshRenderer smr)
        {
            if (mesh == null) return false;
            int id = mesh.GetInstanceID();
            int count;
            SkinnedMeshRenderer owner;
            return _sceneMeshRefCount.TryGetValue(id, out count) && count == 1
                && mesh.isReadable && smr != null && smr.sharedMesh == mesh
                && _sceneMeshOwner.TryGetValue(id, out owner) && SameObject(owner, smr);
        }

        // Accessory (ACP / normal slot) renderers are rebound by
        // ChaAccessoryClothes.Start() and lose their ArmatureRoot on Maker reload.
        // Never clone them or append KB_* helper bones: a stale 35-bone layout
        // (31 destroyed stock slots + 4 helpers) collapses the upper body and
        // makes fitted gloves clip into the arm.
        private static readonly Dictionary<int, bool> _accessoryRendererCache = new Dictionary<int, bool>();
        internal static bool IsAccessoryRenderer(SkinnedMeshRenderer smr)
        {
            if (smr == null) return false;
            int id = smr.GetInstanceID();
            bool cached;
            if (_accessoryRendererCache.TryGetValue(id, out cached)) return cached;
            bool found = false;
            Transform t = smr.transform;
            for (int depth = 0; t != null && depth < 16; depth++, t = t.parent)
            {
                Component[] comps = t.GetComponents<Component>();
                for (int i = 0; i < comps.Length; i++)
                {
                    Component c = comps[i];
                    if (c == null) continue;
                    string tn = c.GetType().Name;
                    if (tn == "ChaAccessoryClothes" || tn == "ChaAccessoryComponent")
                    { found = true; break; }
                }
                if (found) break;
                string n = t.name;
                if (n != null && n.EndsWith("_acc", StringComparison.OrdinalIgnoreCase))
                { found = true; break; }
            }
            if (_accessoryRendererCache.Count > 4096) _accessoryRendererCache.Clear();
            _accessoryRendererCache[id] = found;
            return found;
        }

        internal static bool IsExclusiveMeshOwner(Mesh mesh, SkinnedMeshRenderer smr)
        {
            if (mesh == null || IsPending(mesh)) return false;
            if (!_sceneScanned) ScanMeshOwners();
            return IsExclusiveInSnapshot(mesh, smr);
        }

        // On the KK/KKS players, a positive ID on a body renderer can be a
        // cached bundle asset. A single live user does not mean that the next
        // character will get a fresh mesh. Detach before any region snapshots
        // bones or adds shapes. Runtime copies still need normal ownership checks.
        internal static bool PrepareBodyMesh(SkinnedMeshRenderer smr)
        {
            if (smr == null) return false;
            Mesh src = smr.sharedMesh;
            if (src == null || src.GetInstanceID() <= 0) return true;
            string name = smr.name;
            if (!IsBodyLikeMesh(name) && name != "o_shadowcaster_cm") return true;
            if (!src.isReadable || IsPending(src) || _meshRecords.ContainsKey(src.GetInstanceID()))
                return false;
            return CloneForRenderer(smr, src, true);
        }

        internal static bool EnsureExclusiveGarmentMesh(SkinnedMeshRenderer smr)
        {
            if (smr == null) return false;
            Mesh src = smr.sharedMesh;
            if (src == null || !src.isReadable) return false;
            if (string.Equals(smr.name, "o_body_a", StringComparison.OrdinalIgnoreCase)) return false;
            if (IsExclusiveMeshOwner(src, smr)) return true;
            return CloneForRenderer(smr, src, false);
        }

        private static bool CloneForRenderer(SkinnedMeshRenderer smr, Mesh src, bool body)
        {
            if (IsAccessoryRenderer(smr)) return false;
            // Never evict a preview to clone a shared source. Retry on release.
            if (DisplayMesh(smr) != src) return false;

            Transform[] bones = smr.bones;
            if (bones == null || bones.Length == 0) return false;
            for (int i = 0; i < bones.Length; i++)
                if (bones[i] != null && bones[i].name.StartsWith("KB_", StringComparison.Ordinal)) return false;

            // A second wearer may arrive after the first has been patched.
            // Recover into the detached clone only. Never reset the other wearer.
            MeshRecord activeRec;
            int oldId = src.GetInstanceID();
            if (!_meshRecords.TryGetValue(oldId, out activeRec))
                for (int i = 0; i < _pendingReturns.Count; i++)
                    if (_pendingReturns[i].Mesh == src) { activeRec = _pendingReturns[i]; break; }
            BoneWeight[] cleanRows = null;
            Matrix4x4[] srcBp;
            if (activeRec != null)
            {
                if (activeRec.Smr == smr || activeRec.Mesh != src) return false;
                src.GetBindposes(_bindposeScratch);
                if (!BindposesMatch(activeRec.CurrentBindposes) || ReadNativeRows(src) != src.vertexCount)
                    return false;
                cleanRows = RecoverCopiedRows(activeRec);
                if (cleanRows == null) return false;
                srcBp = activeRec.StockBindposes;
            }
            else srcBp = src.bindposes;
            if (srcBp == null || (srcBp.Length != bones.Length &&
                !HasUnusedBodyTail(smr, src, bones, srcBp.Length, null) &&
                !HasEmptyHosieryTail(smr, bones, srcBp.Length, src.boneWeights, src))) return false;

            int bsCount = src.blendShapeCount;
            var bsWeights = bsCount > 0 ? RigBlendShapes.Capture(smr, src, RigBlendShapes.Owns, false) : null;

            Mesh clone = UnityEngine.Object.Instantiate(src);
            if (clone == null) return false;
            clone.name = body ? src.name : src.name + "_KKClone";
            if (cleanRows != null)
            {
                WriteNativeWeights(clone, cleanRows);
                clone.bindposes = srcBp;
            }

            // Unity 5.6 Instantiate(Mesh) can drop BlendShapes; copy them explicitly if present.
            if (bsCount > 0 && clone.blendShapeCount != bsCount)
            {
                clone.ClearBlendShapes();
                int vCount = src.vertexCount;
                Vector3[] dv = new Vector3[vCount];
                Vector3[] dn = new Vector3[vCount];
                Vector3[] dt = new Vector3[vCount];
                for (int i = 0; i < bsCount; i++)
                {
                    string bsName = src.GetBlendShapeName(i);
                    int fc = src.GetBlendShapeFrameCount(i);
                    for (int f = 0; f < fc; f++)
                    {
                        float fw = src.GetBlendShapeFrameWeight(i, f);
                        src.GetBlendShapeFrameVertices(i, f, dv, dn, dt);
                        clone.AddBlendShapeFrame(bsName, fw, dv, dn, dt);
                    }
                }
            }

            Transform rootBone = smr.rootBone;
            Bounds bounds = smr.localBounds;
            smr.sharedMesh = clone;
            smr.bones = bones;
            smr.rootBone = rootBone;
            smr.localBounds = bounds;
            if (bsWeights != null)
            {
                RigBlendShapes.Restore(smr, clone, bsWeights);
                JointRigInterop.Queue(smr, clone, SkinChanges.Shapes, -1);
            }

            _ownedClones.Add(new OwnedCloneRecord
            {
                Smr = smr,
                OriginalMesh = src,
                CloneMesh = clone,
                OriginalBones = bones,
                OriginalRootBone = rootBone,
                OriginalBounds = bounds
            });
            int oldCount;
            if (_sceneMeshRefCount.TryGetValue(oldId, out oldCount) && oldCount > 0)
                _sceneMeshRefCount[oldId] = oldCount - 1;
            SkinnedMeshRenderer oldOwner;
            if (_sceneMeshOwner.TryGetValue(oldId, out oldOwner) && oldOwner == smr)
                _sceneMeshOwner.Remove(oldId);
            int newId = clone.GetInstanceID();
            _sceneMeshRefCount[newId] = 1;
            _sceneMeshOwner[newId] = smr;
            InvalidateBindings();
            return true;
        }

        private static readonly Dictionary<int, Mesh> _retiredClones = new Dictionary<int, Mesh>();
        private static readonly Dictionary<int, bool> _protectedClones = new Dictionary<int, bool>();
        private static readonly List<int> _releasedIds = new List<int>();
        private static int _checkClonesAt = -1;

        private static void ProtectClone(Mesh mesh)
        {
            if (mesh == null) return;
            int id = mesh.GetInstanceID();
            if (_retiredClones.ContainsKey(id)) _protectedClones[id] = true;
        }

        private static void ReleaseUnusedClones()
        {
            foreach (MeshFilter filter in Resources.FindObjectsOfTypeAll<MeshFilter>())
                if (filter != null) ProtectClone(filter.sharedMesh);
            foreach (MeshCollider collider in Resources.FindObjectsOfTypeAll<MeshCollider>())
                if (collider != null) ProtectClone(collider.sharedMesh);
            for (int i = 0; i < _ownedClones.Count; i++) ProtectClone(_ownedClones[i].OriginalMesh);

            _releasedIds.Clear();
            foreach (KeyValuePair<int, Mesh> pair in _retiredClones)
            {
                if (pair.Value != null)
                {
                    if (_protectedClones.ContainsKey(pair.Key) || _meshRecords.ContainsKey(pair.Key)) continue;
                    UnityEngine.Object.Destroy(pair.Value);
                }
                _releasedIds.Add(pair.Key);
            }
            for (int i = 0; i < _releasedIds.Count; i++) _retiredClones.Remove(_releasedIds[i]);
            _releasedIds.Clear();
            _protectedClones.Clear();
            // Reconsider transferred meshes on the next loss of an owner.
            _checkClonesAt = -1;
        }

        internal static int ComputeSmrSigZeroAlloc(Transform root)
        {
            if (root == null) return 0;
            int rid = root.GetInstanceID();
            int frame = Time.frameCount;
            SmrSignature cached;
            bool hadCached = _smrSignatures.TryGetValue(rid, out cached);
            bool sameRoot = hadCached && cached.Root != null && ReferenceEquals(cached.Root.Target, root);
            if (!_forceNextSceneScan && sameRoot && frame >= cached.Frame
                && frame - cached.Frame < SceneScanIntervalFrames)
                return cached.Value;

            try
            {
                _smrScratch.Clear();
                root.GetComponentsInChildren<SkinnedMeshRenderer>(true, _smrScratch);
                // Count every renderer for ownership, but exclude private
                // bakers from the signature without compacting a second list.
                ObserveRenderers(_smrScratch);
                unchecked
                {
                    int sum = _smrScratch.Count * 1000003;
                    for (int i = 0; i < _smrScratch.Count; i++)
                    {
                        SkinnedMeshRenderer smr = _smrScratch[i];
                        if (smr == null) continue;
                        if (SkinCandidates.IsProxy(smr)) { sum -= 1000003; continue; }
                        Mesh current = smr.sharedMesh;
                        int m = current != null ? current.GetInstanceID() : 0;
                        sum += (smr.GetInstanceID() * 397) ^ m;
                    }
                    // A reused instance ID must never return the old root's
                    // cached signature. Preserve the previous value through
                    // forced scans so changes still invalidate bindings.
                    if (hadCached && (!sameRoot || cached.Value != sum)) InvalidateBindings();
                    if (!sameRoot) cached.Root = new WeakReference(root);
                    cached.Frame = frame;
                    cached.Value = sum;
                    _smrSignatures[rid] = cached;
                    return sum;
                }
            }
            finally { _smrScratch.Clear(); }
        }


        private static readonly List<MeshRecord> _dirtyMeshes = new List<MeshRecord>(32);

        internal static void QueueRamps(List<Edit> edits, float ramp, float relief = 0f)
        {
            for (int i = 0; i < edits.Count; i++)
            {
                Edit e = edits[i];
                if (!OwnsSlot(e) || !ValidateRecord(e.Record)) continue;
                MeshRecord rec = e.Record;
                if (Mathf.Abs(ramp - e.LastRamp) >= 1e-7f
                    || (e.AxillaMask != null && Mathf.Abs(relief - e.AxillaRelief) >= 1e-7f))
                {
                    if (e.UpperArm != null && (ramp >= 1f) != (e.LastRamp >= 1f))
                        MarkDirty(rec, e.UpperArm.Vertices);
                    // Keep the full ring for any actual change in ramp, even
                    // a sub-epsilon difference accepted alongside a relief edit.
                    bool reliefOnly = e.ReliefVertices != null && ramp == e.LastRamp;
                    e.LastRamp = ramp;
                    if (e.ElbowCommon != null && ramp > 0f && ramp < 1f)
                        e.UpdateElbowAmounts(ramp);
                    e.AxillaRelief = relief;
                    MarkDirty(rec, reliefOnly ? e.ReliefVertices : e.RingIndices);
                }
                QueueIfDirty(rec);
            }
        }

        // Transfer is a sparse override, applied only on upload. Keep the
        // unmodified ring targets available for repeated evaluations this frame.
        internal static void QueueFold(Edit edit, float amount)
        {
            if (edit == null || edit.Fold == null || !OwnsSlot(edit)) return;
            if (amount == edit.FoldAmount || (amount > 0f && edit.FoldAmount > 0f
                && Mathf.Abs(amount - edit.FoldAmount) < 0.00005f)) return;
            MeshRecord rec = edit.Record;
            if (!ValidateRecord(rec)) return;
            edit.FoldAmount = amount;
            MarkDirty(rec, edit.Fold.Band);
            QueueIfDirty(rec);
        }

        private static void QueueIfDirty(MeshRecord rec)
        {
            if (rec.Queued || rec.DirtyCount == 0) return;
            rec.Queued = true;
            _dirtyMeshes.Add(rec);
        }

        private static void MarkDirty(MeshRecord rec, int[] ring)
        {
            for (int i = 0; i < ring.Length; i++)
            {
                int v = ring[i];
                if (rec.Dirty[v]) continue;
                rec.Dirty[v] = true;
                rec.DirtyVertices[rec.DirtyCount++] = v;
            }
        }

        internal static void FlushWeightEdits()
        {
            if (_dirtyMeshes.Count == 0) return;
            _sceneScanned = false;
            Exception failure = null;
            try
            {
                for (int i = 0; i < _dirtyMeshes.Count; i++)
                {
                    try { SubmitWeights(_dirtyMeshes[i]); }
                    catch (Exception e) { if (failure == null) failure = e; }
                }
            }
            finally
            {
                for (int i = 0; i < _dirtyMeshes.Count; i++) _dirtyMeshes[i].Queued = false;
                _dirtyMeshes.Clear();
            }
            if (failure != null) throw failure;
        }

        // Ramp changes are queued until the end of the rig pass. Predict
        // only the requested rows, using exactly the pending upload weights.
        internal static bool TryPoseWeight(Edit edit, int vertex, out BoneWeight weight)
        {
            weight = new BoneWeight();
            if (!OwnsSlot(edit)) return false;
            MeshRecord rec = edit.Record;
            if ((uint)vertex >= (uint)rec.WorkingWeights.Length) return false;
            // Always predict from the base mix for a previously adjusted row.
            bool adjusted = edit.FoldAmount > 0f && Array.IndexOf(edit.Fold.Band, vertex) >= 0;
            if (rec.Dirty[vertex] || adjusted) weight = ComposeVertexCore(rec, vertex, false);
            else
            {
                weight = rec.WorkingWeights[vertex];
                // The fold solver expects the original donor indices, including
                // on cached passes after the duplicate bones have been uploaded.
                if (edit.UpperArm != null) edit.UpperArm.RestoreSources(ref weight);
            }
            return true;
        }

        // ICE Yume Toe Weight Transfer hooks this exact method on upload.
        // Pose prediction must not call third-party submission callbacks.
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static BoneWeight ComposeVertex(MeshRecord rec, int vertex)
        {
            BoneWeight result = ComposeVertexCore(rec, vertex, true);
            int[] map = rec.ArmMap;
            if (rec.HasArmAliases && map != null && (rec.ExternalRows == null || !rec.ExternalRows[vertex]))
            {
                if (result.weight0 > 0f) result.boneIndex0 = ArmAlias(map, result.boneIndex0);
                if (result.weight1 > 0f) result.boneIndex1 = ArmAlias(map, result.boneIndex1);
                if (result.weight2 > 0f) result.boneIndex2 = ArmAlias(map, result.boneIndex2);
                if (result.weight3 > 0f) result.boneIndex3 = ArmAlias(map, result.boneIndex3);
            }
            return result;
        }

        internal static int ArmAlias(int[] map, int i)
        {
            return (uint)i < (uint)map.Length && map[i] != 0 ? map[i] : i;
        }

        private static BoneWeight ComposeVertexCore(MeshRecord rec, int vertex, bool submit)
        {
            if (rec.ExternalRows != null && rec.ExternalRows[vertex]) return rec.StockWeights[vertex];
            if (!rec.RingsValid) rec.IndexRings();
            int head = rec.RingHead[vertex];
            if (head == 0) return rec.StockWeights[vertex];

            // Most vertices have just one possible owner. Keep the live slot
            // lookup so partial release and subsequent rebinding stay visible.
            RingLink link = rec.RingLinks[head];
            Edit owner = rec.Slots[link.Slot].Edit;
            int k = link.Ring;
            if (link.Next == 0)
            {
                if (owner == null || owner.LastRamp <= 1e-9f) return rec.StockWeights[vertex];
            }
            else
            {
                int count = 0;
                RingLink first = default(RingLink);
                OverlapComposer mix = rec.Overlap;
                for (;;)
                {
                    if (owner != null && !(owner.LastRamp <= 1e-9f))
                    {
                        if (count == 0) first = link;
                        else
                        {
                            if (mix == null) rec.Overlap = mix = new OverlapComposer();
                            if (count == 1) mix.Links[0] = first;
                            mix.Links[count] = link;
                        }
                        count++;
                    }
                    if (link.Next == 0) break;
                    link = rec.RingLinks[link.Next];
                    owner = rec.Slots[link.Slot].Edit;
                }
                if (count == 0) return rec.StockWeights[vertex];
                if (count > 1) return mix.Compose(rec, rec.StockWeights[vertex], count);
                owner = rec.Slots[first.Slot].Edit;
                k = first.Ring;
            }
            // Still pass through ComposeVertex, including aliases and
            // third-party postprocessing. Never reuse last frame's row.
            if (owner.AxillaMask != null) return owner.AxillaWeight(rec.StockWeights[vertex], k);
            BoneWeight target = owner.SingleRegionWeight(k);
            if (submit && owner.FoldAmount > 0f && owner.LastRamp >= 0.999f)
                return owner.Fold.Adjust(vertex, target, owner.FoldAmount);
            return target;
        }

        // Ease into the four-slot elbow handoffs. The old and new rows can
        // move in different directions, so their speeds must meet at zero.
        // Use a linear middle to limit peak speed between handoffs.
        private static float ElbowCrossfade(float t)
        {
            const float ease = 0.20f;
            if (t < ease) return t * t / (2f * ease * (1f - ease));
            if (t > 1f - ease) return 1f - (1f - t) * (1f - t) / (2f * ease * (1f - ease));
            return (t - ease * 0.5f) / (1f - ease);
        }

        // One plan per handoff segment. Bits 12..14
        // hold the positive source count. Each target uses three bits for its
        // one-based position in the compacted source, or zero to append.
        internal struct ElbowMix
        {
            internal const float Edge = 0.20f, Split = 0.24f;
            internal ushort First, Middle, Last;
            internal byte Steps; // zero uses the direct path, including fallback

            internal static bool HasWeights(BoneWeight row)
            {
                return row.weight0 + row.weight1 + row.weight2 + row.weight3 > 0f;
            }


        }

        private static bool UsesTipPool(Edit e, int k)
        {
            return e.TipWeights != null && e.LastRamp >= 1f && (SlotWeight(e.TipWeights[k], e.TipIdx) > 0f
                || (e.RidgeIdx >= 0 && SlotWeight(e.TipWeights[k], e.RidgeIdx) > 0f)
                || (e.UpperSlopeIdx >= 0 && SlotWeight(e.TipWeights[k], e.UpperSlopeIdx) > 0f));
        }

        private static float ReadPoolTarget(Edit e, int k, int poolIndex)
        {
            int bone = e.PoolBones[poolIndex];
            if (e.PoolTargets != null) return e.PoolTargets[k * e.PoolBones.Length + poolIndex];
            if (e.KneeRows == null || e.KneeRows[k] == KneeRow.Transferred) return SlotWeight(e.RingFullBw[k], bone);
            if (e.C2Gain != null && e.C2Gain[k] > 0f && (bone == e.ThighIdx || bone == e.FTIdx))
            {
                // Overlapping regions use continuous pool targets before their
                // joint four-slot packing, as in the unmodified composer.
                float shift = C2Transfer.Shift(e.RingKf[k], e.RingT3[k], e.C2Gain[k]);
                return bone == e.ThighIdx ? e.RingT3[k] - shift : e.RingKf[k] + shift;
            }
            if (bone == e.ThighIdx) return e.RingT3[k];
            if (bone == e.CalfIdx) return e.RingL1[k];
            if (bone == e.FTIdx) return e.RingKf[k];
            if (bone == e.BTIdx) return e.RingKb[k];
            return 0f;
        }

        /// <summary>
        /// Drop all cached per-mesh records (only called when tearing down all characters).
        /// </summary>
        internal static void ClearSharedCache()
        {
            _retiredRecords.Clear();
            _retiredRecords.AddRange(_meshRecords.Values);
            for (int i = 0; i < _retiredRecords.Count; i++)
                RestoreAndDropRecord(_retiredRecords[i]);
            _retiredRecords.Clear();
            MeshSource.PurgeDeadMeshCache();
            _dirtyMeshes.Clear();
            _sceneMeshRefCount.Clear();
            _sceneMeshOwner.Clear();
            _smrSignatures.Clear();
            // Restore original meshes on still-live renderers before destroying any clone.
            if (_ownedClones.Count > 0)
            {
                for (int i = 0; i < _ownedClones.Count; i++)
                {
                    OwnedCloneRecord c = _ownedClones[i];
                    if (c == null || c.CloneMesh == null) continue;
                    _retiredClones[c.CloneMesh.GetInstanceID()] = c.CloneMesh;
                    if (c.Smr != null && c.Smr.sharedMesh == c.CloneMesh && c.OriginalMesh != null)
                    {
                        try
                        {
                            if (DisplayMesh(c.Smr) != c.CloneMesh || IsPending(c.OriginalMesh)) continue;
                            var saved = RigBlendShapes.Capture(c.Smr, c.CloneMesh, RigBlendShapes.Owns, false);
                            c.Smr.sharedMesh = c.OriginalMesh;
                            if (c.OriginalBones != null) c.Smr.bones = c.OriginalBones;
                            c.Smr.rootBone = c.OriginalRootBone;
                            c.Smr.localBounds = c.OriginalBounds;
                            RigBlendShapes.Restore(c.Smr, c.OriginalMesh, saved);
                        }
                        catch { }
                    }
                }
                _ownedClones.Clear();
            }
            // Use the same source/display, MeshFilter and MeshCollider checks
            // as ordinary owner loss. A preview can keep the final reference
            // even after the original renderer has been restored.
            if (_retiredClones.Count != 0)
            {
                _checkClonesAt = Time.frameCount;
                PurgeDeadMeshRecords();
                // Remaining meshes belong to other live consumers.
                _retiredClones.Clear();
            }
            _checkClonesAt = -1;
            _knownRenderers.Clear();
            NotifySceneTopologyChanged();
            MeshSource.ClearMeshCache();
        }


        internal static bool ShouldThrottleBuild(bool hasBuilt, List<Edit> edits, int lastBuildFrame)
        {
            int elapsed = Time.frameCount - lastBuildFrame;
            if (edits.Count == 0) return hasBuilt && elapsed < 60;
            if (elapsed >= 5) return false;
            // A verified successor is ready now. Keep throttling retries for
            // incomplete outfits or arbitrary renderer churn.
            for (int i = 0; i < edits.Count; i++)
            {
                MeshRecord rec = edits[i].Record;
                if (rec == null || rec.HandedOffTo == 0 || rec.Smr == null) continue;
                Mesh current = rec.Smr.sharedMesh;
                if (current != null && current.GetInstanceID() == rec.HandedOffTo) return false;
            }
            return true;
        }

        internal static int FindBodyRenderer(SkinnedMeshRenderer[] all)
        {
            // During a swap the old body can still be present but hidden.
            int fallback = -1;
            for (int i = 0; i < all.Length; i++)
            {
                SkinnedMeshRenderer smr = all[i];
                if (smr == null || !string.Equals(smr.name, "o_body_a", StringComparison.Ordinal)) continue;
                if (smr.enabled && smr.gameObject.activeInHierarchy) return i;
                if (fallback < 0) fallback = i;
            }
            return fallback;
        }

        internal static bool HasReadyTransientSkip(List<SkinnedMeshRenderer> transientSkips)
        {
            if (transientSkips == null) return false;
            for (int i = 0; i < transientSkips.Count; i++)
            {
                SkinnedMeshRenderer smr = transientSkips[i];
                if (smr == null || SkinCandidates.IsProxy(smr)) continue;
                Mesh m = smr.sharedMesh;
                MeshRecord rec;
                Transform[] bones;
                if (m != null && m.isReadable && TryReadBinding(smr, out rec, out bones))
                    return true;
            }
            return false;
        }

        internal static bool CheckEditsValid(bool hasBuilt, List<Edit> edits, int lastSmrCount,
            ref int lastScanFrame, int lastSmrSig, List<SkinnedMeshRenderer> transientSkips, Transform root)
        {
            int ignored;
            return CheckEditsValid(hasBuilt, edits, lastSmrCount, ref lastScanFrame, lastSmrSig,
                transientSkips, root, out ignored);
        }

        // Only a failed root signature comparison supplies a new signature.
        internal static bool CheckEditsValid(bool hasBuilt, List<Edit> edits, int lastSmrCount,
            ref int lastScanFrame, int lastSmrSig, List<SkinnedMeshRenderer> transientSkips, Transform root,
            out int observed)
        {
            observed = lastSmrSig;
            if (!hasBuilt) return false;
            bool keepAlive = KneeRigPlugin.SafeWarpKeepAlive != null && KneeRigPlugin.SafeWarpKeepAlive.Value;
            bool waiting = transientSkips != null && transientSkips.Count != 0;
            if (keepAlive && edits.Count == 0 && lastSmrCount > 0 && !waiting) return false;
            if (!ValidateEdits(edits)) return false;
            if ((keepAlive || waiting) && root != null && Time.frameCount - lastScanFrame >= SceneScanIntervalFrames)
            {
                lastScanFrame = Time.frameCount;
                if (keepAlive)
                {
                    observed = ComputeSmrSigZeroAlloc(root);
                    if (observed != lastSmrSig) return false;
                }
                if (waiting && HasReadyTransientSkip(transientSkips)) return false;
            }
            return true;
        }

        internal static int CountMeshUsers(Mesh mesh)
        {
            if (mesh == null) return 0;
            if (!_sceneScanned) ScanMeshOwners();
            int count;
            return _sceneMeshRefCount.TryGetValue(mesh.GetInstanceID(), out count) ? count : 0;
        }

        internal static bool SameBone(Transform b, Transform target)
        {
            if (b == null || target == null) return false;
            if (b == target) return true;
            return b.name == target.name;
        }

        internal static float SlotWeight(BoneWeight w, int bone)
        {
            if (bone < 0) return 0f;
            float sum = 0f;
            if (w.boneIndex0 == bone) sum += w.weight0;
            if (w.boneIndex1 == bone) sum += w.weight1;
            if (w.boneIndex2 == bone) sum += w.weight2;
            if (w.boneIndex3 == bone) sum += w.weight3;
            return sum;
        }

        internal static int SlotBone(BoneWeight w, int slot)
        {
            if (slot == 0) return w.boneIndex0;
            if (slot == 1) return w.boneIndex1;
            if (slot == 2) return w.boneIndex2;
            if (slot == 3) return w.boneIndex3;
            return -1;
        }

        internal static float SlotWeightAt(BoneWeight w, int slot)
        {
            if (slot == 0) return w.weight0;
            if (slot == 1) return w.weight1;
            if (slot == 2) return w.weight2;
            if (slot == 3) return w.weight3;
            return 0f;
        }

        internal static void Normalize(ref BoneWeight w)
        {
            float s = w.weight0 + w.weight1 + w.weight2 + w.weight3;
            if (s <= 1e-6f) return;
            if (Mathf.Abs(s - 1f) < 1e-6f) return;
            float inv = 1f / s;
            w.weight0 *= inv;
            w.weight1 *= inv;
            w.weight2 *= inv;
            w.weight3 *= inv;
        }
    }
}
