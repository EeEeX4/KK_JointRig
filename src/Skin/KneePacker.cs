using UnityEngine;

namespace KK_KneeRig
{
    // Live ramp evaluation and initial binding use the same per-side packer.
    internal sealed class KneePacker
    {
        // Per-vertex scratch buffers.  4 stock slots + 4 packed slots is the whole budget,
        // so fixed-size arrays keep Studio from allocating once per vertex.
        private readonly int[] _srcIdx = new int[4];
        private readonly float[] _srcWt = new float[4];
        internal readonly int[] Indices = new int[4];
        internal readonly float[] Weights = new float[4];

        /// <summary>Pack one vertex at the given ramp into `Indices` / `Weights`.</summary>
        internal int PackOne(BoneWeight w, float t3, float l1, float kf, float kb, float ramp,
            int thighIdx, int calfIdx, int kneeFIdx, int kneeBIdx, int fIdx, int bIdx)
        {
            _srcIdx[0] = w.boneIndex0; _srcWt[0] = w.weight0;
            _srcIdx[1] = w.boneIndex1; _srcWt[1] = w.weight1;
            _srcIdx[2] = w.boneIndex2; _srcWt[2] = w.weight2;
            _srcIdx[3] = w.boneIndex3; _srcWt[3] = w.weight3;
            return PackPool(thighIdx, calfIdx, kneeFIdx, kneeBIdx, fIdx, bIdx,
                _srcIdx, _srcWt, t3, l1, kf, kb, ramp, Indices, Weights);
        }

        internal BoneWeight PackedWeight(int cnt)
        {
            BoneWeight w = new BoneWeight();
            if (cnt > 0) { w.boneIndex0 = Indices[0]; w.weight0 = Weights[0]; }
            if (cnt > 1) { w.boneIndex1 = Indices[1]; w.weight1 = Weights[1]; }
            if (cnt > 2) { w.boneIndex2 = Indices[2]; w.weight2 = Weights[2]; }
            if (cnt > 3) { w.boneIndex3 = Indices[3]; w.weight3 = Weights[3]; }
            return w;
        }

        /// <summary>
        /// Scratch bound of PackPool: 4 untouched slots + up to 6 pool candidates
        /// (`fIdx`, `bIdx`, `kneeFIdx`, `kneeBIdx`, `calfIdx`, `thighIdx`).
        /// </summary>
        private const int MaxPack = 10;

        private readonly int[] _candBone = new int[MaxPack];
        private readonly float[] _candVal = new float[MaxPack];
        private readonly int[] _poolBone = new int[6];

        /// <summary>
        /// `pack()`: blend the four pool shares from their stock values toward the
        /// target with `ramp`, then pack the result into 4 SMR slots.
        ///
        /// Non-pool stock slots (`cf_s_thigh02` / `cf_s_leg02` / `cf_s_thigh01` ...) are
        /// NEVER dropped; only the *pool* tail is folded into the biggest pool slot, and
        /// everything is rescaled to the vertex's ORIGINAL weight sum (`wsrc`), so a
        /// vertex whose stock sum is not exactly 1.0 keeps its own normalisation.
        ///
        /// `thighIdx` / `calfIdx` are the stock pool bone ids of THIS mesh, `kneeFIdx` /
        /// `kneeBIdx` the two stock knee bones, `fIdx` / `bIdx` the two new helper
        /// slots.  Any of them may be -1 (a calf-less thigh sleeve).
        ///
        /// Returns the number of slots written to `outIdx` / `outWt` (0 = keep stock).
        /// </summary>
        private int PackPool(
            int thighIdx, int calfIdx, int kneeFIdx, int kneeBIdx, int fIdx, int bIdx,
            int[] srcIdx, float[] srcWt, float t3, float l1, float kf, float kb, float ramp,
            int[] outIdx, float[] outWt)
        {
            // Classify the four source slots once. Accumulate each pool share
            // in its original order and keep non-pool entries in first-use order.
            int nOut = 0;
            float bT3 = 0f, bL1 = 0f, bKf = 0f, bKb = 0f;
            for (int s = 0; s < 4; s++)
            {
                int bi = srcIdx[s];
                float wt = srcWt[s];
                if (bi >= 0)
                {
                    if (bi == thighIdx) { bT3 += wt; continue; }
                    if (bi == calfIdx) { bL1 += wt; continue; }
                    if (bi == kneeFIdx) { bKf += wt; continue; }
                    if (bi == kneeBIdx) { bKb += wt; continue; }
                }
                if (wt <= 0f) continue;
                int hit = 0;
                while (hit < nOut && _candBone[hit] != bi) hit++;
                if (hit < nOut) _candVal[hit] += wt;
                else
                {
                    _candBone[nOut] = bi;
                    _candVal[nOut++] = wt;
                }
            }
            float mT3 = bT3 + (t3 - bT3) * ramp;
            float mL1 = bL1 + (l1 - bL1) * ramp;
            // FIX 1a/pack: `KB_KneeF / KB_KneeB` are *new* slots, so only the ramped
            // part of the target may enter them.  The un-transferred stock share
            // `base[kneeF] * (1 - ramp)` must stay on its own stock slot `cf_d_kneeF`,
            // otherwise a 2.5 deg knee already parks a 0.09 share on a bone that barely
            // turns -> a first-order jump at ramp = 0+.
            float mKf = kf * ramp;
            float mKb = kb * ramp;
            float kfStock = bKf * (1f - ramp);
            float kbStock = bKb * (1f - ramp);

            int nCand = nOut;
            int nPoolPart = 0;
            if (mKf > 1e-7f) { _candBone[nCand] = fIdx; _candVal[nCand] = mKf; nCand++; _poolBone[nPoolPart++] = fIdx; }
            if (mKb > 1e-7f) { _candBone[nCand] = bIdx; _candVal[nCand] = mKb; nCand++; _poolBone[nPoolPart++] = bIdx; }
            if (kfStock > 1e-7f && kneeFIdx >= 0) { _candBone[nCand] = kneeFIdx; _candVal[nCand] = kfStock; nCand++; _poolBone[nPoolPart++] = kneeFIdx; }
            if (kbStock > 1e-7f && kneeBIdx >= 0) { _candBone[nCand] = kneeBIdx; _candVal[nCand] = kbStock; nCand++; _poolBone[nPoolPart++] = kneeBIdx; }
            if (mL1 > 1e-7f && calfIdx >= 0) { _candBone[nCand] = calfIdx; _candVal[nCand] = mL1; nCand++; _poolBone[nPoolPart++] = calfIdx; }
            if (mT3 > 1e-7f) { _candBone[nCand] = thighIdx; _candVal[nCand] = mT3; nCand++; _poolBone[nPoolPart++] = thighIdx; }

            // stable descending sort by weight (Python: sort(key = -w))
            for (int i = 1; i < nCand; i++)
            {
                int bi = _candBone[i];
                float bw = _candVal[i];
                int j = i - 1;
                while (j >= 0 && _candVal[j] < bw)
                {
                    _candBone[j + 1] = _candBone[j];
                    _candVal[j + 1] = _candVal[j];
                    j--;
                }
                _candBone[j + 1] = bi;
                _candVal[j + 1] = bw;
            }

            int folded = 0;
            if (nCand > 4)
            {
                float tail = 0f;
                for (int k = 4; k < nCand; k++) tail += _candVal[k];
                nCand = 4;
                // fold the tail into the largest *pool* slot, never into a fixed one
                int tgt = nOut == 0 ? 0 : -1;
                for (int k = 0; k < 4 && tgt < 0; k++)
                {
                    for (int p = 0; p < nPoolPart; p++)
                    {
                        if (_candBone[k] == _poolBone[p]) { tgt = k; break; }
                    }
                }
                if (tgt < 0) tgt = 0;
                _candVal[tgt] += tail;
                folded = tgt;
            }

            float tot = 0f;
            for (int k = 0; k < nCand; k++) tot += _candVal[k];
            if (tot <= 1e-12f) return 0;

            float wsrc = srcWt[0] + srcWt[1] + srcWt[2] + srcWt[3];
            float ws = (wsrc > 1e-9f) ? (wsrc / tot) : 1f;
            // Only the recipient of the positive tail can move. Reinsert it
            // after computing the sum so floating-point order and ties match DW.
            if (folded > 0)
            {
                int bi = _candBone[folded];
                float bw = _candVal[folded];
                int j = folded;
                while (j > 0 && _candVal[j - 1] < bw)
                {
                    _candBone[j] = _candBone[j - 1];
                    _candVal[j] = _candVal[j - 1];
                    j--;
                }
                _candBone[j] = bi;
                _candVal[j] = bw;
            }
            for (int k = 0; k < nCand; k++)
            {
                outIdx[k] = _candBone[k];
                outWt[k] = _candVal[k] * ws;
            }
            return nCand;
        }
    }
}
