using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Reflection.Emit;
using System.Text;
using System.Threading;
using HarmonyLib;
using UnityEngine;

namespace KK_KneeRig
{
    // Instrument managed callers during the panel trace, never Unity's native setter.
    // A method interval, a plugin's presence or a matching name cannot identify a writer.
    internal sealed partial class DeepTrace
    {
        private const string WriterOwner = Owner + ".mesh";
        private const int MaxWriterMethods = 128, MaxWrites = 512;
        private readonly Harmony _writerHooks = new Harmony(WriterOwner);
        private readonly List<MethodBase> _writerMethods = new List<MethodBase>();
        private readonly StringBuilder _writes = new StringBuilder();
        private struct WriteKey
        {
            internal int Frame, Smr, OldMesh, Mesh, Seq;
            internal string Label;
        }
        private readonly List<WriteKey> _keys = new List<WriteKey>();
        private readonly List<Matrix4x4> _poses = new List<Matrix4x4>();
        private int _scanned, _attached, _unsupported, _writesLost, _detachFailures;
        private static readonly MethodInfo SetMesh = typeof(SkinnedMeshRenderer).GetProperty("sharedMesh").GetSetMethod();

        private void AttachMeshWriters()
        {
            var seen = new Dictionary<Assembly, bool>();
            foreach (var plugin in BepInEx.Bootstrap.Chainloader.PluginInfos.Values)
            {
                if (plugin.Instance == null) continue;
                Assembly asm = plugin.Instance.GetType().Assembly;
                if (seen.ContainsKey(asm)) continue;
                seen.Add(asm, true);
                try
                {
                    if (!MayAssignMesh(asm)) continue;
                    _scanned++;
                    Type[] types;
                    try { types = asm.GetTypes(); }
                    catch (ReflectionTypeLoadException e) { types = e.Types; _unsupported++; }
                    foreach (Type type in types)
                    {
                        if (type == null || type.ContainsGenericParameters || type.IsInterface ||
                            type == typeof(DeepTrace) || type.DeclaringType == typeof(DeepTrace)) continue;
                        try
                        {
                            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic |
                                BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly;
                            foreach (MethodInfo m in type.GetMethods(flags)) TryWriter(m);
                            foreach (ConstructorInfo m in type.GetConstructors(flags))
                                if (!m.IsStatic) TryWriter(m);
                        }
                        catch (Exception) { _unsupported++; }
                    }
                }
                catch (Exception e) { Failure("scan-" + asm.GetName().Name, e); }
            }
        }

        // A streaming metadata string filter avoids reflecting every type in the installation.
        // This filter only reduces work. The runtime call operand is checked again at patch time.
        private static bool MayAssignMesh(Assembly asm)
        {
            if (asm is AssemblyBuilder || string.IsNullOrEmpty(asm.Location)) return false;
            byte[] key = Encoding.ASCII.GetBytes("set_sharedMesh");
            byte[] block = new byte[32768];
            using (var f = new FileStream(asm.Location, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                int n, carry = 0;
                while ((n = f.Read(block, carry, block.Length - carry)) > 0)
                {
                    n += carry;
                    for (int i = 0; i <= n - key.Length; i++)
                    {
                        if (block[i] != key[0]) continue;
                        int j = 1;
                        while (j < key.Length && block[i+j] == key[j]) j++;
                        if (j == key.Length) return true;
                    }
                    carry = Math.Min(n, key.Length - 1);
                    Buffer.BlockCopy(block, n - carry, block, 0, carry);
                }
            }
            return false;
        }

        // Only resolve real call instructions. Operand bytes can look like call tokens.
        private static class IL
        {
            internal static readonly OperandType[] Operands = new OperandType[512];
            static IL()
            {
                foreach (FieldInfo f in typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
                {
                    if (f.FieldType != typeof(OpCode)) continue;
                    OpCode op = (OpCode)f.GetValue(null);
                    Operands[(op.Value & 255) + (op.Size == 2 ? 256 : 0)] = op.OperandType;
                }
            }

            internal static bool AssignsMesh(MethodBase method)
            {
                MethodBody body = method.GetMethodBody();
                if (body == null) return false;
                byte[] code = body.GetILAsByteArray();
                for (int i = 0; i < code.Length;)
                {
                    int op = code[i++];
                    if (op == 0xfe) op = 256 + code[i++];
                    if (op == OpCodes.Callvirt.Value || op == OpCodes.Call.Value)
                    {
                        int token = BitConverter.ToInt32(code, i);
                        if ((token >> 24) == 0x0a)
                        {
                            try { if (method.Module.ResolveMethod(token) == SetMesh) return true; }
                            catch (Exception) { } // Optional references may be absent.
                        }
                    }
                    switch (Operands[op])
                    {
                        case OperandType.InlineNone: break;
                        case OperandType.ShortInlineBrTarget:
                        case OperandType.ShortInlineI:
                        case OperandType.ShortInlineVar: i++; break;
                        case OperandType.InlineVar: i += 2; break;
                        case OperandType.InlineI8:
                        case OperandType.InlineR: i += 8; break;
                        case OperandType.InlineSwitch: i += 4 + 4 * BitConverter.ToInt32(code, i); break;
                        default: i += 4; break;
                    }
                }
                return false;
            }
        }

        private void TryWriter(MethodBase method)
        {
            if (method.IsAbstract || method.ContainsGenericParameters) return;
            try { if (!IL.AssignsMesh(method)) return; }
            catch (Exception) { _unsupported++; return; }
            try
            {
                // Avoid attributing instructions inserted by a different transpiler to the host.
                var patches = Harmony.GetPatchInfo(method);
                if (_writerMethods.Count >= MaxWriterMethods || (patches != null && patches.Transpilers.Count != 0))
                {
                    _unsupported++;
                    return;
                }
                _writerMethods.Add(method);
                _writerHooks.Patch(method, transpiler: new HarmonyMethod(typeof(DeepTrace), "TraceAssignments")
                    { priority = Priority.First });
                _attached++;
            }
            catch (Exception e) { Failure("attach-" + method.Name, e); }
        }

        private static string WriterLabel(MethodBase method)
        {
            Assembly assembly = method.Module.Assembly;
            var ids = new List<string>();
            foreach (var entry in BepInEx.Bootstrap.Chainloader.PluginInfos)
                if (entry.Value.Instance != null && entry.Value.Instance.GetType().Assembly == assembly)
                    ids.Add(entry.Key);
            ids.Sort(StringComparer.Ordinal);
            string name = "writer=" + assembly.GetName().Name + " method=" + method.DeclaringType.FullName + "." + method.Name
                + " token=" + method.MetadataToken + " mvid=" + method.Module.ModuleVersionId
                + " guid=" + (ids.Count == 1 ? ids[0] : "Unknown")
                + (ids.Count > 1 ? " guidCandidates=" + string.Join(",", ids.ToArray()) : "");
            return name.Replace('\r',' ').Replace('\n',' ');
        }

        private static IEnumerable<CodeInstruction> TraceAssignments(IEnumerable<CodeInstruction> instructions,
            MethodBase original)
        {
            string label = WriterLabel(original);
            var write = AccessTools.Method(typeof(DeepTrace), "AssignMesh");
            foreach (CodeInstruction ins in instructions)
            {
                if ((ins.opcode != OpCodes.Call && ins.opcode != OpCodes.Callvirt) || !SetMesh.Equals(ins.operand))
                {
                    yield return ins;
                    continue;
                }
                // Keep branch targets at the start and exception block ends at the call.
                var tag = new CodeInstruction(OpCodes.Ldstr, label);
                tag.labels.AddRange(ins.labels);
                var call = new CodeInstruction(OpCodes.Call, write);
                foreach (var block in ins.blocks)
                    (block.blockType == ExceptionBlockType.EndExceptionBlock ? call : tag).blocks.Add(block);
                yield return tag;
                yield return call;
            }
        }

        private static void AssignMesh(SkinnedMeshRenderer smr, Mesh requested, string label)
        {
            DeepTrace trace = _active;
            int actor = 0;
            Mesh old = null;
            if (trace != null && trace._thread == Thread.CurrentThread.ManagedThreadId)
            {
                try
                {
                    if (smr != null)
                    {
                        var owner = smr.GetComponentInParent<ChaControl>();
                        if (owner != null)
                            foreach (Actor a in trace._actors)
                                if (a.Cha == owner) { actor = a.Id; old = smr.sharedMesh; break; }
                    }
                }
                catch (Exception e) { actor = 0; trace.Failure("mesh-before", e); }
            }
            // Preserve exceptions from the real setter and never issue a second write.
            smr.sharedMesh = requested;
            if (actor == 0 || trace != _active) return;
            try
            {
                Mesh actual = smr.sharedMesh;
                if (actual == old || actual != requested) return;
                trace.RecordWrite(actor, smr, old, actual, label);
            }
            catch (Exception e) { trace.Failure("mesh-after", e); }
        }

        private int PoseCount(Mesh mesh)
        {
            if (mesh == null || !mesh.isReadable) return -1;
            mesh.GetBindposes(_poses);
            return _poses.Count;
        }

        private void RecordWrite(int actor, SkinnedMeshRenderer smr, Mesh old, Mesh mesh, string label)
        {
            if (_keys.Count >= MaxWrites) { _writesLost++; return; }
            int before = PoseCount(old), after = PoseCount(mesh);
            WriteKey key = new WriteKey { Seq = ++_sequence, Frame = Time.frameCount, Smr = smr.GetInstanceID(),
                OldMesh = old == null ? 0 : old.GetInstanceID(), Mesh = mesh == null ? 0 : mesh.GetInstanceID(),
                Label = label };
            _keys.Add(key);
            _writes.Append("MESH_WRITE seq=").Append(key.Seq).Append(" frame=").Append(key.Frame)
                .Append(" actor=").Append(actor).Append(" smrId=").Append(key.Smr)
                .Append(" name=\"").Append(smr.name.Replace('"','\'').Replace('\r',' ').Replace('\n',' ')).Append('"')
                .Append(" oldMesh=").Append(key.OldMesh).Append(" mesh=").Append(key.Mesh)
                .Append(" oldVerts=").Append(old == null ? 0 : old.vertexCount).Append(" verts=").Append(mesh == null ? 0 : mesh.vertexCount)
                .Append(" bones=").Append(smr.bones.Length).Append(" oldBP=").Append(before).Append(" bp=").Append(after)
                .Append(" evidence=directSetter ").AppendLine(label);
        }

        // Observations can lag or coalesce. Never carry the last writer forward.
        internal string WriteReference(int frame, int smr, int oldMesh, int mesh)
        {
            WriteKey found = new WriteKey();
            if (_writesLost == 0)
                for (int i = _keys.Count - 1; i >= 0; i--)
                {
                    WriteKey key = _keys[i];
                    if (key.Frame < frame) break;
                    if (key.Frame != frame || key.Smr != smr || key.OldMesh != oldMesh || key.Mesh != mesh) continue;
                    if (found.Seq != 0) return " writer=Unknown match=ambiguous";
                    found = key;
                }
            return found.Seq == 0 ? " writer=Unknown" :
                " writeSeq=" + found.Seq + " match=frameAndIds " + found.Label;
        }

        private void DetachMeshWriters()
        {
            foreach (var method in _writerMethods)
            {
                try { _writerHooks.Unpatch(method, HarmonyPatchType.Transpiler, WriterOwner); }
                catch (Exception e) { _detachFailures++; Failure("detach-" + method.Name, e); }
            }
            _writerMethods.Clear();
        }

        private void AppendMeshWrites(StringBuilder sb)
        {
            sb.Append("MESH_TRACE setter=SkinnedMeshRenderer.sharedMesh assemblies=").Append(_scanned)
                .Append(" attached=").Append(_attached).Append(" skipped=").Append(_unsupported)
                .Append(" writes=").Append(_keys.Count).Append(" dropped=").Append(_writesLost)
                .Append(" detachErrors=").Append(_detachFailures).AppendLine();
            sb.Append(_writes.ToString());
        }
    }
}
