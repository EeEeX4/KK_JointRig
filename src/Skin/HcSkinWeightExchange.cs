using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Reflection;
using System.Reflection.Emit;
using UnityEngine;

namespace KK_KneeRig
{
    // Owns the temporary native-weight snapshot and the handoff between
    // external rows, the managed working table and Unity's whole-array setter.
    internal partial class HcSkin
    {
        private static readonly List<BoneWeight> _liveRows = new List<BoneWeight>();
        private static readonly List<BoneWeight> _copyRows = new List<BoneWeight>();
        private static BoneWeight[] _rowSnapshot = new BoneWeight[0];
        private delegate BoneWeight[] RowArrayReader(List<BoneWeight> rows);
        private static RowArrayReader _readRowArray = BindRowArrayReader();

        // GetBoneWeights fills a managed List. Read its backing array only for
        // this comparison, and never write to it. Runtimes with a different
        // List layout or restricted reflection use the CopyTo fallback.
        private static RowArrayReader BindRowArrayReader()
        {
            try
            {
                Type type = typeof(List<BoneWeight>);
                FieldInfo field = null;
                FieldInfo[] fields = type.GetFields(BindingFlags.Instance | BindingFlags.NonPublic);
                for (int i = 0; i < fields.Length; i++)
                {
                    if (fields[i].FieldType != typeof(BoneWeight[])) continue;
                    if (field != null) return null;
                    field = fields[i];
                }
                if (field == null) return null;
                DynamicMethod method = new DynamicMethod("KneeRig_ReadWeightRows",
                    typeof(BoneWeight[]), new Type[] { type }, typeof(HcSkin), true);
                ILGenerator il = method.GetILGenerator();
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldfld, field);
                il.Emit(OpCodes.Ret);
                RowArrayReader read = (RowArrayReader)method.CreateDelegate(typeof(RowArrayReader));
                // Exercise the generated method before using it on the live list.
                List<BoneWeight> probe = new List<BoneWeight>(1);
                probe.Add(new BoneWeight());
                BoneWeight[] array = read(probe);
                if (array == null || array.Length < probe.Count || !ReferenceEquals(array, field.GetValue(probe)))
                    return null;
                return read;
            }
            catch (Exception) { return null; }
        }

        private static bool SameRow(BoneWeight a, BoneWeight b)
        {
            return SameLiveRow(ref a, ref b);
        }

        internal static bool SameLiveRow(ref BoneWeight a, ref BoneWeight b)
        {
            return a.weight0 == b.weight0 && a.weight1 == b.weight1
                && a.weight2 == b.weight2 && a.weight3 == b.weight3
                && a.boneIndex0 == b.boneIndex0 && a.boneIndex1 == b.boneIndex1
                && a.boneIndex2 == b.boneIndex2 && a.boneIndex3 == b.boneIndex3;
        }

        private static bool IsStockRow(MeshRecord rec, BoneWeight row)
        {
            bool any = false;
            for (int j = 0; j < 4; j++)
            {
                float w = SlotWeightAt(row, j);
                if (w == 0f) continue;
                int b = SlotBone(row, j);
                if (!(w > 0f && w <= 1f) || (uint)b >= (uint)rec.StockBones.Length
                    || rec.IsIndexReservedByOther(b, null)) return false;
                any = true;
            }
            return any;
        }

        // Unity 5 exposes a whole-array upload. A change can be outside every
        // dirty ring, so compare the entire live prefix on every upload/restore.
        // A byte match proves equality. A mismatch is only a hint: retain the
        // existing float and slot rules on every candidate row.
        private static class WeightBlocks
        {
            internal const int Rows = 256;
            private const int Stride = 32;
            internal static readonly bool Available = Probe();

            [DllImport("msvcrt.dll", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
            private static extern int memcmp(IntPtr left, IntPtr right, UIntPtr bytes);

            // A platform without this CRT or this exact Unity layout uses the
            // managed CY scan. No unsafe code or access to List<T> internals.
            private static bool Probe()
            {
                GCHandle handle = new GCHandle();
                try
                {
                    if (Environment.OSVersion.Platform != PlatformID.Win32NT ||
                        Marshal.SizeOf(typeof(BoneWeight)) != Stride) return false;
                    BoneWeight[] probe = new BoneWeight[3];
                    probe[2].boneIndex3 = 1;
                    handle = GCHandle.Alloc(probe, GCHandleType.Pinned);
                    IntPtr first = handle.AddrOfPinnedObject();
                    IntPtr next = Marshal.UnsafeAddrOfPinnedArrayElement(probe, 1);
                    if (next.ToInt64() - first.ToInt64() != Stride) return false;
                    return memcmp(first, next, (UIntPtr)Stride) == 0 &&
                        memcmp(first, next, (UIntPtr)(2 * Stride)) != 0;
                }
                catch (Exception) { return false; }
                finally { if (handle.IsAllocated) handle.Free(); }
            }

            internal static int Merge(MeshRecord rec, BoneWeight[] rows, BoneWeight[] last, out bool identical)
            {
                identical = true;
                int count = last.Length;
                if (count < Rows || !Available || count > int.MaxValue / Stride)
                    return MergeRange(rec, rows, last, 0, count, ref identical);

                // Both arrays remain pinned only during the read-only comparisons
                // and any row adoption. The scratch buffer may be longer than last.
                GCHandle a = new GCHandle(), b = new GCHandle();
                try
                {
                    a = GCHandle.Alloc(rows, GCHandleType.Pinned);
                    b = GCHandle.Alloc(last, GCHandleType.Pinned);
                    IntPtr live = a.AddrOfPinnedObject(), expected = b.AddrOfPinnedObject();
                    if (memcmp(live, expected, (UIntPtr)(count * Stride)) == 0) return 0;
                    int changed = 0;
                    for (int start = 0; start < count; start += Rows)
                    {
                        int length = Math.Min(Rows, count - start);
                        int offset = start * Stride;
                        if (memcmp(new IntPtr(live.ToInt64() + offset), new IntPtr(expected.ToInt64() + offset),
                            (UIntPtr)(length * Stride)) != 0)
                            changed += MergeRange(rec, rows, last, start, start + length, ref identical);
                    }
                    // Adopted external rows can already match the live mesh.
                    // Compare the resulting working array before requiring an upload.
                    identical = changed != 0 && identical && memcmp(live, expected, (UIntPtr)(count * Stride)) == 0;
                    return changed;
                }
                finally
                {
                    if (b.IsAllocated) b.Free();
                    if (a.IsAllocated) a.Free();
                }
            }
        }


        // A weight editor may adjust a shaft-only row in place. Translate
        // its active aliases back before testing whether that edit survives
        // removal. Other helpers have distinct binds and stay ineligible.
        private static void RestoreShaftRow(MeshRecord rec, ref BoneWeight row)
        {
            int[] map = rec.ArmMap;
            if (map == null) return;
            for (int k = 0; k < 4; k++)
            {
                int index = SlotBone(row, k);
                if (index < map.Length || SlotWeightAt(row, k) <= 0f) continue;
                int source = Array.IndexOf(map, index);
                if (source < 0) continue;
                if (k == 0) row.boneIndex0 = source;
                else if (k == 1) row.boneIndex1 = source;
                else if (k == 2) row.boneIndex2 = source;
                else row.boneIndex3 = source;
            }
        }

        // Normalize only a candidate row. This does not alter the record or mesh.
        private static bool TryNormalizeStockRow(MeshRecord rec, ref BoneWeight row)
        {
            RestoreShaftRow(rec, ref row);
            return IsStockRow(rec, row);
        }

        // Adopt a valid external edit in the managed baseline. Native writes
        // remain the responsibility of the caller after composition.
        private static bool TryAdoptExternalRow(MeshRecord rec, int vertex, BoneWeight row, BoneWeight[] last)
        {
            if (!TryNormalizeStockRow(rec, ref row)) return false;
            if (rec.ExternalRows == null) rec.ExternalRows = new bool[last.Length];
            rec.ExternalRows[vertex] = true;
            rec.StockWeights[vertex] = last[vertex] = row;
            return true;
        }

        private static int MergeRange(MeshRecord rec, BoneWeight[] rows, BoneWeight[] last, int start, int end, ref bool identical)
        {
            int changed = 0;
            for (int v = start; v < end; v++)
            {
                if (SameLiveRow(ref rows[v], ref last[v])) continue;
                if (TryAdoptExternalRow(rec, v, rows[v], last)) changed++;
                // A restored alias or rejected edit still requires an upload.
                if (!SameLiveRow(ref rows[v], ref last[v])) identical = false;
            }
            return changed;
        }

        // A signature change can coincide with an in-place editor write
        // before the next flush. This check must never adopt or submit rows.
        internal static bool MatchesWorkingRows(MeshRecord rec)
        {
            if (!rec.Live || rec.Mesh == null || !rec.Mesh.isReadable) return false;
            BoneWeight[] work = rec.WorkingWeights;
            if (ReadNativeRows(rec.Mesh) != work.Length) return false;
            for (int i = 0; i < work.Length; i++)
            {
                BoneWeight row = _liveRows[i];
                if (!SameLiveRow(ref row, ref work[i])) return false;
            }
            return true;
        }

        // Only the first _liveRows.Count elements are valid. Use synchronously.
        private static BoneWeight[] ReadRowBuffer()
        {
            // The managed list remains unchanged until the next GetBoneWeights.
            // Keep its backing array local and read only during this comparison.
            BoneWeight[] rows = null;
            RowArrayReader read = _readRowArray;
            if (read != null)
            {
                try { rows = read(_liveRows); }
                catch (Exception) { _readRowArray = null; }
            }
            if (rows == null || rows.Length < _liveRows.Count)
            {
                if (_rowSnapshot.Length < _liveRows.Count) _rowSnapshot = new BoneWeight[_liveRows.Count];
                rows = _rowSnapshot;
                _liveRows.CopyTo(rows, 0);
            }
            return rows;
        }

        // Unity uploads the entire array even for a single dirty ring. Before each
        // upload or restore, yield edited rows to their external writer. Only adopt
        // rows that will still work when our temporary bones are removed.
        private static bool MergeExternalRows(MeshRecord rec)
        {
            int count = ReadNativeRows(rec.Mesh);
            BoneWeight[] last = rec.WorkingWeights;
            if (count != last.Length) return false;
            BoneWeight[] rows = ReadRowBuffer();
            bool identical;
            int changed = WeightBlocks.Merge(rec, rows, last, out identical);
            if (changed > 0)
            {
                rec.ExternalRevision++;
                Changed(rec, SkinChanges.ExternalWeights);
            }
            if (changed > 0 && DumpHistory.Enabled)
                DumpHistory.Record("ExternalWeights", rec.Smr, rec.Mesh, "StockRowsAdopted", rows: changed);
            return identical;
        }

        private static bool CopyRowsMatch(Mesh copy, MeshRecord rec)
        {
            copy.GetBoneWeights(_copyRows);
            if (_copyRows.Count != _liveRows.Count) return HandoffRejected(rec, "RowCount");
            BoneWeight[] live = ReadRowBuffer();
            for (int i = 0; i < _copyRows.Count; i++)
            {
                BoneWeight row = _copyRows[i];
                if (!SameLiveRow(ref row, ref live[i])) return HandoffRejected(rec, "NotDirectCopy");
            }
            return true;
        }

        private static BoneWeight[] RecoverCopiedRows(MeshRecord rec)
        {
            // Validate every row before writing anything. Preserve independent
            // edits on the copy without feeding them back to the source.
            if (_liveRows.Count != rec.StockWeights.Length) return null;
            BoneWeight[] restore = rec.StockWeights;
            BoneWeight[] live = ReadRowBuffer();
            for (int v = 0; v < _liveRows.Count; v++)
            {
                if (SameLiveRow(ref live[v], ref rec.WorkingWeights[v])
                    || SameLiveRow(ref live[v], ref rec.StockWeights[v])) continue;
                BoneWeight row = live[v];
                if (!TryNormalizeStockRow(rec, ref row)) return null;
                if (ReferenceEquals(restore, rec.StockWeights)) restore = (BoneWeight[])restore.Clone();
                restore[v] = row;
            }
            return restore;
        }


        // Snapshot access is confined to this file. A copy can be checked
        // without adopting its rows into the source record.
        private static int ReadNativeRows(Mesh mesh)
        {
            mesh.GetBoneWeights(_liveRows);
            return _liveRows.Count;
        }

        private static bool AreReadRowsStock(MeshRecord rec)
        {
            for (int v = 0; v < _liveRows.Count; v++)
                if (!IsStockRow(rec, _liveRows[v])) return false;
            return true;
        }

        // Unhooked writes for detached copies and other non-preview meshes.
        private static void WriteNativeWeights(Mesh mesh, BoneWeight[] weights)
        {
            mesh.boneWeights = weights;
        }

        private static void SubmitWeights(MeshRecord rec)
        {
            if (rec.DirtyCount == 0 || !ValidateRecord(rec, true)) return;
            // Check every live row first. Unadoptable changes and restored
            // aliases still require a write when the working array differs.
            bool identical = MergeExternalRows(rec);
            // One lookup per influence, independent of how many other regions
            // (shoulders, hips, legs) are currently editing the same mesh.
            if (rec.ArmMap != null)
            {
                Array.Clear(rec.ArmMap, 0, rec.ArmMap.Length);
                rec.HasArmAliases = false;
                for (int i = 0; i < rec.Slots.Count; i++)
                {
                    Edit e = rec.Slots[i].Edit;
                    if (e == null || e.UpperArm == null || e.LastRamp < 1f) continue;
                    ArmSkinPair pair = e.UpperArm;
                    rec.HasArmAliases = true;
                    rec.ArmMap[pair.MidSource] = pair.Start;
                    rec.ArmMap[pair.EndSource] = pair.Start + 1;
                }
            }
            for (int i = 0; i < rec.DirtyCount; i++)
            {
                int v = rec.DirtyVertices[i];
                BoneWeight next = ComposeVertex(rec, v);
                if (identical && !SameLiveRow(ref next, ref rec.WorkingWeights[v])) identical = false;
                rec.WorkingWeights[v] = next;
            }
            // StudioFleshFit 1.8.2 intercepts the setter in SubmitWeights itself
            // to transfer changes to its (possibly subdivided) display mesh.
            if (!identical) rec.Mesh.boneWeights = rec.WorkingWeights;
            Changed(rec, identical ? SkinChanges.Weights : SkinChanges.Weights | SkinChanges.Uploaded);
            for (int i = 0; i < rec.DirtyCount; i++) rec.Dirty[rec.DirtyVertices[i]] = false;
            rec.DirtyCount = 0;
        }

    }
}
