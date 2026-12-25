using System;
using System.Reflection;
using System.Reflection.Emit;
using UnityEngine;

namespace KK_KneeRig
{
    internal static class KneeReference
    {
        private delegate bool BoolGetter(ExpressionBone eb);
        private delegate void BoolSetter(ExpressionBone eb, bool enabled);

        private static BoolSetter CompileBoolSetter(FieldInfo fi)
        {
            try
            {
                DynamicMethod dm = new DynamicMethod("Set_" + fi.Name, typeof(void),
                    new Type[] { typeof(ExpressionBone), typeof(bool) }, typeof(ExpressionBone), true);
                ILGenerator il = dm.GetILGenerator();
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Stfld, fi);
                il.Emit(OpCodes.Ret);
                return (BoolSetter)dm.CreateDelegate(typeof(BoolSetter));
            }
            catch
            {
                return null;
            }
        }

        private static BoolGetter CompileBoolGetter(FieldInfo fi)
        {
            try
            {
                DynamicMethod dm = new DynamicMethod(
                    "Get_" + fi.Name, typeof(bool), new Type[] { typeof(ExpressionBone) },
                    typeof(ExpressionBone), true);
                ILGenerator il = dm.GetILGenerator();
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldfld, fi);
                il.Emit(OpCodes.Ret);
                return (BoolGetter)dm.CreateDelegate(typeof(BoolGetter));
            }
            catch
            {
                return null;
            }
        }

        // Rest values used by ExpressionBone's own knee/elbow formulas at straight limbs.
        internal const float BaseBY = 0f, BaseBZ = -0.06f;
        internal const float BaseFY = 0f, BaseFZ = 0.04f;
        internal const float BaseElboFZ = -0.025f;
        internal const float BaseElboBZ = 0.030f;

        internal struct BypassState
        {
            internal int Touched;
            internal int Known, BeforeOn, VerifiedOff, Failed;
            internal RigRegions WritableRegions;
            internal bool Sampled;
        }

        // The table order is also the diagnostic bit order. Bind once, so a
        // missing private field disables only the partition that requires it.
        private sealed class NativeFlag
        {
            internal readonly ExpressionBone.ExpressionIndex Index;
            internal readonly BoolGetter Read;
            internal readonly BoolSetter Restore;

            internal NativeFlag(ExpressionBone.ExpressionIndex index, string name)
            {
                Index = index;
                FieldInfo field = typeof(ExpressionBone).GetField(name,
                    BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                if (field == null || field.FieldType != typeof(bool)) return;
                Read = CompileBoolGetter(field);
                Restore = CompileBoolSetter(field);
            }
        }

        private static readonly NativeFlag[] Flags =
        {
            new NativeFlag(ExpressionBone.ExpressionIndex.KneeL, "enableKneeL"),
            new NativeFlag(ExpressionBone.ExpressionIndex.KneeR, "enableKneeR"),
            new NativeFlag(ExpressionBone.ExpressionIndex.CalfL, "enableCalfL"),
            new NativeFlag(ExpressionBone.ExpressionIndex.CalfR, "enableCalfR"),
            new NativeFlag(ExpressionBone.ExpressionIndex.ThighL, "enableThighL"),
            new NativeFlag(ExpressionBone.ExpressionIndex.ThighR, "enableThighR"),
            new NativeFlag(ExpressionBone.ExpressionIndex.UpperarmL, "enableUpperarmL"),
            new NativeFlag(ExpressionBone.ExpressionIndex.ElboL, "enableElboL"),
            new NativeFlag(ExpressionBone.ExpressionIndex.ForearmL, "enableForearmL"),
            new NativeFlag(ExpressionBone.ExpressionIndex.HandL, "enableHandL"),
            new NativeFlag(ExpressionBone.ExpressionIndex.UpperarmR, "enableUpperarmR"),
            new NativeFlag(ExpressionBone.ExpressionIndex.ElboR, "enableElboR"),
            new NativeFlag(ExpressionBone.ExpressionIndex.ForearmR, "enableForearmR"),
            new NativeFlag(ExpressionBone.ExpressionIndex.HandR, "enableHandR"),
            new NativeFlag(ExpressionBone.ExpressionIndex.ShoulderL, "enableShoulderL"),
            new NativeFlag(ExpressionBone.ExpressionIndex.ShoulderR, "enableShoulderR"),
            new NativeFlag(ExpressionBone.ExpressionIndex.LegL, "enableLegL"),
            new NativeFlag(ExpressionBone.ExpressionIndex.LegR, "enableLegR"),
        };

        private const int KneeL = (1 << 0) | (1 << 2), KneeR = (1 << 1) | (1 << 3);
        private const int ThighL = 1 << 4, ThighR = 1 << 5;
        private const int ArmL = 0xF << 6, ArmR = 0xF << 10;
        private const int ShoulderL = 1 << 14, ShoulderR = 1 << 15;
        private const int LegL = 1 << 16, LegR = 1 << 17;

        internal static void ReadFlags(ExpressionBone eb, out int known, out int on)
        {
            known = 0;
            on = 0;
            if (eb == null) return;
            for (int i = 0; i < Flags.Length; i++)
            {
                BoolGetter get = Flags[i].Read;
                if (get == null) continue;
                int bit = 1 << i;
                if (get(eb)) on |= bit;
                known |= bit;
            }
        }

        internal static readonly bool InStudio = string.Equals(
            BepInEx.Paths.ProcessName, "CharaStudio", StringComparison.OrdinalIgnoreCase);

        // The panel selects regions. Suppress native writes only while a selected
        // region is handled, then restore exactly the flags that were enabled.
        // Each region verifies exactly its own native channels, in bit order.
        private struct NativePart
        {
            internal readonly RigRegions Region;
            internal readonly int Required;
            internal readonly int[] Channels;
            internal NativePart(RigRegions region, int required)
            {
                Region = region;
                Required = required;
                int count = 0;
                for (int bits = required; bits != 0; bits &= bits - 1) count++;
                Channels = new int[count];
                int next = 0;
                for (int i = 0; i < Flags.Length; i++)
                    if ((required & (1 << i)) != 0) Channels[next++] = i;
            }
        }

        private static readonly NativePart[] NativeParts =
        {
            new NativePart(RigRegions.KneeL, KneeL | ThighL),
            new NativePart(RigRegions.KneeR, KneeR | ThighR),
            new NativePart(RigRegions.ArmL, ArmL),
            new NativePart(RigRegions.ArmR, ArmR),
            new NativePart(RigRegions.ShoulderL, ShoulderL),
            new NativePart(RigRegions.ShoulderR, ShoulderR),
            new NativePart(RigRegions.HipL, LegL),
            new NativePart(RigRegions.HipR, LegR)
        };

        internal static void Begin(ExpressionBone eb, RigRegions regions, out BypassState state)
        {
            state = new BypassState();
            if (eb == null || eb.dictBone == null || eb.dictBone.Count == 0) return;

            ReadFlags(eb, out state.Known, out state.BeforeOn);
            state.Sampled = true;
            // Regions without a native flag partition retain their existing
            // policy. AutoClavicle is intentionally independent of Shoulder.
            state.WritableRegions = regions & ~(RigRegions.Knees | RigRegions.Arms
                | RigRegions.ShoulderL | RigRegions.ShoulderR | RigRegions.HipL | RigRegions.HipR);

            for (int i = 0; i < NativeParts.Length; i++)
            {
                NativePart part = NativeParts[i];
                if ((regions & part.Region) != 0) VerifyRegion(eb, part, ref state);
            }
        }

        internal static void RestoreVerifiedHelpers(ExpressionBone eb, RigRegions writable, int beforeOn)
        {
            if ((writable & RigRegions.Knees) != 0)
            {
                // Restore the generic helpers only where the native
                // knee was originally driven. An originally disabled helper
                // may already contain the card's rest shape.
                RestoreHelpers(eb, (writable & RigRegions.KneeL) != 0 && (beforeOn & 1) != 0,
                    (writable & RigRegions.KneeR) != 0 && (beforeOn & 2) != 0);
            }
            if ((writable & RigRegions.Arms) != 0)
                RestoreArmHelpers(eb, (writable & RigRegions.ArmL) != 0 && (beforeOn & (1 << 7)) != 0,
                    (writable & RigRegions.ArmR) != 0 && (beforeOn & (1 << 11)) != 0);
        }

        private static void VerifyRegion(ExpressionBone eb, NativePart part, ref BypassState state)
        {
            int failed = part.Required & ~state.Known;
            if (failed == 0)
            {
                int[] channels = part.Channels;
                for (int k = 0; k < channels.Length; k++)
                {
                    int i = channels[k];
                    int bit = 1 << i;
                    if ((state.BeforeOn & bit) == 0) continue;
                    // Even a throwing setter may already have changed the bit.
                    state.Touched |= bit;
                    try { eb.EnableIndex(Flags[i].Index, false); }
                    catch (Exception) { failed |= bit; }
                }
                // A setter can affect another flag in its group.
                for (int k = 0; k < channels.Length; k++)
                {
                    int i = channels[k];
                    if (Flags[i].Read(eb)) failed |= 1 << i;
                }
            }
            if (failed == 0)
            {
                state.VerifiedOff |= part.Required;
                state.WritableRegions |= part.Region;
            }
            else
            {
                state.Failed |= failed;
                state.Touched &= ~RestoreFlags(eb, state.Touched & part.Required);
            }
        }

        internal static void Abort(ExpressionBone eb, ref BypassState state)
        {
            if (eb != null && state.Touched != 0)
                state.Touched &= ~RestoreFlags(eb, state.Touched);
            state.Failed |= state.VerifiedOff;
            state.VerifiedOff = 0;
            state.WritableRegions = RigRegions.None;
        }

        internal static void VerifyBeforeCommit(ExpressionBone eb, ref BypassState state)
        {
            if (state.VerifiedOff == 0) return;
            int on = 0;
            for (int i = 0; i < Flags.Length; i++)
            {
                int bit = 1 << i;
                if ((state.VerifiedOff & bit) != 0 && Flags[i].Read(eb)) on |= bit;
            }
            if (on == 0) return;
            state.VerifiedOff &= ~on;
            state.Failed |= on;
            // Use the same partitions as Begin, so a re-enabled native writer
            // revokes only the corresponding region and side.
            for (int i = 0; i < NativeParts.Length; i++)
            {
                NativePart part = NativeParts[i];
                if ((on & part.Required) != 0) state.WritableRegions &= ~part.Region;
            }
        }

        internal static void End(ExpressionBone eb, BypassState state)
        {
            if (eb != null && state.Touched != 0) RestoreFlags(eb, state.Touched);
        }

        private static int RestoreFlags(ExpressionBone eb, int touched)
        {
            int restored = 0;
            for (int i = 0; i < Flags.Length; i++)
            {
                int bit = 1 << i;
                if ((touched & bit) == 0) continue;
                // Only flags originally on can enter Touched.
                NativeFlag flag = Flags[i];
                try { eb.EnableIndex(flag.Index, true); }
                catch (Exception) { /* Verify and restore the field directly below. */ }
                try
                {
                    if (flag.Read(eb)) restored |= bit;
                    else if (flag.Restore != null)
                    {
                        flag.Restore(eb, true);
                        if (flag.Read(eb)) restored |= bit;
                    }
                }
                catch (Exception) { /* Isolate per-bit failure so remaining flags still restore. */ }
            }
            return restored;
        }

        private static void RestoreArmHelpers(ExpressionBone eb, bool leftDriven, bool rightDriven)
        {
            Transform t;
            if (leftDriven)
            {
                if (eb.dictBone.TryGetValue(2, out t) && t != null)
                {
                    t.localPosition = new Vector3(0f, t.localPosition.y, BaseElboFZ);
                    t.localRotation = Quaternion.identity;
                }
                if (eb.dictBone.TryGetValue(3, out t) && t != null)
                {
                    t.localPosition = new Vector3(0f, t.localPosition.y, BaseElboBZ);
                    t.localRotation = Quaternion.identity;
                }
            }
            if (rightDriven)
            {
                if (eb.dictBone.TryGetValue(5, out t) && t != null)
                {
                    t.localPosition = new Vector3(0f, t.localPosition.y, BaseElboFZ);
                    t.localRotation = Quaternion.identity;
                }
                if (eb.dictBone.TryGetValue(6, out t) && t != null)
                {
                    t.localPosition = new Vector3(0f, t.localPosition.y, BaseElboBZ);
                    t.localRotation = Quaternion.identity;
                }
            }
        }

        private static void RestoreHelpers(ExpressionBone eb, bool leftDriven, bool rightDriven)
        {
            Transform t;
            if (eb.dictBone.TryGetValue(8, out t)) RestoreBone(t, BaseFY, BaseFZ, leftDriven);
            if (eb.dictBone.TryGetValue(9, out t)) RestoreBone(t, BaseBY, BaseBZ, leftDriven);
            if (eb.dictBone.TryGetValue(11, out t)) RestoreBone(t, BaseFY, BaseFZ, rightDriven);
            if (eb.dictBone.TryGetValue(12, out t)) RestoreBone(t, BaseBY, BaseBZ, rightDriven);
        }

        private static void RestoreBone(Transform t, float y, float z, bool driven)
        {
            if (t == null || !driven) return;
            t.localPosition = new Vector3(t.localPosition.x, y, z);
            t.localRotation = Quaternion.identity;
        }
    }
}
