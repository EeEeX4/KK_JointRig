using System;
using System.Collections;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;

namespace KK_KneeRig
{
    // Read only explicitly keyed KKPE channels. ExpressionBone may have replaced
    // the live transform already, so sampling it here loses both edits and resets.
    internal sealed class KkpeShapeAdapter
    {
        private const BindingFlags Fields = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        private delegate bool ReadValue<T>(object entry, out T value);
        private delegate IDictionary ReadTable(object editor);
        private static Type _controller;
        private static FieldInfo _editor;
        private static ReadTable _table;
        private static ReadValue<Vector3> _position, _scale;
        private static ReadValue<Quaternion> _rotation;

        private Behaviour _owner;
        private object _instance;
        private int _retry;
        private bool _hadEdits;

        internal static void Bind(Assembly assembly, Harmony harmony)
        {
            if (!KneeReference.InStudio) return;
            try
            {
                Type controller = assembly.GetType("HSPE.CharaPoseController", true);
                FieldInfo editor = assembly.GetType("HSPE.PoseController", true).GetField("_bonesEditor", Fields);
                FieldInfo dirty = editor.FieldType.GetField("_dirtyBones", Fields);
                if (!typeof(IDictionary).IsAssignableFrom(dirty.FieldType)) throw new MissingFieldException("_dirtyBones");
                Type entry = dirty.FieldType.GetGenericArguments()[1];
                _position = BindValue<Vector3>(entry, "position");
                _rotation = BindValue<Quaternion>(entry, "rotation");
                _scale = BindValue<Vector3>(entry, "scale");
                DynamicMethod read = new DynamicMethod("KneeRig_KkpeTable", typeof(IDictionary),
                    new Type[] { typeof(object) }, typeof(KkpeShapeAdapter), true);
                ILGenerator il = read.GetILGenerator();
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Castclass, editor.FieldType);
                il.Emit(OpCodes.Ldfld, dirty);
                il.Emit(OpCodes.Ret);
                _table = (ReadTable)read.CreateDelegate(typeof(ReadTable));
                _editor = editor;
                _controller = controller;
                InstallTorsoAccess(editor.FieldType, harmony);
            }
            catch (Exception ex) { KneeRigPlugin.Log.LogWarning("KKPE bone overrides unavailable: " + ex.Message); }
        }

        // KKPE saves the current local transform as the value to restore on
        // the first edit. Expose the underlying input during that read only.
        // Never rewrite the editor's stored values, arguments or reset data.
        private static void InstallTorsoAccess(Type editor, Harmony harmony)
        {
            try
            {
                var methods = new System.Collections.Generic.List<MethodBase>();
                foreach (string name in new string[] { "Position", "Rotation", "Scale" })
                {
                    Type value = name == "Rotation" ? typeof(Quaternion) : typeof(Vector3);
                    MethodInfo set = editor.GetMethod("SetBone" + name, Fields, null,
                        new Type[] { typeof(Transform), value }, null);
                    MethodInfo get = editor.GetMethod("GetBone" + name, Fields, null,
                        new Type[] { typeof(Transform) }, null);
                    if (set != null && set.ReturnType == typeof(void)) methods.Add(set);
                    if (get != null && get.ReturnType == value) methods.Add(get);
                }
                if (methods.Count == 0) throw new MissingMethodException("KKPE Transform accessors");
                TorsoAccessPatch.Methods = methods.ToArray();
                new PatchClassProcessor(harmony, typeof(TorsoAccessPatch)).Patch();
                KneeRigPlugin.Log.LogInfo("KKPE torso baseline isolation enabled, methods=" + methods.Count);
            }
            catch (Exception ex) { KneeRigPlugin.Log.LogWarning("KKPE torso isolation unavailable: " + ex.Message); }
        }

        [HarmonyPatch]
        private static class TorsoAccessPatch
        {
            internal static MethodBase[] Methods;
            private static System.Collections.Generic.IEnumerable<MethodBase> TargetMethods() { return Methods; }

            [HarmonyPriority(Priority.Last)]
            private static void Prefix(Transform __0, out RigDriver.TorsoPass __state)
            {
                __state = default(RigDriver.TorsoPass);
                ShapeBinding binding;
                if (ShapeRegistry.TryGet(__0, out binding)) __state.Begin(binding);
            }

            private static Exception Finalizer(RigDriver.TorsoPass __state, Exception __exception)
            {
                __state.Finish(false);
                return __exception;
            }
        }

        private static ReadValue<T> BindValue<T>(Type entry, string name)
        {
            FieldInfo member = entry.GetField(name, Fields);
            Type type = member.FieldType;
            MethodInfo has = type.GetMethod("get_hasValue", Fields);
            MethodInfo get = type.GetMethod("get_value", Fields);
            if (!type.IsValueType || has == null || has.ReturnType != typeof(bool) ||
                get == null || get.ReturnType != typeof(T)) throw new MissingFieldException(name);
            DynamicMethod method = new DynamicMethod("KneeRig_Kkpe_" + name, typeof(bool),
                new Type[] { typeof(object), typeof(T).MakeByRefType() }, typeof(KkpeShapeAdapter), true);
            ILGenerator il = method.GetILGenerator();
            Label present = il.DefineLabel();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Castclass, entry);
            il.Emit(OpCodes.Ldflda, member);
            il.Emit(OpCodes.Call, has);
            il.Emit(OpCodes.Brtrue_S, present);
            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Ret);
            il.MarkLabel(present);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Castclass, entry);
            il.Emit(OpCodes.Ldflda, member);
            il.Emit(OpCodes.Call, get);
            il.Emit(OpCodes.Stobj, typeof(T));
            il.Emit(OpCodes.Ldc_I4_1);
            il.Emit(OpCodes.Ret);
            return (ReadValue<T>)method.CreateDelegate(typeof(ReadValue<T>));
        }

        private IDictionary Table(ChaControl cha)
        {
            if (_owner == null)
            {
                _instance = null;
                if (Time.frameCount < _retry || cha == null) return null;
                _retry = Time.frameCount + 30;
                _owner = cha.GetComponentInParent(_controller) as Behaviour;
            }
            if (_owner == null || !_owner.isActiveAndEnabled) return null;
            if (_instance == null) _instance = _editor.GetValue(_owner);
            return _instance == null ? null : _table(_instance);
        }

        // Refresh resolves the editor before rig evaluation. An unavailable editor
        // cannot confirm a reset, so retain the previous mask until it returns.
        internal TrsChannels ArmChannels(Transform leaf, TrsChannels previous)
        {
            if (_instance == null || _owner == null || !_owner.isActiveAndEnabled || leaf == null)
                return previous;
            try
            {
                IDictionary table = _table(_instance);
                if (table == null) return previous;
                object entry = table[leaf.gameObject];
                if (entry == null) return TrsChannels.None;
                LocalTrs edits;
                return ReadChannels(entry, out edits);
            }
            catch (Exception ex)
            {
                KneeRigPlugin.LogErrorOnce(ex);
                return previous;
            }
        }

        private static TrsChannels ReadChannels(object entry, out LocalTrs edits)
        {
            edits = default(LocalTrs);
            TrsChannels mask = TrsChannels.None;
            if (_position(entry, out edits.P)) mask |= TrsChannels.Position;
            if (_rotation(entry, out edits.R)) mask |= TrsChannels.R;
            if (_scale(entry, out edits.S)) mask |= TrsChannels.S;
            return mask;
        }

        internal void Refresh(ShapeRoot root)
        {
            if (_controller == null || root == null) return;
            try
            {
                IDictionary table = Table(root.Character);
                bool has = table != null && table.Count != 0;
                if (!has && !_hadEdits) return;
                _hadEdits = has;
                for (int i = 0; i < root.Slots.Length; i++)
                {
                    if (i >= (int)ShapeBone.Spine2 && i <= (int)ShapeBone.Waist1) continue;
                    Transform target = root.Slots[i].Target;
                    object entry = has && target != null ? table[target.gameObject] : null;
                    TrsChannels mask = TrsChannels.None;
                    LocalTrs edits = default(LocalTrs);
                    if (entry != null)
                    {
                        mask = ReadChannels(entry, out edits);
                        if (!edits.Finite) mask = TrsChannels.None;
                    }
                    if (root.Slots[i].SetEditor(edits, mask) && ShapeRoot.IsLegHelper((ShapeBone)i))
                        root.LegRevision++;
                }
            }
            catch (Exception ex)
            {
                for (int i = 0; i < root.Slots.Length; i++)
                    if (root.Slots[i].SetEditor(default(LocalTrs), TrsChannels.None) && ShapeRoot.IsLegHelper((ShapeBone)i))
                        root.LegRevision++;
                _owner = null;
                _instance = null;
                _retry = Time.frameCount + 120;
                KneeRigPlugin.LogErrorOnce(ex);
            }
        }
    }
}
