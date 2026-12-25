using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;

namespace KK_KneeRig
{
    internal static class AbmxShapeAdapter
    {
        private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        private delegate Transform ReadTarget(object modifier);
        private delegate object ReadModifier(object modifier, ChaFileDefine.CoordinateType coordinate);
        private delegate Vector3 ReadVector(object data);
        private delegate float ReadFloat(object data);
        private delegate int ReadCount(object list);
        private delegate void SetBaseline(object modifier, Vector3 p, Quaternion r, Vector3 s, float length, Vector3 p2);
        private delegate void ReadBaseline(object modifier, out Vector3 p, out Quaternion r, out Vector3 s, out float length, out Vector3 p2);

        private static ReadTarget _target;
        private static ReadModifier _modifier;
        private static ReadVector _scale, _position, _rotation;
        private static ReadFloat _length;
        private static ReadCount _count;
        private static SetBaseline _setBaseline;
        private static ReadBaseline _readBaseline;
        private static ICollection<string> _noRotation;
        private static bool _legacy;
        private delegate int ReadMask(object modifier);
        private static ReadMask _mask;
        private static MethodInfo _setMask;
        internal static string InterfaceName { get { return _legacy ? "Apply/3" : _mask == null ? "Apply/2" : "Apply/2 + partial baseline"; } }
        private static int _activeDepth;

        private static MethodInfo _collectMethod, _applyMethod, _resetMethod;

        internal static void Install(Harmony harmony, Assembly assembly)
        {
            Bind(assembly);

            try
            {
                new PatchClassProcessor(harmony, typeof(CollectPatch)).Patch();
                new PatchClassProcessor(harmony, typeof(ApplyPatch)).Patch();
                new PatchClassProcessor(harmony, typeof(ResetPatch)).Patch();
                if (_setMask != null) new PatchClassProcessor(harmony, typeof(MaskPatch)).Patch();
            }
            catch
            {
                harmony.Unpatch(_collectMethod, HarmonyPatchType.All, harmony.Id);
                harmony.Unpatch(_applyMethod, HarmonyPatchType.All, harmony.Id);
                harmony.Unpatch(_resetMethod, HarmonyPatchType.All, harmony.Id);
                if (_setMask != null) harmony.Unpatch(_setMask, HarmonyPatchType.All, harmony.Id);
                throw;
            }
        }

        // Optional on older ABMX builds. A controller can temporarily reset
        // its modifiers while measuring the unmodified shape. Never publish
        // this intermediate scale over an established shoulder reference.
        private static FieldInfo _baselineKnown;
        private static MethodInfo _findModifier;

        // cf_s_arm01 is not a ShapeSlot. Only accept axes confirmed by the
        // persistent modifier, never additional effects or partial baselines.
        private static FieldInfo _hasArmBaseline;
        internal static TrsChannels ReadArmAxes(ShapeRoot root, Transform leaf,
            ref LocalTrs neutral, ref bool hasNeutral, out LocalTrs value)
        {
            value = neutral;
            if (_baselineKnown == null || _findModifier == null || _hasArmBaseline == null
                || root == null || root.Character == null) return TrsChannels.None;
            try
            {
                var controller = root.Character.GetComponentInParent(_baselineKnown.DeclaringType) as Behaviour;
                if (controller == null || !controller.isActiveAndEnabled
                    || !object.Equals(_baselineKnown.GetValue(controller), true)) return TrsChannels.None;
                object mod = _findModifier.Invoke(controller, new object[] { leaf.name });
                // Removing the last edit can remove the modifier entirely.
                // Only the last verified neutral axes are valid in that case.
                if (mod == null) return hasNeutral ? TrsChannels.All : TrsChannels.None;
                if (_target(mod) != leaf || !object.Equals(_hasArmBaseline.GetValue(mod), true))
                    return TrsChannels.None;
                object data = _modifier(mod, (ChaFileDefine.CoordinateType)root.Character.fileStatus.coordinateType);
                if (data == null) return TrsChannels.None;
                int mask = _mask == null ? 0 : _mask(mod);
                Vector3 p, s, p2; Quaternion r; float length;
                _readBaseline(mod, out p, out r, out s, out length, out p2);
                Vector3 scale = _scale(data), rot = _rotation(data);
                if (!LocalTrs.IsFinite(scale) || !LocalTrs.IsFinite(rot)) return TrsChannels.None;
                value = new LocalTrs(p * _length(data) + _position(data), r * Quaternion.Euler(rot), Vector3.Scale(s, scale));
                if (!value.Finite || (_legacy && _noRotation.Contains(leaf.name))) return TrsChannels.None;
                if (mask == 0) { neutral = new LocalTrs(p, r, s); hasNeutral = true; }
                return ((mask & 1) == 0 ? TrsChannels.Position : 0)
                    | ((mask & 2) == 0 ? TrsChannels.R : 0)
                    | ((mask & 4) == 0 ? TrsChannels.S : 0);
            }
            catch (Exception ex)
            {
                KneeRigPlugin.LogErrorOnce(ex);
                return TrsChannels.None;
            }
        }

        internal static bool CanSampleShoulderScale(ShapeRoot root, Transform leaf)
        {
            if (_baselineKnown == null || root == null || root.Character == null) return true;
            try
            {
                var controller = root.Character.GetComponentInParent(_baselineKnown.DeclaringType) as Behaviour;
                if (controller == null || !controller.isActiveAndEnabled) return true;
                if (!object.Equals(_baselineKnown.GetValue(controller), true)) return false;
                if (_mask == null || _findModifier == null) return true;
                object modifier = _findModifier.Invoke(controller, new object[] { leaf.name });
                return modifier == null || _target(modifier) != leaf || (_mask(modifier) & 4) == 0;
            }
            catch (Exception e)
            {
                KneeRigPlugin.LogErrorOnce(e);
                return false;
            }
        }

        private static void Bind(Assembly assembly)
        {
            Type modifier = assembly.GetType("KKABMX.Core.BoneModifier", false);
            Type data = assembly.GetType("KKABMX.Core.BoneModifierData", false);
            Type core = assembly.GetType("KKABMX.Core.KKABMX_Core", false);
            if (modifier == null || data == null || core == null)
                throw new MissingMemberException("KKABMX BoneModifier/BoneModifierData");

            Type controller = assembly.GetType("KKABMX.Core.BoneController", false);
            FieldInfo ready = controller == null ? null : controller.GetField("_baselineKnown", Instance);
            _baselineKnown = ready != null && ready.FieldType == typeof(bool?) ? ready : null;
            _hasArmBaseline = modifier.GetField("_hasBaseline", Instance);
            _findModifier = controller == null ? null : controller.GetMethod("GetModifier", Instance, null, new Type[] { typeof(string) }, null);
            Type coordinate = typeof(ChaFileDefine.CoordinateType);
            Type list = typeof(IList<>).MakeGenericType(data);
            Type collection = typeof(ICollection<>).MakeGenericType(data);
            _collectMethod = RequireMethod(modifier, "CollectBaseline", Type.EmptyTypes);
            _applyMethod = modifier.GetMethod("Apply", Instance, null, new Type[] { coordinate, list }, null);
            _legacy = _applyMethod == null;
            if (_legacy) _applyMethod = RequireMethod(modifier, "Apply", new Type[] { coordinate, list, typeof(bool) });
            if (_applyMethod.ReturnType != typeof(void)) throw new MissingMethodException(modifier.FullName, "Apply");
            _resetMethod = RequireMethod(modifier, "Reset", Type.EmptyTypes);
            _target = (ReadTarget)BindCall(modifier, Getter(modifier, "BoneTransform"), typeof(ReadTarget), typeof(Transform));
            _modifier = (ReadModifier)BindCall(modifier, RequireMethod(modifier, "GetModifier", new Type[] { coordinate }),
                typeof(ReadModifier), typeof(object), coordinate);
            _scale = (ReadVector)BindField(data, "ScaleModifier", typeof(ReadVector), typeof(Vector3));
            _position = (ReadVector)BindField(data, "PositionModifier", typeof(ReadVector), typeof(Vector3));
            _rotation = (ReadVector)BindField(data, "RotationModifier", typeof(ReadVector), typeof(Vector3));
            _length = (ReadFloat)BindField(data, "LengthModifier", typeof(ReadFloat), typeof(float));
            _count = (ReadCount)BindCall(collection, Getter(collection, "Count"), typeof(ReadCount), typeof(int));
            _setBaseline = BindSetBaseline(modifier);
            _readBaseline = BindReadBaseline(modifier);
            _noRotation = null;
            _mask = null;
            _setMask = null;
            if (!_legacy)
            {
                FieldInfo field = modifier.GetField("_collectPartialBaselineMask", Instance);
                if (field == null && modifier.GetMethod("CollectPartialBaseline", Instance) == null) return;
                if (field == null || !field.FieldType.IsEnum || Enum.GetUnderlyingType(field.FieldType) != typeof(int)
                    || (int)Enum.Parse(field.FieldType, "Position") != 1
                    || (int)Enum.Parse(field.FieldType, "Rotation") != 2
                    || (int)Enum.Parse(field.FieldType, "Scale") != 4)
                    throw new MissingFieldException(modifier.FullName, "_collectPartialBaselineMask");
                _setMask = RequireMethod(modifier, "SetCollectPartialBaseline", new Type[] { field.FieldType });
                _mask = (ReadMask)BindField(modifier, field.Name, typeof(ReadMask), typeof(int));
                return;
            }
            FieldInfo noRotation = core.GetField("NoRotationBones", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            _noRotation = noRotation != null ? noRotation.GetValue(null) as ICollection<string> : null;
            if (_noRotation == null) throw new MissingMemberException(core.FullName, "NoRotationBones");
        }

        private static MethodInfo RequireMethod(Type type, string name, Type[] args)
        {
            MethodInfo method = type.GetMethod(name, Instance, null, args, null);
            if (method == null) throw new MissingMethodException(type.FullName, name);
            return method;
        }

        private static MethodInfo Getter(Type type, string name)
        {
            return RequireMethod(type, "get_" + name, Type.EmptyTypes);
        }

        private static Delegate BindCall(Type instance, MethodInfo method, Type signature, Type result, params Type[] args)
        {
            Type[] inputs = new Type[args.Length + 1];
            inputs[0] = typeof(object);
            Array.Copy(args, 0, inputs, 1, args.Length);
            DynamicMethod bound = new DynamicMethod("KneeRig_" + method.Name, result, inputs, typeof(AbmxShapeAdapter), true);
            ILGenerator il = bound.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Castclass, instance);
            for (int i = 0; i < args.Length; i++) il.Emit(OpCodes.Ldarg, (short)(i + 1));
            il.Emit(OpCodes.Callvirt, method);
            il.Emit(OpCodes.Ret);
            return bound.CreateDelegate(signature);
        }

        private static Delegate BindField(Type owner, string name, Type signature, Type result)
        {
            FieldInfo field = owner.GetField(name, Instance);
            if (field == null || (field.FieldType != result && !(field.FieldType.IsEnum
                && Enum.GetUnderlyingType(field.FieldType) == result))) throw new MissingFieldException(owner.FullName, name);
            DynamicMethod bound = new DynamicMethod("KneeRig_Read_" + name, result,
                new Type[] { typeof(object) }, typeof(AbmxShapeAdapter), true);
            ILGenerator il = bound.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Castclass, owner);
            il.Emit(OpCodes.Ldfld, field);
            il.Emit(OpCodes.Ret);
            return bound.CreateDelegate(signature);
        }

        private static SetBaseline BindSetBaseline(Type modifier)
        {
            DynamicMethod bound = new DynamicMethod("KneeRig_SetAbmxBaseline", typeof(void),
                new Type[] { typeof(object), typeof(Vector3), typeof(Quaternion), typeof(Vector3), typeof(float), typeof(Vector3) },
                typeof(AbmxShapeAdapter), true);
            ILGenerator il = bound.GetILGenerator();
            EmitStore(il, modifier, "_posBaseline", typeof(Vector3), 1);
            EmitStore(il, modifier, "_rotBaseline", typeof(Quaternion), 2);
            EmitStore(il, modifier, "_sclBaseline", typeof(Vector3), 3);
            if (_legacy)
            {
                EmitStore(il, modifier, "_lenBaseline", typeof(float), 4);
                EmitStore(il, modifier, "_positionBaseline", typeof(Vector3), 5);
            }
            il.Emit(OpCodes.Ret);
            return (SetBaseline)bound.CreateDelegate(typeof(SetBaseline));
        }

        private static ReadBaseline BindReadBaseline(Type modifier)
        {
            DynamicMethod bound = new DynamicMethod("KneeRig_ReadAbmxBaseline", typeof(void),
                new Type[] { typeof(object), typeof(Vector3).MakeByRefType(), typeof(Quaternion).MakeByRefType(),
                    typeof(Vector3).MakeByRefType(), typeof(float).MakeByRefType(), typeof(Vector3).MakeByRefType() },
                typeof(AbmxShapeAdapter), true);
            ILGenerator il = bound.GetILGenerator();
            EmitLoadToOut(il, modifier, "_posBaseline", typeof(Vector3), 1, OpCodes.Stobj);
            EmitLoadToOut(il, modifier, "_rotBaseline", typeof(Quaternion), 2, OpCodes.Stobj);
            EmitLoadToOut(il, modifier, "_sclBaseline", typeof(Vector3), 3, OpCodes.Stobj);
            if (_legacy)
            {
                EmitLoadToOut(il, modifier, "_lenBaseline", typeof(float), 4, OpCodes.Stind_R4);
                EmitLoadToOut(il, modifier, "_positionBaseline", typeof(Vector3), 5, OpCodes.Stobj);
            }
            else
            {
                il.Emit(OpCodes.Ldarg, (short)4);
                il.Emit(OpCodes.Initobj, typeof(float));
                il.Emit(OpCodes.Ldarg, (short)5);
                il.Emit(OpCodes.Initobj, typeof(Vector3));
            }
            il.Emit(OpCodes.Ret);
            return (ReadBaseline)bound.CreateDelegate(typeof(ReadBaseline));
        }

        private static void EmitStore(ILGenerator il, Type owner, string name, Type expectedType, short arg)
        {
            FieldInfo field = owner.GetField(name, Instance);
            if (field == null || field.IsStatic || field.IsInitOnly || field.FieldType != expectedType)
                throw new MissingFieldException(owner.FullName, name);
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Castclass, owner);
            il.Emit(OpCodes.Ldarg, arg);
            il.Emit(OpCodes.Stfld, field);
        }

        private static void EmitLoadToOut(ILGenerator il, Type owner, string name, Type expectedType, short outArg, OpCode storeOp)
        {
            FieldInfo field = owner.GetField(name, Instance);
            if (field == null || field.IsStatic || field.FieldType != expectedType)
                throw new MissingFieldException(owner.FullName, name);
            il.Emit(OpCodes.Ldarg, outArg);
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Castclass, owner);
            il.Emit(OpCodes.Ldfld, field);
            if (storeOp == OpCodes.Stobj) il.Emit(storeOp, expectedType);
            else il.Emit(storeOp);
        }

        // Only allocated for 5.4 modifiers that opt in to per-frame sampling.
        // The clean animation input, ABMX result and mounted rig output differ.
        // Never multiply the last two by another frame's modifier.
        internal sealed class FrameInput
        {
            internal ShapeBone Bone;
            internal TrsChannels Channels;
            internal LocalTrs Input, Last;
            internal bool HasLast;
            internal int Frame;

            internal void Observe(LocalTrs live)
            {
                if (!live.Finite) return;
                if (!HasLast) Input = live;
                else
                {
                    if (live.P.x != Last.P.x) Input.P.x = live.P.x;
                    if (live.P.y != Last.P.y) Input.P.y = live.P.y;
                    if (live.P.z != Last.P.z) Input.P.z = live.P.z;
                    if (live.S.x != Last.S.x) Input.S.x = live.S.x;
                    if (live.S.y != Last.S.y) Input.S.y = live.S.y;
                    if (live.S.z != Last.S.z) Input.S.z = live.S.z;
                    if (ShapeSlot.RotationChanged(live.R, Last.R)) Input.R = live.R;
                }
            }

            internal void Remember(Transform target)
            {
                if (target == null) return;
                Last = LocalTrs.Read(target);
                HasLast = true;
            }
        }

        private static FrameInput Configure(ShapeBinding binding, int mask, bool seed)
        {
            ShapeRoot root = binding.Root;
            int i = (int)binding.Bone;
            FrameInput frame = root.Slots[i].Animation;
            if (mask == 0)
            {
                if (frame != null)
                {
                    root.Animated.Remove(frame);
                    root.Slots[i].Animation = null;
                }
                return null;
            }
            if (frame == null)
            {
                frame = new FrameInput { Bone = binding.Bone, Input = root.Slots[i].Shape };
                if (seed) frame.Remember(root.Slots[i].Target);
                root.Slots[i].Animation = frame;
                if (root.Animated == null) root.Animated = new List<FrameInput>();
                root.Animated.Add(frame);
            }
            frame.Channels = ((mask & 1) != 0 ? TrsChannels.Position : 0)
                | ((mask & 2) != 0 ? TrsChannels.R : 0) | ((mask & 4) != 0 ? TrsChannels.S : 0);
            frame.Frame = Time.frameCount;
            return frame;
        }

        [HarmonyPatch]
        private static class MaskPatch
        {
            private static MethodBase TargetMethod() { return _setMask; }
            private static void Postfix(object __instance)
            {
                ShapeBinding binding;
                if (ShapeRegistry.TryGet(_target(__instance), out binding))
                    Configure(binding, _mask(__instance), RigDriver.DrivesShapeBinding(binding));
            }
        }

        private struct Boundary
        {
            internal object Instance;
            internal ShapeBinding Binding;
            internal Transform Target;
            internal TorsoAdjustment ResumeTorso;
            internal FrameInput Animation;
            internal LocalTrs Scene, Shape, Persistent;
            internal TrsChannels Owned, Previous, PersistentChannels, Publish;
            internal LocalTrs NewScene;
            internal Vector3 SavedPos, SavedScl, SavedPos2;
            internal Quaternion SavedRot;
            internal float SavedLen;
            internal LocalTrs PendingPersistent, PendingEffective;
            internal TrsChannels PendingChannels;
            internal int InputRevision, ReloadGeneration;
            internal bool IsOwned, Dynamic, Succeeded, SavedBaseline, Collecting, PendingPublish, PendingDynamic, EnteredDepth;
        }

        private static void Begin(object instance, bool collecting, ref Boundary state, bool applying = false)
        {
            if (_activeDepth > 0) return;
            Transform target = _target(instance);
            ShapeBinding binding;
            if (!ShapeRegistry.TryGet(target, out binding)) return;
            ShapeSlot slot = binding.Root.Slots[(int)binding.Bone];
            bool owned = RigDriver.OwnsShapeBinding(binding);
            if (collecting && !owned) return;
            Transform parent = target.parent;
            if (parent != slot.OriginalParent && !RigDriver.IsOwnedMount(binding, parent)) return;
            FrameInput animation = null;
            if (applying && _mask != null)
            {
                int mask = _mask(instance);
                if (mask != 0 || slot.Animation != null) animation = Configure(binding, mask, false);
                if (!owned && animation != null && !RigDriver.DrivesShapeBinding(binding))
                {
                    animation.HasLast = false;
                    animation = null;
                }
            }

            // Let ABMX use its real baseline and native length/position order
            // on the torso. Hide only our own pose during a collection or edit.
            TorsoAdjustment torso = binding.Root.TorsoFor(binding.Bone);
            if (torso != null)
            {
                if (!owned) return;
                if (torso.Applied && torso.Frame == Time.frameCount)
                {
                    state.ResumeTorso = torso;
                    state.Binding = binding;
                    state.ReloadGeneration = binding.Root.ReloadGeneration;
                }
                if (animation != null)
                {
                    animation.Observe(LocalTrs.Read(target));
                    state.Animation = animation;
                    state.Binding = binding;
                }
                torso.Remove(target);
                if (animation != null)
                    ShapeSlot.Merge(LocalTrs.Read(target), animation.Input, animation.Channels).Write(target);
                return;
            }

            _activeDepth++;
            state.EnteredDepth = true;
            state.Instance = instance;
            state.Binding = binding;
            state.Shape = slot.Shape;
            state.InputRevision = slot.ShapeInputRevision;
            state.ReloadGeneration = binding.Root.ReloadGeneration;
            state.Animation = animation;
            if (!owned)
            {
                // Keep persistent edits available for later takeover without touching
                // native locals or ABMX's own baseline while the region is inactive.
                state.Target = target;
                if (animation != null)
                {
                    state.Scene = LocalTrs.Read(target);
                    animation.Observe(state.Scene);
                    ShapeSlot.Merge(state.Scene, animation.Input, animation.Channels).Write(target);
                }
                return;
            }
            state.Scene = LocalTrs.Read(target);
            state.Previous = slot.AbmxChannels;
            if (slot.HasDynamic) state.Previous |= ShapeSlot.Differences(slot.Shape, slot.Dynamic);
            state.Owned = binding.Bone == ShapeBone.Waist2 ? TrsChannels.R : TrsChannels.All;
            state.IsOwned = true;
            state.Target = target;
            _readBaseline(instance, out state.SavedPos, out state.SavedRot, out state.SavedScl, out state.SavedLen, out state.SavedPos2);
            state.SavedBaseline = true;
            // These ABMX methods only access local TRS. Feed the original-parent
            // coordinates without reparenting a mounted bone or dispatching hierarchy events.
            LocalTrs input = state.Shape;
            if (animation != null)
            {
                animation.Observe(state.Scene);
                input = ShapeSlot.Merge(input, animation.Input, animation.Channels);
            }
            input.Write(target);
            state.Collecting = collecting;
            // CollectBaseline owns the baseline, including its length initialization.
            // Apply and Reset only borrow the original-parent frame for this call.
            if (!collecting)
                _setBaseline(instance, input.P, input.R, input.S, input.P.magnitude, input.P);
        }

        private static bool CanPublish(Boundary state)
        {
            return state.Target != null && ShapeRegistry.IsCurrent(state.Binding.Root)
                && state.ReloadGeneration == state.Binding.Root.ReloadGeneration
                && state.InputRevision == state.Binding.Root.Slots[(int)state.Binding.Bone].ShapeInputRevision;
        }

        private static void Finish(Boundary state, Exception error)
        {
            bool keepCollection = false, keepSample = false;
            try
            {
                if (state.ResumeTorso != null)
                {
                    ShapeRoot root = state.Binding.Root;
                    ShapeSlot slot = root.Slots[(int)state.Binding.Bone];
                    if (!state.ResumeTorso.Applied && root.ReloadGeneration == state.ReloadGeneration
                        && ShapeRegistry.IsCurrent(root) && RigDriver.OwnsShapeBinding(state.Binding)
                        && slot.Target != null && slot.Target.parent == slot.OriginalParent)
                        state.ResumeTorso.Apply(slot.Target, state.ResumeTorso.Delta);
                    return;
                }
                if (state.Target == null) return;
                bool ok = error == null && CanPublish(state);
                keepSample = ok && state.Succeeded && state.Animation != null;
                keepCollection = ok && state.Collecting;
                if (ok && state.PendingPublish)
                {
                    ShapeRoot root = state.Binding.Root;
                    int i = (int)state.Binding.Bone;
                    int before = root.Slots[i].ShapeRevision;
                    root.Slots[i].PublishAbmx(state.PendingPersistent, state.PendingChannels,
                        state.PendingEffective, state.PendingDynamic);
                    if (state.Binding.Bone >= ShapeBone.Thigh1L)
                    {
                        root.Slots[i].HelperChannels |= state.PendingChannels;
                        if (state.Animation != null) root.Slots[i].HelperChannels |= state.Animation.Channels;
                        if (ShapeRoot.IsLegHelper(state.Binding.Bone) && before != root.Slots[i].ShapeRevision)
                            root.LegRevision++;
                    }
                }
                if (!state.IsOwned)
                {
                    if (state.Animation != null && !ok) state.Scene.Write(state.Target);
                    return;
                }
                if (ok && state.Succeeded)
                {
                    ShapeSlot.Merge(state.Scene, state.NewScene, state.Publish & ~state.Owned).Write(state.Target);
                }
                else
                {
                    state.Scene.Write(state.Target);
                }
            }
            finally
            {
                if (state.EnteredDepth && _activeDepth > 0) _activeDepth--;
                if (state.Animation != null)
                    state.Animation.Remember(state.Binding.Root.Slots[(int)state.Binding.Bone].Target);
                if (!keepCollection && state.SavedBaseline && state.Instance != null)
                {
                    LocalTrs saved = new LocalTrs(state.SavedPos, state.SavedRot, state.SavedScl);
                    if (keepSample)
                        saved = ShapeSlot.Merge(saved, state.Animation.Input, state.Animation.Channels);
                    _setBaseline(state.Instance, saved.P, saved.R, saved.S, state.SavedLen, state.SavedPos2);
                }
            }
        }

        private static void ReadPersistent(object instance, ChaFileDefine.CoordinateType coordinate, ref Boundary state)
        {
            LocalTrs shape = state.Shape;
            state.Persistent = shape;
            object data = _modifier(instance, coordinate);
            if (data == null) return;
            Vector3 scale = _scale(data);
            Vector3 pos = _position(data);
            Vector3 rot = _rotation(data);
            float length = _length(data);
            if (!LocalTrs.IsFinite(scale) || !LocalTrs.IsFinite(pos) || !LocalTrs.IsFinite(rot) || !LocalTrs.IsFinite(length)) return;

            if (scale.x != 1f || scale.y != 1f || scale.z != 1f)
            {
                state.Persistent.S = Vector3.Scale(shape.S, scale);
                state.PersistentChannels |= TrsChannels.S;
            }
            if ((rot.x != 0f || rot.y != 0f || rot.z != 0f)
                && (!_legacy || !_noRotation.Contains(ShapeRegistry.NameOf(state.Binding.Bone))))
            {
                Quaternion q = shape.R * Quaternion.Euler(rot);
                state.Persistent.R = HcMath.QuatNorm(q.x, q.y, q.z, q.w);
                state.PersistentChannels |= TrsChannels.R;
            }
            bool lengthEnabled = length != 1f && shape.P != Vector3.zero;
            if (lengthEnabled || pos.x != 0f || pos.y != 0f || pos.z != 0f)
            {
                if (!_legacy) state.Persistent.P = shape.P * length + pos;
                else
                {
                    float baselineLength = shape.P.magnitude;
                    state.Persistent.P = (lengthEnabled ? (shape.P / baselineLength) * baselineLength * length : shape.P) + pos;
                }
                state.PersistentChannels |= TrsChannels.Position;
            }
            if (!state.Persistent.Finite)
            {
                state.Persistent = shape;
                state.PersistentChannels = TrsChannels.None;
            }
        }

        [HarmonyPatch]
        private static class CollectPatch
        {
            private static MethodBase TargetMethod() { return _collectMethod; }

            [HarmonyPriority(Priority.Last)]
            private static void Prefix(object __instance, out Boundary __state)
            {
                __state = default(Boundary);
                Begin(__instance, true, ref __state);
            }

            private static Exception Finalizer(Boundary __state, Exception __exception)
            {
                Finish(__state, __exception);
                return __exception;
            }
        }

        [HarmonyPatch]
        private static class ApplyPatch
        {
            private static MethodBase TargetMethod() { return _applyMethod; }

            [HarmonyPriority(Priority.Last)]
            private static void Prefix(object __instance, ChaFileDefine.CoordinateType __0, object __1, out Boundary __state)
            {
                __state = default(Boundary);
                Begin(__instance, false, ref __state, true);
                if (__state.Target == null) return;
                __state.Dynamic = __state.Animation != null || (__state.IsOwned && __1 != null && _count(__1) != 0);
                ReadPersistent(__instance, __0, ref __state);
            }

            private static void Postfix(ref Boundary __state, bool __runOriginal)
            {
                if (!__runOriginal || !CanPublish(__state)) return;
                if (!__state.IsOwned && __state.Animation == null)
                {
                    __state.PendingPersistent = __state.Persistent;
                    __state.PendingChannels = __state.PersistentChannels;
                    __state.PendingEffective = __state.Persistent;
                    __state.PendingDynamic = false;
                    __state.PendingPublish = true;
                    return;
                }
                LocalTrs output = LocalTrs.Read(__state.Target);
                bool valid = output.Finite;
                if (!valid) output = __state.Shape;
                TrsChannels channels = valid || __state.Dynamic ? __state.PersistentChannels : TrsChannels.None;
                LocalTrs persistent = __state.Dynamic ? __state.Persistent : ShapeSlot.Merge(__state.Shape, output, channels);
                if (!valid) output = persistent;
                // Without extra effects the native Apply result is authoritative. The
                // persistent-only calculation keeps transient effects out of bind revisions.
                TrsChannels written = __state.Dynamic
                    ? ShapeSlot.Differences(__state.Shape, output) | channels : channels;
                if (__state.Animation != null) written |= __state.Animation.Channels;
                LocalTrs effective = ShapeSlot.Merge(__state.Shape, output, written);
                bool hasDynamic = __state.Dynamic && !ShapeSlot.Same(effective, persistent);
                __state.PendingPersistent = persistent;
                __state.PendingChannels = channels;
                __state.PendingEffective = effective;
                __state.PendingDynamic = hasDynamic;
                __state.PendingPublish = true;
                __state.NewScene = effective;
                __state.Publish = written | __state.Previous;
                __state.Succeeded = true;
            }

            private static Exception Finalizer(Boundary __state, Exception __exception)
            {
                Finish(__state, __exception);
                return __exception;
            }
        }

        [HarmonyPatch]
        private static class ResetPatch
        {
            private static MethodBase TargetMethod() { return _resetMethod; }

            [HarmonyPriority(Priority.Last)]
            private static void Prefix(object __instance, out Boundary __state)
            {
                __state = default(Boundary);
                Begin(__instance, false, ref __state);
            }

            private static void Postfix(ref Boundary __state, bool __runOriginal)
            {
                if (!__runOriginal || !CanPublish(__state)) return;
                __state.PendingPersistent = __state.Shape;
                __state.PendingChannels = TrsChannels.None;
                __state.PendingEffective = __state.Shape;
                __state.PendingDynamic = false;
                __state.PendingPublish = true;
                __state.NewScene = __state.Shape;
                __state.Publish = __state.Previous;
                __state.Succeeded = true;
            }

            private static Exception Finalizer(Boundary __state, Exception __exception)
            {
                Finish(__state, __exception);
                return __exception;
            }
        }
    }
}
