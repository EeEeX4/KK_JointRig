using System;
using System.Threading;
using UnityEngine;

namespace KK_KneeRig
{
    // Optional main-thread integration. A cancelled edit has no live state to unwind.
    public static class MeshHandoffV1
    {
        public delegate void CompleteSwap();
        internal static int MainThread;
        internal static bool OnMainThread
        {
            get { return MainThread != 0 && Thread.CurrentThread.ManagedThreadId == MainThread; }
        }

        // Call immediately after cloning, before changing vertex order or count.
        public static bool TryCleanCopy(Mesh source, Mesh copy)
        {
            return OnMainThread && HcSkin.CleanDetachedCopy(source, copy);
        }

        // Obtain immediately before synchronous assignment. Invoke once after success.
        // Discard on cancellation. A null result means no safe handoff was found.
        public static MeshHandoffV1.CompleteSwap BeginSwap(SkinnedMeshRenderer renderer, Mesh expected, Mesh next)
        {
            if (!OnMainThread || renderer == null) return null;
            return HcSkin.ObserveSwap(renderer, expected, next);
        }
    }

    internal partial class HcSkin
    {
        // The amortized scene inventory can miss a new inactive renderer or a
        // MeshFilter. Only pay for this check at a tracked editor handoff.
        private static bool NoOtherUsers(Mesh source, Mesh next, SkinnedMeshRenderer owner)
        {
            bool checkNext = next != null;
            // Both Unity versions convert the generic result into a second array.
            // Iterate the native result directly and never cache an ownership snapshot.
            foreach (SkinnedMeshRenderer s in Resources.FindObjectsOfTypeAll(typeof(SkinnedMeshRenderer)))
            {
                if (s == null || s == owner) continue;
                Mesh m = s.sharedMesh;
                if (m == source || (checkNext && m == next)) return false;
            }
            return NoFilterUsers(source, next);
        }

        private static bool NoFilterUsers(Mesh source, Mesh next = null)
        {
            bool checkNext = next != null;
            foreach (MeshFilter f in Resources.FindObjectsOfTypeAll(typeof(MeshFilter)))
            {
                if (f == null) continue;
                Mesh m = f.sharedMesh;
                if (m == source || (checkNext && m == next)) return false;
            }
            return true;
        }

        private static bool HandoffRejected(MeshRecord rec, string reason)
        {
            if (DumpHistory.Enabled) DumpHistory.Record("HandoffSkipped", rec.Smr, rec.Mesh, reason);
            return false;
        }

        private static bool CheckSource(Mesh source, Mesh next, SkinnedMeshRenderer expected,
            out MeshRecord rec)
        {
            rec = null;
            if (source == null || next == null || source == next
                || !_meshRecords.TryGetValue(source.GetInstanceID(), out rec)) return false;
            SkinnedMeshRenderer s = rec.Smr;
            if (!rec.Live || rec.Mesh != source || s == null || (expected != null && s != expected)
                || !s.gameObject.scene.isLoaded || s.sharedMesh != source || DisplayMesh(s) != source
                || !rec.AnyActive() || HasDeadHelpers(rec)) return HandoffRejected(rec, "Ownership");
            if (!string.Equals(s.name, "o_body_a", StringComparison.OrdinalIgnoreCase) && !HasHosieryLease(rec))
                return false;
            if (IsPending(next) || !source.isReadable || !next.isReadable || next.vertexCount == 0
                || _meshRecords.ContainsKey(next.GetInstanceID()) || source.vertexCount != rec.StockWeights.Length
                || !SameBoneOrder(rec.CurrentBones, s.bones)) return HandoffRejected(rec, "Layout");
            source.GetBindposes(_bindposeScratch);
            if (!BindposesMatch(rec.CurrentBindposes) || ReadNativeRows(source) != source.vertexCount)
                return HandoffRejected(rec, "SourceChanged");
            return true;
        }

        internal static bool CleanDetachedCopy(Mesh source, Mesh copy)
        {
            MeshRecord rec;
            if (!CheckSource(source, copy, null, out rec)) return false;
            copy.GetBindposes(_bindposeScratch);
            if (copy.vertexCount != source.vertexCount || !BindposesMatch(rec.CurrentBindposes))
                return HandoffRejected(rec, "NotDirectCopy");
            if (!CopyRowsMatch(copy, rec)) return false;
            BoneWeight[] clean = RecoverCopiedRows(rec);
            if (clean == null) return HandoffRejected(rec, "UnknownWeights");
            if (!NoOtherUsers(source, copy, rec.Smr)) return HandoffRejected(rec, "Shared");
            WriteNativeWeights(copy, clean);
            copy.bindposes = rec.StockBindposes;
            if (DumpHistory.Enabled) DumpHistory.Record("HandoffCopy", rec.Smr, copy, "Clean", rec.MeshId, source.vertexCount);
            return true;
        }

        private static bool CleanTarget(MeshRecord rec, Mesh target)
        {
            target.GetBindposes(_bindposeScratch);
            return BindposesMatch(rec.StockBindposes) && ReadNativeRows(target) == target.vertexCount
                && AreReadRowsStock(rec);
        }

        internal static MeshHandoffV1.CompleteSwap ObserveSwap(SkinnedMeshRenderer s, Mesh expected, Mesh next)
        {
            MeshRecord rec;
            if (!CheckSource(expected, next, s, out rec)) return null;
            if (!CleanTarget(rec, next))
            {
                HandoffRejected(rec, "UnverifiedTarget");
                return null;
            }
            if (!NoOtherUsers(expected, next, s))
            {
                HandoffRejected(rec, "Shared");
                return null;
            }
            int frame = Time.frameCount;
            bool used = false;
            return delegate
            {
                if (!MeshHandoffV1.OnMainThread || used) return;
                used = true;
                if (Time.frameCount != frame || !IsCurrentRecord(rec) || s == null || next == null
                    || expected == null || s.sharedMesh != next || DisplayMesh(s) != next
                    || !expected.isReadable || !next.isReadable || _meshRecords.ContainsKey(next.GetInstanceID())
                    || expected.vertexCount != rec.StockWeights.Length || !SameBoneOrder(rec.CurrentBones, s.bones)
                    || !CleanTarget(rec, next) || !NoOtherUsers(expected, next, s)) return;
                expected.GetBindposes(_bindposeScratch);
                if (!BindposesMatch(rec.CurrentBindposes) || HasDeadHelpers(rec)) return;
                // Only now is the swap real. Do not transfer old rows to the new topology.
                s.bones = rec.PaddedBones ?? rec.StockBones;
                RestoreAndDropRecord(rec);
                rec.HandedOffTo = next.GetInstanceID();
                WatchReturn(s, next);
                JointRigInterop.Queue(s, next, SkinChanges.BonesRestored, -1);
            };
        }
    }
}

