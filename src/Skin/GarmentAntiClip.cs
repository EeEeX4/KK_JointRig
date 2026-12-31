using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace KK_KneeRig
{
    /// <summary>
    /// Procedural GPU BlendShape anti-clipping micro-push for tight garments:
    /// 1) Underwear / panties (`o_shorts*`, `bottoms*`, `swim*`, etc.): pushes crotch & inner
    ///    leg-opening smoothly outward (+3.8 mm) during deep hip flexion (55..125 deg), 0.0 mm at rest.
    /// 2) Stockings / tights (`Tights*`, `o_socks*`, etc.): pushes front patella apex smoothly
    ///    outward (+2.2 mm) during extreme knee flexion (115..155 deg), 0.0 mm below 115 deg.
    ///
    /// GPU BlendShapes are baked for an exclusive renderer and its current bind geometry.
    /// Per-frame updates only set the owning renderer's weights.
    /// </summary>
    internal class GarmentAntiClip
    {
        private const string BsCrotchL = "KK_AntiClip_Crotch_L";
        private const string BsCrotchR = "KK_AntiClip_Crotch_R";
        private const string BsKneeL = "KK_AntiClip_Knee_L";
        private const string BsKneeR = "KK_AntiClip_Knee_R";
        private const string BsElbowL = "KK_AntiClip_Elbow_L";
        private const string BsElbowR = "KK_AntiClip_Elbow_R";

        private const float MaxGain = 2.5f;
        private const float CrotchPushM = 0.0068f * MaxGain;
        private const float KneePushM = 0.0036f * MaxGain;
        private const float ElbowPushM = 0.0050f * MaxGain;

        private class Entry
        {
            public SkinnedMeshRenderer Smr;
            public Mesh Mesh;
            public bool BakeDeferred;
            public Transform RootBone;
            public int[] BindposeIndices;
            public Matrix4x4[] BindposeValues;
        }

        private struct SideGeometry
        {
            public int BindVersion;
            public float ThighLen;
            public Vector3 KneePosition, HipScale, KneeScale, AnkleScale, ParentScale;
            public int ArmBindVersion;
            public Vector3 ElbowInArm, ArmScale, ElbowScale, ArmParentScale;

            public bool SameAs(SideGeometry other)
            {
                return BindVersion == other.BindVersion && ThighLen == other.ThighLen
                    && KneePosition == other.KneePosition && HipScale == other.HipScale
                    && KneeScale == other.KneeScale && AnkleScale == other.AnkleScale
                    && ParentScale == other.ParentScale
                    && ArmBindVersion == other.ArmBindVersion && ElbowInArm == other.ElbowInArm
                    && ArmScale == other.ArmScale && ElbowScale == other.ElbowScale
                    && ArmParentScale == other.ArmParentScale;
            }
        }

        private readonly List<Entry> _entries = new List<Entry>();
        private readonly List<SkinnedMeshRenderer> _smrScratch = new List<SkinnedMeshRenderer>();
        private List<Matrix4x4> _bindposeScratch;
        private Transform _geometryOwner;
        private SideGeometry _leftGeometry, _rightGeometry;
        private static int _discoveryPhase;
        private readonly int _phase = HcSkin.AllocatePhase(ref _discoveryPhase);
        private int _nextScanFrame = -1;
        private bool _logged;

        private static SideGeometry ReadGeometry(SideMap side, ArmSideMap arm)
        {
            SideGeometry value = new SideGeometry();
            if (side != null)
            {
                value.BindVersion = side.Rig.BindVersion;
                value.ThighLen = side.Rig.ThighLen;
                if (side.Hip != null)
                {
                    value.HipScale = side.Hip.localScale;
                    if (side.Hip.parent != null) value.ParentScale = side.Hip.parent.localScale;
                }
                if (side.Knee != null)
                {
                    value.KneePosition = side.Knee.localPosition;
                    value.KneeScale = side.Knee.localScale;
                }
                if (side.Ankle != null) value.AnkleScale = side.Ankle.localScale;
            }

            if (arm != null)
            {
                value.ArmBindVersion = arm.Rig != null ? arm.Rig.BindVersion : 0;
                if (arm.Arm00 != null)
                {
                    value.ArmScale = arm.Arm00.localScale;
                    if (arm.Arm00.parent != null) value.ArmParentScale = arm.Arm00.parent.localScale;
                }
                if (arm.Elbow != null)
                {
                    value.ElbowScale = arm.Elbow.localScale;
                    value.ElbowInArm = ElbowInArm(arm);
                }
            }
            return value;
        }

        internal void Apply(BoneMap map, RigRegions regions, float hipFlexL, float hipFlexR,
            float kneeFlexL, float kneeFlexR, float elbFlexL, float elbFlexR,
            float crotchGain, float legGain, float elbowGain)
        {
            if (map.MeshRoot == null) return;

            SideGeometry left = ReadGeometry(map.L, map.ArmL), right = ReadGeometry(map.R, map.ArmR);
            if (_geometryOwner != map.MeshRoot || !_leftGeometry.SameAs(left) || !_rightGeometry.SameAs(right))
            {
                Clear();
                _geometryOwner = map.MeshRoot;
                _leftGeometry = left;
                _rightGeometry = right;
            }

            for (int i = _entries.Count - 1; i >= 0; i--)
            {
                Entry e = _entries[i];
                if (HasCurrentBinding(e)) continue;
                ClearProceduralWeights(e.Smr);
                _entries.RemoveAt(i);
                _nextScanFrame = -1;
            }

            int frame = Time.frameCount;
            if (frame >= _nextScanFrame)
            {
                Discover(map);
                _nextScanFrame = HcSkin.NextCheckFrame(frame, _phase);
            }

            ApplyWeightsOnly(regions, hipFlexL, hipFlexR, kneeFlexL, kneeFlexR, elbFlexL, elbFlexR,
                crotchGain, legGain, elbowGain);
        }

        // The outer elbow stretches the sleeve well before a right angle.
        // Ramp up with flexion while keeping the straight and deep-bend limits.
        private static float ElbowClearance(float flex)
        {
            return Smooth01((flex - 15f) / 75f);
        }

        internal void ApplyWeightsOnly(RigRegions regions, float hipFlexL, float hipFlexR,
            float kneeFlexL, float kneeFlexR, float elbFlexL, float elbFlexR,
            float crotchGain, float legGain, float elbowGain)
        {
            if (_entries.Count == 0) return;
            float crotchNorm = crotchGain / MaxGain;
            float legNorm = legGain / MaxGain;
            float elbNorm = elbowGain / MaxGain;
            float rawCrotchL = (regions & RigRegions.HipL) != 0 ? Smooth01((hipFlexL - 35f) / 75f) : 0f;
            float rawCrotchR = (regions & RigRegions.HipR) != 0 ? Smooth01((hipFlexR - 35f) / 75f) : 0f;
            // Cross-side coupling: unilateral high hip lift tilts shared cf_s_waist02 and pulls the opposite
            // inner thigh-root on HD bodies; couple 45% onto the standing side so panst/tights never clip.
            float wCrotchL = (regions & RigRegions.HipL) != 0 ? 100f * crotchNorm * Mathf.Max(rawCrotchL, 0.45f * rawCrotchR) : 0f;
            float wCrotchR = (regions & RigRegions.HipR) != 0 ? 100f * crotchNorm * Mathf.Max(rawCrotchR, 0.45f * rawCrotchL) : 0f;
            float wKneeL = (regions & RigRegions.KneeL) != 0 ? 100f * legNorm * Smooth01((kneeFlexL - 65f) / 65f) : 0f;
            float wKneeR = (regions & RigRegions.KneeR) != 0 ? 100f * legNorm * Smooth01((kneeFlexR - 65f) / 65f) : 0f;
            float wElbowL = (regions & RigRegions.ArmL) != 0 ? 100f * elbNorm * ElbowClearance(elbFlexL) : 0f;
            float wElbowR = (regions & RigRegions.ArmR) != 0 ? 100f * elbNorm * ElbowClearance(elbFlexR) : 0f;

            for (int i = 0; i < _entries.Count; i++)
            {
                Entry e = _entries[i];
                Mesh visible = PoseWeights.Visible(e.Smr, e.Mesh);
                if (visible == null) continue;
                PoseWeights.Write(e.Smr, visible, BsCrotchL, wCrotchL);
                PoseWeights.Write(e.Smr, visible, BsCrotchR, wCrotchR);
                PoseWeights.Write(e.Smr, visible, BsKneeL, wKneeL);
                PoseWeights.Write(e.Smr, visible, BsKneeR, wKneeR);
                PoseWeights.Write(e.Smr, visible, BsElbowL, wElbowL);
                PoseWeights.Write(e.Smr, visible, BsElbowR, wElbowR);
            }
        }

        private bool HasCurrentBinding(Entry e)
        {
            // BlendShapes live in mesh vertex space and do not depend on KB_* bone slot changes.
            if (!HcSkin.IsExclusiveMeshOwner(e.Mesh, e.Smr) || e.Smr.rootBone != e.RootBone) return false;
            if (e.BakeDeferred && HcSkin.DisplayMesh(e.Smr) == e.Mesh) return false;
            if (e.BindposeIndices == null) return true;
            if (_bindposeScratch == null) _bindposeScratch = new List<Matrix4x4>();
            e.Mesh.GetBindposes(_bindposeScratch);
            for (int i = 0; i < e.BindposeIndices.Length; i++)
            {
                int index = e.BindposeIndices[i];
                if (index >= _bindposeScratch.Count || !HcSkin.SameBindpose(e.BindposeValues[i], _bindposeScratch[index]))
                    return false;
            }
            return true;
        }

        internal void ResetRegions(RigRegions leaving)
        {
            for (int i = 0; i < _entries.Count; i++)
            {
                Entry e = _entries[i];
                Mesh visible = PoseWeights.Visible(e.Smr, e.Mesh);
                if (visible == null) continue;
                if ((leaving & RigRegions.HipL) != 0) PoseWeights.Write(e.Smr, visible, BsCrotchL, 0f);
                if ((leaving & RigRegions.HipR) != 0) PoseWeights.Write(e.Smr, visible, BsCrotchR, 0f);
                if ((leaving & RigRegions.KneeL) != 0) PoseWeights.Write(e.Smr, visible, BsKneeL, 0f);
                if ((leaving & RigRegions.KneeR) != 0) PoseWeights.Write(e.Smr, visible, BsKneeR, 0f);
                if ((leaving & RigRegions.ArmL) != 0) PoseWeights.Write(e.Smr, visible, BsElbowL, 0f);
                if ((leaving & RigRegions.ArmR) != 0) PoseWeights.Write(e.Smr, visible, BsElbowR, 0f);
            }
        }

        internal void Clear()
        {
            for (int i = 0; i < _entries.Count; i++)
                ClearProceduralWeights(_entries[i].Smr);
            _entries.Clear();
            _smrScratch.Clear();
            _bindposeScratch = null;
            _ignoredNames.Clear();
            _geometryOwner = null;
            _nextScanFrame = -1;
        }

        private static void ClearProceduralWeights(SkinnedMeshRenderer smr)
        {
            if (smr == null || smr.sharedMesh == null) return;
            Mesh mesh = HcSkin.DisplayMesh(smr);
            if (mesh == null) return;
            ClearShapeWeight(smr, mesh.GetBlendShapeIndex(BsCrotchL));
            ClearShapeWeight(smr, mesh.GetBlendShapeIndex(BsCrotchR));
            ClearShapeWeight(smr, mesh.GetBlendShapeIndex(BsKneeL));
            ClearShapeWeight(smr, mesh.GetBlendShapeIndex(BsKneeR));
            ClearShapeWeight(smr, mesh.GetBlendShapeIndex(BsElbowL));
            ClearShapeWeight(smr, mesh.GetBlendShapeIndex(BsElbowR));
        }

        private static void ClearShapeWeight(SkinnedMeshRenderer smr, int index)
        {
            if (index >= 0) smr.SetBlendShapeWeight(index, 0f);
        }

        internal static bool IsProceduralShape(string name)
        {
            return name == BsCrotchL || name == BsCrotchR || name == BsKneeL || name == BsKneeR
                || name == BsElbowL || name == BsElbowR;
        }

        private bool AlreadyTracked(SkinnedMeshRenderer smr)
        {
            for (int i = 0; i < _entries.Count; i++)
                if (ReferenceEquals(_entries[i].Smr, smr) || _entries[i].Smr == smr) return true;
            return false;
        }

        private void Discover(BoneMap map)
        {
            // A periodic search is not a topology change. Force fresh ownership
            // before touching the first untracked candidate, even within the TTL.
            bool refreshOwners = true;
            _smrScratch.Clear();
            map.MeshRoot.GetComponentsInChildren<SkinnedMeshRenderer>(true, _smrScratch);
            SkinCandidates.Compact(_smrScratch);
            HcSkin.ObserveRenderers(_smrScratch);
            int crotchCount = 0, kneeCount = 0, elbowCount = 0;
            for (int i = 0; i < _smrScratch.Count; i++)
            {
                SkinnedMeshRenderer smr = _smrScratch[i];
                if (smr == null || AlreadyTracked(smr)) continue;
                if (HcSkin.IsAccessoryRenderer(smr)) continue;
                Mesh mesh = smr.sharedMesh;
                if (mesh == null || mesh.vertexCount == 0) continue;
                string name = smr.name ?? "";
                if (IgnoredName(name)) continue;
                if (refreshOwners)
                {
                    HcSkin.InvalidateBindings();
                    refreshOwners = false;
                }
                if (!HcSkin.IsExclusiveMeshOwner(mesh, smr))
                {
                    bool mayNeedClone = IsUnderwearPath(smr, map.MeshRoot, name);
                    if (!mayNeedClone)
                    {
                        Transform[] peekBones = smr.bones;
                        if (peekBones != null && peekBones.Length > 0)
                        {
                            GarmentBones peek = ReadBones(peekBones);
                            mayNeedClone = peek.HasLimb;
                        }
                    }
                    if (!mayNeedClone || !HcSkin.EnsureExclusiveGarmentMesh(smr))
                    {
                        ClearProceduralWeights(smr);
                        continue;
                    }
                    mesh = smr.sharedMesh;
                    if (mesh == null) continue;
                }

                HcSkin.MeshRecord record;
                Transform[] bones;
                if (!HcSkin.TryReadBinding(smr, out record, out bones)) continue;
                Transform[] stockBones = record != null ? record.StockBones : bones;
                Matrix4x4[] bp = record != null ? record.StockBindposes : mesh.bindposes;
                if (!HcSkin.TryBoundPrefix(smr, mesh, bp, ref stockBones)) continue;

                bool underwear = IsUnderwearPath(smr, map.MeshRoot, name);
                GarmentBones found = ReadBones(stockBones);
                int waist = underwear ? found.Waist : -1;
                int calfL = found.CalfL, thighL = found.ThighL, calfR = found.CalfR, thighR = found.ThighR;
                int faL = found.ForeL, armL = found.ArmL, faR = found.ForeR, armR = found.ArmR;
                bool oldShapes = mesh.GetBlendShapeIndex(BsCrotchL) >= 0 || mesh.GetBlendShapeIndex(BsCrotchR) >= 0
                    || mesh.GetBlendShapeIndex(BsKneeL) >= 0 || mesh.GetBlendShapeIndex(BsKneeR) >= 0
                    || mesh.GetBlendShapeIndex(BsElbowL) >= 0 || mesh.GetBlendShapeIndex(BsElbowR) >= 0;
                Entry e = new Entry();
                e.Smr = smr;
                e.Mesh = mesh;
                e.RootBone = smr.rootBone;
                _entries.Add(e);
                if (waist < 0 && !oldShapes && !found.HasLimb) continue;
                e.BindposeIndices = HcSkin.CreatePool(waist, calfL, thighL, calfR, thighR, faL, armL, faR, armR);
                e.BindposeValues = new Matrix4x4[e.BindposeIndices.Length];
                Matrix4x4[] liveBindposes = record != null ? record.CurrentBindposes : bp;
                for (int j = 0; j < e.BindposeIndices.Length; j++)
                    e.BindposeValues[j] = liveBindposes[e.BindposeIndices[j]];

                // Rebinding would release the workbench's visual mesh. Use
                // the channels it copied and bake once the source is visible.
                if (HcSkin.DisplayMesh(smr) != mesh)
                {
                    e.BakeDeferred = true;
                    continue;
                }

                Vector3[] normals = mesh.normals;
                if (normals == null || normals.Length != mesh.vertexCount)
                {
                    ClearProceduralWeights(smr);
                    continue;
                }

                int prevCount = mesh.blendShapeCount;
                Dictionary<string, float> stockWeights = RigBlendShapes.Capture(smr, mesh, IsProceduralShape, oldShapes);
                try
                {
                    if (waist >= 0)
                    {
                        bool briefs = name.StartsWith("o_shorts", StringComparison.OrdinalIgnoreCase);
                        int idxL, idxR;
                        TryBakeCrotch(mesh, bp, waist, normals, briefs, out idxL, out idxR);
                        if (idxL >= 0 || idxR >= 0) crotchCount++;
                    }
                    int idx;
                    bool knees = TryBakeKnee(mesh, bp, calfL, thighL, normals, map.L, BsKneeL, out idx);
                    knees |= TryBakeKnee(mesh, bp, calfR, thighR, normals, map.R, BsKneeR, out idx);
                    if (knees) kneeCount++;
                    bool elbows = TryBakeElbow(mesh, bp, faL, armL, map.ArmL, BsElbowL, out idx);
                    elbows |= TryBakeElbow(mesh, bp, faR, armR, map.ArmR, BsElbowR, out idx);
                    if (elbows) elbowCount++;
                }
                finally
                {
                    if (oldShapes || mesh.blendShapeCount != prevCount)
                        RigBlendShapes.Rebind(smr, mesh, bones, e.RootBone, stockWeights);
                }
            }
            _smrScratch.Clear();

            if (!_logged && (crotchCount > 0 || kneeCount > 0 || elbowCount > 0))
            {
                _logged = true;
                KneeRigPlugin.LogRuntime(string.Format(CultureInfo.InvariantCulture,
                    "[AntiClip] BlendShapes ready: underwear={0} legGarment={1} elbowGarment={2}",
                    crotchCount, kneeCount, elbowCount));
            }
        }

        private struct GarmentBones
        {
            internal int Waist, CalfL, CalfR, ThighL, ThighR, ArmL, ArmR, ForeL, ForeR;
            internal bool HasLimb
            {
                get { return (CalfL >= 0 && ThighL >= 0) || (CalfR >= 0 && ThighR >= 0)
                    || (ForeL >= 0 && ArmL >= 0) || (ForeR >= 0 && ArmR >= 0); }
            }
        }

        // Transform.name creates a managed string. Read it once per bone, per
        // discovery. Walk backwards so duplicate names keep the first index.
        private readonly Dictionary<string, int> _boneIndex = new Dictionary<string, int>(StringComparer.Ordinal);
        private GarmentBones ReadBones(Transform[] bones)
        {
            _boneIndex.Clear();
            for (int i = bones.Length - 1; i >= 0; i--)
            {
                Transform t = bones[i];
                if (t == null) continue;
                string n = t.name;
                if (!string.IsNullOrEmpty(n)) _boneIndex[n] = i;
            }
            GarmentBones found = new GarmentBones();
            found.Waist = Bone("cf_s_waist02", "cf_j_waist02");
            found.CalfL = Bone("cf_s_leg01_L");
            found.CalfR = Bone("cf_s_leg01_R");
            found.ThighL = Bone("cf_s_thigh03_L", "cf_s_thigh02_L");
            found.ThighR = Bone("cf_s_thigh03_R", "cf_s_thigh02_R");
            found.ForeL = Bone("cf_s_forearm01_L", "cf_j_forearm01_L");
            found.ForeR = Bone("cf_s_forearm01_R", "cf_j_forearm01_R");
            found.ArmL = Bone("cf_s_arm03_L", "cf_s_arm02_L", "cf_s_arm01_L", "cf_j_arm00_L");
            found.ArmR = Bone("cf_s_arm03_R", "cf_s_arm02_R", "cf_s_arm01_R", "cf_j_arm00_R");
            _boneIndex.Clear();
            return found;
        }

        private int Bone(string first, string second = null, string third = null, string fourth = null)
        {
            int i;
            if (_boneIndex.TryGetValue(first, out i) ||
                (second != null && _boneIndex.TryGetValue(second, out i)) ||
                (third != null && _boneIndex.TryGetValue(third, out i)) ||
                (fourth != null && _boneIndex.TryGetValue(fourth, out i))) return i;
            return -1;
        }

        // Cache only the pure string predicate. Renames, reparenting, slot
        // changes, ownership and same-count channel swaps are still observed.
        private readonly Dictionary<string, bool> _ignoredNames = new Dictionary<string, bool>(StringComparer.Ordinal);
        private bool IgnoredName(string name)
        {
            bool ignored;
            if (_ignoredNames.TryGetValue(name, out ignored)) return ignored;
            if (_ignoredNames.Count >= 256) _ignoredNames.Clear();
            ignored = IsBodyOrIgnored(name);
            _ignoredNames[name] = ignored;
            return ignored;
        }

        private static bool IsBodyOrIgnored(string name)
        {
            if (name.Length == 0) return true;
            if (string.Equals(name, "o_body_a", StringComparison.OrdinalIgnoreCase)) return true;
            if (string.Equals(name, "o_shadowcaster", StringComparison.OrdinalIgnoreCase)) return true;
            if (name.IndexOf("silhouette", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            if (name.StartsWith("cf_O_", StringComparison.OrdinalIgnoreCase)) return true;
            if (name.StartsWith("cf_hair", StringComparison.OrdinalIgnoreCase)) return true;
            if (name.IndexOf("hair", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            if (name.IndexOf("o_bra", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            if (name.IndexOf("shoes", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        private static bool IsUnderwearPath(SkinnedMeshRenderer smr, Transform root, string name)
        {
            string low = name.ToLowerInvariant();
            if (low.IndexOf("shorts", StringComparison.Ordinal) >= 0
                || low.IndexOf("panty", StringComparison.Ordinal) >= 0
                || low.IndexOf("pantsu", StringComparison.Ordinal) >= 0
                || low.IndexOf("bottoms", StringComparison.Ordinal) >= 0
                || low.IndexOf("swim", StringComparison.Ordinal) >= 0
                || low.IndexOf("panst", StringComparison.Ordinal) >= 0
                || low.IndexOf("tights", StringComparison.Ordinal) >= 0
                || low.IndexOf("bodysuit", StringComparison.Ordinal) >= 0)
                return true;

            Transform t = smr.transform;
            int guard = 0;
            while (t != null && t != root && guard++ < 12)
            {
                string tn = t.name;
                if (tn != null)
                {
                    string tl = tn.ToLowerInvariant();
                    if (tl.IndexOf("ct_shorts", StringComparison.Ordinal) >= 0
                        || tl.IndexOf("ct_panst", StringComparison.Ordinal) >= 0
                        || tl.IndexOf("under", StringComparison.Ordinal) >= 0
                        || tl.IndexOf("swim", StringComparison.Ordinal) >= 0)
                        return true;
                }
                t = t.parent;
            }
            return false;
        }

        private static void TryBakeCrotch(Mesh mesh, Matrix4x4[] bp, int waistIdx, Vector3[] normals, bool briefs,
            out int idxL, out int idxR)
        {
            idxL = mesh.GetBlendShapeIndex(BsCrotchL);
            idxR = mesh.GetBlendShapeIndex(BsCrotchR);
            if (idxL >= 0 && idxR >= 0) return;

            Vector3[] verts = MeshSource.GetOrigVertices(mesh);
            if (verts == null) verts = mesh.vertices;
            if (verts == null || verts.Length != normals.Length) return;

            Quaternion qW = HcMath.MatrixRotation(bp[waistIdx]);
            Vector3 wOrig = HcMath.Inverse(bp[waistIdx]).MultiplyPoint3x4(Vector3.zero);
            Matrix4x4 toPelvis = HcMath.Trs(-(qW * wOrig), qW, Vector3.one);
            Vector3 pelCenter = new Vector3(0f, -0.02f, -0.02f);

            int n = verts.Length;
            Vector3[] dL = new Vector3[n];
            Vector3[] dR = new Vector3[n];
            int hitL = 0, hitR = 0;

            for (int v = 0; v < n; v++)
            {
                Vector3 p = toPelvis.MultiplyPoint3x4(verts[v]);
                float ax = p.x >= 0f ? p.x : -p.x;
                if (ax > 0.135f || p.y > 0.065f || p.y < -0.220f || p.z < -0.105f) continue;

                float wX = 1f - Smooth01((ax - 0.075f) / 0.060f);
                float wY = Smooth01((p.y + 0.220f) / 0.050f) * (1f - Smooth01((p.y - 0.020f) / 0.045f));
                float wZ = Smooth01((p.z + 0.100f) / 0.075f);
                float w = wX * wY * wZ;
                // At deep flexion the anterior thigh folds against the pelvis.
                // A large rest-normal offset then pushes the trim through the
                // fold. Keep the centre gusset, hip sides and hosiery intact.
                if (briefs && p.z > 0.018f)
                {
                    float front = Smooth01((p.z - 0.018f) / 0.032f)
                        * Smooth01((ax - 0.012f) / 0.028f)
                        * Smooth01((0.120f - ax) / 0.015f)
                        * Smooth01((p.y + 0.145f) / 0.050f);
                    // Leave a little more allowance above the moving fold
                    // where thin bands bridge between sparse vertices.
                    float relief = 0.97f - 0.08f * Smooth01((p.y + 0.002f) / 0.010f);
                    w *= 1f - relief * front;
                }
                if (w <= 1e-4f) continue;

                // Orient normal strictly outward from pelvis center so folded hems never invert.
                Vector3 nPel = qW * normals[v];
                Vector3 rad = p - pelCenter;
                float rLen = rad.magnitude;
                if (rLen > 1e-5f) rad /= rLen;
                else rad = Vector3.forward;

                if (Vector3.Dot(nPel, rad) < 0f) nPel = -nPel;
                Vector3 dirPel = 0.75f * nPel + 0.25f * rad;
                float dLen = dirPel.magnitude;
                if (dLen > 1e-5f) dirPel /= dLen;
                else dirPel = rad;

                Vector3 dirMesh = Quaternion.Inverse(qW) * dirPel;
                float sideL = Smooth01((0.025f - p.x) / 0.050f);
                float sideR = 1f - sideL;

                float mag = w * CrotchPushM;
                if (sideL > 1e-4f) { dL[v] = dirMesh * (mag * sideL); hitL++; }
                if (sideR > 1e-4f) { dR[v] = dirMesh * (mag * sideR); hitR++; }
            }

            if (hitL > 0 && idxL < 0)
            {
                mesh.AddBlendShapeFrame(BsCrotchL, 100f, dL, null, null);
                idxL = mesh.GetBlendShapeIndex(BsCrotchL);
            }
            if (hitR > 0 && idxR < 0)
            {
                mesh.AddBlendShapeFrame(BsCrotchR, 100f, dR, null, null);
                idxR = mesh.GetBlendShapeIndex(BsCrotchR);
            }
        }

        private static bool TryBakeKnee(Mesh mesh, Matrix4x4[] bp, int calfIdx, int thighIdx, Vector3[] normals,
            SideMap side, string bsName, out int idx)
        {
            idx = mesh.GetBlendShapeIndex(bsName);
            if (idx >= 0) return true;
            if (side == null || side.Rig == null) return false;

            if (calfIdx < 0 || thighIdx < 0) return false;

            Vector3[] verts = MeshSource.GetOrigVertices(mesh);
            if (verts == null) verts = mesh.vertices;
            if (verts == null || verts.Length != normals.Length) return false;

            Quaternion qFrame = HcMath.MatrixRotation(bp[thighIdx]);
            Vector3 kOrig = HcMath.Inverse(bp[calfIdx]).MultiplyPoint3x4(Vector3.zero);
            Matrix4x4 toFrame = HcMath.Trs(-(qFrame * kOrig), qFrame, Vector3.one);

            float tlen = side.Rig.ThighLen >= 0.05f ? side.Rig.ThighLen : HcMath.NormThighLen;
            float invScale = HcMath.NormThighLen / tlen;
            float pushM = KneePushM * (tlen / HcMath.NormThighLen);

            int n = verts.Length;
            Vector3[] delta = new Vector3[n];
            int hits = 0;

            for (int v = 0; v < n; v++)
            {
                Vector3 p = toFrame.MultiplyPoint3x4(verts[v]);
                float xStd = p.x * invScale;
                float yStd = p.y * invScale;
                float zStd = p.z * invScale;
                float ax = xStd >= 0f ? xStd : -xStd;
                float ay = yStd >= 0f ? yStd : -yStd;
                if (ax > 0.075f || yStd > 0.080f || yStd < -0.120f) continue;

                // 1) Front patella apex push
                float wFront = 0f;
                if (ay <= 0.080f && ax <= 0.070f && zStd >= 0.012f)
                {
                    float wY = 1f - Smooth01((ay - 0.030f) / 0.045f);
                    float wZ = Smooth01((zStd - 0.015f) / 0.025f);
                    float wX = 1f - Smooth01((ax - 0.035f) / 0.030f);
                    wFront = wY * wZ * wX;
                }
                // 2) Upper-calf / below-popliteal smooth outward push (prevents HD-body calf pokes through low-poly panst/socks at 90..150 deg)
                float wCalf = 0f;
                if (yStd >= -0.120f && yStd <= -0.012f && zStd <= 0.025f && zStd >= -0.085f)
                {
                    float wYc = Smooth01((yStd + 0.120f) / 0.045f) * (1f - Smooth01((yStd + 0.035f) / 0.023f));
                    float wZc = (1f - Smooth01((zStd - 0.000f) / 0.025f)) * Smooth01((zStd + 0.085f) / 0.035f);
                    float wXc = 1f - Smooth01((ax - 0.040f) / 0.035f);
                    wCalf = 0.80f * wYc * wZc * wXc;
                }
                float w = wFront > wCalf ? wFront : wCalf;
                if (w <= 1e-4f) continue;

                Vector3 nLoc = qFrame * normals[v];
                Vector3 rad = new Vector3(p.x, wCalf > wFront ? 0f : p.y, p.z);
                float rLen = rad.magnitude;
                if (rLen > 1e-5f) rad /= rLen;
                else rad = Vector3.forward;

                if (Vector3.Dot(nLoc, rad) < 0f) nLoc = -nLoc;
                Vector3 dirLoc = 0.80f * nLoc + 0.20f * rad;
                float dLen = dirLoc.magnitude;
                if (dLen > 1e-5f) dirLoc /= dLen;
                else dirLoc = rad;

                delta[v] = (Quaternion.Inverse(qFrame) * dirLoc) * (w * pushM);
                hits++;
            }

            if (hits == 0) return false;
            mesh.AddBlendShapeFrame(bsName, 100f, delta, null, null);
            idx = mesh.GetBlendShapeIndex(bsName);
            return idx >= 0;
        }

        private static bool TryBakeElbow(Mesh mesh, Matrix4x4[] bp, int faIdx, int armIdx,
            ArmSideMap side, string bsName, out int idx)
        {
            idx = mesh.GetBlendShapeIndex(bsName);
            if (idx >= 0) return true;
            if (side == null || side.Arm00 == null || side.Elbow == null) return false;
            if (faIdx < 0 || armIdx < 0) return false;

            Vector3[] verts = MeshSource.GetOrigVertices(mesh);
            if (verts == null) verts = mesh.vertices;
            if (verts == null || verts.Length != mesh.vertexCount) return false;

            Quaternion qFrame = HcMath.MatrixRotation(bp[armIdx]);
            Vector3 eOrig = HcMath.Inverse(bp[faIdx]).MultiplyPoint3x4(Vector3.zero);
            Matrix4x4 toFrame = HcMath.Trs(-(qFrame * eOrig), qFrame, Vector3.one);

            // Match HcArmSkin.ElbowLength: bake in mesh bind space using the
            // unscaled Arm00-local elbow length, independent of arm rig startup.
            float alen = ElbowLength(side);
            float invScale = HcArmMath.NormArmLen / alen;
            float pushM = ElbowPushM * (alen / HcArmMath.NormArmLen);

            int n = verts.Length;
            Vector3[] delta = new Vector3[n];
            int hits = 0;

            for (int v = 0; v < n; v++)
            {
                Vector3 p = toFrame.MultiplyPoint3x4(verts[v]);
                float xStd = p.x * invScale;
                float yStd = p.y * invScale;
                // In KK arm bindpose space, +Z is the inner elbow crease (front of body)
                // and -Z is the outer elbow tip (olecranon / back of arm).
                // Cover both outer tip (-Z) and upper/lower sides (±Y), fading out only
                // toward the inner crease (+Z > +12mm).
                float zStd = p.z * invScale;
                float ax = xStd >= 0f ? xStd : -xStd;
                float ay = yStd >= 0f ? yStd : -yStd;
                if (ax > 0.105f || ay > 0.080f || zStd > 0.015f) continue;

                float wX = 1f - Smooth01((ax - 0.048f) / 0.055f);
                float wY = 1f - Smooth01((ay - 0.038f) / 0.042f);
                float wZ = 1f - Smooth01((zStd + 0.012f) / 0.027f);
                float w = wX * wY * wZ;
                if (w <= 1e-4f) continue;

                // Split vertices on a hard fold may have different normals.
                // Use bind position alone so both sides of the seam move together.
                Vector3 radial = new Vector3(0f, p.y, p.z);
                float radius = radial.magnitude;
                if (radius < 1e-5f) continue;
                delta[v] = (Quaternion.Inverse(qFrame) * radial) * (w * pushM / radius);
                hits++;
            }

            if (hits == 0) return false;
            mesh.AddBlendShapeFrame(bsName, 100f, delta, null, null);
            idx = mesh.GetBlendShapeIndex(bsName);
            return idx >= 0;
        }

        private static Vector3 ElbowInArm(ArmSideMap side)
        {
            if (side == null || side.Arm00 == null || side.Elbow == null) return Vector3.zero;
            // The stock hierarchy is direct. Keep its local value to avoid
            // needless world-matrix round trips; handle alternate rigs below.
            if (side.Elbow.parent == side.Arm00) return side.Elbow.localPosition;
            return side.Arm00.InverseTransformPoint(side.Elbow.position);
        }

        private static float ElbowLength(ArmSideMap side)
        {
            float length = ElbowInArm(side).magnitude;
            return length >= 0.05f ? length : HcArmMath.NormArmLen;
        }

        private static float Smooth01(float x)
        {
            if (x <= 0f) return 0f;
            if (x >= 1f) return 1f;
            return x * x * (3f - 2f * x);
        }
    }
}
