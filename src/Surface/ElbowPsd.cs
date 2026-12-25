using System;
using UnityEngine;

namespace KK_KneeRig
{
    // Local curvature correction only. All FK motion, the elbow hollow and
    // the contact solve stay on the DY path. No per-card vertex numbers.
    internal sealed class ElbowPsd
    {
        private const string Left = "KK_KneeRig_PSD_ElbowOuter_v2_L";
        private const string Right = "KK_KneeRig_PSD_ElbowOuter_v2_R";
        private const string PriorLeft = "KK_KneeRig_PSD_ElbowOuter_v1_L";
        private const string PriorRight = "KK_KneeRig_PSD_ElbowOuter_v1_R";
        internal static bool Owns(string name)
        {
            return name == Left || name == Right || name == PriorLeft || name == PriorRight;
        }

        private PoseChannel _outer;
        private bool _body;
        private static readonly PoseChannel.Field Shape = Outer;

        internal void Bind(HcSkin.Edit edit, Vector3[] vertices, Matrix4x4 frame,
            bool geomLeft, bool left, bool body, bool sleeve)
        {
            if (!body && !(sleeve && _body)) return;
            if (_outer == null) _outer = new PoseChannel(left ? Left : Right);
            if (geomLeft)
                frame = Matrix4x4.Scale(new Vector3(-1f,1f,1f)) * frame;
            try
            {
                bool attached = _outer.Bind(edit, vertices, frame, !body, Shape);
                // An exclusive mesh may still carry an older bake. Retire only
                // this side's prior channel after the new binding succeeded.
                if (attached)
                {
                    int prior = edit.Mesh.GetBlendShapeIndex(left ? PriorLeft : PriorRight);
                    if (prior >= 0) edit.Smr.SetBlendShapeWeight(prior, 0f);
                }
                if (body) _body = attached;
            }
            catch (Exception ex)
            {
                KneeRigPlugin.Log.LogWarning("[ElbowPsd] skipped " + edit.MeshName + " " + ex.Message);
            }
        }

        private static float Bell(float x, float width)
        {
            float t = x / width;
            return Mathf.Exp(-t*t);
        }

        // Canonical arm frame, +X toward the wrist. The field lives in bind
        // space; the existing skin matrices carry it through nonuniform scale.
        private static Vector3 Outer(Vector3 p, bool sleeve)
        {
            if (p.z >= -0.004f || p.x < -0.084f || p.x > 0.040f) return Vector3.zero;
            float r = Mathf.Sqrt(p.y*p.y + p.z*p.z);
            if (r <= 0.011f || r >= 0.062f) return Vector3.zero;
            float dorsal = -p.z / r;
            float weight = dorsal*dorsal*dorsal*dorsal
                * HcMath.Smooth01((r - 0.011f) / 0.009f)
                * (1f - HcMath.Smooth01((r - 0.039f) / 0.023f))
                * HcMath.Smooth01((-p.z - 0.004f) / 0.007f);
            float x = p.x * 1000f;
            float z = 2.15f * Bell(x + 32f, 9.4f) - 0.63f * Bell(x + 21f, 9f)
                - 0.38f * Bell(x + 52f, 11f) - 0.46f * Bell(x + 8f, 7f)
                + 0.56f * Bell(x - 3f, 6.5f) + 0.19f * Bell(x - 17f, 10f);
            // Redistribute the bend proximal to the tip. The same window
            // gates the correction and its numerical normal derivative.
            float proximal = HcMath.Smooth01((-x - 6f) / 6f)
                           * HcMath.Smooth01((x + 80f) / 10f);
            if (sleeve)
            {
                if (z > 0f) z *= 0.70f;
                // Sparse sleeves bridge the narrow body peak. Spread it over
                // the adjacent rows, attenuating inward travel at small radii.
                // Bind radius is a proxy, not the live body-to-cloth gap.
                float radius = r * 1000f;
                float reach = 1.60f - 0.65f * HcMath.Smooth01((radius - 32f) / 4f);
                float follow = reach * Bell(x + 36f, 10f) - 0.86f * Bell(x + 20f, 8f);
                if (follow > 0f) follow *= HcMath.Smooth01((radius - 28f) / 3f);
                z += proximal * follow;
            }
            else
            {
                z += proximal * (0.40f * Bell(x + 43f, 10f) + 0.09f * Bell(x + 32f, 8f)
                    - 0.70f * Bell(x + 22f, 6f) - 0.25f * Bell(x + 16f, 5f)
                    - 0.16f * Bell(x + 11f, 4f));
            }
            return new Vector3(0f, 0f, 0.001f * z * weight);
        }

        internal void Drive(float flex, Quaternion relative, bool left)
        {
            if (!_body) return;
            float w = HcMath.Smooth01((flex - 83f) / 45f)
                * (1f - HcMath.Smooth01((flex - 148f) / 24f));
            if (w > 0f)
            {
                // Swing direction is independent of axial twist. Fade out
                // instead of rotating a baked posterior lobe onto a side bend.
                Vector3 v = relative * (left ? Vector3.left : Vector3.right);
                float side = Mathf.Atan2(Mathf.Abs(v.y), v.z) * Mathf.Rad2Deg;
                float roll = 2f * Mathf.Atan2(Mathf.Abs(relative.x), Mathf.Abs(relative.w)) * Mathf.Rad2Deg;
                w *= (1f - HcMath.Smooth01((side - 6f) / 36f))
                    * (1f - HcMath.Smooth01((roll - 20f) / 50f));
            }
            _outer.Drive(w);
        }

        internal void Release()
        {
            if (_outer != null) _outer.Release();
            _body = false;
        }
    }
}


