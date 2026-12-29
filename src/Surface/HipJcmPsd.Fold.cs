using UnityEngine;

namespace KK_KneeRig
{
    // Pose-space residual relative to the existing hip solve. Sampled once
    // per bind, after the renderer ownership and garment checks in TryBakeRenderer.
    internal partial class HipJcmPsd
    {
        private const string FoldBackL = "KK_HipJCM_FoldBack_L";
        private const string FoldBackR = "KK_HipJCM_FoldBack_R";
        private const string FoldEarlyL = "KK_HipJCM_FoldEarly_L";
        private const string FoldEarlyR = "KK_HipJCM_FoldEarly_R";
        private const string FoldFrontL = "KK_HipJCM_FoldFront_L";
        private const string FoldFrontR = "KK_HipJCM_FoldFront_R";
        private const string FoldWideL = "KK_HipJCM_FoldWide_L";
        private const string FoldWideR = "KK_HipJCM_FoldWide_R";

        private static void WriteFold(SkinnedMeshRenderer smr, Mesh visible, bool left, Vector4 weights)
        {
            PoseWeights.Write(smr, visible, left ? FoldBackL : FoldBackR, weights.x);
            PoseWeights.Write(smr, visible, left ? FoldFrontL : FoldFrontR, weights.y);
            PoseWeights.Write(smr, visible, left ? FoldWideL : FoldWideR, weights.z);
            PoseWeights.Write(smr, visible, left ? FoldEarlyL : FoldEarlyR, weights.w);
        }

        private static Vector4 FoldWeights(float ext, float flex, float abd, float gain, float strength)
        {
            // ExtDeg is already soft-clamped above 35 degrees. Use swing,
            // not twist. The side split takes over instead of adding two full poses.
            float wide = HcMath.Smooth01((abd - 52f) / 36f);
            float back = HcMath.Smooth01((ext - 17f) / 27f);
            float front = HcMath.Smooth01((flex - 92f) / 42f);
            float sagittal = (1f - wide) / Mathf.Max(1f, front + back);
            // Small swings need medial support before the rear profile moves.
            // Keep the sum bounded and let the original side-split response take over.
            float early = 0f;
            if (ext > 1f && back < 1f && abd < 48f)
            {
                early = HcMath.Smooth01((ext - 1f) / 25f) * (1f - back)
                    * (1f - 0.73f * HcMath.Smooth01((ext - 22f) / 15f))
                    * (1f - HcMath.Smooth01((abd - 14f) / 34f));
            }
            // Scale after mixing so the rear and early channels retain their
            // original contribution even in combined abduction/extension poses.
            Vector4 weights = new Vector4(back * sagittal, front * sagittal, wide, early * sagittal) * (100f * gain);
            weights.y *= strength;
            weights.z *= strength;
            return weights;
        }

        // Cubic B-spline controls in right thigh bind space, in millimetres.
        // Each field has medial, central and lateral rails. Front and wide
        // use rows 45 + 25*i. Back uses 46 + 20*i to follow the shorter
        // crease-to-thigh transition during extension.
        // Fitted on posed surfaces against posterior chords across the fold,
        // oblique depth profiles, neighbouring face angles and local strain.
        private static readonly Vector3[] BackRail = new Vector3[]
        {
            new Vector3(-2.00f, 4.00f, -4.93f), new Vector3(1.74f, -6.09f, -7.39f),
            new Vector3(0.71f, -19.46f, -22.23f), new Vector3(5.67f, -20.56f, -10.43f),
            new Vector3(-8.92f, -8.03f, 4.44f), new Vector3(-1.57f, -6.72f, 7.72f),
            new Vector3(-4.49f, 2.37f, -0.99f), new Vector3(-3.07f, 0.49f, -6.03f),
            new Vector3(-8.19f, 1.69f, -21.52f), new Vector3(-1.27f, -18.56f, -36.45f),
            new Vector3(-3.00f, -14.74f, -17.95f), new Vector3(3.54f, -22.12f, -9.31f),
            new Vector3(0.00f, 1.56f, -1.88f), new Vector3(0.00f, -1.04f, -0.91f),
            new Vector3(0.00f, -4.94f, -4.18f), new Vector3(0.00f, -12.76f, -11.75f),
            new Vector3(0.00f, -7.49f, -17.11f), new Vector3(0.00f, 0.06f, -16.33f),
            // Medial transition and inner fold.
            new Vector3(-13.49f, -1.16f, -3.70f), new Vector3(-9.14f, 0.77f, -5.88f),
            new Vector3(3.17f, -5.80f, -6.97f), new Vector3(-2.83f, -1.85f, -6.70f),
            new Vector3(4.59f, -0.28f, -3.36f), new Vector3(-2.78f, -0.03f, -0.23f),
            new Vector3(-5.84f, 20.06f, 6.30f), new Vector3(-6.44f, 24.73f, -2.54f),
            new Vector3(1.26f, -0.10f, 8.08f), new Vector3(-5.74f, 8.66f, 0.55f),
            new Vector3(8.08f, 16.11f, -2.15f), new Vector3(1.22f, -4.98f, -3.02f),
            // Narrow inner turn and broader oblique transition.
            new Vector3(12.82f, -11.35f, -7.42f), new Vector3(7.56f, -6.18f, -2.77f),
            new Vector3(-0.92f, 10.37f, 13.23f), new Vector3(1.34f, 0.59f, 8.93f),
            new Vector3(2.09f, 11.26f, 9.47f), new Vector3(0.69f, -2.40f, 0.06f),
            new Vector3(4.69f, -4.94f, 8.73f), new Vector3(-3.77f, -5.36f, 2.65f),
            new Vector3(-3.54f, 0.74f, 2.43f), new Vector3(-7.58f, 2.41f, 3.62f),
            new Vector3(-2.30f, -4.55f, -0.28f), new Vector3(-1.13f, -0.72f, 0.06f),
        };

        private static readonly Vector3[] FrontRail = new Vector3[]
        {
            new Vector3(0.00f, 0.87f, -0.76f), new Vector3(0.00f, -2.14f, 3.57f),
            new Vector3(0.00f, 6.46f, 3.35f), new Vector3(0.00f, 3.84f, -0.10f),
            new Vector3(0.00f, -0.77f, 1.21f), new Vector3(0.00f, -1.29f, 1.49f),
            new Vector3(0.00f, 0.51f, -1.48f), new Vector3(0.00f, -4.45f, -3.64f),
            new Vector3(0.00f, 1.82f, 1.76f), new Vector3(0.00f, 1.91f, -0.69f),
            new Vector3(0.00f, 0.00f, 1.22f), new Vector3(0.00f, 0.11f, 1.80f),
            new Vector3(0.00f, 0.19f, -0.45f), new Vector3(0.00f, -2.95f, -4.10f),
            new Vector3(0.00f, 0.62f, -2.79f), new Vector3(0.00f, 0.38f, 1.09f),
            new Vector3(0.00f, -0.01f, 3.17f), new Vector3(0.00f, 0.18f, 2.30f),
        };

        private static readonly Vector3[] WideRail = new Vector3[]
        {
            new Vector3(-0.34f, 1.21f, -0.86f), new Vector3(10.15f, -2.42f, 3.70f),
            new Vector3(0.80f, 3.15f, 2.07f), new Vector3(-3.44f, 3.19f, -0.51f),
            new Vector3(-4.32f, 0.32f, 1.30f), new Vector3(-1.05f, 0.12f, 5.14f),
            new Vector3(-3.89f, -1.52f, 1.48f), new Vector3(-1.66f, 2.28f, -3.95f),
            new Vector3(5.99f, 10.22f, -0.68f), new Vector3(1.41f, -0.55f, -1.79f),
            new Vector3(-0.81f, -1.02f, -1.65f), new Vector3(-3.11f, -1.54f, -0.62f),
            new Vector3(-5.85f, -2.25f, -4.92f), new Vector3(1.79f, 1.27f, -0.67f),
            new Vector3(-1.09f, -5.18f, -5.47f), new Vector3(-5.80f, -2.54f, -3.96f),
            new Vector3(-3.22f, -1.27f, -3.88f), new Vector3(-1.46f, -0.96f, -3.82f),
        };

        private static float FoldBasis(float x)
        {
            x = Mathf.Abs(x);
            if (x >= 2f) return 0f;
            if (x < 1f) return (4f + x * x * (3f * x - 6f)) / 6f;
            float t = 2f - x;
            return t * t * t / 6f;
        }

        private static Vector3 FoldDelta(Vector3[] table, float row, float medial, float lateral,
            float inner = 0f, float turn = 0f, float oblique = 0f)
        {
            Vector3 d = Vector3.zero;
            float centre = 1f - medial - lateral;
            float bridge = 4f * medial * (1f - medial);
            for (int i = 0; i < 6; i++)
            {
                float b = FoldBasis(row - i);
                if (b <= 0f) continue;
                Vector3 v = table[i] * medial + table[i + 6] * centre + table[i + 12] * lateral;
                if (table == BackRail && medial > 0f)
                    v += table[i + 18] * bridge + table[i + 24] * inner
                        + table[i + 30] * turn + table[i + 36] * oblique;
                d += v * b;
            }
            return d;
        }

        private static Vector3 ToMeshDelta(Matrix4x4 inv, Vector3 d, float side, float mask)
        {
            d.x *= side;
            return inv.MultiplyVector(d * (mask * 0.001f));
        }

        private static void BakeFold(Mesh mesh, Matrix4x4 bind, bool left, Vector3[] verts,
            Vector3[] normals, int[] tris)
        {
            float side = left ? -1f : 1f;
            Matrix4x4 inverse = bind.inverse;
            Vector3[] back = null, early = null, front = null, wide = null;
            for (int i = 0; i < verts.Length; i++)
            {
                Vector3 q = bind.MultiplyPoint3x4(verts[i]);
                float x = q.x * side * 1000f, s = -q.y * 1000f, z = q.z * 1000f;
                if (s <= 10f || s >= 191f || z >= -25f || z <= -155f || x <= -77f || x >= 86f)
                    continue;
                // Same continuous field on seam twins and close-fitting clothes.
                float mask = HcMath.Smooth01((x + 77f) / 24f) * HcMath.Smooth01((86f - x) / 33f)
                    * HcMath.Smooth01((-z - 25f) / 48f) * HcMath.Smooth01((z + 155f) / 32f)
                    * HcMath.Smooth01((s - 10f) / 34f) * HcMath.Smooth01((191f - s) / 44f);
                if (!(mask > 0.0001f)) continue;
                if (back == null)
                {
                    back = new Vector3[verts.Length];
                    early = new Vector3[verts.Length];
                    front = new Vector3[verts.Length];
                    wide = new Vector3[verts.Length];
                }
                float medial = HcMath.Smooth01(-x / 57f);
                float lateral = HcMath.Smooth01(x / 60f);
                float row = (s - 45f) / 25f;
                // Support the rear profile slightly lateral to the thigh axis.
                // Taper towards the medial fold without widening the whole hip.
                float backMedial = HcMath.Smooth01((17f - x) / 63f);
                float backLateral = HcMath.Smooth01((x - 17f) / 45f);
                // Separate the tight medial turn from the broad rear transition.
                // The existing mask fades both deltas out before the midline.
                float inner = HcMath.Smooth01((-x - 34f) / 25f);
                float turn = HcMath.Smooth01((-x - 44f) / 18f) * HcMath.Smooth01((x + 76f) / 13f);
                float oblique = HcMath.Smooth01((-x - 9f) / 18f) * HcMath.Smooth01((x + 46f) / 18f);
                Vector3 rear = FoldDelta(BackRail, (s - 46f) / 20f, backMedial, backLateral, inner, turn, oblique);
                back[i] = ToMeshDelta(inverse, rear, side, mask);
                // Reuse the fitted field, tapering across the thigh and down its length.
                // Scale in thigh space before mirroring and applying the bind transform.
                float support = (0.32f + 0.37f * HcMath.Smooth01((18f - x) / 49f))
                    * (1f - 0.58f * HcMath.Smooth01((s - 115f) / 54f));
                rear.x *= 0.76f;
                rear.y *= 0.70f;
                early[i] = ToMeshDelta(inverse, rear, side, mask * support);
                front[i] = ToMeshDelta(inverse, FoldDelta(FrontRail, row, medial, lateral), side, mask);
                wide[i] = ToMeshDelta(inverse, FoldDelta(WideRail, row, medial, lateral), side, mask);
            }
            if (back == null) return;
            mesh.AddBlendShapeFrame(left ? FoldBackL : FoldBackR, 100f, back,
                ComputeDeltaNormals(verts, normals, tris, back), null);
            mesh.AddBlendShapeFrame(left ? FoldFrontL : FoldFrontR, 100f, front,
                ComputeDeltaNormals(verts, normals, tris, front), null);
            mesh.AddBlendShapeFrame(left ? FoldWideL : FoldWideR, 100f, wide,
                ComputeDeltaNormals(verts, normals, tris, wide), null);
            mesh.AddBlendShapeFrame(left ? FoldEarlyL : FoldEarlyR, 100f, early,
                ComputeDeltaNormals(verts, normals, tris, early), null);
        }
    }
}
