namespace KK_KneeRig
{
    internal static partial class RigDriver
    {
        private static RigRegions FilterReadyRegions(BoneMap map, RigRegions effective)
        {
            RigRegions regions = effective;
            if (map.Frame.InExpressionPass) regions &= map.Frame.ActiveWritable;
            map.MissingSeeds = MissingShapeRegions(map, regions);
            regions &= ~map.MissingSeeds;
            if (!KneeReady(map.L)) regions &= ~RigRegions.KneeL;
            if (!KneeReady(map.R)) regions &= ~RigRegions.KneeR;
            if (!ArmReady(map.ArmL)) regions &= ~RigRegions.ArmL;
            if (!ArmReady(map.ArmR)) regions &= ~RigRegions.ArmR;
            if (map.ArmL.Arm00 == null || map.ArmL.Shoulder == null) regions &= ~RigRegions.AutoClavicleL;
            if (map.ArmR.Arm00 == null || map.ArmR.Shoulder == null) regions &= ~RigRegions.AutoClavicleR;
            if (map.L.Hip == null || map.L.LegS == null || map.L.SiriD == null) regions &= ~RigRegions.HipL;
            if (map.R.Hip == null || map.R.LegS == null || map.R.SiriD == null) regions &= ~RigRegions.HipR;
            if (!map.Torso.Resolved) regions &= ~RigRegions.Waist;

            if (regions != RigRegions.None && !map.BodyBindingReady()) regions = RigRegions.None;
            RigRegions leaving = map.ActiveRegions & ~regions;
            if (leaving != RigRegions.None)
            {
                if ((leaving & RigRegions.Knees) != 0) map.KneeSharedFailFrame = -1;
                if ((leaving & RigRegions.Arms) != 0) map.ArmSharedFailFrame = -1;
                ReleaseRegions(map, leaving);
            }
            return regions;
        }

        private static bool KneeReady(SideMap s)
        {
            return s.Complete && s.Hip != null && s.Knee != null && s.Ankle != null
                && s.ThighD1 != null && s.ThighD2 != null && s.ThighD3 != null
                && s.LegD2 != null && s.LegD3 != null && s.CalfS != null;
        }

        private static bool ArmReady(ArmSideMap s)
        {
            return s.Complete && s.Arm00 != null && s.Elbow != null && s.ForearmS1 != null
                && s.ArmD1 != null && s.ArmD2 != null && s.ArmD3 != null;
        }

        internal static void ReleaseUnverified(ExpressionBone eb, BoneMap preparedMap, RigRegions requested, RigRegions writable)
        {
            RigRegions leaving = requested & ~writable;
            if (leaving == RigRegions.None) return;
            BoneMap map;
            if (_maps.TryGetValue(ResolveCharacterId(eb), out map) && ReferenceEquals(preparedMap, map))
                ReleaseRegions(map, leaving);
        }
    }
}
