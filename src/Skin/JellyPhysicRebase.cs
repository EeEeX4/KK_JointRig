using System;
using UnityEngine;

namespace KK_KneeRig
{
    internal partial class HcSkin
    {
        // JellyPhysic's SoftBody contact refine (SbContactRefineMesh -> SbSoft.InstallRefinedCopy)
        // replaces o_body_a's sharedMesh with a mesh that has the original N0 vertices plus M
        // appended seam vertices (e.g. 12785 -> 14577). RestoreSkinCopy only knows exact copies
        // and drops the record there, leaving KB_* bone slots without an owner ("UntrackedHelper").
        //
        // The refined mesh was copied from the JointRig-patched body, so its first N0 weights
        // contain our KB slots. Rebuild a clean stock table for the whole mesh (first N0 rows
        // from the stored stock snapshot, appended vertices from their nearest original vertex)
        // and put the renderer back on the stock bone/bindpose table. The normal Build pass then
        // patches the larger mesh as a fresh record. Runs only while JellyPhysic is loaded.
        private static bool TryRebaseJellyPhysicBody(MeshRecord rec, Mesh replacement)
        {
            if (!JellyPhysicCompat.Present || rec == null || rec.Smr == null || replacement == null) return false;
            if (!JellyPhysicCompat.IsBody(rec.Smr)) return false;
            if (!replacement.isReadable || rec.StockWeights == null || rec.StockBones == null
                || rec.StockBindposes == null) return false;

            int n = rec.StockWeights.Length;
            int v = replacement.vertexCount;
            if (n <= 0 || v <= n || v > 65000) return false;
            if (!SameBoneOrder(rec.CurrentBones, rec.Smr.bones)) return false;

            replacement.GetBindposes(_bindposeScratch);
            bool bpCurrent = BindposesMatch(rec.CurrentBindposes);
            bool bpStock = !bpCurrent && BindposesMatch(rec.StockBindposes);
            if (!bpCurrent && !bpStock) return false;

            BoneWeight[] rows = replacement.boneWeights;
            if (rows == null || rows.Length != v) return false;
            Vector3[] pos = replacement.vertices;
            if (pos == null || pos.Length != v) return false;

            BoneWeight[] clean = new BoneWeight[v];
            Array.Copy(rec.StockWeights, clean, n);
            for (int i = n; i < v; i++)
            {
                Vector3 p = pos[i];
                float best = float.MaxValue;
                int bestIndex = 0;
                for (int j = 0; j < n; j++)
                {
                    float dx = pos[j].x - p.x;
                    float dy = pos[j].y - p.y;
                    float dz = pos[j].z - p.z;
                    float d = dx * dx + dy * dy + dz * dz;
                    if (d < best) { best = d; bestIndex = j; if (d < 1e-12f) break; }
                }
                clean[i] = rec.StockWeights[bestIndex];
            }

            Transform[] stock = rec.PaddedBones ?? rec.StockBones;
            if (stock == null || stock.Length != rec.StockBindposes.Length) return false;

            replacement.boneWeights = clean;
            replacement.bindposes = rec.StockBindposes;
            rec.Smr.bones = stock;
            return true;
        }

        // Fallback for a renderer that already lost its MeshRecord and still carries our
        // KB_* slots in smr.bones ("UntrackedHelper"). Only used while JellyPhysic is loaded.
        // Truncate to mesh.bindposes.Length and replace any remaining KB_ slot with an
        // ordinary Transform already present in the table, keeping every weighted index
        // inside the resulting bone array. TryPatch then rebuilds a fresh record normally.
        private static bool TryCleanOrphanKbSlots(SkinnedMeshRenderer smr, Mesh mesh,
            Transform[] bones, out Transform[] cleaned)
        {
            cleaned = null;
            if (smr == null || mesh == null || bones == null || !mesh.isReadable) return false;
            Matrix4x4[] bp = mesh.bindposes;
            if (bp == null || bp.Length == 0) return false;
            int len = bp.Length;
            BoneWeight[] bw;
            try { bw = mesh.boneWeights; } catch (Exception) { return false; }
            if (bw == null || bw.Length != mesh.vertexCount) return false;

            Transform fallback = null;
            for (int i = 0; i < bones.Length && i < len; i++)
            {
                Transform t = bones[i];
                if (t != null && !t.name.StartsWith("KB_", StringComparison.Ordinal)) { fallback = t; break; }
            }
            if (fallback == null) return false;

            Transform[] result = new Transform[len];
            for (int i = 0; i < len; i++)
            {
                Transform t = i < bones.Length ? bones[i] : null;
                if (t == null || t.name.StartsWith("KB_", StringComparison.Ordinal)) t = fallback;
                result[i] = t;
            }

            for (int v = 0; v < bw.Length; v++)
            {
                BoneWeight w = bw[v];
                if (w.weight0 > 0f && (w.boneIndex0 < 0 || w.boneIndex0 >= len)) return false;
                if (w.weight1 > 0f && (w.boneIndex1 < 0 || w.boneIndex1 >= len)) return false;
                if (w.weight2 > 0f && (w.boneIndex2 < 0 || w.boneIndex2 >= len)) return false;
                if (w.weight3 > 0f && (w.boneIndex3 < 0 || w.boneIndex3 >= len)) return false;
            }

            smr.bones = result;
            cleaned = result;
            return true;
        }

    }
}
