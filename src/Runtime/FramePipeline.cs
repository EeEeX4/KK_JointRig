using System.Collections.Generic;
using UnityEngine;

namespace KK_KneeRig
{
    // Entry points own acquisition. A frame can only address the generation that was prepared.
    internal static partial class RigDriver
    {
        private struct FrameRequest
        {
            internal readonly BoneMap Map;
            internal readonly RigRegions Parts;
            internal readonly RigRegions Effective;
            internal readonly CommitSource Source;
            internal readonly int Generation;
            internal bool Replay { get { return Source == CommitSource.Timeline; } }
            internal FrameRequest(BoneMap map, RigRegions parts, CommitSource source, RigRegions effective)
            {
                Map = map;
                Parts = parts;
                Effective = effective;
                Source = source;
                Generation = source == CommitSource.ExpressionBone && map.Frame.InExpressionPass
                    ? map.Frame.PreparedGeneration : (map.Shapes == null ? 0 : map.Shapes.Generation);
            }
        }

        private static bool Running
        {
            get { return KneeRigPlugin.Enabled != null && KneeRigPlugin.Enabled.Value; }
        }

        private static bool _previouslyEnabled;
        private static bool _inTimelineReapply;

        internal static void RefreshSettings()
        {
            if (Time.frameCount - _lastPurgeFrame >= 30) PurgeDeadMaps();
            RigRegions next = KneeRigPlugin.GetEnabledRegions();
            bool enabled = Running;
            bool settingsChanged = enabled != _previouslyEnabled || next != _enabledRegions;
            // A paused character may not get Prepare or RunFallback. Process
            // panel edits here once, even if the global mask is unchanged.
            if (!settingsChanged && !ProfileRegionsDirty) return;

            if (settingsChanged) HcSkin.NotifySceneTopologyChanged();
            HcSkin.BeginMeshPass();
            foreach (KeyValuePair<int, BoneMap> pair in _maps)
            {
                BoneMap map = pair.Value;
                RigRegions keep = enabled ? EffectiveRegions(map.Profile) : RigRegions.None;
                RigRegions leaving = map.ActiveRegions & ~keep;
                if (settingsChanged || (leaving & RigRegions.Knees) != 0) map.KneeSharedFailFrame = -1;
                if (settingsChanged || (leaving & RigRegions.Arms) != 0) map.ArmSharedFailFrame = -1;
                ReleaseRegions(map, leaving);
            }
            _enabledRegions = next;
            _previouslyEnabled = enabled;
            ProfileRegionsDirty = false;
        }

        // Both entry points share reload and skeleton validation. The fallback has no EB
        // to sample, so an unavailable native skeleton never supplies a rest transform.
        private static BoneMap Acquire(int id, ChaControl cha, ExpressionBone eb)
        {
            if (!Running || id == 0 || IsReloading(id)) return null;
            if (cha != null && !cha.loadEnd) return null;
            BoneMap map;
            if (_maps.TryGetValue(id, out map))
            {
                if (IsCurrentMap(id, map) && (eb == null || map.MatchesSkeleton(eb))) return map;
                ReleaseMapById(id);
            }
            map = eb == null ? BoneMap.ResolveFromChaControl(cha) : BoneMap.Resolve(eb);
            if (map == null || !map.Resolved || !IsCurrentMap(id, map)) return null;
            HcSkin.CharacterChanged(map.Chara == null ? map.MeshRoot : map.Chara.transform);
            BindProfile(id, map);
            _maps.Add(id, map);
            return map;
        }

        internal static RigRegions Prepare(ExpressionBone eb, out BoneMap preparedMap)
        {
            preparedMap = null;
            if (eb == null || eb.dictBone == null || eb.dictBone.Count == 0) return RigRegions.None;
            RefreshSettings();
            if (!Running) return RigRegions.None;
            HcSkin.BeginMeshPass();
            ChaControl cha;
            int id = ResolveCharacter(eb, out cha);
            preparedMap = Acquire(id, cha, eb);
            if (preparedMap == null) return RigRegions.None;
            if (preparedMap.Shapes != null) preparedMap.Shapes.TrackAnimation(false);
            return FilterReadyRegions(preparedMap, EffectiveRegions(preparedMap.Profile));
        }

        internal static void Apply(ExpressionBone eb, BoneMap preparedMap, RigRegions regions)
        {
            if (preparedMap == null || eb == null || !Running || regions == RigRegions.None) return;
            int id = ResolveCharacterId(eb);
            BoneMap live;
            if (!_maps.TryGetValue(id, out live) || !ReferenceEquals(live, preparedMap)
                || !IsCurrentMap(id, live) || !live.MatchesSkeleton(eb)) return;
            RigRegions effective = EffectiveRegions(live.Profile);
            RigRegions allowed = regions & effective;
            allowed &= ~MissingShapeRegions(live, allowed);
            HcSkin.BeginMeshPass();
            if (allowed != regions) ReleaseRegions(live, regions & ~allowed);
            Commit(new FrameRequest(live, allowed, CommitSource.ExpressionBone, effective));
        }

        internal static void RunFallback(ChaControl cha, CommitSource source)
        {
            if (cha == null || !cha.loadEnd || cha.objBodyBone == null) return;
            RefreshSettings();
            if (!Running) return;
            HcSkin.BeginMeshPass();
            int id = cha.GetInstanceID();
            BoneMap map = Acquire(id, cha, null);
            if (map == null) return;
            RigRegions effective = EffectiveRegions(map.Profile);
            Commit(new FrameRequest(map, FilterReadyRegions(map, effective), source, effective));
        }

        private static RigRegions Replayable(int id, BoneMap m, out RigRegions effective)
        {
            effective = RigRegions.None;
            if (!IsCurrentMap(id, m)) return RigRegions.None;
            // The outer expression postfix will evaluate the latest FK inputs.
            if (m.Frame.InExpressionPass) return RigRegions.None;
            effective = EffectiveRegions(m.Profile);
            RigRegions mask = m.ActiveRegions & effective;
            ExpressionBone eb = m.Chara == null ? null : m.Chara.expression;
            if (eb != null && eb.enabled && eb.gameObject.activeInHierarchy
                && eb.dictBone != null && eb.dictBone.Count > 0)
                mask &= m.LastExpression.Writable;
            mask &= ~MissingShapeRegions(m, mask);
            if ((m.L == null || !m.L.Alive) && (m.R == null || !m.R.Alive)) return RigRegions.None;
            if (m.L == null || m.L.Rig == null || !m.L.Rig.Built) mask &= ~RigRegions.KneeL;
            if (m.R == null || m.R.Rig == null || !m.R.Rig.Built) mask &= ~RigRegions.KneeR;
            mask = ReplayArm(mask, m.ArmL, RigRegions.ArmL, RigRegions.ShoulderL);
            return ReplayArm(mask, m.ArmR, RigRegions.ArmR, RigRegions.ShoulderR);
        }

        private static RigRegions ReplayArm(RigRegions mask, ArmSideMap side, RigRegions arm, RigRegions shoulder)
        {
            if (side == null || side.Rig == null || !side.Rig.Built) mask &= ~arm;
            if (side == null || side.AxillaRig == null || !side.AxillaRig.Built) mask &= ~shoulder;
            return mask;
        }

        internal static void ReapplyAfterTimeline()
        {
            if (!Running || _inTimelineReapply || _maps.Count == 0) return;
            _inTimelineReapply = true;
            try
            {
                HcSkin.BeginMeshPass();
                foreach (KeyValuePair<int, BoneMap> pair in _maps)
                {
                    RigRegions effective;
                    RigRegions parts = Replayable(pair.Key, pair.Value, out effective);
                    Commit(new FrameRequest(pair.Value, parts, CommitSource.Timeline, effective));
                }
            }
            finally
            {
                try { HcSkin.FlushWeightEdits(); }
                finally { _inTimelineReapply = false; }
            }
        }

        private static void Commit(FrameRequest frame)
        {
            BoneMap map = frame.Map;
            if (frame.Parts == RigRegions.None || map == null ||
                frame.Generation != (map.Shapes == null ? 0 : map.Shapes.Generation)) return;
            HcSkin.BeginRigChecks();
            try
            {
                ApplyRegionsCore(map, frame.Parts, frame.Replay);
                RecordCommit(map, frame.Parts, frame.Source, frame.Effective);
            }
            finally
            {
                HcSkin.EndRigChecks();
                if (!frame.Replay) HcSkin.FlushWeightEdits();
            }
            if ((frame.Parts & RigRegions.GarmentAntiClip) != 0) UpdateGarments(frame);
        }

        private static void UpdateGarments(FrameRequest frame)
        {
            BoneMap m = frame.Map;
            RigRegions parts = frame.Parts;
            float hl = (parts & RigRegions.HipL) != 0 ? GetHipFlexDeg(m.L) : 0f;
            float hr = (parts & RigRegions.HipR) != 0 ? GetHipFlexDeg(m.R) : 0f;
            float kl = (parts & RigRegions.KneeL) != 0 ? GetKneeFlexDeg(m.L) : 0f;
            float kr = (parts & RigRegions.KneeR) != 0 ? GetKneeFlexDeg(m.R) : 0f;
            float el = (parts & RigRegions.ArmL) != 0 ? GetElbowFlexDeg(m.ArmL) : 0f;
            float er = (parts & RigRegions.ArmR) != 0 ? GetElbowFlexDeg(m.ArmR) : 0f;
            float hip = (parts & (RigRegions.HipL | RigRegions.HipR)) != 0 ? GetCrotchAntiClipGain(m.Profile) : 0f;
            float knee = (parts & RigRegions.Knees) != 0 ? GetAntiClipGain(m.Profile) : 0f;
            float elbow = (parts & RigRegions.Arms) != 0 ? GetElbowAntiClipGain(m.Profile) : 0f;
            if (frame.Replay)
                m.AntiClip.ApplyWeightsOnly(frame.Parts, hl, hr, kl, kr, el, er, hip, knee, elbow);
            else
                m.AntiClip.Apply(m, frame.Parts, hl, hr, kl, kr, el, er, hip, knee, elbow);
        }
    }
}
