using UnityEngine;

namespace KK_KneeRig
{
    internal static class PoseWeights
    {
        // Take one displayed-mesh snapshot per synchronous batch. A preview can
        // use a private mesh while sharedMesh still points at the baked source.
        internal static Mesh Visible(SkinnedMeshRenderer smr, Mesh source)
        {
            if (smr == null || source == null || smr.sharedMesh != source) return null;
            Mesh visible = HcSkin.DisplayMesh(smr);
            return visible != null && visible.blendShapeCount > 0 ? visible : null;
        }

        // Resolve by name on every write. A third party can reorder channels
        // without replacing the mesh or changing its shape count.
        internal static void Write(SkinnedMeshRenderer smr, Mesh visible, string name, float value)
        {
            if (smr == null || visible == null) return;
            int index = visible.GetBlendShapeIndex(name);
            // Skip only exact matches. Small changes also matter on a seek:
            // a dead band would preserve the last paused value indefinitely.
            if (index >= 0 && smr.GetBlendShapeWeight(index) != value)
                smr.SetBlendShapeWeight(index, value);
        }
    }
}
