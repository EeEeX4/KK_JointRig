using UnityEngine;

namespace KK_KneeRig
{
    // Per side and binding. All lengths in world units, measured at rest.
    internal sealed class C2Geometry
    {
        internal readonly float Thigh, Calf, Depth;
        internal C2Geometry(float thigh, float calf, float depth)
        {
            Thigh = thigh; Calf = calf; Depth = depth;
        }
    }

    // Temporary bind-time sampler. No mesh read, retained vertex buffer or
    // inferred neutral pose from the current FK bend in the frame loop.
    internal sealed class C2Field
    {
        private readonly Matrix4x4[] _skin;
        private readonly BoneWeight[] _weights;
        private readonly Vector3[] _vertices;
        private C2Geometry _size;
        internal C2Field(Matrix4x4[] skin, BoneWeight[] weights, Vector3[] vertices, C2Geometry size)
        {
            _skin = skin; _weights = weights; _vertices = vertices; _size = size;
        }

        private bool Add(ref Vector3 q, Vector3 v, int i, float w)
        {
            if (w == 0f) return true;
            if ((uint)i >= (uint)_skin.Length || _skin[i].m33 == 0f) return false;
            q += _skin[i].MultiplyPoint3x4(v) * w;
            return true;
        }

        private bool Sample(int i, out Vector3 q)
        {
            BoneWeight b = _weights[i];
            Vector3 v = _vertices[i];
            q = Vector3.zero;
            return Add(ref q,v,b.boneIndex0,b.weight0) && Add(ref q,v,b.boneIndex1,b.weight1)
                && Add(ref q,v,b.boneIndex2,b.weight2) && Add(ref q,v,b.boneIndex3,b.weight3)
                && b.weight0 > 0f;
        }

        private static void Edge(Vector3 a, Vector3 b, ref float lo, ref float hi)
        {
            if ((a.y < 0f) == (b.y < 0f)) return;
            float z = a.z + (b.z - a.z) * (a.y / (a.y - b.y));
            if (z < lo) lo = z;
            if (z > hi) hi = z;
        }

        internal C2Geometry Measure(int[] tri, float thigh, float calf)
        {
            Vector3[] points = new Vector3[_weights.Length];
            for (int i = 0; i < points.Length; i++)
                if (!Sample(i,out points[i])) points[i].y = float.NaN;
            float lo = float.PositiveInfinity, hi = float.NegativeInfinity;
            for (int i = 0; i + 2 < tri.Length; i += 3)
            {
                Vector3 a = points[tri[i]], b = points[tri[i+1]], c = points[tri[i+2]];
                if (float.IsNaN(a.y) || float.IsNaN(b.y) || float.IsNaN(c.y)) continue;
                Edge(a,b,ref lo,ref hi); Edge(b,c,ref lo,ref hi); Edge(c,a,ref lo,ref hi);
            }
            float depth = hi - lo;
            if (!(lo < 0f && hi > 0f && depth > .04f * thigh && depth < .9f * thigh)) return null;
            return _size = new C2Geometry(thigh, calf, depth);
        }

        private static float Lobe(float x)
        {
            if (!(x > 0f && x < 1f)) return 0f;
            float w = x * (1f-x);
            return 16f*w*w;
        }

        internal float Gain(int v)
        {
            Vector3 p;
            if (!Sample(v,out p)) return 0f;
            float u = p.y / _size.Thigh;
            float z = Mathf.Clamp01((p.z / _size.Depth + .10f) / .55f);
            if (!(z > 0f)) return 0f;
            return z*z*(3f-2f*z) * (.25f*Lobe((u+.03f)/.145f) + .06381528f*Lobe((u-.035f)/.145f));
        }
    }

    internal partial class HcSkin
    {
        internal C2Geometry C2;
        private C2Field PrepareC2(SideMap s, HcRig rig, SkinnedMeshRenderer smr, Mesh src,
            Transform[] bones, Matrix4x4[] bp, BoneWeight[] bw, Vector3[] verts, int thighIdx, bool sockBand)
        {
            bool body = smr == _body;
            if (body) C2 = null;
            if (sockBand || (!body && C2 == null) || s.ThighS3 == null || s.Ankle == null ||
                bones[thighIdx] != s.ThighS3 || bw.Length != src.vertexCount) return null;
            Matrix4x4 parent = s.Hip.parent == null ? Matrix4x4.identity : s.Hip.parent.localToWorldMatrix;
            Matrix4x4 hip = parent * Matrix4x4.TRS(Vector3.zero,rig.RestHipRot,s.Hip.localScale);
            Matrix4x4 knee = rig.CalfLocalInHip * rig.CalfInKnee.inverse;
            Vector3 up = hip.MultiplyVector(-rig.KneeInHipPos);
            Vector3 front = Vector3.Cross(hip.MultiplyVector(Vector3.right),up);
            float thigh = up.magnitude;
            float calf = (hip*knee).MultiplyVector(s.Knee.InverseTransformPoint(s.Ankle.position)).magnitude;
            if (!(thigh > .001f && calf > .001f && front.sqrMagnitude > 1e-12f)) return null;
            hip.SetColumn(3,new Vector4(0,0,0,1));
            Matrix4x4 frame = Matrix4x4.TRS(Vector3.zero,Quaternion.Inverse(Quaternion.LookRotation(front,up)),Vector3.one)
                * hip * Matrix4x4.TRS(-rig.KneeInHipPos,Quaternion.identity,Vector3.one);
            // Reconstruct only known neutral chains. A foreign influence makes
            // that sample ineligible, leaving the existing packed row intact.
            Matrix4x4[] skin = new Matrix4x4[bp.Length];
            for (int i = 0; i < bp.Length && i < bones.Length; i++)
            {
                Transform b = bones[i];
                if (b == null) continue;
                Matrix4x4 m;
                if (b == s.ThighS3) m = rig.Thigh3LocalInHip;
                else if (b == s.ThighS2) m = rig.Thigh2LocalInHip;
                else if (b == s.CalfS) m = rig.CalfLocalInHip;
                else if (b == s.KneeF) m = knee * Matrix4x4.TRS(s.BaseKneeFPos,s.BaseKneeFRot,b.localScale);
                else if (b == s.KneeB) m = rig.CalfLocalInHip * Matrix4x4.TRS(s.BaseKneeBPos,s.BaseKneeBRot,b.localScale);
                else if (b == s.CalfS2) m = knee * Matrix4x4.TRS(rig.LegD2Pos0,rig.LegD2Rot0,rig.LegD2Scale0)
                    * Matrix4x4.TRS(b.localPosition,b.localRotation,b.localScale);
                else continue;
                skin[i] = frame * m * bp[i];
            }
            C2Field field = new C2Field(skin,bw,verts,C2);
            if (body) C2 = field.Measure(src.triangles,thigh,calf);
            return C2 != null ? field : null;
        }
    }
}
