using UnityEngine;

namespace KK_KneeRig
{
    // Transfer only between existing positive influences in a packed row.
    internal static class C2Transfer
    {
        internal static float Shift(float front, float thigh, float gain)
        {
            if (!(front > 0f && thigh > 0f && gain > 0f && gain <= 1f)) return 0f;
            return gain * front * thigh / (front + thigh);
        }

        internal static float Apply(ref BoneWeight row, int frontIdx, int thighIdx, float gain)
        {
            if (frontIdx < 0 || thighIdx < 0 || frontIdx == thighIdx || !(gain > 0f && gain <= 1f)) return 0f;
            int front = -1, thigh = -1;
            for (int i = 0; i < 4; i++)
            {
                if (Weight(row, i) <= 0f) continue;
                int id = Index(row, i);
                if (id == frontIdx) { if (front >= 0) return 0f; front = i; }
                if (id == thighIdx) { if (thigh >= 0) return 0f; thigh = i; }
            }
            if (front < 0 || thigh < 0) return 0f;
            float wf = Weight(row, front), wt = Weight(row, thigh);
            float shift = Shift(wf, wt, gain);
            if (!(shift > 0f && shift <= wt)) return 0f;
            Set(ref row, front, frontIdx, wf + shift);
            Set(ref row, thigh, thighIdx, wt - shift);

            // Unity expects the largest influence first. Keep ties stable.
            for (int i = 1; i < 4; i++)
            {
                int j = i;
                while (j > 0 && Weight(row, j) > Weight(row, j - 1))
                {
                    int id = Index(row, j - 1);
                    float w = Weight(row, j - 1);
                    Set(ref row, j - 1, Index(row, j), Weight(row, j));
                    Set(ref row, j, id, w);
                    j--;
                }
            }
            return shift;
        }

        private static int Index(BoneWeight row, int i)
        {
            if (i == 0) return row.boneIndex0;
            if (i == 1) return row.boneIndex1;
            if (i == 2) return row.boneIndex2;
            return row.boneIndex3;
        }

        private static float Weight(BoneWeight row, int i)
        {
            if (i == 0) return row.weight0;
            if (i == 1) return row.weight1;
            if (i == 2) return row.weight2;
            return row.weight3;
        }

        private static void Set(ref BoneWeight row, int i, int id, float weight)
        {
            if (i == 0) { row.boneIndex0 = id; row.weight0 = weight; }
            else if (i == 1) { row.boneIndex1 = id; row.weight1 = weight; }
            else if (i == 2) { row.boneIndex2 = id; row.weight2 = weight; }
            else { row.boneIndex3 = id; row.weight3 = weight; }
        }
    }
}
