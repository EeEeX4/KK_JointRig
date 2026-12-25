using System;
using System.Collections.Generic;
using UnityEngine;

namespace KK_KneeRig
{
    internal static class MeshSource
    {
        private struct GeometryEntry
        {
            internal WeakReference MeshRef;
            internal Vector3[] Vertices;
        }

        private static readonly Dictionary<int, GeometryEntry> _vertices =
            new Dictionary<int, GeometryEntry>();
        private static readonly List<int> _deadIds = new List<int>(16);

        internal static Vector3[] GetOrigVertices(Mesh mesh)
        {
            if (mesh == null) return null;
            int id = mesh.GetInstanceID();
            GeometryEntry entry;
            if (!_vertices.TryGetValue(id, out entry) || !ReferenceEquals(entry.MeshRef.Target, mesh)
                || entry.Vertices == null || entry.Vertices.Length != mesh.vertexCount)
            {
                // Unity returns a detached array. Cached vertices are read-only to callers.
                Vector3[] vertices = mesh.vertices;
                if (vertices == null) return null;
                _vertices[id] = new GeometryEntry { MeshRef = new WeakReference(mesh), Vertices = vertices };
                return vertices;
            }
            return entry.Vertices;
        }

        internal static void PurgeDeadMeshCache()
        {
            if (_vertices.Count == 0) return;
            _deadIds.Clear();
            foreach (KeyValuePair<int, GeometryEntry> pair in _vertices)
                if ((pair.Value.MeshRef.Target as Mesh) == null) _deadIds.Add(pair.Key);
            for (int i = 0; i < _deadIds.Count; i++) _vertices.Remove(_deadIds[i]);
            _deadIds.Clear();
        }

        internal static void ClearMeshCache()
        {
            _vertices.Clear();
            _deadIds.Clear();
        }

        internal static int ComputeSmrSig(SkinnedMeshRenderer[] all)
        {
            if (all == null) return 0;
            unchecked
            {
                int sum = all.Length * 1000003;
                for (int i = 0; i < all.Length; i++)
                {
                    SkinnedMeshRenderer smr = all[i];
                    if (smr == null) continue;
                    int meshId = smr.sharedMesh != null ? smr.sharedMesh.GetInstanceID() : 0;
                    sum += (smr.GetInstanceID() * 397) ^ meshId;
                }
                return sum;
            }
        }

        internal static int ComputeSmrSig(Transform root)
        {
            if (root == null) return 0;
            return ComputeSmrSig(root.GetComponentsInChildren<SkinnedMeshRenderer>(true));
        }
    }
}
