using System;
using UnityEngine;

namespace KK_KneeRig
{
    internal partial class HcSkin
    {
        // Only meshes with simultaneous influences need this scratch space.
        // Store slot indices, never references to a released region or renderer.
        internal sealed class OverlapComposer
        {
            private const int MaxRegions = 8;
            private const int MaxPoolBones = 12;
            private const int MaxCandidates = 4 + MaxRegions * MaxPoolBones;
            internal readonly RingLink[] Links = new RingLink[MaxRegions];
            private readonly float[] _poolDeltas = new float[MaxRegions * MaxPoolBones];
            private readonly int[] _composeBones = new int[MaxCandidates];
            private readonly float[] _composeWeights = new float[MaxCandidates];
            private readonly bool[] _composePool = new bool[MaxCandidates];
            private readonly float[] _stockClaims = new float[4];

            private readonly float[] _poolStockRow = new float[MaxPoolBones];

            internal BoneWeight Compose(MeshRecord rec, BoneWeight stock, int count)
            {
                int stockCount = 0;
                for (int i = 0; i < 4; i++)
                {
                    float weight = SlotWeightAt(stock, i);
                    if (weight > 0f) AccumulateWeight(ref stockCount, SlotBone(stock, i), weight, false);
                }
                for (int r = 0; r < count; r++)
                {
                    Edit e = rec.Slots[Links[r].Slot].Edit;
                    int k = Links[r].Ring;
                    int row = r * MaxPoolBones;
                    // The tip selection depends on the region and row only.
                    bool useTip = UsesTipPool(e, k);
                    float poolStock = 0f, poolTarget = 0f;
                    for (int p = 0; p < e.PoolBones.Length; p++)
                    {
                        float wt = useTip ? SlotWeight(e.TipWeights[k], e.PoolBones[p]) : ReadPoolTarget(e, k, p);
                        _poolDeltas[row + p] = wt;
                        poolTarget += wt;
                        float original = SlotWeight(stock, e.PoolBones[p]);
                        _poolStockRow[p] = original;
                        poolStock += original;
                    }
                    for (int p = 0; p < e.PoolBones.Length; p++)
                    {
                        float original = _poolStockRow[p];
                        float delta = poolTarget > 1e-9f
                            ? (_poolDeltas[row + p] * (poolStock / poolTarget) - original) * e.LastRamp : 0f;
                        _poolDeltas[row + p] = delta;
                        if (delta < 0f) _stockClaims[FindCandidate(e.PoolBones[p], stockCount)] -= delta;
                    }
                }

                // Cap each source independently. Regions sharing a source receive a
                // proportional share of its original budget, regardless of apply order.
                for (int i = 0; i < stockCount; i++)
                    _stockClaims[i] = _stockClaims[i] > _composeWeights[i]
                        ? _composeWeights[i] / _stockClaims[i] : 1f;

                int candidates = stockCount;
                for (int r = 0; r < count; r++)
                {
                    Edit e = rec.Slots[Links[r].Slot].Edit;
                    int row = r * MaxPoolBones;
                    float granted = 0f, credited = 0f;
                    for (int p = 0; p < e.PoolBones.Length; p++)
                    {
                        float delta = _poolDeltas[row + p];
                        if (delta >= 0f) { credited += delta; continue; }
                        int i = FindCandidate(e.PoolBones[p], stockCount);
                        float debit = -delta * _stockClaims[i];
                        _composeWeights[i] -= debit;
                        _composePool[i] = true;
                        granted += debit;
                    }
                    if (credited <= 1e-9f || granted <= 1e-9f) continue;
                    float scale = granted / credited;
                    for (int p = 0; p < e.PoolBones.Length; p++)
                    {
                        float delta = _poolDeltas[row + p];
                        if (delta > 0f)
                            AccumulateWeight(ref candidates, e.PoolBones[p], delta * scale, true);
                    }
                }
                BoneWeight combined = PackCombinedWeights(candidates);
                for (int r = 0; r < count; r++)
                {
                    Edit e = rec.Slots[Links[r].Slot].Edit;
                    if (e.AxillaRelief > 0f && e.AxillaMask != null)
                        combined = e.RelieveAxilla(combined, Links[r].Ring);
                }
                return combined;
            }

            private int FindCandidate(int bone, int count)
            {
                for (int i = 0; i < count; i++)
                    if (_composeBones[i] == bone) return i;
                return -1;
            }

            private void AccumulateWeight(ref int count, int bone, float weight, bool pool)
            {
                int i = FindCandidate(bone, count);
                if (i < 0)
                {
                    i = count++;
                    _composeBones[i] = bone;
                    _composeWeights[i] = 0f;
                    _composePool[i] = false;
                    if (!pool) _stockClaims[i] = 0f;
                }
                _composeWeights[i] += weight;
                _composePool[i] |= pool;
            }

            private BoneWeight PackCombinedWeights(int count)
            {
                // Reserve the original out-of-pool slots, then rank the remaining
                // candidates by mass. The discarded tail stays inside the active pool.
                int remaining = 0;
                for (int i = 0; i < count; i++)
                {
                    if (_composeWeights[i] <= 0f) continue;
                    int b = _composeBones[i];
                    float w = _composeWeights[i];
                    bool pool = _composePool[i];
                    int j = remaining++;
                    while (j > 0 && ((!pool && _composePool[j - 1])
                        || (pool == _composePool[j - 1] && w > _composeWeights[j - 1])))
                    {
                        _composeBones[j] = _composeBones[j - 1];
                        _composeWeights[j] = _composeWeights[j - 1];
                        _composePool[j] = _composePool[j - 1];
                        j--;
                    }
                    _composeBones[j] = b;
                    _composeWeights[j] = w;
                    _composePool[j] = pool;
                }
                int kept = Math.Min(4, remaining);
                if (remaining > kept)
                {
                    int largestPool = 0;
                    while (largestPool < kept - 1 && !_composePool[largestPool]) largestPool++;
                    for (int i = kept; i < remaining; i++) _composeWeights[largestPool] += _composeWeights[i];
                }
                for (int i = 1; i < kept; i++)
                {
                    int bone = _composeBones[i];
                    float weight = _composeWeights[i];
                    int j = i;
                    while (j > 0 && weight > _composeWeights[j - 1])
                    {
                        _composeBones[j] = _composeBones[j - 1];
                        _composeWeights[j] = _composeWeights[j - 1];
                        j--;
                    }
                    _composeBones[j] = bone;
                    _composeWeights[j] = weight;
                }
                BoneWeight result = new BoneWeight();
                if (kept > 0) { result.boneIndex0 = _composeBones[0]; result.weight0 = _composeWeights[0]; }
                if (kept > 1) { result.boneIndex1 = _composeBones[1]; result.weight1 = _composeWeights[1]; }
                if (kept > 2) { result.boneIndex2 = _composeBones[2]; result.weight2 = _composeWeights[2]; }
                if (kept > 3) { result.boneIndex3 = _composeBones[3]; result.weight3 = _composeWeights[3]; }
                return result;
            }
        }
    }
}
