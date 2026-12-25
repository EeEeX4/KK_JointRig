using System;
using System.Collections;
using System.Reflection;
using UnityEngine;

namespace KK_KneeRig
{
    // Soma 2.3.0.21 records both chain and spring output on FleshBone.Layer.
    // Only cache metadata, never a solver, a character or a layer snapshot.
    internal static class SomaArmPose
    {
        private static Type _controller, _solver;
        private static FieldInfo _flesh, _owner, _part, _settings, _enabled, _layer;
        private static MethodInfo _findBone, _inputPosition, _inputRotation;
        private static object _arm;
        private static bool _warned;
        private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        internal static void Initialize(Type solver)
        {
            _controller = _solver = null;
            if (solver == null) return;
            try
            {
                Type controller = solver.Assembly.GetType("ThighPhysicsController.ThighController", true);
                _flesh = Field(controller, "_flesh");
                _owner = Field(solver, "ChaControlRef");
                _part = Field(solver, "_partId");
                _arm = Enum.Parse(_part.FieldType, "Arm");
                _settings = Field(solver, "ParamsRef");
                _enabled = Field(_settings.FieldType, "Enabled");
                _findBone = Method(solver, "FindEditorBone", typeof(Transform));
                _layer = Field(_findBone.ReturnType, "Layer");
                _inputPosition = Method(_layer.FieldType, "InputPosition", typeof(Transform), typeof(Vector3));
                _inputRotation = Method(_layer.FieldType, "InputRotation", typeof(Transform), typeof(Quaternion));
                if (_inputPosition.ReturnType != typeof(Vector3) || _inputRotation.ReturnType != typeof(Quaternion)
                    || _enabled.FieldType != typeof(bool))
                    throw new NotSupportedException("Unexpected Soma arm layer signature");
                _solver = solver;
                _controller = controller;
            }
            catch (Exception e) { WarnOnce(e); }
        }

        private static void WarnOnce(Exception e)
        {
            if (_warned) return;
            _warned = true;
            KneeRigPlugin.Log.LogWarning("Soma arm rest unavailable, using live pose: " + e.Message);
        }

        private static FieldInfo Field(Type type, string name)
        {
            FieldInfo field = type.GetField(name, Flags);
            if (field == null) throw new MissingFieldException(type.FullName, name);
            return field;
        }

        private static MethodInfo Method(Type type, string name, params Type[] args)
        {
            MethodInfo method = type.GetMethod(name, Flags, null, args, null);
            if (method == null) throw new MissingMethodException(type.FullName, name);
            return method;
        }

        internal static LocalTrs ReadRest(Transform leaf, Transform parent)
        {
            LocalTrs live = LocalTrs.Read(leaf);
            if (_controller == null || leaf.parent != parent) return live;
            try
            {
                ChaControl owner = leaf.GetComponentInParent<ChaControl>();
                if (owner == null) return live;
                Component controller = owner.GetComponent(_controller);
                if (controller == null) return live;
                IEnumerable solvers = _flesh.GetValue(controller) as IEnumerable;
                if (solvers == null) return live;
                foreach (Component solver in solvers)
                {
                    if (solver == null || !_solver.IsInstanceOfType(solver)
                        || !solver.transform.IsChildOf(owner.transform)
                        || !ReferenceEquals(_owner.GetValue(solver), owner)
                        || !_arm.Equals(_part.GetValue(solver))) continue;
                    // A capture freeze can pause the component with its output still applied.
                    object settings = _settings.GetValue(solver);
                    if (settings == null || !(bool)_enabled.GetValue(settings)) return live;
                    object bone = _findBone.Invoke(solver, new object[] { leaf });
                    if (bone == null) continue;

                    // Read the same boxed snapshot for both channels. Soma checks
                    // the parent and preserves edits made after its last write.
                    object layer = _layer.GetValue(bone);
                    Vector3 p = (Vector3)_inputPosition.Invoke(layer, new object[] { leaf, live.P });
                    Quaternion r = (Quaternion)_inputRotation.Invoke(layer, new object[] { leaf, live.R });
                    if (LocalTrs.IsFinite(p)) live.P = p;
                    if (Mathf.Abs(Quaternion.Dot(r, r) - 1f) < 1e-4f) live.R = r;
                    return live;
                }
            }
            catch (Exception e) { WarnOnce(e); }
            return live;
        }
    }
}
