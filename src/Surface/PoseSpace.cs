using System;
using System.Collections.Generic;
using UnityEngine;

namespace KK_KneeRig
{
    // A joint supplies a bind-space displacement field and a separate scalar
    // driver. Each channel belongs to one side and one mesh-region lifetime.
    internal sealed class PoseChannel
    {
        internal delegate Vector3 Field(Vector3 point, bool garment);

        private struct Target
        {
            internal SkinnedMeshRenderer Renderer;
            internal Mesh Mesh;
            internal float Gain;
        }
        private readonly List<Target> _targets = new List<Target>();
        private readonly string _name;
        internal PoseChannel(string name) { _name = name; }

        // The deformation gradient transforms the original artist normals by
        // inverse transpose. Do not smooth across UV splits or recalculate the mesh.
        private static Vector3 NormalDelta(Field field, Vector3 p, bool cloth, Vector3 n)
        {
            const float h = 0.00025f;
            Vector3 x = Vector3.right, y = Vector3.up, z = Vector3.forward;
            Vector3 u = x + (field(p+x*h,cloth)-field(p-x*h,cloth))/(2f*h);
            Vector3 v = y + (field(p+y*h,cloth)-field(p-y*h,cloth))/(2f*h);
            Vector3 w = z + (field(p+z*h,cloth)-field(p-z*h,cloth))/(2f*h);
            Vector3 changed = n.x*Vector3.Cross(v,w) + n.y*Vector3.Cross(w,u) + n.z*Vector3.Cross(u,v);
            return changed.normalized * n.magnitude - n;
        }

        // Called only after CommitRegion on an exclusive, readable mesh. A
        // versioned shape describes the unscaled mesh, not the actor or live
        // ABMX pose. Existing slots stay in their original order across toggles.
        internal bool Bind(HcSkin.Edit edit, Vector3[] vertices, Matrix4x4 frame,
            bool garment, Field field, float gain = 1f)
        {
            Mesh m = edit.Mesh;
            SkinnedMeshRenderer r = edit.Smr;
            if (m == null || r == null || m != HcSkin.DisplayMesh(r) || m != r.sharedMesh
                || !m.isReadable || vertices.Length != m.vertexCount
                || !HcSkin.IsExclusiveMeshOwner(m, r)) return false;
            int index = m.GetBlendShapeIndex(_name);
            if (index < 0)
            {
                int n = vertices.Length;
                Vector3[] delta = null, normals = null, dn = null;
                Matrix4x4 inverse = HcMath.Inverse(frame);
                int touched = 0;
                foreach (int k in edit.RingIndices)
                {
                    Vector3 pos = frame.MultiplyPoint3x4(vertices[k]);
                    Vector3 d = field(pos, garment);
                    if (d.sqrMagnitude < 1e-12f) continue;
                    if (!(d.sqrMagnitude <= 0.004f * 0.004f)) return false;
                    if (delta == null)
                    {
                        delta = new Vector3[n];
                        normals = m.normals;
                        if (normals != null && normals.Length == n) dn = new Vector3[n];
                    }
                    delta[k] = inverse.MultiplyVector(d);
                    if (dn != null)
                        dn[k] = inverse.MultiplyVector(NormalDelta(field, pos, garment, frame.MultiplyVector(normals[k])));
                    touched++;
                }
                if (touched < 6) return false;
                var saved = RigBlendShapes.Capture(r, m, KeepAll, false);
                Transform[] bones = r.bones;
                Transform root = r.rootBone;
                try { m.AddBlendShapeFrame(_name, 100f, delta, dn, null); }
                finally { RigBlendShapes.Rebind(r, m, bones, root, saved); }
                index = m.GetBlendShapeIndex(_name);
            }
            if (index < 0 || m.GetBlendShapeFrameCount(index) != 1
                || m.GetBlendShapeFrameWeight(index, 0) != 100f) return false;
            _targets.Add(new Target { Renderer = r, Mesh = m, Gain = gain });
            return true;
        }

        private static bool KeepAll(string unused) { return false; }

        internal void Drive(float normalized)
        {
            float weight = normalized > 0f ? Mathf.Min(normalized, 1f) * 100f : 0f;
            for (int i = 0; i < _targets.Count; i++)
            {
                Target t = _targets[i];
                Mesh current = PoseWeights.Visible(t.Renderer, t.Mesh);
                if (current == null) continue;
                PoseWeights.Write(t.Renderer, current, _name, weight * t.Gain);
            }
        }

        internal void Release()
        {
            Drive(0f);
            _targets.Clear();
        }
    }
}
