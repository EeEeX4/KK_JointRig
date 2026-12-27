using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using UnityEngine;

namespace KK_KneeRig
{
    // All producers are existing main-thread skin checks. No polling, scene
    // searches, file writes, or retained Mesh / Transform / renderer objects.
    internal static class DumpHistory
    {
        private struct Entry
        {
            internal int Frame, Last, Smr, Mesh, Verts, OldMesh, OldVerts, Code, Count, Rows;
            internal string Kind, Name, Reason, Side;
        }

        private const int Capacity = 256;
        private static Entry[] _entries;
        private static int _head, _count, _overwritten;
        internal static int Epoch { get; private set; }
        internal static bool Enabled { get { return _entries != null; } }

        internal static void Enable(bool value)
        {
            if (Enabled == value) return;
            _entries = value ? new Entry[Capacity] : null;
            _head = _count = _overwritten = 0;
            Epoch++;
        }

        internal static void Record(string kind, SkinnedMeshRenderer smr, Mesh mesh, string reason,
            int oldMesh = 0, int oldVerts = -1, string side = "-", int code = 0, int rows = 0)
        {
            if (_entries == null || smr == null) return;
            try
            {
                int frame = Time.frameCount;
                int renderer = smr.GetInstanceID();
                int id = mesh == null ? 0 : mesh.GetInstanceID();
                int size = mesh == null ? -1 : mesh.vertexCount;
                // Consolidate repeated refusals without merging distinct swaps
                // or a failure with one that happened after recovery.
                if (kind != "MeshChange")
                {
                    for (int i = 1; i <= Math.Min(_count, 16); i++)
                    {
                        int index = (_head + Capacity - i) % Capacity;
                        Entry prev = _entries[index];
                        if (prev.Smr != renderer) continue;
                        if (prev.Kind == "MeshChange" || prev.Mesh != id) break;
                        if (prev.Kind != kind || prev.Side != side) continue;
                        if (prev.Reason != reason || prev.Code != code || prev.Verts != size) break;
                        _entries[index].Last = frame;
                        _entries[index].Count++;
                        _entries[index].Rows += rows;
                        return;
                    }
                }
                _entries[_head] = new Entry { Frame = frame, Last = frame, Smr = renderer, Mesh = id,
                    Verts = size, OldMesh = oldMesh, OldVerts = oldVerts, Kind = kind, Name = smr.name,
                    Reason = reason, Code = code, Side = side, Count = 1, Rows = rows };
                _head = (_head + 1) % Capacity;
                if (_count < Capacity) _count++; else _overwritten++;
            }
            catch (Exception) { } // Diagnostics cannot block a restore or upload.
        }

        internal static void Append(StringBuilder sb, int afterFrame = -1, DeepTrace trace = null)
        {
            bool updates = afterFrame >= 0;
            if (updates) sb.Append("HISTORY_UPDATES_BEGIN afterFrame=").Append(afterFrame).Append(" counts=cumulative");
            else sb.Append("HISTORY_BEGIN");
            sb.Append(" enabled=").Append(Enabled ? 1 : 0).Append(" frame=").Append(Time.frameCount)
                .Append(" capacity=").Append(Capacity).Append(updates ? " retained=" : " count=").Append(_count)
                .Append(" overwritten=").Append(_overwritten).AppendLine(" scope=session");
            for (int i = 0; i < _count; i++)
            {
                Entry e = _entries[(_head + Capacity - _count + i) % Capacity];
                if (updates && e.Last <= afterFrame) continue;
                sb.Append(updates ? "HISTORY_UPDATE frame=" : "HISTORY_EVENT frame=").Append(e.Frame).Append(" lastFrame=").Append(e.Last)
                    .Append(" count=").Append(e.Count).Append(" kind=").Append(e.Kind)
                    .Append(" smrId=").Append(e.Smr).Append(" name=\"").Append((e.Name ?? "").Replace('"', '\'').Replace('\r',' ').Replace('\n',' '))
                    .Append("\" side=").Append(e.Side).Append(" mesh=").Append(e.Mesh).Append(" verts=").Append(e.Verts);
                if (e.OldMesh != 0) sb.Append(" oldMesh=").Append(e.OldMesh).Append(" oldVerts=").Append(e.OldVerts);
                if (e.Rows > 0) sb.Append(" rows=").Append(e.Rows);
                sb.Append(" reason=").Append(e.Reason).Append(" code=").Append(e.Code)
                    .AppendLine(trace != null && e.Kind == "MeshChange"
                        ? trace.WriteReference(e.Frame, e.Smr, e.OldMesh, e.Mesh) : " writer=Unknown");
            }
            sb.AppendLine(updates ? "HISTORY_UPDATES_END" : "HISTORY_END");
        }
    }

    internal static partial class DumpTool
    {
        // Only inventory the loaded plugin metadata. Never include paths or config values.
        private static void AppendInventory(StringBuilder sb)
        {
            sb.Append("DIAG_BEGIN frame=").Append(Time.frameCount).Append(" kneeRigMvid=")
                .Append(typeof(KneeRigPlugin).Module.ModuleVersionId).AppendLine();
            try
            {
                var plugins = BepInEx.Bootstrap.Chainloader.PluginInfos;
                var ids = new List<string>(plugins.Keys);
                ids.Sort(StringComparer.Ordinal);
                foreach (string id in ids)
                {
                    try
                    {
                        var item = plugins[id];
                        var instance = item.Instance;
                        Type type = instance == null ? null : instance.GetType();
                        sb.Append("LOADED_PLUGIN guid=\"").Append(Sanitize(id)).Append("\" name=\"")
                            .Append(Sanitize(item.Metadata.Name)).Append("\" version=").Append(item.Metadata.Version)
                            .Append(" active=").Append(instance != null && instance.isActiveAndEnabled ? 1 : 0);
                        if (type != null)
                            sb.Append(" assembly=\"").Append(Sanitize(type.Assembly.GetName().Name))
                                .Append("\" mvid=").Append(type.Module.ModuleVersionId);
                        sb.AppendLine();
                    }
                    catch (Exception e) { sb.AppendLine("DIAG_ERROR section=plugin error=" + e.GetType().Name); }
                }
            }
            catch (Exception e) { sb.AppendLine("DIAG_ERROR section=inventory error=" + e.GetType().Name); }
            sb.AppendLine("DIAG_END inventoryOnly=1");
        }

        internal static bool TraceKey(string name)
        {
            return name.StartsWith("KB_", StringComparison.Ordinal) || Array.IndexOf(KeyBoneNames, name) >= 0;
        }

        internal static string Values(LocalTrs v)
        {
            return "P(" + FmtVec3(v.P) + ")R(" + FmtQuat(v.R) + ")S(" + FmtVec3(v.S) + ")";
        }

        // Field reads only. Calling a plugin's modifier getters may create a new
        // modifier or refresh the pose. A registered target is not proof of a write.
        private static object Field(object obj, string name)
        {
            if (obj == null) return null;
            for (Type t = obj.GetType(); t != null; t = t.BaseType)
            {
                FieldInfo field = t.GetField(name, BindingFlags.Instance | BindingFlags.Public |
                    BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
                if (field != null) return field.GetValue(obj);
            }
            return null;
        }

        private static void Target(StringBuilder sb, ChaControl cha, Transform t, string plugin, string detail)
        {
            if (t == null || !t.IsChildOf(cha.transform) || !TraceKey(t.name)) return;
            sb.Append("BONE_TARGET bone=").Append(Sanitize(t.name)).Append(" id=").Append(t.GetInstanceID())
                .Append(" plugin=").Append(plugin).Append(" evidence=registered ").AppendLine(detail);
        }

        private static void Targets(StringBuilder sb, ChaControl cha, Type type)
        {
            if (type == null) return;
            Behaviour host = cha.GetComponentInParent(type) as Behaviour;
            if (host == null) return;
            string active = "controllerActive=" + (host.isActiveAndEnabled ? "1" : "0");
            if (type.FullName == "KKABMX.Core.BoneController")
            {
                IEnumerable groups = Field(host, "<ModifierDict>k__BackingField") as IEnumerable;
                if (groups == null) { sb.AppendLine("BONE_TARGET_STATUS plugin=ABMX layout=Unknown"); return; }
                foreach (object group in groups)
                {
                    // Dictionary enumerators can expose a DictionaryEntry or a KeyValuePair.
                    object items = group is DictionaryEntry ? ((DictionaryEntry)group).Value : Field(group, "value");
                    if (!(items is IEnumerable)) continue;
                    foreach (object mod in (IEnumerable)items)
                    {
                        Transform bone = Field(mod, "_boneTransform") as Transform ??
                            Field(mod, "<BoneTransform>k__BackingField") as Transform;
                        if (bone == null) continue;
                        Array slots = Field(mod, "<CoordinateModifiers>k__BackingField") as Array;
                        Target(sb, cha, bone, "ABMX", active + " slots=" + (slots == null ? -1 : slots.Length));
                    }
                }
            }
            else if (type.FullName == "HSPE.CharaPoseController")
            {
                IDictionary dirty = Field(Field(host, "_bonesEditor"), "_dirtyBones") as IDictionary;
                if (dirty == null) return;
                foreach (DictionaryEntry pair in dirty)
                {
                    GameObject go = pair.Key as GameObject;
                    if (go != null) Target(sb, cha, go.transform, "KKPE", active);
                }
            }
            else
            {
                IEnumerable solvers = Field(host, "_flesh") as IEnumerable;
                if (solvers == null) return;
                foreach (object solver in solvers)
                {
                    if (!ReferenceEquals(Field(solver, "ChaControlRef"), cha)) continue;
                    object settings = Field(solver, "ParamsRef");
                    bool chain = true.Equals(Field(settings, "GamePhysics")) &&
                        !true.Equals(Field(solver, "_timelineSpringFallbackLastFrame"));
                    string detail = active + " part=" + Field(solver, "_partId") + " enabled=" +
                        (Field(settings, "Enabled") ?? "Unknown") + " mode=" + (chain ? "Chain" : "Spring");
                    IEnumerable states = Field(solver, chain ? "_chains" : "_bones") as IEnumerable;
                    if (states == null) continue;
                    foreach (object state in states)
                    {
                        if (!chain) Target(sb, cha, Field(state, "Bone") as Transform, "Soma", detail);
                        else
                        {
                            IEnumerable list = Field(state, "Particles") as IEnumerable;
                            if (list == null) continue;
                            foreach (object particle in list)
                                Target(sb, cha, Field(particle, "Bone") as Transform, "Soma", detail);
                        }
                    }
                }
            }
        }

        internal static void AppendTargets(StringBuilder sb, ChaControl cha)
        {
            foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                try
                {
                    Targets(sb, cha, asm.GetType("KKABMX.Core.BoneController"));
                    Targets(sb, cha, asm.GetType("HSPE.CharaPoseController"));
                    Targets(sb, cha, asm.GetType("ThighPhysicsController.ThighController"));
                }
                catch (Exception e) { sb.AppendLine("DIAG_ERROR section=targets error=" + e.GetType().Name); }
            }
        }
    }

    internal static partial class RigDriver
    {
        internal static void AppendBoneSources(StringBuilder sb, ChaControl cha)
        {
            BoneMap map;
            _maps.TryGetValue(cha.GetInstanceID(), out map);
            ShapeRoot root = map != null ? map.Shapes : ShapeRegistry.Find(cha);
            if (root == null || root.Character != cha) { sb.AppendLine("BONE_SOURCE state=Unavailable"); return; }
            for (int i = 0; i < root.Slots.Length; i++)
            {
                ShapeSlot slot = root.Slots[i];
                if (slot.Target == null) continue;
                sb.Append("BONE_SOURCE bone=").Append(slot.Target.name).Append(" id=").Append(slot.Target.GetInstanceID())
                    .Append(" slot=").Append((ShapeBone)i).Append(" baseSource=").Append(slot.Source)
                    .Append(" abmx=").Append((int)slot.AbmxChannels).Append(" kkpe=").Append((int)slot.EditorChannels)
                    .Append(" dynamicFrame=").Append(slot.HasDynamic ? slot.DynamicFrame : -1)
                    .Append(" basis=").Append(DumpTool.Values(slot.CurrentEffective)).AppendLine();
            }
        }

        internal static string BindingSnapshot(ChaControl cha, bool left)
        {
            int id = cha.GetInstanceID();
            string gate = GetKneeGate(id, left);
            BoneMap map;
            if (!_maps.TryGetValue(id, out map)) return gate;
            SideMap s = left ? map.L : map.R;
            return s == null || s.Skin == null ? gate : gate + "/" + s.Skin.FailureSnapshot();
        }
    }

    internal partial class HcSkin
    {
        internal string FailureSnapshot()
        {
            return (_bodyFailure ?? "None") + "/" + _bodyReason + "/" + _bodyMeshId
                + "/last=" + (_lastFailure ?? "None") + "@" + _lastFailureFrame;
        }

        // Never call ValidateRecord, TryReadBinding or the owner refresh path from diagnostics.
        internal static string RecordStatus(SkinnedMeshRenderer smr, Mesh mesh, out MeshRecord rec)
        {
            rec = null;
            if (mesh == null) return "NoMesh";
            if (!_meshRecords.TryGetValue(mesh.GetInstanceID(), out rec)) return "Absent";
            if (!rec.Live || rec.Mesh != mesh) return "Stale";
            if (rec.Smr != smr) return "OwnerMismatch";
            if (rec.StockWeights == null || rec.StockWeights.Length != mesh.vertexCount) return "VertexCountMismatch";
            return "Tracked";
        }

        internal static void AppendMeshStatus(StringBuilder sb, SkinnedMeshRenderer smr, Mesh mesh,
            Transform[] bones, Matrix4x4[] poses, bool hasHelpers, int bad)
        {
            MeshRecord rec;
            string state = RecordStatus(smr, mesh, out rec);
            // Keep raw counts in SMR_SKIN. Compare only the bound prefix when
            // this renderer still has its verified, unused stock tail.
            bool unusedTail = mesh != null && bones != null && poses != null
                && bones.Length != poses.Length && TryBoundPrefix(smr, mesh, poses, ref bones);
            string reason = null;
            int external = 0, users = -1;
            if (mesh != null && !_sceneMeshRefCount.TryGetValue(mesh.GetInstanceID(), out users)) users = -1;
            if (state == "Absent") { if (hasHelpers) reason = "UntrackedHelper"; }
            else if (state != "Tracked") reason = state;
            else
            {
                if (rec.CurrentBones == null || !SameBoneOrder(rec.CurrentBones, bones)) reason = "BoneOrderMismatch";
                else if (poses == null) reason = "Unreadable";
                else if (rec.CurrentBindposes == null || poses.Length != rec.CurrentBindposes.Length) reason = "BindposeCountMismatch";
                else for (int i = 0; i < poses.Length; i++)
                    if (!SameBindpose(poses[i], rec.CurrentBindposes[i])) { reason = "BindposeMismatch"; break; }
                if (rec.ExternalRows != null)
                    for (int i = 0; i < rec.ExternalRows.Length; i++) if (rec.ExternalRows[i]) external++;
            }
            if (reason == null && bad > 0) reason = "InvalidBoneReference";
            if (reason == null && poses != null && bones != null && poses.Length != bones.Length) reason = "BindposeCountMismatch";
            sb.Append("MESH_RECORD smrId=").Append(smr.GetInstanceID()).Append(" meshId=").Append(mesh == null ? 0 : mesh.GetInstanceID())
                .Append(" state=").Append(state).Append(" cachedUsers=").Append(users)
                .Append(unusedTail ? " unusedTail=1" : "")
                .Append(" stockVerts=").Append(rec != null && rec.StockWeights != null ? rec.StockWeights.Length : -1)
                .Append(" externalRowsSeen=").Append(external).Append(" check=").AppendLine(reason ?? "None");
            if (reason != null)
                sb.Append("MESH_ALERT smrId=").Append(smr.GetInstanceID()).Append(" reason=").Append(reason)
                    .Append(" writer=Unknown").AppendLine();
        }
    }
}
