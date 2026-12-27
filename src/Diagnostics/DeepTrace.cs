using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using System.Threading;
using HarmonyLib;
using UnityEngine;

namespace KK_KneeRig
{
    public partial class KneeRigPlugin
    {
        private DeepTrace _trace;
        private void BeginTrace(int target)
        {
            if (_trace != null) return;
            try
            {
                DeepTrace session = new DeepTrace(target);
                _trace = session;
                _dumpFile = null;
                _dumpMessage = Msg.Saving;
                StartCoroutine(RunTrace(session));
            }
            catch (Exception e) { CancelTrace(); TraceError(e); }
        }

        private void TraceError(Exception e)
        {
            _dumpMessage = _dumpFile == null ? Msg.Failed : Msg.Partial;
            Log.LogWarning("[Dump] Trace failed: " + e);
        }

        private IEnumerator RunTrace(DeepTrace session)
        {
            string snapshot = null;
            try
            {
                yield return new WaitForEndOfFrame();
                if (_trace != session) yield break;
                // Persist the original failure before installing any diagnostic
                // scopes. The normal MCP dump remains a synchronous snapshot.
                snapshot = DumpTool.DumpAll();
                if (string.IsNullOrEmpty(snapshot)) { _dumpMessage = Msg.ExportFailed; yield break; }
                if (!session.HasTargets)
                {
                    _dumpMessage = Msg.NoTarget;
                    yield break;
                }
                _dumpMessage = Msg.Tracing;
                try { session.Start(); }
                catch (Exception e) { _dumpFile = snapshot; TraceError(e); yield break; }
                float end = Time.realtimeSinceStartup + 12f;
                bool incomplete = false;
                while (!session.Stop && Time.realtimeSinceStartup < end)
                {
                    yield return null;
                    if (_trace != session) yield break;
                    try { session.Tick(); }
                    catch (Exception e) { _dumpFile = snapshot; TraceError(e); incomplete = true; break; }
                }
                _dumpMessage = Msg.SaveTrace;
                session.Detach();
                yield return new WaitForEndOfFrame();
                if (_trace != session) yield break;
                try
                {
                    string text = session.Finish();
                    System.IO.File.AppendAllText(snapshot, text, System.Text.Encoding.UTF8);
                    _dumpMessage = incomplete ? Msg.TracePartial : Msg.TraceSaved;
                }
                catch (Exception e) { _dumpFile = snapshot; TraceError(e); }
            }
            finally
            {
                if (_trace == session) { _dumpFile = snapshot; CancelTrace(); }
            }
        }

        private void OnDisable() { FinishPanelInput(); CancelTrace(); }
        private void CancelTrace()
        {
            DeepTrace session = _trace;
            _trace = null;
            if (session != null) session.Detach();
        }
    }

    // Created exclusively by the panel. No idle update, global setter patch or retained scene references.
    internal sealed partial class DeepTrace
    {
        private const string Owner = "kk.kneerig.dump.scopes";
        private const int MaxEvents = 512, MaxGroups = 2048;
        private static DeepTrace _active;
        private readonly int _thread = Thread.CurrentThread.ManagedThreadId;
        private readonly Harmony _hooks = new Harmony(Owner);
        private readonly Dictionary<MethodBase, string> _methods = new Dictionary<MethodBase, string>();
        private readonly List<Actor> _actors = new List<Actor>();
        private readonly StringBuilder _events = new StringBuilder();
        private readonly List<Change> _groups = new List<Change>();
        private int _sequence, _startFrame, _lastList, _eventCount, _lost, _errors, _skipped;
        private bool _sampling;
        internal bool Stop;
        internal bool HasTargets { get { return _actors.Count > 0; } }

        private sealed class Actor
        {
            internal ChaControl Cha;
            internal int Id;
            internal string Gates;
            internal Dictionary<int, Bone> Bones = new Dictionary<int, Bone>();
            internal Dictionary<int, Skin> Skins = new Dictionary<int, Skin>();
        }

        private sealed class Bone
        {
            internal Transform Target;
            internal string Name;
            internal LocalTrs Value;
            internal readonly Dictionary<string, Change> Changes = new Dictionary<string, Change>();
        }

        private sealed class Change
        {
            internal int Actor, Id, First, Last, FirstSeq, LastSeq, Count;
            internal string Name, Scope;
            internal LocalTrs Before, After;
            internal TrsChannels Channels;
        }

        private sealed class Skin
        {
            internal SkinnedMeshRenderer Target;
            internal int MeshId, Vertices;
            internal string Name, Record;
            internal bool Ready;
        }

        internal DeepTrace(int target)
        {
            foreach (ChaControl cha in UnityEngine.Object.FindObjectsOfType<ChaControl>())
            {
                if (cha == null || !cha.gameObject.activeInHierarchy) continue;
                int id = cha.GetInstanceID();
                if (target != 0 && id != target) continue;
                if (_actors.Count >= 4) { _skipped++; continue; }
                _actors.Add(new Actor { Cha = cha, Id = id });
            }
        }

        internal void Start()
        {
            if (_active != null) throw new InvalidOperationException("Already tracing");
            _startFrame = _lastList = Time.frameCount;
            foreach (Actor actor in _actors) Refresh(actor);
            Tick();
            // Only managed, known producer boundaries. Never detour Transform / sharedMesh setters.
            Attach(typeof(RigDriver), "ApplyRegionsCore");
            foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                try
                {
                    Attach(asm.GetType("KKABMX.Core.BoneController"), "LateUpdate");
                    Attach(asm.GetType("HSPE.AMModules.BonesEditor"), "ApplyBoneManualCorrection");
                    Attach(asm.GetType("Timeline.Timeline"), "Interpolate");
                    Attach(asm.GetType("ThighPhysicsController.ThighFleshJiggle"), "WriteChainOutputs", "UpdateSpringPhysics");
                    Attach(asm.GetType("FleshSqueeze.Runtime.MeshHandle"), "Commit", "Swap");
                    Attach(asm.GetType("StudioFleshFit.BodyFitLease"), "AssignMesh", "AssignBindings", "AssignWeights");
                    Attach(asm.GetType("KK_Fleshy.BlendShapeTarget"), "EnsureBound", "ApplyWorldDisplacements");
                }
                catch (Exception e) { Failure("resolve", e); }
            }
            try { AttachMeshWriters(); }
            catch (Exception e) { Failure("mesh-writers", e); }
            _active = this;
        }

        private void Attach(Type type, params string[] names)
        {
            if (type == null) return;
            foreach (MethodInfo method in type.GetMethods(BindingFlags.Static | BindingFlags.Instance |
                BindingFlags.DeclaredOnly | BindingFlags.Public | BindingFlags.NonPublic))
            {
                if (Array.IndexOf(names, method.Name) < 0 || method.ContainsGenericParameters ||
                    method.IsAbstract || method.GetMethodBody() == null || _methods.ContainsKey(method)) continue;
                string name = type.Assembly.GetName().Name + "/" + type.FullName + "." + method.Name;
                _methods.Add(method, name);
                try
                {
                    _hooks.Patch(method, new HarmonyMethod(typeof(DeepTrace), "Before") { priority = Priority.Last },
                        new HarmonyMethod(typeof(DeepTrace), "After") { priority = Priority.First });
                    _events.AppendLine("TRACE_SCOPE method=" + name);
                }
                catch (Exception e) { Failure(name, e); }
            }
        }

        internal void Detach()
        {
            if (_active == this) _active = null;
            DetachMeshWriters();
            foreach (var entry in _methods)
            {
                try { _hooks.Unpatch(entry.Key, HarmonyPatchType.All, Owner); }
                catch (Exception e)
                {
                    KneeRigPlugin.Log.LogWarning("[Dump] Trace detach " + entry.Value + ": " + e.Message);
                    Failure(entry.Value, e);
                }
            }
            _methods.Clear();
        }

        private static void Before() { Observe(null); }
        private static void After(MethodBase __originalMethod) { Observe(__originalMethod); }
        private static void Observe(MethodBase method)
        {
            DeepTrace t = _active;
            if (t == null || t._sampling || Thread.CurrentThread.ManagedThreadId != t._thread) return;
            try
            {
                string scope;
                t.Sample(method != null && t._methods.TryGetValue(method, out scope) ? scope : "Unknown");
            }
            catch (Exception e) { t.Failure("sample", e); }
        }

        private void Failure(string section, Exception e)
        {
            if (++_errors <= 8) _events.AppendLine("TRACE_ERROR section=" + section + " error=" + e.GetType().Name);
        }

        private void Event(int actor, string line)
        {
            if (_eventCount >= MaxEvents) { _lost++; return; }
            _eventCount++;
            _events.Append("TRACE_EVENT seq=").Append(++_sequence).Append(" frame=").Append(Time.frameCount)
                .Append(" actor=").Append(actor).Append(' ').AppendLine(line);
        }

        private void Refresh(Actor a)
        {
            var bones = new Dictionary<int, Bone>();
            var skins = new Dictionary<int, Skin>();
            foreach (Transform t in a.Cha.GetComponentsInChildren<Transform>(true))
            {
                if (t == null || !DumpTool.TraceKey(t.name)) continue;
                int id = t.GetInstanceID();
                Bone bone;
                if (!a.Bones.TryGetValue(id, out bone) || bone.Target != t)
                    bone = new Bone { Name = t.name, Target = t, Value = LocalTrs.Read(t) };
                bones[id] = bone;
            }
            foreach (SkinnedMeshRenderer smr in a.Cha.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                if (smr == null || !smr.gameObject.activeInHierarchy || !smr.enabled) continue;
                int id = smr.GetInstanceID();
                Skin skin;
                if (!a.Skins.TryGetValue(id, out skin) || skin.Target != smr)
                    skin = new Skin { Target = smr, Name = smr.name.Replace('\n',' ').Replace('\r',' ') };
                skins[id] = skin;
            }
            foreach (var old in a.Skins)
                if (!skins.ContainsKey(old.Key))
                    Event(a.Id, "kind=RendererLeft scope=Unknown smrId=" + old.Key + " oldMesh=" + old.Value.MeshId);
            a.Skins = skins;
            a.Bones = bones;
        }

        internal void Tick()
        {
            bool refresh = Time.frameCount - _lastList >= 20;
            if (refresh) _lastList = Time.frameCount;
            for (int i = _actors.Count - 1; i >= 0; i--)
            {
                Actor a = _actors[i];
                if (a.Cha == null)
                {
                    Event(a.Id, "kind=CharacterRemoved");
                    _actors.RemoveAt(i);
                    continue;
                }
                if (refresh) Refresh(a);
                string gate = "L=" + RigDriver.BindingSnapshot(a.Cha, true) + " R=" + RigDriver.BindingSnapshot(a.Cha, false);
                if (gate != a.Gates) { Event(a.Id, "kind=Binding " + gate); a.Gates = gate; }
            }
            Sample("Unknown");
            if (!HasTargets) Stop = true;
        }

        private void Sample(string scope)
        {
            if (_sampling) return;
            _sampling = true;
            try
            {
                foreach (Actor a in _actors)
                {
                    if (a.Cha == null) continue;
                    foreach (var item in a.Skins)
                    {
                        Skin s = item.Value;
                        if (s.Target == null) continue;
                        Mesh m = s.Target.sharedMesh;
                        int id = m != null ? m.GetInstanceID() : 0;
                        int vertices = m != null ? m.vertexCount : 0;
                        HcSkin.MeshRecord rec;
                        string status = HcSkin.RecordStatus(s.Target, m, out rec);
                        bool change = s.MeshId != id || vertices != s.Vertices;
                        if (s.Ready && !change && s.Record == status) continue;
                        int helpers = 0;
                        foreach (Transform b in s.Target.bones)
                            if (b != null && b.name.StartsWith("KB_", StringComparison.Ordinal)) helpers++;
                        Event(a.Id, "kind=" + (!s.Ready ? "RendererSeen" : change ? "MeshChange" : "RecordChange")
                            + " scope=" + scope + " smrId=" + item.Key + " name=\"" + s.Name + "\" oldMesh=" + s.MeshId
                            + " mesh=" + id + " oldVerts=" + s.Vertices + " verts=" + vertices
                            + " oldRecord=" + (s.Record ?? "NA") + " record=" + status + " helpers=" + helpers
                            + (s.Ready && change ? WriteReference(Time.frameCount, item.Key, s.MeshId, id) : "")
                            + (status == "Absent" && helpers > 0 ? " alert=UntrackedHelper" : ""));
                        s.Ready = true; s.MeshId = id; s.Vertices = vertices; s.Record = status;
                    }

                    foreach (var item in a.Bones)
                    {
                        Bone bone = item.Value;
                        if (bone.Target == null) continue;
                        LocalTrs v = LocalTrs.Read(bone.Target);
                        TrsChannels diff = ShapeSlot.Differences(bone.Value, v);
                        if (diff == TrsChannels.None) continue;
                        Change c;
                        if (!bone.Changes.TryGetValue(scope, out c))
                        {
                            if (_groups.Count >= MaxGroups) { _lost++; bone.Value = v; continue; }
                            c = new Change { Actor = a.Id, Name = bone.Name, Id = item.Key,
                                Scope = scope, First = Time.frameCount, FirstSeq = _sequence + 1 };
                            bone.Changes.Add(scope, c);
                            _groups.Add(c);
                        }
                        c.Count++; c.Last = Time.frameCount; c.LastSeq = ++_sequence;
                        c.Channels |= diff; c.Before = bone.Value; c.After = v;
                        bone.Value = v;
                    }
                }
            }
            finally { _sampling = false; }
        }

        internal string Finish()
        {
            Detach();
            foreach (Actor a in _actors) if (a.Cha != null) Refresh(a);
            Tick();
            StringBuilder sb = new StringBuilder();
            sb.Append("TRACE_BEGIN startFrame=").Append(_startFrame).Append(" endFrame=").Append(Time.frameCount)
                .Append(" skippedActors=").Append(_skipped).Append(" errors=").Append(_errors)
                .Append(" dropped=").Append(_lost).AppendLine(" attribution=methodInterval values=lastPair");
            sb.Append(_events.ToString());
            AppendMeshWrites(sb);
            foreach (Change c in _groups)
            {
                sb.Append("BONE_DELTA actor=").Append(c.Actor).Append(" bone=").Append(c.Name).Append(" id=").Append(c.Id)
                    .Append(" scope=").Append(c.Scope).Append(" count=").Append(c.Count).Append(" firstFrame=").Append(c.First)
                    .Append(" lastFrame=").Append(c.Last).Append(" firstSeq=").Append(c.FirstSeq).Append(" lastSeq=").Append(c.LastSeq)
                    .Append(" channels=").Append((int)c.Channels).Append(" before=").Append(DumpTool.Values(c.Before))
                    .Append(" after=").Append(DumpTool.Values(c.After)).AppendLine();
            }
            // Keep the legacy CHAR_BEGIN / SMR_BEGIN blocks unique: the
            // geometry belongs to the click frame, the trailing state to stop.
            foreach (Actor a in _actors)
            {
                sb.Append("FINAL_ACTOR actor=").Append(a.Id).Append(' ').AppendLine(a.Gates);
                foreach (var pair in a.Bones)
                    sb.Append("FINAL_BONE id=").Append(pair.Key).Append(" bone=").Append(pair.Value.Name)
                        .Append(" local=").AppendLine(DumpTool.Values(pair.Value.Value));
                foreach (var pair in a.Skins)
                    sb.Append("FINAL_SKIN smrId=").Append(pair.Key).Append(" mesh=").Append(pair.Value.MeshId)
                        .Append(" verts=").Append(pair.Value.Vertices).Append(" record=").AppendLine(pair.Value.Record);
            }
            DumpHistory.Append(sb, _startFrame, this);
            sb.AppendLine("TRACE_END");
            return sb.ToString();
        }
    }
}
