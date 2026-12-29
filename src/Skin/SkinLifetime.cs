using System;
using System.Collections.Generic;
using UnityEngine;

namespace KK_KneeRig
{
    internal partial class HcSkin
    {
        // A shared body's original tables belong to this exact mesh generation.
        // Keep them out of active binding until the last extra user lets go.
        private static readonly List<MeshRecord> _pendingReturns = new List<MeshRecord>();
        private static readonly List<Transform> _releasedHelpers = new List<Transform>();
        private static int _nextCleanup;
        private sealed class ReturnWatch
        {
            internal SkinnedMeshRenderer Owner;
            internal Mesh Mesh;
            internal int Until;
        }
        private static readonly List<ReturnWatch> _watches = new List<ReturnWatch>();

        private static void WatchReturn(SkinnedMeshRenderer owner, Mesh mesh)
        {
            for (int i = _watches.Count - 1; i >= 0; --i)
                if (_watches[i].Owner == owner) _watches.RemoveAt(i);
            _watches.Add(new ReturnWatch { Owner = owner, Mesh = mesh, Until = Time.frameCount + 30 });
            InvalidateBindings();
        }

        // A legacy editor can install a different topology without a handoff.
        // Keep only the old slot layout, never weight rows or an Edit graph.
        private static readonly List<MeshRecord> _loans = new List<MeshRecord>();
        private static MeshRecord LoanFor(SkinnedMeshRenderer owner)
        {
            for (int i = 0; i < _loans.Count; i++)
                if (_loans[i].Smr == owner) return _loans[i];
            return null;
        }

        private static void RememberLoan(MeshRecord rec, Mesh replacement)
        {
            if (replacement == null || replacement == rec.Mesh || DisplayMesh(rec.Smr) != replacement
                || !string.Equals(rec.Smr.name, "o_body_a", StringComparison.OrdinalIgnoreCase)
                || !SameBoneOrder(rec.CurrentBones, rec.Smr.bones)
                || SameBoneOrder(rec.StockBones, rec.CurrentBones) || LoanFor(rec.Smr) != null) return;
            var layout = new MeshRecord { Smr = rec.Smr, Mesh = replacement,
                StockBones = rec.StockBones, PaddedBones = rec.PaddedBones,
                CurrentBones = rec.CurrentBones, StockBindposes = rec.StockBindposes };
            foreach (RegionSlot slot in rec.Slots)
                layout.Slots.Add(new RegionSlot { FIdx = slot.FIdx, BIdx = slot.BIdx, TipIdx = slot.TipIdx,
                    RidgeIdx = slot.RidgeIdx, UpperSlopeIdx = slot.UpperSlopeIdx, ArmStart = slot.ArmStart,
                    Key = slot.Key });
            _loans.Add(layout);
        }

        private static void CheckLoans()
        {
            for (int i = _loans.Count - 1; i >= 0; i--)
            {
                MeshRecord layout = _loans[i];
                SkinnedMeshRenderer owner = layout.Smr;
                if (owner == null) { _loans.RemoveAt(i); continue; }
                Mesh current = DisplayMesh(owner);
                if (current == null || current == layout.Mesh) continue;
                if (!SameBoneOrder(layout.CurrentBones, owner.bones))
                {
                    _loans.RemoveAt(i);
                    InvalidateBindings();
                    continue;
                }
                if (CanReturnTo(layout, current))
                {
                    owner.bones = layout.PaddedBones ?? layout.StockBones;
                    JointRigInterop.Queue(owner, current, SkinChanges.BonesRestored, -1);
                    WatchReturn(owner, current);
                    _loans.RemoveAt(i);
                    _nextCleanup = 0;
                }
                else layout.Mesh = current; // do not retry an unsafe target each frame
            }
        }


        private static bool IsPending(Mesh mesh)
        {
            for (int i = 0; i < _pendingReturns.Count; ++i)
                if (_pendingReturns[i].Mesh == mesh) return true;
            return false;
        }

        private static bool MustDefer(MeshRecord rec)
        {
            if (rec.Mesh == null) return false;
            int count;
            bool shared = _sceneMeshRefCount.TryGetValue(rec.MeshId, out count) && count > 1;
            // An unobserved borrower may have appeared in the same frame.
            if (!shared && rec.Smr != null && rec.Smr.sharedMesh == rec.Mesh &&
                !string.Equals(rec.Smr.name, "o_body_a", StringComparison.OrdinalIgnoreCase)) return false;
            return !NoOtherUsers(rec.Mesh, null, rec.Smr);
        }

        private static void DeferReturn(MeshRecord rec)
        {
            _pendingReturns.Add(rec);
            rec.Live = false;
            _meshRecords.Remove(rec.MeshId);
            Changed(rec, SkinChanges.Dropped | SkinChanges.ReturnPending);
            _nextCleanup = 0;
            if (DumpHistory.Enabled) DumpHistory.Record("ReturnPending", rec.Smr, rec.Mesh, "Shared");
        }

        // Never replay an old record on a replacement mesh. A detached source
        // is cleaned only after all its other owners have released it.
        private static void DrainReturns()
        {
            for (int i = _pendingReturns.Count - 1; i >= 0; --i)
            {
                MeshRecord rec = _pendingReturns[i];
                Mesh mesh = rec.Mesh;
                if (mesh != null && !NoOtherUsers(mesh, null, rec.Smr)) continue;
                _pendingReturns.RemoveAt(i);
                InvalidateBindings();
                if (mesh == null || !mesh.isReadable || mesh.vertexCount != rec.StockWeights.Length
                    || _meshRecords.ContainsKey(rec.MeshId)) continue;
                mesh.GetBindposes(_bindposeScratch);
                if (!BindposesMatch(rec.CurrentBindposes) || ReadNativeRows(mesh) != mesh.vertexCount) continue;
                BoneWeight[] clean = RecoverCopiedRows(rec);
                if (clean == null) continue;
                bool current = rec.Smr != null && DisplayMesh(rec.Smr) == mesh;
                if (current && !SameBoneOrder(rec.CurrentBones, rec.Smr.bones)) continue;
                WriteNativeWeights(mesh, clean);
                mesh.bindposes = rec.StockBindposes;
                if (current)
                {
                    rec.Smr.bones = rec.PaddedBones ?? rec.StockBones;
                    WatchReturn(rec.Smr, mesh);
                    Changed(rec, SkinChanges.BonesRestored);
                }
            }
        }

        // Batch all regions released in a frame. Only transforms created by the
        // rigs are candidates. Never infer ownership from a name or a padding slot.
        internal static void RetireHelper(Transform helper)
        {
            helper.name = "KB_retired_" + helper.GetInstanceID();
            _releasedHelpers.Add(helper);
            _nextCleanup = 0;
        }

        private static void DrainHelpers()
        {
            if (_releasedHelpers.Count == 0) return;
            var held = new Dictionary<Transform, bool>();
            foreach (Transform t in _releasedHelpers) if (t != null) held[t] = false;
            if (held.Count != 0)
            {
                foreach (SkinnedMeshRenderer r in Resources.FindObjectsOfTypeAll(typeof(SkinnedMeshRenderer)))
                {
                    if (r == null) continue;
                    Transform root = r.rootBone;
                    if (root != null && held.ContainsKey(root)) held[root] = true;
                    foreach (Transform bone in r.bones)
                        if (bone != null && held.ContainsKey(bone)) held[bone] = true;
                }
                // Preserve all parents of a referenced helper, even across rigs.
                foreach (Transform t in _releasedHelpers)
                    if (t != null && held[t])
                        for (Transform p = t.parent; p != null; p = p.parent)
                            if (held.ContainsKey(p)) held[p] = true;
            }
            for (int i = _releasedHelpers.Count - 1; i >= 0; --i)
            {
                Transform t = _releasedHelpers[i];
                if (t != null && held[t]) continue;
                _releasedHelpers.RemoveAt(i);
                if (t == null) continue;
                t.SetParent(null, false);
                UnityEngine.Object.Destroy(t.gameObject);
            }
        }

        internal static void ServiceReturns(bool force)
        {
            if (_loans.Count != 0) CheckLoans();
            if (_watches.Count == 0 && _pendingReturns.Count == 0 && _releasedHelpers.Count == 0) return;
            int frame = Time.frameCount;
            for (int i = _watches.Count - 1; i >= 0; --i)
            {
                ReturnWatch watch = _watches[i];
                if (watch.Owner == null || frame > watch.Until) { _watches.RemoveAt(i); continue; }
                Mesh now = DisplayMesh(watch.Owner);
                if (now != watch.Mesh)
                {
                    watch.Mesh = now;
                    _smrSignatures.Clear();
                    InvalidateBindings();
                }
            }
            if (!force && frame < _nextCleanup) return;
            _nextCleanup = frame + 60;
            DrainReturns();
            DrainHelpers();
        }
    }
}
