using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using UnityEngine;

namespace KK_KneeRig
{
    internal static partial class DumpTool
    {
        private static string GetDumpDir()
        {
            string root = BepInEx.Paths.GameRootPath;
            if (string.IsNullOrEmpty(root)) return @"E:\ai\kk\live_dumps";
            return Path.Combine(root, "dump");
        }

        private static readonly FieldInfo EbLegL = typeof(ExpressionBone).GetField("enableLegL", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        private static readonly FieldInfo EbThighL = typeof(ExpressionBone).GetField("enableThighL", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        private static readonly FieldInfo EbKneeL = typeof(ExpressionBone).GetField("enableKneeL", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        private static readonly FieldInfo EbCalfL = typeof(ExpressionBone).GetField("enableCalfL", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        private static readonly FieldInfo EbLegR = typeof(ExpressionBone).GetField("enableLegR", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        private static readonly FieldInfo EbThighR = typeof(ExpressionBone).GetField("enableThighR", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        private static readonly FieldInfo EbKneeR = typeof(ExpressionBone).GetField("enableKneeR", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        private static readonly FieldInfo EbCalfR = typeof(ExpressionBone).GetField("enableCalfR", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        private static readonly FieldInfo EbShoulderL = typeof(ExpressionBone).GetField("enableShoulderL", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        private static readonly FieldInfo EbUpperarmL = typeof(ExpressionBone).GetField("enableUpperarmL", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        private static readonly FieldInfo EbElboL = typeof(ExpressionBone).GetField("enableElboL", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        private static readonly FieldInfo EbForearmL = typeof(ExpressionBone).GetField("enableForearmL", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        private static readonly FieldInfo EbHandL = typeof(ExpressionBone).GetField("enableHandL", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        private static readonly FieldInfo EbShoulderR = typeof(ExpressionBone).GetField("enableShoulderR", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        private static readonly FieldInfo EbUpperarmR = typeof(ExpressionBone).GetField("enableUpperarmR", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        private static readonly FieldInfo EbElboR = typeof(ExpressionBone).GetField("enableElboR", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        private static readonly FieldInfo EbForearmR = typeof(ExpressionBone).GetField("enableForearmR", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        private static readonly FieldInfo EbHandR = typeof(ExpressionBone).GetField("enableHandR", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);

        private static readonly string[] KeyBoneNames = new string[]
        {
            "cf_j_waist01", "cf_j_waist02", "cf_j_spine01", "cf_j_spine02", "cf_j_spine03",
            "cf_s_waist01", "cf_s_waist02", "cf_s_spine01", "cf_s_spine02", "cf_s_spine03",
            "cf_d_siri_L", "cf_d_siri_R", "cf_s_leg_L", "cf_s_leg_R",
            "cf_j_thigh00_L", "cf_d_thigh01_L", "cf_d_thigh02_L", "cf_d_thigh03_L",
            "cf_s_thigh01_L", "cf_s_thigh02_L", "cf_s_thigh03_L",
            "cf_j_leg01_L", "cf_s_leg01_L", "cf_d_leg02_L", "cf_d_leg03_L",
            "cf_s_leg02_L", "cf_s_leg03_L", "cf_j_leg03_L",
            "cf_j_foot_L", "cf_j_toes_L",
            "cf_d_kneeF_L", "cf_s_kneeB_L",
            "cf_j_thigh00_R", "cf_d_thigh01_R", "cf_d_thigh02_R", "cf_d_thigh03_R",
            "cf_s_thigh01_R", "cf_s_thigh02_R", "cf_s_thigh03_R",
            "cf_j_leg01_R", "cf_s_leg01_R", "cf_d_leg02_R", "cf_d_leg03_R",
            "cf_s_leg02_R", "cf_s_leg03_R", "cf_j_leg03_R",
            "cf_j_foot_R", "cf_j_toes_R",
            "cf_d_kneeF_R", "cf_s_kneeB_R",
            "cf_j_shoulder_L", "cf_d_shoulder02_L", "cf_s_shoulder02_L",
            "cf_j_arm00_L", "cf_d_arm01_L", "cf_d_arm02_L", "cf_d_arm03_L",
            "cf_s_arm01_L", "cf_s_arm02_L", "cf_s_arm03_L",
            "cf_j_forearm01_L", "cf_s_forearm01_L", "cf_d_forearm02_L", "cf_s_forearm02_L",
            "cf_s_elbo_L", "cf_s_elboback_L",
            "cf_d_wrist_L", "cf_s_wrist_L", "cf_d_hand_L", "cf_j_hand_L", "cf_s_hand_L",
            "cf_j_shoulder_R", "cf_d_shoulder02_R", "cf_s_shoulder02_R",
            "cf_j_arm00_R", "cf_d_arm01_R", "cf_d_arm02_R", "cf_d_arm03_R",
            "cf_s_arm01_R", "cf_s_arm02_R", "cf_s_arm03_R",
            "cf_j_forearm01_R", "cf_s_forearm01_R", "cf_d_forearm02_R", "cf_s_forearm02_R",
            "cf_s_elbo_R", "cf_s_elboback_R",
            "cf_d_wrist_R", "cf_s_wrist_R", "cf_d_hand_R", "cf_j_hand_R", "cf_s_hand_R"
        };

        internal static string DumpAll()
        {
            return DumpWithTrace(null);
        }

        internal static string DumpWithTrace(string trace)
        {
            try
            {
                string dumpDir = GetDumpDir();
                Directory.CreateDirectory(dumpDir);
                ChaControl[] allCharas = UnityEngine.Object.FindObjectsOfType<ChaControl>();
                List<ChaControl> characters = new List<ChaControl>();
                if (allCharas != null)
                {
                    for (int i = 0; i < allCharas.Length; i++)
                    {
                        ChaControl c = allCharas[i];
                        if (c != null && c.gameObject.activeInHierarchy)
                            characters.Add(c);
                    }
                }
                characters.Sort(CompareCharas);

                StringBuilder sb = new StringBuilder(1024 * 256);
                sb.AppendLine("# " + KneeRigPlugin.PluginName + " Live Dump v2");
                sb.AppendLine("TIMESTAMP " + DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss.fff", CultureInfo.InvariantCulture));
                sb.AppendLine("PLUGIN enabled=" + BoolStr(KneeRigPlugin.Enabled != null && KneeRigPlugin.Enabled.Value)
                    + JointFlags(KneeRigPlugin.GetEnabledRegions()));
                sb.AppendLine("CFG autoClavicleStrength=" + FmtCfg(KneeRigPlugin.AutoClavicleStrength)
                    + " autoClaviclePinHand=" + FmtBoolCfg(KneeRigPlugin.AutoClaviclePinHand)
                    + " crotchAntiClipGain=" + FmtCfg(KneeRigPlugin.CrotchAntiClipGain)
                    + " garmentAntiClipGain=" + FmtCfg(KneeRigPlugin.GarmentAntiClipGain)
                    + " elbowAntiClipGain=" + FmtCfg(KneeRigPlugin.ElbowAntiClipGain)
                    + " thighShelfGain=" + FmtCfg(KneeRigPlugin.ThighShelfGain)
                    + " hipJcmGain=" + FmtCfg(KneeRigPlugin.HipJcmGain)
                    + " hipFoldStrength=" + FmtCfg(KneeRigPlugin.HipFoldStrength)
                    + " hipPullStrength=" + FmtCfg(KneeRigPlugin.HipPullStrength));
                sb.AppendLine("CFG kneeFoldGain=" + FmtCfg(KneeRigPlugin.KneeFoldGain)
                    + " kneeRearFit=" + FmtBoolCfg(KneeRigPlugin.KneeRearFit)
                    + " kneeCreaseFit=" + FmtBoolCfg(KneeRigPlugin.KneeCreaseFit)
                    + " kneeSmoothMotion=" + FmtBoolCfg(KneeRigPlugin.KneeSmoothMotion)
                    + " kneeRearContour=" + FmtBoolCfg(KneeRigPlugin.KneeRearContour)
                    + " supportManyBones=" + FmtBoolCfg(KneeRigPlugin.HcSupportManyBones)
                    + " sockTransferFromBody=" + FmtBoolCfg(KneeRigPlugin.SockTransferFromBody)
                    + " keepMeshCache=" + FmtBoolCfg(KneeRigPlugin.SafeWarpKeepAlive));

                AppendInventory(sb);
                DumpHistory.Append(sb);
                if (trace != null) sb.Append(trace);
                string firstLabel = "nochar";
                bool pickedActiveLabel = false;
                int totalSmrs = 0;

                for (int ci = 0; ci < characters.Count; ci++)
                {
                    ChaControl c = characters[ci];
                    string charName = GetCharaName(c);
                    ExpressionBone eb = c.expression;

                    Transform[] allTransforms = c.transform.GetComponentsInChildren<Transform>(true);
                    Dictionary<string, Transform> boneDict = new Dictionary<string, Transform>(StringComparer.Ordinal);
                    List<Transform> kbBones = new List<Transform>();
                    for (int ti = 0; ti < allTransforms.Length; ti++)
                    {
                        Transform t = allTransforms[ti];
                        if (t == null || t.name == null) continue;
                        if (!boneDict.ContainsKey(t.name)) boneDict[t.name] = t;
                        if (t.name.StartsWith("KB_", StringComparison.Ordinal))
                            kbBones.Add(t);
                    }
                    if (eb != null && eb.dictBone != null)
                    {
                        foreach (KeyValuePair<int, Transform> kv in eb.dictBone)
                        {
                            if (kv.Value != null && kv.Value.name != null && !boneDict.ContainsKey(kv.Value.name))
                                boneDict[kv.Value.name] = kv.Value;
                        }
                    }

                    float kneeAngL = ComputeKneeAngle(boneDict, "L");
                    float kneeAngR = ComputeKneeAngle(boneDict, "R");
                    float flexL = kneeAngL < 0f ? -1f : Mathf.Clamp(180f - kneeAngL, 0f, 180f);
                    float flexR = kneeAngR < 0f ? -1f : Mathf.Clamp(180f - kneeAngR, 0f, 180f);
                    float elbAngL = ComputeElbowAngle(boneDict, "L");
                    float elbAngR = ComputeElbowAngle(boneDict, "R");
                    float elbFlexL = elbAngL < 0f ? -1f : Mathf.Clamp(180f - elbAngL, 0f, 180f);
                    float elbFlexR = elbAngR < 0f ? -1f : Mathf.Clamp(180f - elbAngR, 0f, 180f);

                    string curLabel;
                    {
                        bool en = KneeRigPlugin.Enabled != null && KneeRigPlugin.Enabled.Value;
                        int jc = c.enableExpression ? 1 : 0;
                        int fL = flexL >= 0f ? Mathf.RoundToInt(flexL) : 0;
                        int fR = flexR >= 0f ? Mathf.RoundToInt(flexR) : 0;
                        curLabel = string.Format(CultureInfo.InvariantCulture,
                            "{0}_jc{1}_L{2}_R{3}",
                            en ? "on" : "off", jc, fL, fR);
                        if (ci == 0) firstLabel = curLabel;
                    }

                    sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "CHAR_BEGIN index={0} name=\"{1}\" obj=\"{2}\" id={3} enableExpression={4} ebEnable={5} ebLegL={6} ebThighL={7} ebKneeL={8} ebCalfL={9} ebLegR={10} ebThighR={11} ebKneeR={12} ebCalfR={13} ebShoulderL={14} ebUpperarmL={15} ebElboL={16} ebForearmL={17} ebHandL={18} ebShoulderR={19} ebUpperarmR={20} ebElboR={21} ebForearmR={22} ebHandR={23} flexL={24:F3} flexR={25:F3} kneeAngleL={26:F3} kneeAngleR={27:F3} elbFlexL={28:F3} elbFlexR={29:F3} elbowAngleL={30:F3} elbowAngleR={31:F3}",
                        ci, Sanitize(charName), Sanitize(c.name), c.GetInstanceID(),
                        BoolStr(c.enableExpression),
                        BoolStr(eb != null && eb.enable),
                        BoolStr(ReadEbBool(eb, EbLegL)),
                        BoolStr(ReadEbBool(eb, EbThighL)),
                        BoolStr(ReadEbBool(eb, EbKneeL)),
                        BoolStr(ReadEbBool(eb, EbCalfL)),
                        BoolStr(ReadEbBool(eb, EbLegR)),
                        BoolStr(ReadEbBool(eb, EbThighR)),
                        BoolStr(ReadEbBool(eb, EbKneeR)),
                        BoolStr(ReadEbBool(eb, EbCalfR)),
                        BoolStr(ReadEbBool(eb, EbShoulderL)),
                        BoolStr(ReadEbBool(eb, EbUpperarmL)),
                        BoolStr(ReadEbBool(eb, EbElboL)),
                        BoolStr(ReadEbBool(eb, EbForearmL)),
                        BoolStr(ReadEbBool(eb, EbHandL)),
                        BoolStr(ReadEbBool(eb, EbShoulderR)),
                        BoolStr(ReadEbBool(eb, EbUpperarmR)),
                        BoolStr(ReadEbBool(eb, EbElboR)),
                        BoolStr(ReadEbBool(eb, EbForearmR)),
                        BoolStr(ReadEbBool(eb, EbHandR)),
                        flexL, flexR, kneeAngL, kneeAngR,
                        elbFlexL, elbFlexR, elbAngL, elbAngR) + JointFlags(RigDriver.GetActiveRegions(eb, c)));

                    RigDriver.AppendCommitDiagnostic(sb, c);
                    try { RigDriver.AppendBoneSources(sb, c); AppendTargets(sb, c); }
                    catch (Exception e) { sb.AppendLine("DIAG_ERROR section=boneSources error=" + e.GetType().Name); }
                    Dictionary<Transform, bool> dumpedBones = new Dictionary<Transform, bool>();
                    for (int bi = 0; bi < KeyBoneNames.Length; bi++)
                    {
                        Transform bt;
                        if (boneDict.TryGetValue(KeyBoneNames[bi], out bt) && bt != null && !dumpedBones.ContainsKey(bt))
                        {
                            dumpedBones[bt] = true;
                            AppendBone(sb, bt);
                        }
                    }
                    kbBones.Sort(CompareTransforms);
                    for (int bi = 0; bi < kbBones.Count; bi++)
                    {
                        Transform bt = kbBones[bi];
                        if (bt != null && !dumpedBones.ContainsKey(bt))
                        {
                            dumpedBones[bt] = true;
                            AppendBone(sb, bt);
                        }
                    }

                    int charSmrs = 0;
                    SkinnedMeshRenderer[] smrs = c.transform.GetComponentsInChildren<SkinnedMeshRenderer>(true);
                    Array.Sort(smrs, CompareSmrs);
                    for (int si = 0; si < smrs.Length; si++)
                    {
                        SkinnedMeshRenderer smr = smrs[si];
                        if (smr != null && smr.gameObject.activeInHierarchy && smr.enabled && smr.sharedMesh == null)
                            sb.AppendLine("MESH_ALERT reason=NoMesh smrId=" + smr.GetInstanceID() + " name=\"" + Sanitize(smr.name) + "\"");
                        if (smr == null) continue;
                        int start = sb.Length;
                        try
                        {
                            if (!ShouldDumpSmr(smr)) continue;
                            if (AppendSmr(sb, smr, c.transform))
                            {
                                totalSmrs++;
                                charSmrs++;
                                continue;
                            }
                        }
                        catch (Exception e)
                        {
                            sb.Length = start;
                            sb.AppendLine("DIAG_ERROR section=bake error=" + e.GetType().Name);
                        }
                        sb.AppendLine("MESH_ALERT reason=BakeFailed smrId=" + smr.GetInstanceID());
                        try { AppendSmrSkinDiag(sb, smr); }
                        catch (Exception e) { sb.AppendLine("DIAG_ERROR section=skin error=" + e.GetType().Name); }
                    }
                    if (!pickedActiveLabel && charSmrs > 0)
                    {
                        firstLabel = curLabel;
                        pickedActiveLabel = true;
                    }

                    sb.AppendLine("CHAR_END");
                }

                string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
                string fileName = "dump_" + stamp + "_" + firstLabel + ".txt";
                string outPath = Path.Combine(dumpDir, fileName);
                if (File.Exists(outPath))
                {
                    stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss_fff", CultureInfo.InvariantCulture);
                    outPath = Path.Combine(dumpDir, "dump_" + stamp + "_" + firstLabel + ".txt");
                }

                File.WriteAllText(outPath, sb.ToString(), Encoding.UTF8);
                if (KneeRigPlugin.Log != null)
                {
                    KneeRigPlugin.Log.LogInfo(string.Format(CultureInfo.InvariantCulture,
                        "[Dump] Saved {0} (characters={1}, smrs={2})",
                        outPath, characters.Count, totalSmrs));
                }
                return outPath;
            }
            catch (Exception e)
            {
                if (KneeRigPlugin.Log != null)
                    KneeRigPlugin.Log.LogError("[Dump] Failed: " + e.Message);
                return null;
            }
        }

        private static bool ShouldDumpSmr(SkinnedMeshRenderer smr)
        {
            if (smr == null || smr.sharedMesh == null) return false;
            if (!smr.gameObject.activeInHierarchy || !smr.enabled) return false;
            string n = smr.name ?? "";
            if (string.Equals(n, "o_body_a", StringComparison.OrdinalIgnoreCase)
                || n.IndexOf("o_body", StringComparison.OrdinalIgnoreCase) >= 0)
                return true;
            Transform[] bones = smr.bones;
            if (bones != null)
            {
                for (int i = 0; i < bones.Length; i++)
                {
                    Transform b = bones[i];
                    if (b == null || b.name == null) continue;
                    string bn = b.name;
                    if (bn.StartsWith("cf_s_leg", StringComparison.OrdinalIgnoreCase)
                        || bn.StartsWith("cf_j_leg", StringComparison.OrdinalIgnoreCase)
                        || bn.StartsWith("cf_s_thigh", StringComparison.OrdinalIgnoreCase)
                        || bn.StartsWith("cf_j_foot", StringComparison.OrdinalIgnoreCase)
                        || bn.StartsWith("cf_s_arm", StringComparison.OrdinalIgnoreCase)
                        || bn.StartsWith("cf_j_arm", StringComparison.OrdinalIgnoreCase)
                        || bn.StartsWith("cf_s_forearm", StringComparison.OrdinalIgnoreCase)
                        || bn.StartsWith("cf_j_forearm", StringComparison.OrdinalIgnoreCase)
                        || bn.StartsWith("cf_s_wrist", StringComparison.OrdinalIgnoreCase)
                        || bn.StartsWith("cf_s_elbo", StringComparison.OrdinalIgnoreCase)
                        || bn.StartsWith("cf_s_hand", StringComparison.OrdinalIgnoreCase))
                        return true;
                }
            }
            return false;
        }

        private static bool AppendSmr(StringBuilder sb, SkinnedMeshRenderer smr, Transform charRoot)
        {
            Mesh baked = new Mesh();
            try
            {
                smr.BakeMesh(baked);
                Vector3[] bVerts = baked.vertices;
                int[] tris = baked.triangles;
                if (bVerts == null || bVerts.Length == 0) return false;

                Transform st = smr.transform;
                Matrix4x4 noScaleMat = Matrix4x4.TRS(st.position, st.rotation, Vector3.one);
                Matrix4x4 l2wMat = st.localToWorldMatrix;

                float errNoScale;
                float errWithScale;
                MeasureBakeScaleError(smr, bVerts, noScaleMat, l2wMat, out errNoScale, out errWithScale);

                bool useWithScale = false;
                if ((st.lossyScale - Vector3.one).sqrMagnitude > 1e-6f
                    && errWithScale >= 0f && errNoScale >= 0f
                    && errWithScale < errNoScale * 0.1f)
                {
                    useWithScale = true;
                }
                Matrix4x4 conv = useWithScale ? l2wMat : noScaleMat;
                string convMode = useWithScale ? "withScale" : "noScale";

                int triCount = tris != null ? (tris.Length / 3) : 0;
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "SMR_BEGIN name=\"{0}\" path=\"{1}\" verts={2} tris={3} convertMode={4} errNoScale={5:F6} errWithScale={6:F6} pos={7} rot={8} lossy={9} l2w={10}",
                    Sanitize(smr.name),
                    Sanitize(GetRelPath(st, charRoot)),
                    bVerts.Length,
                    triCount,
                    convMode,
                    errNoScale,
                    errWithScale,
                    FmtVec3(st.position),
                    FmtQuat(st.rotation),
                    FmtVec3(st.lossyScale),
                    FmtMat4(l2wMat)));

                AppendSmrSkinDiag(sb, smr);

                for (int i = 0; i < bVerts.Length; i++)
                {
                    Vector3 w = conv.MultiplyPoint3x4(bVerts[i]);
                    sb.Append("v ")
                      .Append(w.x.ToString("F6", CultureInfo.InvariantCulture)).Append(' ')
                      .Append(w.y.ToString("F6", CultureInfo.InvariantCulture)).Append(' ')
                      .Append(w.z.ToString("F6", CultureInfo.InvariantCulture)).AppendLine();
                }

                if (tris != null)
                {
                    for (int i = 0; i + 2 < tris.Length; i += 3)
                    {
                        sb.Append("t ")
                          .Append(tris[i]).Append(' ')
                          .Append(tris[i + 1]).Append(' ')
                          .Append(tris[i + 2]).AppendLine();
                    }
                }

                sb.AppendLine("SMR_END");
                return true;
            }
            finally
            {
                UnityEngine.Object.Destroy(baked);
            }
        }

        private static void AppendSmrSkinDiag(StringBuilder sb, SkinnedMeshRenderer smr)
        {
            Mesh shared = smr != null ? smr.sharedMesh : null;
            Transform[] bones = smr != null ? smr.bones : null;
            int bLen = bones != null ? bones.Length : -1;
            Matrix4x4[] bp = (shared != null && shared.isReadable) ? shared.bindposes : null;
            int bpLen = bp != null ? bp.Length : -1;
            int nullBones = 0;
            int[] kneeSlots = { -1, -1, -1, -1 };
            int[] kneeVerts = new int[4];
            bool readWeights = false;
            StringBuilder kbSlots = new StringBuilder();
            if (bones != null)
            {
                for (int i = 0; i < bones.Length; i++)
                {
                    if (bones[i] == null) { nullBones++; continue; }
                    string bn = bones[i].name;
                    if (bn != null && bn.StartsWith("KB_", StringComparison.Ordinal))
                    {
                        if (kbSlots.Length > 0) kbSlots.Append(',');
                        kbSlots.Append(i).Append(':').Append(bn);
                        if (bn == "KB_KneeF_L") kneeSlots[0] = i;
                        else if (bn == "KB_KneeB_L") kneeSlots[1] = i;
                        else if (bn == "KB_KneeF_R") kneeSlots[2] = i;
                        else if (bn == "KB_KneeB_R") kneeSlots[3] = i;
                    }
                }
            }
            int oobVerts = 0;
            int nullRefVerts = 0;
            if (shared != null && shared.isReadable && bones != null)
            {
                BoneWeight[] bw = shared.boneWeights;
                if (bw != null)
                {
                    readWeights = bw.Length > 0;
                    for (int v = 0; v < bw.Length; v++)
                    {
                        BoneWeight w = bw[v];
                        for (int j = 0; j < kneeSlots.Length; j++)
                            if (kneeSlots[j] >= 0 && HcSkin.SlotWeight(w, kneeSlots[j]) > 1e-4f) kneeVerts[j]++;
                        bool oob = false, nref = false;
                        if (w.weight0 > 1e-4f) { if (w.boneIndex0 < 0 || w.boneIndex0 >= bLen) oob = true; else if (bones[w.boneIndex0] == null) nref = true; }
                        if (w.weight1 > 1e-4f) { if (w.boneIndex1 < 0 || w.boneIndex1 >= bLen) oob = true; else if (bones[w.boneIndex1] == null) nref = true; }
                        if (w.weight2 > 1e-4f) { if (w.boneIndex2 < 0 || w.boneIndex2 >= bLen) oob = true; else if (bones[w.boneIndex2] == null) nref = true; }
                        if (w.weight3 > 1e-4f) { if (w.boneIndex3 < 0 || w.boneIndex3 >= bLen) oob = true; else if (bones[w.boneIndex3] == null) nref = true; }
                        if (oob) oobVerts++;
                        if (nref) nullRefVerts++;
                    }
                }
            }
            sb.AppendFormat(CultureInfo.InvariantCulture,
                "SMR_SKIN bonesLen={0} bpLen={1} nullBones={2} oobVerts={3} nullRefVerts={4} kbSlots=[{5}] smrId={6} meshId={7} kneeVertsLF_LB_RF_RB={8}\n",
                bLen, bpLen, nullBones, oobVerts, nullRefVerts, kbSlots.ToString(),
                smr != null ? smr.GetInstanceID() : 0, shared != null ? shared.GetInstanceID() : 0,
                readWeights ? string.Join(",", Array.ConvertAll(kneeVerts, v => v.ToString(CultureInfo.InvariantCulture))) : "NA");
            try { HcSkin.AppendMeshStatus(sb, smr, shared, bones, bp, kbSlots.Length != 0, oobVerts + nullRefVerts); }
            catch (Exception e) { sb.AppendLine("DIAG_ERROR section=mesh error=" + e.GetType().Name); }
        }

        private static void MeasureBakeScaleError(
            SkinnedMeshRenderer smr, Vector3[] bakedVerts,
            Matrix4x4 noScaleMat, Matrix4x4 l2wMat,
            out float minErrNoScale, out float minErrWithScale)
        {
            minErrNoScale = -1f;
            minErrWithScale = -1f;
            Mesh shared = smr.sharedMesh;
            if (shared == null || !shared.isReadable) return;
            Transform[] bones = smr.bones;
            if (bones == null || bones.Length == 0) return;
            Vector3[] srcVerts = shared.vertices;
            BoneWeight[] bw = shared.boneWeights;
            Matrix4x4[] bp = shared.bindposes;
            if (srcVerts == null || bw == null || bp == null) return;
            if (srcVerts.Length != bakedVerts.Length || bw.Length != bakedVerts.Length) return;

            int nb = bones.Length < bp.Length ? bones.Length : bp.Length;
            Matrix4x4[] bm = new Matrix4x4[nb];
            for (int i = 0; i < nb; i++)
                bm[i] = bones[i] != null ? (bones[i].localToWorldMatrix * bp[i]) : Matrix4x4.identity;

            int samples = 64;
            int step = Mathf.Max(1, bakedVerts.Length / samples);
            float bestNo = float.MaxValue;
            float bestWith = float.MaxValue;
            for (int v = 0; v < bakedVerts.Length; v += step)
            {
                BoneWeight w = bw[v];
                Vector3 p = srcVerts[v];
                Vector3 lbs = Vector3.zero;
                float wsum = 0f;
                if (w.weight0 > 0f && w.boneIndex0 >= 0 && w.boneIndex0 < nb) { lbs += bm[w.boneIndex0].MultiplyPoint3x4(p) * w.weight0; wsum += w.weight0; }
                if (w.weight1 > 0f && w.boneIndex1 >= 0 && w.boneIndex1 < nb) { lbs += bm[w.boneIndex1].MultiplyPoint3x4(p) * w.weight1; wsum += w.weight1; }
                if (w.weight2 > 0f && w.boneIndex2 >= 0 && w.boneIndex2 < nb) { lbs += bm[w.boneIndex2].MultiplyPoint3x4(p) * w.weight2; wsum += w.weight2; }
                if (w.weight3 > 0f && w.boneIndex3 >= 0 && w.boneIndex3 < nb) { lbs += bm[w.boneIndex3].MultiplyPoint3x4(p) * w.weight3; wsum += w.weight3; }
                if (wsum < 0.99f) continue;

                float eNo = (noScaleMat.MultiplyPoint3x4(bakedVerts[v]) - lbs).magnitude;
                float eWith = (l2wMat.MultiplyPoint3x4(bakedVerts[v]) - lbs).magnitude;
                if (eNo < bestNo) bestNo = eNo;
                if (eWith < bestWith) bestWith = eWith;
            }
            if (bestNo < float.MaxValue) minErrNoScale = bestNo;
            if (bestWith < float.MaxValue) minErrWithScale = bestWith;
        }

        private static void AppendBone(StringBuilder sb, Transform t)
        {
            string pname = t.parent != null ? t.parent.name : "(null)";
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "BONE {0} parent={1} pos={2} rot={3} lpos={4} lrot={5} lscale={6} lossy={7}",
                t.name,
                pname,
                FmtVec3(t.position),
                FmtQuat(t.rotation),
                FmtVec3(t.localPosition),
                FmtQuat(t.localRotation),
                FmtVec3(t.localScale),
                FmtVec3(t.lossyScale)));
        }

        private static float ComputeKneeAngle(Dictionary<string, Transform> dict, string side)
        {
            Transform hip, knee, ankle;
            if (!dict.TryGetValue("cf_j_thigh00_" + side, out hip) || hip == null) return -1f;
            if (!dict.TryGetValue("cf_j_leg01_" + side, out knee) || knee == null) return -1f;
            if (!dict.TryGetValue("cf_j_leg03_" + side, out ankle) || ankle == null) return -1f;
            Vector3 a = hip.position - knee.position;
            Vector3 b = ankle.position - knee.position;
            if (a.sqrMagnitude < 1e-10f || b.sqrMagnitude < 1e-10f) return -1f;
            return Vector3.Angle(a, b);
        }

        private static float ComputeElbowAngle(Dictionary<string, Transform> dict, string side)
        {
            Transform arm, elbo, hand;
            if (!dict.TryGetValue("cf_j_arm00_" + side, out arm) || arm == null) return -1f;
            if (!dict.TryGetValue("cf_j_forearm01_" + side, out elbo) || elbo == null) return -1f;
            if (!dict.TryGetValue("cf_j_hand_" + side, out hand) || hand == null) return -1f;
            Vector3 a = arm.position - elbo.position;
            Vector3 b = hand.position - elbo.position;
            if (a.sqrMagnitude < 1e-10f || b.sqrMagnitude < 1e-10f) return -1f;
            return Vector3.Angle(a, b);
        }

        private static bool ReadEbBool(ExpressionBone eb, FieldInfo fi)
        {
            if (eb == null || fi == null) return false;
            try { return (bool)fi.GetValue(eb); }
            catch (Exception) { return false; }
        }

        private static string GetCharaName(ChaControl c)
        {
            if (c == null) return "";
            if (c.chaFile != null && c.chaFile.parameter != null && !string.IsNullOrEmpty(c.chaFile.parameter.fullname))
                return c.chaFile.parameter.fullname;
            return c.name ?? "";
        }

        private static string GetRelPath(Transform t, Transform root)
        {
            if (t == null) return "";
            List<string> parts = new List<string>();
            Transform cur = t;
            int guard = 0;
            while (cur != null && cur != root && guard < 32)
            {
                parts.Add(cur.name);
                cur = cur.parent;
                guard++;
            }
            parts.Reverse();
            return string.Join("/", parts.ToArray());
        }

        private static string FmtCfg(BepInEx.Configuration.ConfigEntry<float> entry)
        {
            if (entry == null) return "0";
            return entry.Value.ToString("G7", CultureInfo.InvariantCulture);
        }

        private static string FmtBoolCfg(BepInEx.Configuration.ConfigEntry<bool> entry)
        {
            return BoolStr(entry != null && entry.Value);
        }

        private static string JointFlags(RigRegions regions)
        {
            return string.Format(CultureInfo.InvariantCulture,
                " kneeL={0} kneeR={1} armL={2} armR={3} shoulderL={4} shoulderR={5} autoClavicleL={6} autoClavicleR={7} hipL={8} hipR={9} waist={10} garmentAntiClip={11}",
                BoolStr((regions & RigRegions.KneeL) != 0), BoolStr((regions & RigRegions.KneeR) != 0),
                BoolStr((regions & RigRegions.ArmL) != 0), BoolStr((regions & RigRegions.ArmR) != 0),
                BoolStr((regions & RigRegions.ShoulderL) != 0), BoolStr((regions & RigRegions.ShoulderR) != 0),
                BoolStr((regions & RigRegions.AutoClavicleL) != 0), BoolStr((regions & RigRegions.AutoClavicleR) != 0),
                BoolStr((regions & RigRegions.HipL) != 0), BoolStr((regions & RigRegions.HipR) != 0),
                BoolStr((regions & RigRegions.Waist) != 0), BoolStr((regions & RigRegions.GarmentAntiClip) != 0));
        }

        private static string BoolStr(bool v) { return v ? "1" : "0"; }

        private static string Sanitize(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Replace('"', '\'').Replace('\r', ' ').Replace('\n', ' ');
        }

        private static string FmtVec3(Vector3 v)
        {
            return string.Format(CultureInfo.InvariantCulture, "{0:F6},{1:F6},{2:F6}", v.x, v.y, v.z);
        }

        private static string FmtQuat(Quaternion q)
        {
            return string.Format(CultureInfo.InvariantCulture, "{0:F6},{1:F6},{2:F6},{3:F6}", q.x, q.y, q.z, q.w);
        }

        private static string FmtMat4(Matrix4x4 m)
        {
            return string.Format(CultureInfo.InvariantCulture,
                "{0:F6},{1:F6},{2:F6},{3:F6},{4:F6},{5:F6},{6:F6},{7:F6},{8:F6},{9:F6},{10:F6},{11:F6},{12:F6},{13:F6},{14:F6},{15:F6}",
                m.m00, m.m01, m.m02, m.m03,
                m.m10, m.m11, m.m12, m.m13,
                m.m20, m.m21, m.m22, m.m23,
                m.m30, m.m31, m.m32, m.m33);
        }

        private static int CompareCharas(ChaControl a, ChaControl b)
        {
            if (a == null) return b == null ? 0 : 1;
            if (b == null) return -1;
            return a.GetInstanceID().CompareTo(b.GetInstanceID());
        }

        private static int CompareTransforms(Transform a, Transform b)
        {
            if (a == null) return b == null ? 0 : 1;
            if (b == null) return -1;
            return string.Compare(a.name, b.name, StringComparison.Ordinal);
        }

        private static int CompareSmrs(SkinnedMeshRenderer a, SkinnedMeshRenderer b)
        {
            if (a == null) return b == null ? 0 : 1;
            if (b == null) return -1;
            return string.Compare(a.name, b.name, StringComparison.Ordinal);
        }
    }
}
