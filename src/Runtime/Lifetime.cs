using System;
using System.Collections.Generic;
using UnityEngine;

namespace KK_KneeRig
{
    internal static partial class RigDriver
    {
        private sealed class ReloadGate
        {
            internal ChaControl Character;
            internal int LastStartFrame;
            internal readonly List<int> Transactions = new List<int>(1);
        }


        private static readonly Dictionary<int, BoneMap> _maps = new Dictionary<int, BoneMap>();
        private struct CharacterIdentity
        {
            internal ExpressionBone Expression;
            internal ChaControl Character;
            internal int Id;
        }
        private static readonly Dictionary<int, CharacterIdentity> _identities = new Dictionary<int, CharacterIdentity>();
        private static readonly Dictionary<int, ReloadGate> _reloading = new Dictionary<int, ReloadGate>();
        private static int _reloadSeq;
        private static int _lastDiagFrame;
        private static int _lastPurgeFrame = -999;
        private static RigRegions _enabledRegions;
        internal static int ResolveCharacterId(ExpressionBone eb)
        {
            ChaControl cha;
            return ResolveCharacter(eb, out cha);
        }

        private static int ResolveCharacter(ExpressionBone eb, out ChaControl cha)
        {
            cha = null;
            if (eb == null) return 0;
            int ebId = eb.GetInstanceID();
            CharacterIdentity identity;
            if (_identities.TryGetValue(ebId, out identity) && ReferenceEquals(identity.Expression, eb)
                && identity.Character != null)
            {
                cha = identity.Character;
                return identity.Id;
            }
            cha = eb.GetComponentInParent<ChaControl>();
            int charId = cha != null ? cha.GetInstanceID() : ebId;
            if (cha != null)
                _identities[ebId] = new CharacterIdentity { Expression = eb, Character = cha, Id = charId };
            else _identities.Remove(ebId);
            return charId;
        }

        internal static void ClearIdentityCaches()
        {
            _identities.Clear();
        }

        internal static bool IsReloading(int charId)
        {
            if (charId == 0) return false;
            ReloadGate gate;
            if (!_reloading.TryGetValue(charId, out gate)) return false;
            if (gate.Character == null || Time.frameCount - gate.LastStartFrame > 600)
            {
                _reloading.Remove(charId);
                return false;
            }
            return true;
        }

        internal static int BeginReload(ChaControl cha, bool noChangeBody)
        {
            if (cha == null) return 0;
            int id = cha.GetInstanceID();
            ReloadGate gate;
            if (!_reloading.TryGetValue(id, out gate))
            {
                gate = new ReloadGate { Character = cha };
                _reloading.Add(id, gate);
            }
            gate.LastStartFrame = Time.frameCount;
            int token = ++_reloadSeq;
            gate.Transactions.Add(token);
            try
            {
                ReleaseCharacter(cha);
                if (!noChangeBody) InvalidateShapeRootForBodyReload(cha);
            }
            catch (Exception e) { KneeRigPlugin.LogErrorOnce(e); }
            return token;
        }

        internal static void EndReload(int charId, int token)
        {
            ReloadGate gate;
            if (_reloading.TryGetValue(charId, out gate) && gate.Transactions.Remove(token)
                && gate.Transactions.Count == 0)
            {
                _reloading.Remove(charId);
                HcSkin.CharacterChanged(gate.Character != null ? gate.Character.transform : null);
            }
        }

        // Release outgoing edits before native ExpressionBone can write this frame.
        internal struct FrameState
        {
            internal int PassDepth;
            internal bool InExpressionPass { get { return PassDepth > 0; } }
            internal int PreparedGeneration;
            internal RigRegions ActiveWritable;
            internal int LastReleaseFrame;
        }

        internal static void BeginExpressionPass(BoneMap map, RigRegions writable)
        {
            if (map == null) return;
            if (map.Frame.PassDepth++ == 0)
            {
                map.Frame.PreparedGeneration = map.Shapes == null ? 0 : map.Shapes.Generation;
                map.Frame.ActiveWritable = writable;
            }
            else map.Frame.ActiveWritable &= writable;
        }

        internal static void EndExpressionPass(BoneMap map)
        {
            if (map == null) return;
            if (map.Frame.PassDepth > 0) map.Frame.PassDepth--;
            if (map.Frame.PassDepth == 0)
            {
                map.Frame.ActiveWritable = RigRegions.None;
            }
        }

        internal static void ReleaseCharacter(ChaControl cha)
        {
            if (cha == null) return;
            HcSkin.CharacterChanged(cha.transform);
            HcSkin.BeginMeshPass();
            ExpressionBone eb = cha.expression;
            if (eb != null)
            {
                int ebId = eb.GetInstanceID();
                _identities.Remove(ebId);
                ReleaseMapById(ebId);
            }
            ReleaseMapById(cha.GetInstanceID());
        }

        private static void ReleaseMapById(int id)
        {
            BoneMap map;
            if (!_maps.TryGetValue(id, out map)) return;
            HcSkin.InvalidateBindings();
            try { ReleaseRegions(map, map.ActiveRegions); }
            finally
            {
                _maps.Remove(id);
            }
        }

        internal static void PurgeDeadMaps()
        {
            _lastPurgeFrame = Time.frameCount;
            List<int> dead = null;
            foreach (KeyValuePair<int, BoneMap> kv in _maps)
            {
                BoneMap m = kv.Value;
                bool alive = m != null && m.MeshRoot != null
                    && ((m.L != null && m.L.Alive) || (m.R != null && m.R.Alive));
                if (!alive)
                {
                    if (dead == null) dead = new List<int>(4);
                    dead.Add(kv.Key);
                }
            }
            if (dead != null)
            {
                HcSkin.CharacterChanged(null);
                for (int i = 0; i < dead.Count; i++)
                {
                    int did = dead[i];
                    BoneMap m;
                    if (_maps.TryGetValue(did, out m) && m != null)
                    {
                        ReleaseRegions(m, m.ActiveRegions);
                    }
                    _maps.Remove(did);
                    // A surviving character may rebind to a different skeleton.
                    if (m == null || m.Chara == null) _profiles.Remove(did);
                }
            }
            // Identity and profile records can outlive a map during a reload.
            // Retire them with their own Unity owner.
            if (dead != null) dead.Clear();
            foreach (KeyValuePair<int, CharacterIdentity> entry in _identities)
                if (entry.Value.Expression == null || entry.Value.Character == null)
                {
                    if (dead == null) dead = new List<int>(4);
                    dead.Add(entry.Key);
                }
            if (dead != null)
            {
                for (int i = 0; i < dead.Count; i++) _identities.Remove(dead[i]);
                dead.Clear();
            }
            foreach (KeyValuePair<int, CharacterProfile> entry in _profiles)
                if (!ReferenceEquals(entry.Value.Character, null) && entry.Value.Character == null)
                {
                    if (dead == null) dead = new List<int>(4);
                    dead.Add(entry.Key);
                }
            if (dead != null)
            {
                for (int i = 0; i < dead.Count; i++) _profiles.Remove(dead[i]);
                dead.Clear();
            }
            ShapeRegistry.Purge(IsReloading);
            foreach (KeyValuePair<int, ReloadGate> entry in _reloading)
                if (entry.Value.Character == null)
                {
                    if (dead == null) dead = new List<int>(4);
                    dead.Add(entry.Key);
                }
            if (dead != null)
                for (int i = 0; i < dead.Count; i++) _reloading.Remove(dead[i]);
            KneeRigPlugin.PurgeDeadAbmxControllers();
            HcSkin.PurgeDeadMeshRecords();
        }

        private static void RestoreAll()
        {
            foreach (BoneMap map in _maps.Values)
                ReleaseRegions(map, map.ActiveRegions);
        }

        internal static void Shutdown()
        {
            HcSkin.BeginMeshPass();
            RestoreAll();
            _maps.Clear();
            _profiles.Clear();
            _reloading.Clear();
            ShapeRegistry.Clear();
            ClearIdentityCaches();
            _enabledRegions = RigRegions.None;
        }

        private static void ReleaseRegions(BoneMap map, RigRegions leaving)
        {
            leaving &= map.ActiveRegions;
            if (leaving == RigRegions.None) return;

            if (map.MeshRoot != null)
                HcSkin.SanitizeOrphanedKbMeshes(map.MeshRoot, leaving);

            if ((leaving & RigRegions.GarmentAntiClip) != 0) map.AntiClip.Clear();
            else map.AntiClip.ResetRegions(leaving);
            if ((leaving & RigRegions.AutoClavicleL) != 0) RestoreAutoClavicle(map.ArmL);
            if ((leaving & RigRegions.AutoClavicleR) != 0) RestoreAutoClavicle(map.ArmR);
            if ((leaving & RigRegions.ShoulderL) != 0) RestoreShoulder(map.ArmL);
            if ((leaving & RigRegions.ShoulderR) != 0) RestoreShoulder(map.ArmR);
            if ((leaving & (RigRegions.Knees | RigRegions.Arms)) != 0 && ShapeRegistry.IsCurrent(map.Shapes))
                map.Shapes.Editor.Refresh(map.Shapes);
            if ((leaving & RigRegions.ArmL) != 0) DisarmArm(map.ArmL);
            if ((leaving & RigRegions.ArmR) != 0) DisarmArm(map.ArmR);
            if ((leaving & RigRegions.HipL) != 0) RestoreHip(map.L);
            if ((leaving & RigRegions.HipR) != 0) RestoreHip(map.R);
            if ((leaving & (RigRegions.HipL | RigRegions.HipR)) != 0)
            {
                map.HipJcm.ResetWeights();
                if (((map.ActiveRegions & ~leaving) & (RigRegions.HipL | RigRegions.HipR)) == 0)
                {
                    Transform ws2 = (map.L != null && map.L.WaistS2 != null) ? map.L.WaistS2
                        : (map.R != null ? map.R.WaistS2 : null);
                    if (ws2 != null && map.Shapes != null && map.Shapes.Has(ShapeBone.Waist2, ws2, TrsChannels.None))
                        ws2.localRotation = map.Shapes.Slots[(int)ShapeBone.Waist2].CurrentEffective.R;
                }
            }
            if ((leaving & RigRegions.KneeL) != 0) ReleaseKneeSide(map.L);
            if ((leaving & RigRegions.KneeR) != 0) ReleaseKneeSide(map.R);
            if ((leaving & RigRegions.Waist) != 0)
            {
                RestoreWaistSpine(map.Torso);
            }
            map.ActiveRegions &= ~leaving;
            if (map.ActiveRegions == RigRegions.None) RigBlendShapes.ClearCharacter(map.MeshRoot);
            if (map.Shapes != null) map.Shapes.TrackAnimation(true);
            map.Frame.LastReleaseFrame = Time.frameCount;
        }
    }
}
