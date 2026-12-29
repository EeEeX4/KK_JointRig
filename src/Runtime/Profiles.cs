using System;
using System.Collections.Generic;
using UnityEngine;

namespace KK_KneeRig
{
    [Flags]
    internal enum RigRegions
    {
        None = 0,
        KneeL = 1 << 0, KneeR = 1 << 1,
        ArmL = 1 << 2, ArmR = 1 << 3,
        ShoulderL = 1 << 4, ShoulderR = 1 << 5,
        AutoClavicleL = 1 << 6, AutoClavicleR = 1 << 7,
        HipL = 1 << 8, HipR = 1 << 9,
        Waist = 1 << 10,
        GarmentAntiClip = 1 << 11,
        Knees = KneeL | KneeR,
        Arms = ArmL | ArmR
    }

    internal class CharacterProfile
    {
        internal ChaControl Character;
        public RigRegions Regions;
        public float AutoClavicleStrength;
        public bool AutoClaviclePinHand;
        public float CrotchAntiClipGain;
        public float GarmentAntiClipGain;
        public float ElbowAntiClipGain;
        public float ThighShelfGain;
        public float HipJcmGain;
        public float HipFoldStrength = 1f;
        public float HipPullStrength = 1f;

        public static CharacterProfile FromGlobal()
        {
            CharacterProfile p = new CharacterProfile();
            p.Regions = KneeRigPlugin.GetEnabledRegionsIgnoringMaster();
            p.AutoClavicleStrength = KneeRigPlugin.AutoClavicleStrength != null
                ? KneeRigPlugin.AutoClavicleStrength.Value : 1.0f;
            p.AutoClaviclePinHand = KneeRigPlugin.AutoClaviclePinHand == null || KneeRigPlugin.AutoClaviclePinHand.Value;
            p.CrotchAntiClipGain = KneeRigPlugin.CrotchAntiClipGain != null
                ? KneeRigPlugin.CrotchAntiClipGain.Value : 1.0f;
            p.GarmentAntiClipGain = KneeRigPlugin.GarmentAntiClipGain != null
                ? KneeRigPlugin.GarmentAntiClipGain.Value : 1.0f;
            p.ElbowAntiClipGain = KneeRigPlugin.ElbowAntiClipGain != null
                ? KneeRigPlugin.ElbowAntiClipGain.Value : 1.0f;
            p.ThighShelfGain = KneeRigPlugin.ThighShelfGain != null
                ? KneeRigPlugin.ThighShelfGain.Value : 1.0f;
            p.HipJcmGain = KneeRigPlugin.HipJcmGain != null
                ? KneeRigPlugin.HipJcmGain.Value : 1.0f;
            p.HipFoldStrength = KneeRigPlugin.HipFoldStrength != null
                ? KneeRigPlugin.HipFoldStrength.Value : 1.0f;
            p.HipPullStrength = KneeRigPlugin.HipPullStrength != null
                ? KneeRigPlugin.HipPullStrength.Value : 1.0f;
            return p;
        }
    }

    internal static partial class RigDriver
    {
        private static readonly Dictionary<int, CharacterProfile> _profiles = new Dictionary<int, CharacterProfile>();
        internal static bool ProfileRegionsDirty;

        internal static bool HasProfile(int ebId)
        {
            return ebId != 0 && _profiles.ContainsKey(ebId);
        }

        internal static bool TryGetProfile(int ebId, out CharacterProfile profile)
        {
            if (ebId != 0 && _profiles.TryGetValue(ebId, out profile)) return true;
            profile = null;
            return false;
        }

        // A panel selection must still refer to the same live character.
        // A skeleton can be replaced while this character remains the owner.
        internal static bool TryGetProfileOwner(int id, out ChaControl character)
        {
            character = null;
            BoneMap map;
            if (id == 0 || !_maps.TryGetValue(id, out map) || map == null || map.Chara == null
                || !IsCurrentMap(id, map)) return false;
            if ((map.L == null || !map.L.Alive) && (map.R == null || !map.R.Alive)) return false;
            character = map.Chara;
            return true;
        }

        internal static bool IsProfileOwner(int id, ChaControl character)
        {
            ChaControl current;
            return character != null && TryGetProfileOwner(id, out current)
                && ReferenceEquals(character, current);
        }

        internal static CharacterProfile GetOrCreateProfile(int id, ChaControl character)
        {
            if (!IsProfileOwner(id, character)) return null;
            CharacterProfile profile;
            if (!_profiles.TryGetValue(id, out profile) || !ReferenceEquals(profile.Character, character))
            {
                profile = CharacterProfile.FromGlobal();
                profile.Character = character;
                _profiles[id] = profile;
            }
            _maps[id].Profile = profile;
            return profile;
        }

        // Profiles survive skeleton replacement for the same character.
        private static void BindProfile(int id, BoneMap map)
        {
            CharacterProfile profile;
            if (!_profiles.TryGetValue(id, out profile)) return;
            if (map.Chara == null || !ReferenceEquals(profile.Character, map.Chara))
                _profiles.Remove(id);
            else map.Profile = profile;
        }

        internal static void ResetProfile(int id, ChaControl character)
        {
            if (!IsProfileOwner(id, character)) return;
            CharacterProfile profile;
            if (!_profiles.TryGetValue(id, out profile) || !ReferenceEquals(profile.Character, character)) return;
            _profiles.Remove(id);
            _maps[id].Profile = null;
            ProfileRegionsDirty = true;
        }

        internal static RigRegions GetEffectiveRegionsFor(int id)
        {
            CharacterProfile profile = null;
            if (id != 0) _profiles.TryGetValue(id, out profile);
            return EffectiveRegions(profile);
        }

        private static RigRegions EffectiveRegions(CharacterProfile profile)
        {
            if (KneeRigPlugin.Enabled == null || !KneeRigPlugin.Enabled.Value)
                return RigRegions.None;
            // With an incompatible ABMX loaded, avoid replacing its bone transforms.
            RigRegions allowed = KneeRigPlugin.AbmxBindingFailed ? RigRegions.GarmentAntiClip : (RigRegions)(-1);
            if (profile != null)
                return profile.Regions & allowed;
            return KneeRigPlugin.GetEnabledRegions() & allowed;
        }

        private static void GetAutoClavicleParams(CharacterProfile profile, out float strength, out bool pinHand)
        {
            if (profile != null)
            {
                strength = Mathf.Clamp(profile.AutoClavicleStrength, 0f, 1.2f);
                pinHand = profile.AutoClaviclePinHand;
                return;
            }
            strength = KneeRigPlugin.AutoClavicleStrength != null
                ? Mathf.Clamp(KneeRigPlugin.AutoClavicleStrength.Value, 0f, 1.2f) : 1.0f;
            pinHand = KneeRigPlugin.AutoClaviclePinHand != null && KneeRigPlugin.AutoClaviclePinHand.Value;
        }

        private static float SafeFinite(float value, float fallback)
        {
            return (float.IsNaN(value) || float.IsInfinity(value)) ? fallback : value;
        }

        private static float GetCrotchAntiClipGain(CharacterProfile profile)
        {
            if (profile != null) return SafeFinite(profile.CrotchAntiClipGain, 1.0f);
            return KneeRigPlugin.CrotchAntiClipGain != null
                ? SafeFinite(KneeRigPlugin.CrotchAntiClipGain.Value, 1.0f) : 1.0f;
        }

        private static float GetAntiClipGain(CharacterProfile profile)
        {
            if (profile != null) return SafeFinite(profile.GarmentAntiClipGain, 1.0f);
            return KneeRigPlugin.GarmentAntiClipGain != null
                ? SafeFinite(KneeRigPlugin.GarmentAntiClipGain.Value, 1.0f) : 1.0f;
        }

        private static float GetElbowAntiClipGain(CharacterProfile profile)
        {
            if (profile != null) return SafeFinite(profile.ElbowAntiClipGain, 1.0f);
            return KneeRigPlugin.ElbowAntiClipGain != null
                ? SafeFinite(KneeRigPlugin.ElbowAntiClipGain.Value, 1.0f) : 1.0f;
        }

        private static float GetThighShelfGain(CharacterProfile profile)
        {
            if (profile != null) return SafeFinite(profile.ThighShelfGain, 1.0f);
            return KneeRigPlugin.ThighShelfGain != null
                ? SafeFinite(KneeRigPlugin.ThighShelfGain.Value, 1.0f) : 1.0f;
        }

        private static float GetHipJcmGain(CharacterProfile profile)
        {
            if (profile != null) return SafeFinite(profile.HipJcmGain, 1.0f);
            return KneeRigPlugin.HipJcmGain != null
                ? SafeFinite(KneeRigPlugin.HipJcmGain.Value, 1.0f) : 1.0f;
        }

        private static float GetHipFoldStrength(CharacterProfile profile)
        {
            if (profile != null) return Mathf.Clamp01(SafeFinite(profile.HipFoldStrength, 1.0f));
            return KneeRigPlugin.HipFoldStrength != null
                ? SafeFinite(KneeRigPlugin.HipFoldStrength.Value, 1.0f) : 1.0f;
        }

        private static float GetHipPullStrength(CharacterProfile profile)
        {
            if (profile != null) return Mathf.Clamp01(SafeFinite(profile.HipPullStrength, 1.0f));
            return KneeRigPlugin.HipPullStrength != null
                ? SafeFinite(KneeRigPlugin.HipPullStrength.Value, 1.0f) : 1.0f;
        }

        internal struct CharacterChoice
        {
            internal int Id;
            internal ChaControl Owner;
            internal string Name;
        }

        internal static void GetCharacterList(List<CharacterChoice> choices)
        {
            choices.Clear();
            foreach (KeyValuePair<int, BoneMap> kv in _maps)
            {
                BoneMap m = kv.Value;
                if (m == null || !m.Resolved || m.MeshRoot == null || m.Chara == null || !IsCurrentMap(kv.Key, m)) continue;
                bool alive = (m.L != null && m.L.Alive) || (m.R != null && m.R.Alive);
                if (!alive) continue;
                choices.Add(new CharacterChoice { Id = kv.Key, Owner = m.Chara, Name = m.GetDisplayName() });
            }
        }
    }
}
