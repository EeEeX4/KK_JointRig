using System;
using System.Globalization;
using System.Text;
using UnityEngine;

namespace KK_KneeRig
{
    internal static partial class RigDriver
    {
        internal enum CommitSource { None, ExpressionBone, ChaControl, Abmx, Timeline }

        internal struct CommitDiagnostic
        {
            internal CommitSource Source;
            internal int Frame, Sequence, RootGeneration;
            internal RigRegions Global, Profile, Effective, Active, Written;
            internal bool HasProfile;
            internal Quaternion RestHipL, RestHipR, Waist2Rotation;
        }

        internal struct ExpressionDiagnostic
        {
            internal int Frame, Known, BeforeOn, VerifiedOff, Failed, RestoredOn, RestoredKnown;
            internal RigRegions Requested, Writable;
        }

        internal struct HipBoneDiagnostic
        {
            internal LocalTrs Base, Delta, Committed;
            internal int Revision;
            internal ShapeSource Source;
        }
        internal static RigRegions GetActiveRegions(ExpressionBone eb, ChaControl cha = null)
        {
            BoneMap map;
            int id = cha != null ? cha.GetInstanceID() : ResolveCharacterId(eb);
            if (id != 0 && _maps.TryGetValue(id, out map))
                return map.ActiveRegions;
            return RigRegions.None;
        }

        internal static void RecordExpression(ExpressionBone eb, BoneMap preparedMap, RigRegions requested, KneeReference.BypassState bypass)
        {
            if (!bypass.Sampled) return;
            BoneMap map;
            if (!_maps.TryGetValue(ResolveCharacterId(eb), out map)
                || (preparedMap != null && !ReferenceEquals(preparedMap, map))) return;
            int known, on;
            KneeReference.ReadFlags(eb, out known, out on);
            ExpressionDiagnostic previous = map.LastExpression;
            RigRegions writable = bypass.WritableRegions;
            map.LastExpression = new ExpressionDiagnostic
            {
                Frame = Time.frameCount, Known = bypass.Known, BeforeOn = bypass.BeforeOn,
                VerifiedOff = bypass.VerifiedOff, Failed = bypass.Failed, RestoredKnown = known,
                RestoredOn = on, Requested = requested, Writable = writable
            };
            if (KneeRigPlugin.WillLogRuntime && (previous.Known != bypass.Known || previous.BeforeOn != bypass.BeforeOn
                || previous.Requested != requested || previous.Writable != writable || previous.Failed != bypass.Failed
                || previous.RestoredKnown != known || previous.RestoredOn != on))
            {
                KneeRigPlugin.LogRuntime("[Ref] id=" + eb.GetInstanceID()
                    + " beforeOn=0x" + bypass.BeforeOn.ToString("X5", CultureInfo.InvariantCulture)
                    + " verifiedOff=0x" + bypass.VerifiedOff.ToString("X5", CultureInfo.InvariantCulture)
                    + " failed=0x" + bypass.Failed.ToString("X5", CultureInfo.InvariantCulture)
                    + " restoredOn=0x" + on.ToString("X5", CultureInfo.InvariantCulture)
                    + " requested=" + requested + " writable=" + writable);
            }
        }

        private static void RecordCommit(BoneMap map, RigRegions regions, CommitSource source, RigRegions effective)
        {
            CharacterProfile profile = map.Profile;
            bool hasProfile = profile != null;
            map.LastCommit.Source = source;
            map.LastCommit.Frame = Time.frameCount;
            map.LastCommit.Sequence++;
            map.LastCommit.RootGeneration = map.Shapes != null ? map.Shapes.Generation : 0;
            map.LastCommit.Global = _enabledRegions;
            map.LastCommit.Profile = hasProfile ? profile.Regions : RigRegions.None;
            map.LastCommit.HasProfile = hasProfile;
            map.LastCommit.Effective = effective;
            map.LastCommit.Active = map.ActiveRegions;
            map.LastCommit.Written = regions;
            map.LastCommit.RestHipL = GetRestHipRotation(map.L);
            map.LastCommit.RestHipR = GetRestHipRotation(map.R);
        }

        private static Quaternion GetRestHipRotation(SideMap side)
        {
            return side.Rig != null && side.Rig.Built ? side.Rig.RestHipRot : side.BaseHipRot;
        }

        // UI and dump must not refresh settings, rebuild meshes or read the flags
        // suppressed by the current ExpressionBone pass. All returns are literals.
        internal static string GetKneeGate(int characterId, bool left)
        {
            if (KneeRigPlugin.Enabled == null) return "Unknown";
            if (!KneeRigPlugin.Enabled.Value) return "Disabled";
            if (characterId == 0) return "Unknown";
            RigRegions knee = left ? RigRegions.KneeL : RigRegions.KneeR;
            CharacterProfile profile;
            if (TryGetProfile(characterId, out profile))
            {
                if ((profile.Regions & knee) == 0) return "Off";
            }
            else if ((KneeRigPlugin.GetEnabledRegions() & knee) == 0) return "Off";
            if (KneeRigPlugin.AbmxBindingFailed) return "AbmxUnavailable";

            BoneMap map;
            if (!_maps.TryGetValue(characterId, out map) || map == null || map.Chara == null) return "Unknown";
            if (map.MeshRoot == null || !map.Chara.loadEnd) return "NotReady";
            if ((map.ActiveRegions & knee) == 0) return "NotReady";
            SideMap side = left ? map.L : map.R;
            if (side == null || side.Skin == null) return "NotReady";
            string body = side.Skin.BodyBindingState();
            if (body == "NoNamedBody") return "Unknown";
            return body == "Bound" || body == "Waiting" ? body : "NotReady";
        }

        private static void AppendKneeProfile(StringBuilder sb, SideMap side)
        {
            if (side == null || side.Skin == null) return;
            side.Skin.AppendBodyDiagnostic(sb, side.Side);
            if (side.Rig == null || !side.Rig.Built) return;
            KneeEnvelope p = side.Skin.Envelope;
            if (p == null) return;
            sb.AppendFormat(CultureInfo.InvariantCulture,
                "RIG_KNEE side={0} samples={1},{2} bindBackMm={3:F2},{4:F2} depthRatio={5:F4},{6:F4} gain={7:F3}",
                side.Side, p.UpperCount, p.LowerCount, p.Upper * 1000f, p.Lower * 1000f,
                side.Rig.RzHip, side.Rig.CalfDepthRatio, side.Rig.CachedFoldGain).AppendLine();
        }

        internal static void AppendCommitDiagnostic(StringBuilder sb, ChaControl cha)
        {
            BoneMap map;
            int id = cha.GetInstanceID();
            sb.Append("RIG_KNEE_GATE L=").Append(GetKneeGate(id, true))
                .Append(" R=").Append(GetKneeGate(id, false)).AppendLine();
            if (!_maps.TryGetValue(id, out map))
            {
                ShapeRoot shapes = ShapeRegistry.Find(cha);
                sb.Append("RIG_COMMIT source=None rootGen=").Append(shapes != null ? shapes.Generation : 0)
                    .Append(" reload=").Append(IsReloading(id)).Append(" loadEnd=").Append(cha.loadEnd);
                if (shapes == null) sb.Append(" seed=MissingSeed");
                sb.AppendLine();
                return;
            }
            AppendKneeProfile(sb, map.L);
            AppendKneeProfile(sb, map.R);
            AppendTorsoDiagnostic(sb, map.Shapes, ShapeBone.Waist1);
            AppendTorsoDiagnostic(sb, map.Shapes, ShapeBone.Spine1);
            AppendTorsoDiagnostic(sb, map.Shapes, ShapeBone.Spine2);
            CommitDiagnostic d = map.LastCommit;
            ExpressionDiagnostic eb = map.LastExpression;
            sb.AppendFormat(CultureInfo.InvariantCulture,
                "RIG_COMMIT source={0} frame={1} dumpFrame={10} releaseFrame={11} sequence={2} rootGen={3} global={4} profile={5} effective={6} active={7} written={8} activeNow={9}",
                d.Source, d.Frame, d.Sequence, d.Sequence != 0 ? d.RootGeneration : (map.Shapes != null ? map.Shapes.Generation : 0), d.Global,
                d.HasProfile ? d.Profile.ToString() : "(global)", d.Effective, d.Active, d.Written, map.ActiveRegions,
                Time.frameCount, map.Frame.LastReleaseFrame).AppendLine();
            sb.AppendFormat(CultureInfo.InvariantCulture,
                "RIG_EB frame={0} known=0x{1:X5} beforeOn=0x{2:X5} verifiedOff=0x{3:X5} failed=0x{4:X5} restoredKnown=0x{5:X5} restoredOn=0x{6:X5} requested={7} writable={8}",
                eb.Frame, eb.Known, eb.BeforeOn, eb.VerifiedOff, eb.Failed, eb.RestoredKnown, eb.RestoredOn,
                eb.Requested, eb.Writable).AppendLine();
            RigRegions missing = MissingShapeRegions(map, GetEffectiveRegionsFor(id));
            if (missing != RigRegions.None || map.MissingSeeds != RigRegions.None)
                sb.Append("RIG_SHAPE MissingSeed=").Append(missing)
                    .Append(" lastPrepareMissing=").Append(map.MissingSeeds).AppendLine();
            sb.AppendLine("RIG_EB_BITS 0..17=KneeL,KneeR,CalfL,CalfR,ThighL,ThighR,UpperarmL,ElboL,ForearmL,HandL,UpperarmR,ElboR,ForearmR,HandR,ShoulderL,ShoulderR,LegL,LegR");
            AppendHipSideDiagnostic(sb, map.L, (d.Written & RigRegions.HipL) != 0,
                d.Sequence == 0 ? GetRestHipRotation(map.L) : d.RestHipL);
            AppendHipSideDiagnostic(sb, map.R, (d.Written & RigRegions.HipR) != 0,
                d.Sequence == 0 ? GetRestHipRotation(map.R) : d.RestHipR);
            if ((d.Written & (RigRegions.HipL | RigRegions.HipR)) != 0 && map.L.WaistS2 != null)
            {
                Quaternion end = map.L.WaistS2.localRotation;
                sb.AppendFormat(CultureInfo.InvariantCulture,
                    "RIG_WAIST2 qW2={0} EndOfFrame={1} EndOfFrameResidual(R={2:G9})",
                    FormatRotation(d.Waist2Rotation), FormatRotation(end), RotationResidual(d.Waist2Rotation, end)).AppendLine();
            }
        }

        private static void AppendTorsoDiagnostic(StringBuilder sb, ShapeRoot root, ShapeBone index)
        {
            if (root == null) return;
            ShapeSlot slot = root.Slots[(int)index];
            if (slot.Target == null) return;
            TorsoAdjustment layer = root.TorsoFor(index);
            sb.Append("RIG_TORSO name=").Append(ShapeRegistry.NameOf(index)).Append(" applied=").Append(layer.Applied ? 1 : 0);
            AppendTrs(sb, " ShapeBody", slot.Shape);
            if (layer.Applied)
            {
                sb.Append(" frame=").Append(layer.Frame);
                AppendTrs(sb, " Input", layer.Input);
                AppendTrs(sb, " PoseDelta", layer.Delta);
                AppendTrs(sb, " Committed", layer.Output);
            }
            AppendTrs(sb, " EndOfFrame", LocalTrs.Read(slot.Target));
            if (index == ShapeBone.Waist1)
                sb.Append(" somaComposed=").Append(layer.Applied && layer.SomaFrame == Time.frameCount ? 1 : 0);
            sb.AppendLine();
        }

        private static void AppendHipSideDiagnostic(StringBuilder sb, SideMap side, bool committed, Quaternion rest)
        {
            sb.Append("RIG_HIP side=").Append(side.Side).Append(" RestHipRot=").AppendLine(FormatRotation(rest));
            if (committed)
            {
                AppendHipBoneDiagnostic(sb, side.LegS, side.LegDiagnostic);
                AppendHipBoneDiagnostic(sb, side.SiriD, side.SiriDiagnostic);
                return;
            }
            AppendUnwrittenBone(sb, side.Shapes, side.LegSlot, side.LegS);
            AppendUnwrittenBone(sb, side.Shapes, side.SiriSlot, side.SiriD);
        }

        private static void AppendUnwrittenBone(StringBuilder sb, ShapeRoot shapes, ShapeBone index, Transform bone)
        {
            sb.Append("RIG_HIP_BONE name=").Append(ShapeRegistry.NameOf(index));
            if (shapes != null && shapes.Has(index, bone, TrsChannels.None))
            {
                ShapeSlot slot = shapes.Slots[(int)index];
                sb.Append(" BaseSource=").Append(slot.Source).Append(" revision=").Append(slot.ShapeRevision);
                AppendTrs(sb, " Base", slot.CurrentEffective);
            }
            else sb.Append(" BaseSource=MissingSeed");
            sb.Append(" PoseDelta=none Committed=none");
            if (bone != null) AppendTrs(sb, " EndOfFrame", LocalTrs.Read(bone));
            sb.AppendLine();
        }

        private static void AppendHipBoneDiagnostic(StringBuilder sb, Transform bone, HipBoneDiagnostic d)
        {
            if (bone == null || d.Source == ShapeSource.MissingSeed) return;
            LocalTrs end = LocalTrs.Read(bone);
            Vector3 expectedScale = Vector3.Scale(d.Base.S, d.Delta.S);
            Quaternion expectedRot = d.Base.R * d.Delta.R;
            sb.AppendFormat(CultureInfo.InvariantCulture, "RIG_HIP_BONE name={0} BaseSource={1} revision={2}",
                bone.name, d.Source, d.Revision);
            AppendTrs(sb, " Base", d.Base);
            AppendTrs(sb, " PoseDelta", d.Delta);
            AppendTrs(sb, " Committed", d.Committed);
            AppendTrs(sb, " EndOfFrame", end);
            sb.AppendFormat(CultureInfo.InvariantCulture,
                " FormulaResidual(P={0},R={1:G9},S={2}) EndOfFrameResidual(P={3},R={4:G9},S={5})",
                FormatVector(d.Committed.P - (d.Base.P + d.Delta.P)), RotationResidual(expectedRot, d.Committed.R),
                FormatVector(d.Committed.S - expectedScale), FormatVector(end.P - d.Committed.P),
                RotationResidual(end.R, d.Committed.R), FormatVector(end.S - d.Committed.S)).AppendLine();
        }

        private static float RotationResidual(Quaternion a, Quaternion b)
        {
            return Mathf.Max(0f, 1f - Mathf.Abs(Quaternion.Dot(a, b)));
        }

        private static void AppendTrs(StringBuilder sb, string label, LocalTrs trs)
        {
            sb.Append(label).Append("(P=").Append(FormatVector(trs.P))
                .Append(",R=").Append(FormatRotation(trs.R)).Append(",S=").Append(FormatVector(trs.S)).Append(')');
        }

        private static string FormatVector(Vector3 v)
        {
            return string.Format(CultureInfo.InvariantCulture, "({0:G9},{1:G9},{2:G9})", v.x, v.y, v.z);
        }

        private static string FormatRotation(Quaternion q)
        {
            return string.Format(CultureInfo.InvariantCulture, "({0:G9},{1:G9},{2:G9},{3:G9})", q.x, q.y, q.z, q.w);
        }

    }
}
