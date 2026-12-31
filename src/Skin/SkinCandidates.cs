using System;
using System.Collections.Generic;
using UnityEngine;

namespace KK_KneeRig
{
    // Only binding passes may detach a cached body asset. Diagnostics and teardown stay read-only.
    internal static class SkinCandidates
    {
        internal static bool IsProxy(SkinnedMeshRenderer r)
        {
            if (r == null || r.enabled) return false;
            const HideFlags mask = HideFlags.HideAndDontSave;
            if ((r.gameObject.hideFlags & mask) != mask) return false;
            Mesh mesh = r.sharedMesh;
            return mesh == null || (mesh.hideFlags & mask) == mask;
        }

        internal static SkinnedMeshRenderer[] Read(Transform root, bool forBinding = false)
        {
            var all = root.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            int n = 0;
            for (int i = 0; i < all.Length; i++)
            {
                if (IsProxy(all[i]) || HcSkin.IsAccessoryRenderer(all[i]) || (forBinding && !HcSkin.PrepareBodyMesh(all[i])))
                {
                    HcSkin.ObserveRenderer(all[i]);
                    continue;
                }
                if (i != n) all[n] = all[i];
                n++;
            }
            if (n != all.Length) Array.Resize(ref all, n);
            return all;
        }

        // Both list callers build surface edits.
        internal static void Compact(List<SkinnedMeshRenderer> all)
        {
            int n = 0;
            for (int i = 0; i < all.Count; i++)
            {
                if (IsProxy(all[i]) || HcSkin.IsAccessoryRenderer(all[i]) || !HcSkin.PrepareBodyMesh(all[i]))
                {
                    HcSkin.ObserveRenderer(all[i]);
                    continue;
                }
                if (i != n) all[n] = all[i];
                n++;
            }
            if (n < all.Count) all.RemoveRange(n, all.Count - n);
        }
    }

    internal sealed partial class HcElbowProfile
    {
        private static readonly List<int> Triangles = new List<int>();
        internal void CheckSurface(Mesh mesh)
        {
            if (SampleCount != Count) return;
            try
            {
                if (MatchesSurface(mesh)) return;
            }
            catch (Exception) { /* Some replacement meshes deny triangle access. */ }
            finally { Triangles.Clear(); }
            SampleCount = 9;
            Band = new int[0];
        }

        private bool MatchesSurface(Mesh mesh)
        {
            if (mesh == null || !mesh.isReadable || Index.Length != 18 || Faces.Length != 42) return false;
            int size = mesh.vertexCount;
            // Complete already rejected duplicate indices.
            for (int i = 0; i < Count; i++) if ((uint)Index[i] >= (uint)size) return false;
            int p = Index[5], q = Index[9], r = Index[11], found = 0;
            int parts = mesh.subMeshCount;
            for (int part = 0; part < parts; part++)
            {
                if (mesh.GetTopology(part) != MeshTopology.Triangles) return false;
                mesh.GetTriangles(Triangles, part);
                for (int t = 0; t < Triangles.Count; t += 3)
                {
                    int a = Triangles[t], b = Triangles[t+1], c = Triangles[t+2];
                    if (a != p && b != p && c != p && a != q && b != q && c != q
                        && a != r && b != r && c != r) continue;
                    if (a == b || a == c || b == c) return false;
                    int bit = 0;
                    for (int f = 0; f < Faces.Length; f += 3)
                    {
                        int x = Index[Faces[f]], y = Index[Faces[f+1]], z = Index[Faces[f+2]];
                        if ((x == a || x == b || x == c) && (y == a || y == b || y == c)
                            && (z == a || z == b || z == c)) { bit = 1 << (f / 3); break; }
                    }
                    if (bit == 0 || (found & bit) != 0) return false;
                    found |= bit;
                }
            }
            return found == (1 << 14) - 1;
        }
    }
}
