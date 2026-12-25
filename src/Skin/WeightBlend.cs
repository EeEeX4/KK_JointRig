using UnityEngine;

namespace KK_KneeRig
{
    internal partial class HcSkin
    {
        // Keep the transient four-slot blend with its region and its plans.
        internal partial class Edit
        {
            private readonly int[] _blendIdx = new int[8];
            private readonly float[] _blendWt = new float[8];

            // A plan maps each target slot to its original source slot. General
            // blends may have up to eight candidates before the same four-slot pack.
            private ushort PlanBlend(BoneWeight a, BoneWeight b, bool allowOverflow = false)
            {
                int count = 0;
                for (int i = 0; i < 4; i++)
                {
                    float w = SlotWeightAt(a, i);
                    if (w == 0f) continue;
                    int id = SlotBone(a, i);
                    if (!(w > 0f && w <= 1f) || id < 0) return 0;
                    for (int j = 0; j < count; j++) if (_blendIdx[j] == id) return 0;
                    _blendIdx[count++] = id;
                }
                if (count == 0) return 0;
                int code = count << 12, total = count;
                for (int i = 0; i < 4; i++)
                {
                    float w = SlotWeightAt(b, i);
                    if (w == 0f) continue;
                    int id = SlotBone(b, i);
                    if (!(w > 0f && w <= 1f) || id < 0) return 0;
                    for (int j = 0; j < i; j++)
                        if (SlotWeightAt(b, j) > 0f && SlotBone(b, j) == id) return 0;
                    int p = 0;
                    while (p < count && _blendIdx[p] != id) p++;
                    if (p < count) code |= (p + 1) << (3 * i);
                    else if (++total > 4 && !allowOverflow) return 0;
                }
                return (ushort)code;
            }

            private BoneWeight BlendPlanned(BoneWeight a, BoneWeight b, float t, ushort plan)
            {
                if (plan == 0 || !(t >= 0f && t <= 1f)) return BlendWeights(a, b, t);
                int[] idx = _blendIdx;
                float[] wt = _blendWt;
                int n = 0;
                float w = a.weight0 * (1f - t);
                if (w > 1e-7f) { idx[n] = a.boneIndex0; wt[n++] = w; }
                w = a.weight1 * (1f - t);
                if (w > 1e-7f) { idx[n] = a.boneIndex1; wt[n++] = w; }
                w = a.weight2 * (1f - t);
                if (w > 1e-7f) { idx[n] = a.boneIndex2; wt[n++] = w; }
                w = a.weight3 * (1f - t);
                if (w > 1e-7f) { idx[n] = a.boneIndex3; wt[n++] = w; }
                // Culling a tiny source changes compacted offsets and tie order.
                if (n != (plan >> 12)) return BlendWeights(a, b, t);
                w = b.weight0 * t;
                if (w > 1e-7f)
                {
                    int hit = plan & 7;
                    if (hit != 0) wt[hit - 1] += w;
                    else { idx[n] = b.boneIndex0; wt[n++] = w; }
                }
                w = b.weight1 * t;
                if (w > 1e-7f)
                {
                    int hit = (plan >> 3) & 7;
                    if (hit != 0) wt[hit - 1] += w;
                    else { idx[n] = b.boneIndex1; wt[n++] = w; }
                }
                w = b.weight2 * t;
                if (w > 1e-7f)
                {
                    int hit = (plan >> 6) & 7;
                    if (hit != 0) wt[hit - 1] += w;
                    else { idx[n] = b.boneIndex2; wt[n++] = w; }
                }
                w = b.weight3 * t;
                if (w > 1e-7f)
                {
                    int hit = (plan >> 9) & 7;
                    if (hit != 0) wt[hit - 1] += w;
                    else { idx[n] = b.boneIndex3; wt[n++] = w; }
                }
                return FinishBlend(n, idx, wt);
            }

            internal BoneWeight SingleRegionWeight(int k)
            {
                BoneWeight stock = RingOrigBw[k];
                if (AxillaMask != null && AxillaMask[k] > 0f && stock.weight3 > 0f
                    && LastRamp > 0f && LastRamp < 1f)
                    return AxillaTransition(stock, RingFullBw[k], LastRamp, k);
                if (TipWeights != null && LastRamp >= 1f) return TipWeights[k];
                if (ElbowMixes != null && LastRamp > 0f && LastRamp < 1f)
                {
                    ElbowMix mix = ElbowMixes[k];
                    if (mix.Steps == 3)
                    {
                        if (LastRamp < ElbowMix.Edge)
                            return BlendPlanned(stock, ElbowCommon[k], ThreeStepAmount, mix.First);
                        if (LastRamp > 1f - ElbowMix.Edge)
                            return BlendPlanned(ElbowIncoming[k], RingFullBw[k], ThreeStepAmount, mix.Last);
                        return BlendPlanned(ElbowCommon[k], ElbowIncoming[k], ThreeStepAmount, mix.Middle);
                    }
                    if (mix.Steps == 2)
                        return LastRamp < ElbowMix.Split
                            ? BlendPlanned(stock, ElbowCommon[k], TwoStepAmount, mix.First)
                            : BlendPlanned(ElbowCommon[k], RingFullBw[k], TwoStepAmount, mix.Last);
                    return BlendPlanned(stock, RingFullBw[k], LastRamp, mix.First);
                }
                if (KneeRows == null || KneeRows[k] == KneeRow.Transferred)
                {
                    ushort plan = BlendPlans == null ? (ushort)0 : BlendPlans[k];
                    return BlendPlanned(stock, RingFullBw[k], LastRamp, plan);
                }
                // Analytic knee only. Keep intermediate ramps, transferred
                // garments and overlapping regions on their own composition paths.
                if (LastRamp == 1f || KneeRows[k] == KneeRow.Constant) return RingFullBw[k];
                int count = Packer.PackOne(stock, RingT3[k], RingL1[k], RingKf[k], RingKb[k],
                    LastRamp, ThighIdx, CalfIdx, KneeFIdx, KneeBIdx, FTIdx, BTIdx);
                if (count == 0) return stock;
                BoneWeight row = Packer.PackedWeight(count);
                if (C2Gain != null && C2Gain[k] > 0f)
                    C2Transfer.Apply(ref row, FTIdx, ThighIdx, C2Gain[k]);
                return row;
            }

            /// <summary>Linear interpolation of two 4-slot weights with renormalisation.</summary>
            private BoneWeight BlendWeights(BoneWeight a, BoneWeight b, float t)
            {
                int n = 0;
                int[] idx = _blendIdx;
                float[] wt = _blendWt;
                for (int s = 0; s < 4; s++)
                {
                    int bi = SlotBone(a, s);
                    float w = SlotWeightAt(a, s) * (1f - t);
                    if (w > 1e-7f) { idx[n] = bi; wt[n] = w; n++; }
                }
                for (int s = 0; s < 4; s++)
                {
                    int bi = SlotBone(b, s);
                    float w = SlotWeightAt(b, s) * t;
                    if (w <= 1e-7f) continue;
                    int hit = -1;
                    for (int k = 0; k < n; k++) if (idx[k] == bi) { hit = k; break; }
                    if (hit >= 0) wt[hit] += w;
                    else { idx[n] = bi; wt[n] = w; n++; }
                }
                return FinishBlend(n, idx, wt);
            }

            private static BoneWeight FinishBlend(int n, int[] idx, float[] wt)
            {
                BoneWeight res = new BoneWeight();
                // keep the 4 largest, fold the tail into the largest
                for (int i = 1; i < n; i++)
                {
                    int bi = idx[i];
                    float bw = wt[i];
                    int j = i - 1;
                    while (j >= 0 && wt[j] < bw) { idx[j + 1] = idx[j]; wt[j + 1] = wt[j]; j--; }
                    idx[j + 1] = bi;
                    wt[j + 1] = bw;
                }
                if (n > 4)
                {
                    for (int k = 4; k < n; k++) wt[0] += wt[k];
                    n = 4;
                }
                float tot = 0f;
                for (int k = 0; k < n; k++) tot += wt[k];
                float sc = (tot > 1e-9f) ? (1f / tot) : 1f;
                if (n > 0) { res.boneIndex0 = idx[0]; res.weight0 = wt[0] * sc; }
                if (n > 1) { res.boneIndex1 = idx[1]; res.weight1 = wt[1] * sc; }
                if (n > 2) { res.boneIndex2 = idx[2]; res.weight2 = wt[2] * sc; }
                if (n > 3) { res.boneIndex3 = idx[3]; res.weight3 = wt[3] * sc; }
                return res;
            }
        }
    }
}
