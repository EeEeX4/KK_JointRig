using System;
using System.Collections.Generic;
using UnityEngine;

namespace KK_KneeRig
{
    [Flags]
    public enum SkinChanges
    {
        Layout = 1, Weights = 2, ExternalWeights = 4, Shapes = 8, Dropped = 16,
        BonesRestored = 32, Uploaded = 64, ReturnPending = 128
    }

    public struct SkinChange
    {
        public readonly SkinnedMeshRenderer Renderer;
        public readonly Mesh Mesh;
        public readonly SkinChanges Changes;
        public readonly int ExternalRevision;

        internal SkinChange(SkinnedMeshRenderer renderer, Mesh mesh, SkinChanges changes, int revision)
        {
            Renderer = renderer; Mesh = mesh; Changes = changes; ExternalRevision = revision;
        }
    }

    // Immutable bind data. The affected mask covers all potential contributors,
    // including zero-ramp rows. It does not change as the character animates.
    public sealed class StockSkinSnapshot
    {
        private readonly BoneWeight[] weights;
        private readonly Matrix4x4[] poses;
        private readonly bool[] affected, helpers;
        public readonly int ExternalRevision;
        public int VertexCount { get { return weights.Length; } }
        public int BindCount { get { return poses.Length; } }
        public int SlotCount { get { return helpers.Length; } }
        public BoneWeight Weight(int vertex) { return weights[vertex]; }
        public Matrix4x4 Bindpose(int slot) { return poses[slot]; }
        public bool Affected(int vertex) { return affected[vertex]; }
        public bool Reserved(int slot) { return helpers[slot]; }
        public void CopyWeightsTo(BoneWeight[] destination) { weights.CopyTo(destination, 0); }

        internal StockSkinSnapshot(HcSkin.MeshRecord rec)
        {
            ExternalRevision = rec.ExternalRevision;
            weights = (BoneWeight[])rec.StockWeights.Clone();
            poses = (Matrix4x4[])rec.StockBindposes.Clone();
            affected = new bool[weights.Length];
            helpers = new bool[rec.CurrentBones.Length];
            foreach (HcSkin.RegionSlot slot in rec.Slots)
            {
                HcSkin.Edit edit = slot.Edit;
                if (edit == null) continue;
                Mark(edit.RingIndices);
                if (edit.UpperArm != null) Mark(edit.UpperArm.Vertices);
                if (edit.Fold != null) Mark(edit.Fold.Band);
                Mark(edit.ReliefVertices);
            }
            for (int i = 0; i < helpers.Length; i++) helpers[i] = rec.IsIndexReservedByOther(i, null);
        }

        private void Mark(int[] rows)
        {
            if (rows == null) return;
            foreach (int index in rows) affected[index] = true;
        }
    }

    public static class JointRigInterop
    {
        public const int ApiVersion = 1;
        public delegate void Handler(SkinChange change);
        private static readonly List<Handler> Listeners = new List<Handler>();
        private static readonly List<Handler> Delivery = new List<Handler>();
        public static event Handler Changed
        {
            add { if (MeshHandoffV1.OnMainThread && value != null && !Listeners.Contains(value)) Listeners.Add(value); }
            remove { if (MeshHandoffV1.OnMainThread) Listeners.Remove(value); }
        }

        public static bool TryGetStockSkinSnapshot(SkinnedMeshRenderer renderer, Mesh mesh, out StockSkinSnapshot snapshot)
        {
            snapshot = null;
            return MeshHandoffV1.OnMainThread && HcSkin.ReadStock(renderer, mesh, out snapshot);
        }

        // A completion token ties the return to one renderer, one lease and one frame.
        public static MeshHandoffV1.CompleteSwap BeginBorrowedMeshReturn(SkinnedMeshRenderer renderer, Mesh loan, Mesh original)
        {
            if (!MeshHandoffV1.OnMainThread || renderer == null || loan == null || original == null || loan == original) return null;
            return HcSkin.BeginReturn(renderer, loan, original);
        }

        private static List<SkinChange> pending = new List<SkinChange>();
        private static List<SkinChange> sending = new List<SkinChange>();
        private static bool dispatching;

        internal static void Queue(SkinnedMeshRenderer smr, Mesh mesh, SkinChanges flags, int revision)
        {
            if (Listeners.Count == 0) return;
            for (int i = pending.Count - 1; i >= 0; --i)
            {
                SkinChange prev = pending[i];
                if (!ReferenceEquals(prev.Renderer, smr) || !ReferenceEquals(prev.Mesh, mesh)) continue;
                pending[i] = new SkinChange(smr, mesh, flags | prev.Changes, revision < 0 ? prev.ExternalRevision : revision);
                return;
            }
            pending.Add(new SkinChange(smr, mesh, flags, revision));
        }

        // Deliver at the next Update, outside scans and native writes. Edits
        // triggered by a listener wait for a later Update, never recurse.
        internal static void Dispatch()
        {
            if (pending.Count == 0 || dispatching) return;
            dispatching = true;
            var tmp = sending; sending = pending; pending = tmp;
            Delivery.AddRange(Listeners);
            try
            {
                foreach (SkinChange change in sending)
                    foreach (Handler fn in Delivery)
                        try { fn(change); }
                        catch (Exception ex)
                        {
                            if (Listeners.Remove(fn)) Debug.LogWarning("JointRig removed failing listener: " + ex.Message);
                        }
            }
            finally { Delivery.Clear(); sending.Clear(); dispatching = false; }
        }

        internal static void Shutdown() { Listeners.Clear(); pending.Clear(); }
    }

    internal partial class HcSkin
    {
        internal static bool ReadStock(SkinnedMeshRenderer smr, Mesh mesh, out StockSkinSnapshot snapshot)
        {
            snapshot = null;
            MeshRecord rec;
            if (smr == null || mesh == null || !_meshRecords.TryGetValue(mesh.GetInstanceID(), out rec)
                || !rec.Live || rec.Mesh != mesh || rec.Smr != smr || mesh.vertexCount != rec.StockWeights.Length
                || !IsExclusiveInSnapshot(mesh, smr)) return false;
            if (rec.Snapshot == null) rec.Snapshot = new StockSkinSnapshot(rec);
            snapshot = rec.Snapshot;
            return true;
        }

        private static void Changed(MeshRecord rec, SkinChanges flags)
        {
            if ((flags & (SkinChanges.Layout | SkinChanges.ExternalWeights | SkinChanges.Dropped)) != 0)
                rec.Snapshot = null;
            JointRigInterop.Queue(rec.Smr, rec.Mesh, flags, rec.ExternalRevision);
        }

        internal static MeshHandoffV1.CompleteSwap BeginReturn(SkinnedMeshRenderer s, Mesh loan, Mesh original)
        {
            // The normal live, exclusive path already verifies both meshes twice.
            MeshRecord rec = LoanFor(s);
            if (rec == null)
            {
                if (!IsPending(loan)) return ObserveSwap(s, loan, original);
                rec = _pendingReturns.Find(delegate(MeshRecord item) { return item.Mesh == loan && item.Smr == s; });
            }
            else if (rec.Mesh != loan) return null;
            if (rec == null || DisplayMesh(s) != loan || !CanReturnTo(rec, original)) return null;
            bool used = false;
            int frame = Time.frameCount;
            return delegate
            {
                if (!MeshHandoffV1.OnMainThread || used) return;
                used = true;
                if (frame != Time.frameCount || s == null || loan == null || original == null
                    || DisplayMesh(s) != original || (!_pendingReturns.Contains(rec) && !_loans.Contains(rec))
                    || !CanReturnTo(rec, original)) return;
                s.bones = rec.PaddedBones ?? rec.StockBones;
                _loans.Remove(rec);
                WatchReturn(s, original);
                JointRigInterop.Queue(s, original, SkinChanges.BonesRestored, -1);
                _nextCleanup = 0;
            };
        }

        private static bool CanReturnTo(MeshRecord rec, Mesh original)
        {
            return original.isReadable && original.vertexCount > 0 && !_meshRecords.ContainsKey(original.GetInstanceID())
                && !IsPending(original) && SameBoneOrder(rec.CurrentBones, rec.Smr.bones)
                && CleanTarget(rec, original) && NoOtherUsers(original, null, rec.Smr);
        }
    }
}
