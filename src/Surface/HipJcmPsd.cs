using System;
using System.Collections.Generic;
using UnityEngine;

namespace KK_KneeRig
{
    /// <summary>
    /// Procedural GPU BlendShape Pose-Space Deformation (JCM) for the hip/buttock/thigh-root
    /// junction (baked in headless Blender 4.4.3 and normalized by character hip_R).
    ///
    /// - Bakes local deltas once and drives renderer weights, zero at rest.
    /// - Uses the existing hip_R tables and a thigh-local fold field.
    /// - Coexists cleanly with GarmentAntiClip procedural BlendShapes (never strips them).
    /// </summary>
    internal partial class HipJcmPsd
    {
        private const string BsAbdSmoothL = "KK_HipJCM_AbdSmooth_L";
        private const string BsAbdSmoothR = "KK_HipJCM_AbdSmooth_R";
        private const string BsDeepFlexL  = "KK_HipJCM_DeepFlex_L";
        private const string BsDeepFlexR  = "KK_HipJCM_DeepFlex_R";

        private class Entry
        {
            public SkinnedMeshRenderer Smr;
            public Mesh Mesh;
            public bool BakeDeferred;
            // A stocking uses only the deep-flex channels of this body.
            public Entry Body;
            public bool Stale
            {
                get
                {
                    return Smr == null || Mesh == null || Smr.sharedMesh != Mesh
                        || (BakeDeferred && HcSkin.DisplayMesh(Smr) == Mesh)
                        || (Body != null && (Body.Smr == null || Body.Mesh == null || Body.Smr.sharedMesh != Body.Mesh));
                }
            }
        }

        private readonly List<Entry> _entries = new List<Entry>();
        private readonly List<SkinnedMeshRenderer> _smrScratch = new List<SkinnedMeshRenderer>();
        private Transform _meshRoot;
        private int _lastScanFrame = -9999;
        private int _lastSmrCount = -1;
        private float _charHipR = RefHipR;

        public void Ensure(Transform meshRoot)
        {
            if (meshRoot == null) return;
            if (_meshRoot != meshRoot)
            {
                Release();
                _meshRoot = meshRoot;
                _lastScanFrame = -9999;
                _lastSmrCount = -1;
            }

            // Re-scan periodically (or immediately on first run / outfit change)
            int frame = Time.frameCount;
            if (frame - _lastScanFrame < 60 && _lastScanFrame >= 0)
            {
                if (_entries.Count == 0) return;
                bool stale = false;
                for (int i = 0; i < _entries.Count; i++)
                {
                    Entry e = _entries[i];
                    if (e.Stale)
                    {
                        stale = true;
                        break;
                    }
                }
                if (!stale) return;
            }
            _lastScanFrame = frame;

            int smrSig = HcSkin.ComputeSmrSigZeroAlloc(meshRoot);
            if (smrSig == _lastSmrCount && _entries.Count > 0)
            {
                bool allValid = true;
                for (int i = 0; i < _entries.Count; i++)
                {
                    Entry e = _entries[i];
                    if (e.Stale)
                    {
                        allValid = false;
                        break;
                    }
                }
                if (allValid) return;
            }
            _lastSmrCount = smrSig;

            _smrScratch.Clear();
            meshRoot.GetComponentsInChildren<SkinnedMeshRenderer>(true, _smrScratch);
            SkinCandidates.Compact(_smrScratch);

            // Prune destroyed or replaced renderers
            for (int i = _entries.Count - 1; i >= 0; i--)
            {
                Entry e = _entries[i];
                if (!e.Stale) continue;
                // A body can be replaced while the same stocking stays in use.
                if (e.Body != null) WriteDeep(e, PoseWeights.Visible(e.Smr, e.Mesh), 0f, 0f);
                _entries.RemoveAt(i);
            }

            // Measure character's hip_R from o_body_a first so body + o_thighs + garments share identical scale
            float measuredR = MeasureCharacterHipR(_smrScratch);
            if (measuredR > 0.06f && measuredR < 0.40f)
                _charHipR = measuredR;

            // Bake the reference before its dependents, independent of hierarchy order.
            for (int pass = 0; pass < 2; pass++)
            for (int i = 0; i < _smrScratch.Count; i++)
            {
                SkinnedMeshRenderer smr = _smrScratch[i];
                if (smr == null || smr.sharedMesh == null) continue;
                if ((pass == 0) != string.Equals(smr.name, "o_body_a", StringComparison.OrdinalIgnoreCase)) continue;
                if (AlreadyTracked(smr)) continue;
                TryBakeRenderer(smr, _charHipR);
            }
            _smrScratch.Clear();
        }

        public void Apply(HcMath.HcHipSiriDeltas left, HcMath.HcHipSiriDeltas right, float gain, float foldStrength)
        {
            if (_entries.Count == 0) return;
            // Hard clamp to [0, 1.0]: tables are calibrated at 100% (1.0); legacy configs with gain=2.0
            // must not overdrive BlendShapes past 100% and cause outline creases on high-scale ABMX bodies.
            float g = Mathf.Clamp01(gain);

            float wAbdL = AbductionWeight(left, g);
            float wAbdR = AbductionWeight(right, g);
            float wDeepL = 100f * g * left.PosteriorLoad;
            float wDeepR = 100f * g * right.PosteriorLoad;
            Vector4 foldL = FoldWeights(left.ExtDeg, left.RawFlexDeg, left.RawAbdDeg, g, foldStrength);
            Vector4 foldR = FoldWeights(right.ExtDeg, right.RawFlexDeg, right.RawAbdDeg, g, foldStrength);

            for (int i = 0; i < _entries.Count; i++)
            {
                Entry e = _entries[i];
                Mesh visible = PoseWeights.Visible(e.Smr, e.Mesh);
                if (visible == null) continue;
                WriteDeep(e, visible, wDeepL, wDeepR);
                if (e.Body != null) continue;
                PoseWeights.Write(e.Smr, visible, BsAbdSmoothL, wAbdL);
                PoseWeights.Write(e.Smr, visible, BsAbdSmoothR, wAbdR);
                WriteFold(e.Smr, visible, true, foldL);
                WriteFold(e.Smr, visible, false, foldR);
            }
        }

        private static float AbductionWeight(HcMath.HcHipSiriDeltas pose, float gain)
        {
            return HcMath.Smooth01((pose.LiftDeg - 35f) / 35f)
                * HcMath.Smooth01((pose.RawAbdDeg - 40f) / 35f) * (100f * gain);
        }

        private static void WriteDeep(Entry e, Mesh visible, float left, float right)
        {
            if (visible == null) return;
            PoseWeights.Write(e.Smr, visible, BsDeepFlexL, left);
            PoseWeights.Write(e.Smr, visible, BsDeepFlexR, right);
        }

        public void ResetWeights()
        {
            for (int i = 0; i < _entries.Count; i++)
            {
                Entry e = _entries[i];
                Mesh visible = PoseWeights.Visible(e.Smr, e.Mesh);
                if (visible == null) continue;
                WriteDeep(e, visible, 0f, 0f);
                if (e.Body != null) continue;
                PoseWeights.Write(e.Smr, visible, BsAbdSmoothL, 0f);
                PoseWeights.Write(e.Smr, visible, BsAbdSmoothR, 0f);
                WriteFold(e.Smr, visible, true, Vector4.zero);
                WriteFold(e.Smr, visible, false, Vector4.zero);
            }
        }

        public void Release()
        {
            ResetWeights();
            _entries.Clear();
            _meshRoot = null;
            _lastScanFrame = -9999;
            _lastSmrCount = -1;
        }

        private bool AlreadyTracked(SkinnedMeshRenderer smr)
        {
            for (int i = 0; i < _entries.Count; i++)
                if (_entries[i].Smr == smr) return true;
            return false;
        }

        internal static bool IsHipJcmShape(string name)
        {
            return name == BsAbdSmoothL || name == BsAbdSmoothR
                || name == BsDeepFlexL  || name == BsDeepFlexR
                || name == FoldBackL || name == FoldBackR
                || name == FoldEarlyL || name == FoldEarlyR
                || name == FoldFrontL || name == FoldFrontR
                || name == FoldWideL || name == FoldWideR;
        }

        private static int FindBoneIdx(Transform[] bones, string exactName)
        {
            for (int i = 0; i < bones.Length; i++)
                if (bones[i] != null && bones[i].name == exactName) return i;
            return -1;
        }

        private static Vector3 BindPosOf(Matrix4x4[] bindposes, int idx)
        {
            Matrix4x4 inv = bindposes[idx].inverse;
            return new Vector3(inv.m03, inv.m13, inv.m23);
        }

        private static float MeasureCharacterHipR(List<SkinnedMeshRenderer> smrs)
        {
            for (int s = 0; s < smrs.Count; s++)
            {
                SkinnedMeshRenderer smr = smrs[s];
                if (smr == null || smr.sharedMesh == null) continue;
                string n = smr.name;
                if (n == null || n.IndexOf("o_body", StringComparison.OrdinalIgnoreCase) < 0) continue;
                Mesh mesh = smr.sharedMesh;
                if (!mesh.isReadable) continue;
                Transform[] bones = smr.bones;
                Matrix4x4[] bps = mesh.bindposes;
                if (!HcSkin.TryBoundPrefix(smr, mesh, bps, ref bones)) continue;
                int w2 = FindBoneIdx(bones, "cf_s_waist02");
                if (w2 < 0) w2 = FindBoneIdx(bones, "cf_j_waist02");
                int thR = FindBoneIdx(bones, "cf_s_thigh01_R");
                if (thR < 0) thR = FindBoneIdx(bones, "cf_j_thigh00_R");
                if (w2 < 0 || thR < 0) continue;

                Vector3 pW2 = BindPosOf(bps, w2);
                Vector3 pHipR = BindPosOf(bps, thR);
                Vector3[] verts = mesh.vertices;
                List<float> sxs = new List<float>(256);
                for (int i = 0; i < verts.Length; i++)
                {
                    float sx = verts[i].x - pW2.x;
                    float py = verts[i].y - pHipR.y;
                    if (sx > 0.05f && py > -0.06f && py < 0.04f)
                        sxs.Add(sx);
                }
                if (sxs.Count >= 16)
                {
                    sxs.Sort();
                    int p95 = (int)((sxs.Count - 1) * 0.95f);
                    return sxs[p95];
                }
            }
            return RefHipR;
        }

        private void TryBakeRenderer(SkinnedMeshRenderer smr, float hipR)
        {
            Mesh mesh = smr.sharedMesh;
            if (mesh == null || !mesh.isReadable) return;
            Transform[] bones = smr.bones;
            if (bones == null || bones.Length == 0) return;
            Matrix4x4[] bps = mesh.bindposes;
            if (!HcSkin.TryBoundPrefix(smr, mesh, bps, ref bones)) return;

            string smrName = smr.name ?? "";
            bool isBodyOrThigh = smrName.IndexOf("o_body", StringComparison.OrdinalIgnoreCase) >= 0
                || smrName.IndexOf("o_thigh", StringComparison.OrdinalIgnoreCase) >= 0;

            if (!HcSkin.IsExclusiveMeshOwner(mesh, smr))
            {
                // Reject unrelated shared renderers before allocating a private
                // copy. Use the same bone eligibility as the bake below, then
                // re-read the binding after cloning in case an edit was retired.
                if (isBodyOrThigh) return;
                if (FindBoneIdx(bones, "cf_s_waist02") < 0 && FindBoneIdx(bones, "cf_j_waist02") < 0) return;
                if (FindBoneIdx(bones, "cf_s_thigh01_L") < 0 && FindBoneIdx(bones, "cf_j_thigh00_L") < 0
                    && FindBoneIdx(bones, "cf_s_thigh01_R") < 0 && FindBoneIdx(bones, "cf_j_thigh00_R") < 0) return;
                if (!HcSkin.EnsureExclusiveGarmentMesh(smr)) return;
                mesh = smr.sharedMesh;
                if (mesh == null || !mesh.isReadable) return;
                bones = smr.bones;
                bps = mesh.bindposes;
                if (!HcSkin.TryBoundPrefix(smr, mesh, bps, ref bones)) return;
            }

            int w2 = FindBoneIdx(bones, "cf_s_waist02");
            if (w2 < 0) w2 = FindBoneIdx(bones, "cf_j_waist02");
            int thL = FindBoneIdx(bones, "cf_s_thigh01_L");
            if (thL < 0) thL = FindBoneIdx(bones, "cf_j_thigh00_L");
            int thR = FindBoneIdx(bones, "cf_s_thigh01_R");
            if (thR < 0) thR = FindBoneIdx(bones, "cf_j_thigh00_R");

            // Must touch at least one hip/thigh bone
            if (thL < 0 && thR < 0) return;

            bool[] cuff = null;
            // Check if this is body, o_thighs, or a hip-thigh garment (skip head/hair/shoes/far tops)
            if (!isBodyOrThigh)
            {
                if (w2 < 0) return;
                // Require vertices actually weighted to both pelvis and thigh so skirts/shoes are untouched
                BoneWeight[] bws = mesh.boneWeights;
                if (bws == null || bws.Length != mesh.vertexCount) return;
                int siriL = FindBoneIdx(bones, "cf_s_siri_L");
                int siriR = FindBoneIdx(bones, "cf_s_siri_R");
                int legL = FindBoneIdx(bones, "cf_s_leg_L");
                int legR = FindBoneIdx(bones, "cf_s_leg_R");
                int hipHits = 0;
                for (int v = 0; v < bws.Length; v++)
                {
                    float wp = HcSkin.SlotWeight(bws[v], w2)
                        + HcSkin.SlotWeight(bws[v], siriL) + HcSkin.SlotWeight(bws[v], siriR)
                        + HcSkin.SlotWeight(bws[v], legL) + HcSkin.SlotWeight(bws[v], legR);
                    float wt = HcSkin.SlotWeight(bws[v], thL) + HcSkin.SlotWeight(bws[v], thR);
                    if (wp > 0.05f && wt > 0.05f) { hipHits++; if (hipHits >= 6) break; }
                }
                if (hipHits < 6)
                {
                    // Thigh-high stockings end below the pelvis. Only consider
                    // the thigh-weighted band, and only with a nearby body surface.
                    if (!smrName.StartsWith("o_thsocks", StringComparison.OrdinalIgnoreCase)
                        && !smrName.StartsWith("o_socks", StringComparison.OrdinalIgnoreCase)) return;
                    int t2L = FindBoneIdx(bones, "cf_s_thigh02_L");
                    int t2R = FindBoneIdx(bones, "cf_s_thigh02_R");
                    int hits = 0;
                    cuff = new bool[bws.Length];
                    for (int v = 0; v < bws.Length; v++)
                    {
                        float upper = HcSkin.SlotWeight(bws[v], thL) + HcSkin.SlotWeight(bws[v], thR);
                        if (upper > 0.05f) hits++;
                        cuff[v] = upper + HcSkin.SlotWeight(bws[v], t2L) + HcSkin.SlotWeight(bws[v], t2R) > 0.05f;
                    }
                    if (hits < 6) return;
                }
            }

            if (HcSkin.DisplayMesh(smr) != mesh)
            {
                _entries.Add(new Entry { Smr = smr, Mesh = mesh, BakeDeferred = true });
                return;
            }

            Vector3 pW2 = w2 >= 0 ? BindPosOf(bps, w2) : Vector3.zero;
            Vector3 pHipL = thL >= 0 ? BindPosOf(bps, thL) : new Vector3(-0.083f, pW2.y - 0.025f, pW2.z);
            Vector3 pHipR = thR >= 0 ? BindPosOf(bps, thR) : new Vector3(+0.083f, pW2.y - 0.025f, pW2.z);
            if (w2 < 0)
                pW2 = new Vector3(0.5f * (pHipL.x + pHipR.x), 0.5f * (pHipL.y + pHipR.y) + 0.025f, 0.5f * (pHipL.z + pHipR.z));

            Vector3[] verts = mesh.vertices;
            if (verts == null || verts.Length == 0) return;

            // Some exporters bake a quarter turn into the garment mesh. The
            // anchor fields use body axes. Fold and normal generation below
            // already operate in the correct space and need the original data.
            bool fitted = !isBodyOrThigh && (smrName.StartsWith("o_shorts", StringComparison.OrdinalIgnoreCase)
                || smrName.StartsWith("o_panst", StringComparison.OrdinalIgnoreCase));
            Vector3[] samples = verts;
            HipSurface surface = new HipSurface();
            if (fitted || cuff != null) surface = FindHipSurface(bones[w2], bps[w2]);
            if (cuff != null)
            {
                if (surface.Body == null) return;
                BakeStocking(smr, mesh, bones, verts, surface, cuff, bps, thL, thR);
                return;
            }
            if (surface.Reorient)
            {
                Matrix4x4 axes = surface.ClothToBody;
                samples = new Vector3[verts.Length];
                for (int i = 0; i < samples.Length; i++) samples[i] = axes.MultiplyVector(verts[i]);
                pW2 = axes.MultiplyVector(pW2);
                pHipL = axes.MultiplyVector(pHipL);
                pHipR = axes.MultiplyVector(pHipR);
            }
            Vector3[] dAbdL, dAbdR, dDeepL, dDeepR;
            int hAbdL  = BuildDeltaArray(samples, pW2, pHipL, hipR, true,  JcmAbdSmoothAnchorsR, out dAbdL);
            int hAbdR  = BuildDeltaArray(samples, pW2, pHipR, hipR, false, JcmAbdSmoothAnchorsR, out dAbdR);
            int hDeepL = BuildDeltaArray(samples, pW2, pHipL, hipR, true,  JcmDeepFlexAnchorsR,  out dDeepL);
            int hDeepR = BuildDeltaArray(samples, pW2, pHipR, hipR, false, JcmDeepFlexAnchorsR,  out dDeepR);

            if (hAbdL == 0 && hAbdR == 0 && hDeepL == 0 && hDeepR == 0) return;

            // A narrow trim can cross several sparse anchor neighborhoods
            // within one edge. Use the same surface as the underlying skin.
            if (surface.Reorient)
            {
                Matrix4x4 inv = surface.BodyToCloth;
                for (int i = 0; i < verts.Length; i++)
                {
                    dAbdL[i] = inv.MultiplyVector(dAbdL[i]);
                    dAbdR[i] = inv.MultiplyVector(dAbdR[i]);
                    dDeepL[i] = inv.MultiplyVector(dDeepL[i]);
                    dDeepR[i] = inv.MultiplyVector(dDeepR[i]);
                }
            }
            if (surface.Body != null && (hAbdL > 0 || hAbdR > 0))
                TransferAbduction(surface, hipR, verts, dAbdL, dAbdR);

            CommitFields(smr, mesh, bones, verts, null,
                hAbdL > 0 ? dAbdL : null, hAbdR > 0 ? dAbdR : null,
                hDeepL > 0 ? dDeepL : null, hDeepR > 0 ? dDeepR : null, bps, thL, thR);
            KneeRigPlugin.LogRuntime("[HipJcm] Baked " + smrName
                + " hipR=" + hipR.ToString("F4")
                + " hits=(abd=" + hAbdR + ",deep=" + hDeepR + ")");
        }

        private void CommitFields(SkinnedMeshRenderer smr, Mesh mesh, Transform[] bones, Vector3[] verts,
            Entry body, Vector3[] abdL, Vector3[] abdR, Vector3[] deepL, Vector3[] deepR,
            Matrix4x4[] bps, int thL, int thR)
        {
            bool hadOld = HasAnyHipJcmShape(mesh);
            var saved = RigBlendShapes.Capture(smr, mesh, IsHipJcmShape, hadOld);
            int[] tris = mesh.triangles;
            Vector3[] normals = mesh.normals;
            AddField(mesh, BsAbdSmoothL, verts, normals, tris, abdL);
            AddField(mesh, BsAbdSmoothR, verts, normals, tris, abdR);
            // Stockings already have the transferred position field.
            BakeDeep(mesh, BsDeepFlexL, verts, normals, tris, deepL, bps, thL, true, body != null);
            BakeDeep(mesh, BsDeepFlexR, verts, normals, tris, deepR, bps, thR, false, body != null);
            if (body == null && thL >= 0) BakeFold(mesh, bps[thL], true, verts, normals, tris);
            if (body == null && thR >= 0) BakeFold(mesh, bps[thR], false, verts, normals, tris);
            RigBlendShapes.Rebind(smr, mesh, bones, smr.rootBone, saved);
            _entries.Add(new Entry { Smr = smr, Mesh = mesh, Body = body });
        }

        // Cubic controls at 20 mm intervals along the thigh, shared by both sides.
        // Bind Y/Z offset (mm) and rotation about thigh X (degrees), fitted against
        // skinned profiles and surface normals across poses at unit channel load.
        private static readonly Vector3[] PosteriorProfile = {
            new Vector3(   0.72f,    1.85f,  -31.81f),
            new Vector3( -10.81f,   -7.51f,  -19.58f),
            new Vector3( -34.48f,   -3.22f,  -37.70f),
            new Vector3( -44.37f,  -14.67f,  -36.42f),
            new Vector3( -51.15f,  -18.77f,  -31.44f),
            new Vector3(-110.98f,  -55.25f,  -23.17f),
            new Vector3( -30.34f,  -44.10f,   -8.78f),
            new Vector3(  -0.13f,  -26.54f,   -1.39f),
            new Vector3(   5.71f,   -1.60f,    1.35f),
            new Vector3(   5.14f,   21.75f,    1.91f),
        };

        private static void BakeDeep(Mesh mesh, string name, Vector3[] verts, Vector3[] normals,
            int[] tris, Vector3[] field, Matrix4x4[] bps, int thigh, bool left, bool transferred)
        {
            if (thigh < 0)
            {
                AddField(mesh, name, verts, normals, tris, field);
                return;
            }
            if (transferred && field == null) return;

            Matrix4x4 bind = bps[thigh], inverse = bind.inverse;
            Vector2[] rotations = new Vector2[verts.Length];
            for (int i = 0; i < verts.Length; i++)
            {
                Vector3 q = bind.MultiplyPoint3x4(verts[i]);
                float x = q.x * (left ? -1000f : 1000f), s = -q.y * 1000f, rear = -q.z * 1000f;
                if (s <= -55f || s >= 195f || rear <= 12f || rear >= 166f || x <= -80f || x >= 95f)
                    continue;
                float mask = HcMath.Smooth01((x + 72f) / 50f) * HcMath.Smooth01((88f - x) / 60f)
                    * HcMath.Smooth01((rear - 32f) / 54f) * HcMath.Smooth01((166f - rear) / 40f);
                float coverage = HcMath.Smooth01((s + 55f) / 55f) * HcMath.Smooth01((195f - s) / 55f)
                    * HcMath.Smooth01((rear - 12f) / 42f) * HcMath.Smooth01((166f - rear) / 40f)
                    * HcMath.Smooth01((x + 80f) / 26f) * HcMath.Smooth01((95f - x) / 36f);
                Vector3 profile = Vector3.zero;
                float row = s / 20f;
                for (int k = 0; k < PosteriorProfile.Length; k++)
                    profile += PosteriorProfile[k] * FoldBasis(row - k);
                if (!transferred)
                {
                    if (field == null) field = new Vector3[verts.Length];
                    Vector3 delta = new Vector3(0f, profile.x, profile.y) * (mask * 0.001f);
                    field[i] = Vector3.Lerp(field[i], inverse.MultiplyVector(delta), coverage);
                }
                if (!transferred || field[i].sqrMagnitude > 1e-10f)
                    rotations[i] = new Vector2(coverage, profile.z * mask);
            }
            if (field == null) return;

            // The full deep-flex offset can fold the straight bind mesh inside out.
            // Preserve the authored normal and turn it with the skinned profile;
            // retain the geometric normal delta on the surrounding anchor field.
            Vector3[] dn = ComputeDeltaNormals(verts, normals, tris, field);
            if (dn != null)
            {
                Vector3 axis = inverse.MultiplyVector(Vector3.right).normalized;
                for (int i = 0; i < dn.Length; i++)
                {
                    Vector2 r = rotations[i];
                    if (r.x <= 0f) continue;
                    Vector3 turned = Quaternion.AngleAxis(r.y, axis) * normals[i];
                    dn[i] = Vector3.Lerp(dn[i], turned - normals[i], r.x);
                }
            }
            mesh.AddBlendShapeFrame(name, 100f, field, dn, null);
        }

        private static void AddField(Mesh mesh, string name, Vector3[] verts,
            Vector3[] normals, int[] tris, Vector3[] delta)
        {
            if (delta == null) return;
            mesh.AddBlendShapeFrame(name, 100f, delta, ComputeDeltaNormals(verts, normals, tris, delta), null);
        }

        // Temporary bind-time data only. No ownership of body meshes,
        // skin weights or third-party shape channels survives this pass.
        private struct HipSurface
        {
            public Mesh Body;
            public Matrix4x4 ClothToBody, BodyToCloth;
            public Vector3 Origin, Left, Right;
            public bool Reorient;
        }

        private HipSurface FindHipSurface(Transform waist, Matrix4x4 clothBind)
        {
            HipSurface surface = new HipSurface();
            if (waist == null) return surface;
            for (int i = 0; i < _smrScratch.Count; i++)
            {
                SkinnedMeshRenderer body = _smrScratch[i];
                if (body == null || !body.enabled || !body.gameObject.activeInHierarchy
                    || !string.Equals(body.name, "o_body_a", StringComparison.OrdinalIgnoreCase)) continue;
                Mesh mesh = body.sharedMesh;
                if (mesh == null || !mesh.isReadable || HcSkin.DisplayMesh(body) != mesh) continue;
                Transform[] bones = body.bones;
                int w = Array.IndexOf(bones, waist);
                int l = FindBoneIdx(bones, "cf_s_thigh01_L");
                int r = FindBoneIdx(bones, "cf_s_thigh01_R");
                if (l < 0) l = FindBoneIdx(bones, "cf_j_thigh00_L");
                if (r < 0) r = FindBoneIdx(bones, "cf_j_thigh00_R");
                if (w < 0 || l < 0 || r < 0) continue;
                Matrix4x4[] bp = mesh.bindposes;
                if (!HcSkin.TryBoundPrefix(body, mesh, bp, ref bones)) continue;
                Matrix4x4 axes = bp[w].inverse * clothBind;
                float det = Mathf.Abs(axes.determinant);
                if (!(det > 0.01f && det < 100f)) continue;
                surface.Body = mesh;
                surface.Origin = BindPosOf(bp, w);
                surface.Left = BindPosOf(bp, l);
                surface.Right = BindPosOf(bp, r);
                surface.ClothToBody = axes;
                surface.BodyToCloth = clothBind.inverse * bp[w];
                surface.Reorient = (axes.MultiplyVector(Vector3.right) - Vector3.right).sqrMagnitude > 1e-8f
                    || (axes.MultiplyVector(Vector3.up) - Vector3.up).sqrMagnitude > 1e-8f
                    || (axes.MultiplyVector(Vector3.forward) - Vector3.forward).sqrMagnitude > 1e-8f;
                break;
            }
            return surface;
        }

        private void BakeStocking(SkinnedMeshRenderer smr, Mesh mesh, Transform[] bones,
            Vector3[] verts, HipSurface surface, bool[] cuff, Matrix4x4[] bps, int thL, int thR)
        {
            Entry body = null;
            for (int i = 0; i < _entries.Count; i++)
                if (_entries[i].Mesh == surface.Body && !_entries[i].BakeDeferred)
                {
                    body = _entries[i];
                    break;
                }
            if (body == null) return;
            Mesh skinMesh = surface.Body;
            int l = skinMesh.GetBlendShapeIndex(BsDeepFlexL);
            int r = skinMesh.GetBlendShapeIndex(BsDeepFlexR);
            if (l < 0 && r < 0) return;
            Vector3[] skin = skinMesh.vertices;
            Vector3[] dl = new Vector3[skin.Length], dr = new Vector3[skin.Length];
            if (l >= 0) skinMesh.GetBlendShapeFrameVertices(l, 0, dl, null, null);
            if (r >= 0) skinMesh.GetBlendShapeFrameVertices(r, 0, dr, null, null);
            Vector3[] left = new Vector3[verts.Length];
            Vector3[] right = new Vector3[verts.Length];
            TransferSurface(surface, verts, left, right, skin, dl, dr, cuff);
            bool useL = false, useR = false;
            for (int i = 0; i < verts.Length; i++)
            {
                useL |= left[i].sqrMagnitude > 1e-10f;
                useR |= right[i].sqrMagnitude > 1e-10f;
            }
            if (useL || useR)
                CommitFields(smr, mesh, bones, verts, body, null, null,
                    useL ? left : null, useR ? right : null, bps, thL, thR);
        }

        private static void TransferAbduction(HipSurface surface, float hipR,
            Vector3[] cloth, Vector3[] left, Vector3[] right)
        {
            Vector3[] skin = surface.Body.vertices, dl, dr;
            if (BuildDeltaArray(skin, surface.Origin, surface.Left, hipR, true, JcmAbdSmoothAnchorsR, out dl) == 0
                || BuildDeltaArray(skin, surface.Origin, surface.Right, hipR, false, JcmAbdSmoothAnchorsR, out dr) == 0) return;
            TransferSurface(surface, cloth, left, right, skin, dl, dr, null);
        }

        private static void TransferSurface(HipSurface surface, Vector3[] cloth, Vector3[] left,
            Vector3[] right, Vector3[] skin, Vector3[] dl, Vector3[] dr, bool[] cuff)
        {
            for (int j = 0; j < skin.Length; j++)
            {
                skin[j] = surface.BodyToCloth.MultiplyPoint3x4(skin[j]);
                dl[j] = surface.BodyToCloth.MultiplyVector(dl[j]);
                dr[j] = surface.BodyToCloth.MultiplyVector(dr[j]);
            }
            BindTrim(cloth, left, right, skin, surface.Body.triangles, dl, dr, cuff);
        }

        private static long TrimCell(int x, int y, int z)
        {
            return ((long)x << 42) ^ (((long)y & 0x1fffffL) << 21) ^ ((long)z & 0x1fffffL);
        }

        private static void BindTrim(Vector3[] cloth, Vector3[] left, Vector3[] right, Vector3[] skin,
            int[] faces, Vector3[] dl, Vector3[] dr, bool[] cuff)
        {
            // Query nearby triangles once, including undeformed neighbors at
            // the edge of the field. Keep the original transfer on loose fabric.
            const float radius = 0.008f, grid = 50f;
            Dictionary<long, int> heads = new Dictionary<long, int>();
            int[] next = new int[cloth.Length];
            float[] best = new float[cloth.Length];
            Vector3 low = Vector3.one * 1000f, high = -low;
            for (int i = 0; i < cloth.Length; i++)
            {
                if (cuff != null ? !cuff[i] : left[i].sqrMagnitude + right[i].sqrMagnitude < 1e-12f) continue;
                Vector3 q = cloth[i] * grid;
                low = Vector3.Min(low, q);
                high = Vector3.Max(high, q);
                long key = TrimCell(Mathf.FloorToInt(q.x), Mathf.FloorToInt(q.y), Mathf.FloorToInt(q.z));
                heads.TryGetValue(key, out next[i]);
                heads[key] = i + 1;
                best[i] = radius * radius;
            }
            int[] face = new int[cloth.Length];
            Vector3[] bary = new Vector3[cloth.Length];
            Vector3 pad = Vector3.one * radius;
            for (int i = 0; i + 2 < faces.Length; i += 3)
            {
                Vector3 a = skin[faces[i]], b = skin[faces[i + 1]], c = skin[faces[i + 2]];
                Vector3 lo = (Vector3.Min(a, Vector3.Min(b, c)) - pad) * grid;
                if (lo.y > high.y || lo.x > high.x || lo.z > high.z) continue;
                Vector3 hi = (Vector3.Max(a, Vector3.Max(b, c)) + pad) * grid;
                if (hi.y < low.y || hi.x < low.x || hi.z < low.z) continue;
                if (!(lo.sqrMagnitude < 1e6f && hi.sqrMagnitude < 1e6f && (hi - lo).sqrMagnitude < 100f)) continue;
                for (int x = Mathf.FloorToInt(lo.x); x <= hi.x; x++)
                for (int y = Mathf.FloorToInt(lo.y); y <= hi.y; y++)
                for (int z = Mathf.FloorToInt(lo.z); z <= hi.z; z++)
                {
                    int head;
                    if (!heads.TryGetValue(TrimCell(x, y, z), out head)) continue;
                    for (int k = head - 1; k >= 0; k = next[k] - 1)
                    {
                        Vector3 w = NearestWeights(a, b, c, cloth[k]);
                        float d = (w.x * a + w.y * b + w.z * c - cloth[k]).sqrMagnitude;
                        if (!(d < best[k])) continue;
                        best[k] = d;
                        face[k] = i + 1;
                        bary[k] = w;
                    }
                }
            }
            for (int i = 0; i < cloth.Length; i++)
            {
                if (face[i] == 0) continue;
                int j = face[i] - 1, a = faces[j], b = faces[j + 1], c = faces[j + 2];
                Vector3 w = bary[i];
                float strength = HcMath.Smooth01((radius - Mathf.Sqrt(best[i])) / 0.003f);
                left[i] = Vector3.Lerp(left[i], w.x * dl[a] + w.y * dl[b] + w.z * dl[c], strength);
                right[i] = Vector3.Lerp(right[i], w.x * dr[a] + w.y * dr[b] + w.z * dr[c], strength);
            }
        }

        // Barycentric coordinates of the closest point, including edges.
        internal static Vector3 NearestWeights(Vector3 a, Vector3 b, Vector3 c, Vector3 p)
        {
            Vector3 ab = b - a, ac = c - a;
            float d1 = Vector3.Dot(ab, p - a), d2 = Vector3.Dot(ac, p - a);
            if (d1 <= 0f && d2 <= 0f) return Vector3.right;
            float d3 = Vector3.Dot(ab, p - b), d4 = Vector3.Dot(ac, p - b);
            if (d3 >= 0f && d4 <= d3) return Vector3.up;
            float vc = d1 * d4 - d3 * d2;
            if (vc <= 0f && d1 >= 0f && d3 <= 0f && d1 > d3)
                return new Vector3(-d3, d1, 0f) / (d1 - d3);
            float d5 = Vector3.Dot(ab, p - c), d6 = Vector3.Dot(ac, p - c);
            if (d6 >= 0f && d5 <= d6) return Vector3.forward;
            float vb = d5 * d2 - d1 * d6;
            if (vb <= 0f && d2 >= 0f && d6 <= 0f && d2 > d6)
                return new Vector3(-d6, 0f, d2) / (d2 - d6);
            float va = d3 * d6 - d5 * d4;
            float u = d4 - d3, v = d5 - d6;
            if (va <= 0f && u >= 0f && v >= 0f && u + v > 0f)
                return new Vector3(0f, v, u) / (u + v);
            float area = va + vb + vc;
            return area > 1e-20f ? new Vector3(va, vb, vc) / area : Vector3.right;
        }

        private static int BuildDeltaArray(
            Vector3[] verts, Vector3 pW2, Vector3 pHip, float hipR, bool isLeft,
            float[] anchors, out Vector3[] deltas)
        {
            int n = verts.Length;
            deltas = new Vector3[n];
            int ancCnt = anchors.Length / 6;
            if (ancCnt == 0 || hipR < 1e-4f) return 0;

            float side = isLeft ? -1f : 1f;
            float invR = 1f / hipR;

            // Compute tight normalized AABB of anchors to skip >95% of vertices in O(1)
            float minX = 1e9f, maxX = -1e9f, minY = 1e9f, maxY = -1e9f, minZ = 1e9f, maxZ = -1e9f;
            for (int a = 0; a < ancCnt; a++)
            {
                int o = a * 6;
                float ax = anchors[o], ay = anchors[o + 1], az = anchors[o + 2];
                if (ax < minX) minX = ax; if (ax > maxX) maxX = ax;
                if (ay < minY) minY = ay; if (ay > maxY) maxY = ay;
                if (az < minZ) minZ = az; if (az > maxZ) maxZ = az;
            }
            const float rMax = 0.17f;
            const float rMaxSq = rMax * rMax;
            const float snapSq = 0.015f * 0.015f;
            const float sigmaSq = 0.065f * 0.065f;
            minX -= rMax; maxX += rMax;
            minY -= rMax; maxY += rMax;
            minZ -= rMax; maxZ += rMax;

            int hits = 0;
            for (int v = 0; v < n; v++)
            {
                float sx = side * (verts[v].x - pW2.x) * invR;
                if (sx < minX || sx > maxX) continue;
                float py = (verts[v].y - pHip.y) * invR;
                if (py < minY || py > maxY) continue;
                float pz = (verts[v].z - pHip.z) * invR;
                if (pz < minZ || pz > maxZ) continue;

                float bestD2 = 1e9f;
                int bestA = -1;
                float wSum = 0f;
                float dxSum = 0f, dySum = 0f, dzSum = 0f;

                for (int a = 0; a < ancCnt; a++)
                {
                    int o = a * 6;
                    float ex = sx - anchors[o];
                    float ey = py - anchors[o + 1];
                    float ez = pz - anchors[o + 2];
                    float d2 = ex * ex + ey * ey + ez * ez;
                    if (d2 >= rMaxSq) continue;
                    if (d2 < bestD2) { bestD2 = d2; bestA = a; }
                    float w = Mathf.Exp(-0.5f * d2 / sigmaSq) * (1f - d2 / rMaxSq);
                    wSum += w;
                    dxSum += w * anchors[o + 3];
                    dySum += w * anchors[o + 4];
                    dzSum += w * anchors[o + 5];
                }

                if (bestA < 0) continue;

                float odx, ody, odz;
                if (bestD2 < snapSq)
                {
                    // Exact 1:1 match on stock body vertices (and UV-seam twins!)
                    int o = bestA * 6;
                    odx = anchors[o + 3];
                    ody = anchors[o + 4];
                    odz = anchors[o + 5];
                }
                else if (wSum > 1e-6f)
                {
                    // Smooth spatial transfer onto o_thighs, HD bodies, and tight garments
                    float fade = 1f - HcMath.Smooth01((Mathf.Sqrt(bestD2) - 0.04f) / (rMax - 0.04f));
                    float invW = fade / wSum;
                    odx = dxSum * invW;
                    ody = dySum * invW;
                    odz = dzSum * invW;
                }
                else continue;

                Vector3 d = new Vector3(side * odx * hipR, ody * hipR, odz * hipR);
                if (d.sqrMagnitude > 1e-10f)
                {
                    deltas[v] = d;
                    hits++;
                }
            }
            return hits;
        }

        private static Vector3[] ComputeDeltaNormals(Vector3[] verts, Vector3[] origNorms, int[] tris, Vector3[] deltas)
        {
            int n = verts != null ? verts.Length : 0;
            if (n == 0 || origNorms == null || origNorms.Length != n || tris == null || tris.Length < 3 || deltas == null)
                return null;

            bool[] active = new bool[n];
            int activeCount = 0;
            for (int i = 0; i < n; i++)
            {
                if (deltas[i].sqrMagnitude > 1e-10f)
                {
                    active[i] = true;
                    activeCount++;
                }
            }
            if (activeCount == 0) return null;

            // Mark 1-ring vertices around displaced triangles so boundary normals stay smooth
            bool[] touch = new bool[n];
            for (int t = 0; t + 2 < tris.Length; t += 3)
            {
                int i0 = tris[t], i1 = tris[t + 1], i2 = tris[t + 2];
                if (active[i0] || active[i1] || active[i2])
                {
                    touch[i0] = true; touch[i1] = true; touch[i2] = true;
                }
            }

            // Accumulate area-weighted face normals on rest and displaced meshes, welded by quantized rest position
            // so UV-seam twins receive identical normal deltas (zero toon-outline seam cracks).
            Dictionary<long, Vector3> accOld = new Dictionary<long, Vector3>(activeCount * 2);
            Dictionary<long, Vector3> accNew = new Dictionary<long, Vector3>(activeCount * 2);
            long[] keys = new long[n];
            for (int i = 0; i < n; i++)
            {
                if (!touch[i]) continue;
                Vector3 v = verts[i];
                long kx = (long)Mathf.Round(v.x * 10000f) + 100000L;
                long ky = (long)Mathf.Round(v.y * 10000f) + 100000L;
                long kz = (long)Mathf.Round(v.z * 10000f) + 100000L;
                keys[i] = (kx << 40) ^ (ky << 20) ^ kz;
            }

            for (int t = 0; t + 2 < tris.Length; t += 3)
            {
                int i0 = tris[t], i1 = tris[t + 1], i2 = tris[t + 2];
                if (!touch[i0] && !touch[i1] && !touch[i2]) continue;

                Vector3 a0 = verts[i0], b0 = verts[i1], c0 = verts[i2];
                Vector3 fn0 = Vector3.Cross(b0 - a0, c0 - a0);
                Vector3 a1 = a0 + deltas[i0], b1 = b0 + deltas[i1], c1 = c0 + deltas[i2];
                Vector3 fn1 = Vector3.Cross(b1 - a1, c1 - a1);

                AccumNorm(accOld, keys[i0], fn0); AccumNorm(accNew, keys[i0], fn1);
                AccumNorm(accOld, keys[i1], fn0); AccumNorm(accNew, keys[i1], fn1);
                AccumNorm(accOld, keys[i2], fn0); AccumNorm(accNew, keys[i2], fn1);
            }

            Vector3[] dn = new Vector3[n];
            for (int i = 0; i < n; i++)
            {
                if (!touch[i]) continue;
                Vector3 nOld, nNew;
                if (!accOld.TryGetValue(keys[i], out nOld) || !accNew.TryGetValue(keys[i], out nNew)) continue;
                if (nOld.sqrMagnitude < 1e-12f || nNew.sqrMagnitude < 1e-12f) continue;
                nOld.Normalize();
                nNew.Normalize();
                // Rotate original authored normal by the minimal rotation from nOld -> nNew
                // so custom smooth groups / shading normals are preserved identically at weight=0.
                Quaternion q = Quaternion.FromToRotation(nOld, nNew);
                Vector3 target = q * origNorms[i];
                dn[i] = target - origNorms[i];
            }
            return dn;
        }

        private static void AccumNorm(Dictionary<long, Vector3> map, long key, Vector3 fn)
        {
            Vector3 cur;
            if (map.TryGetValue(key, out cur))
                map[key] = cur + fn;
            else
                map[key] = fn;
        }

        private static bool HasAnyHipJcmShape(Mesh mesh)
        {
            for (int i = 0; i < mesh.blendShapeCount; i++)
                if (IsHipJcmShape(mesh.GetBlendShapeName(i))) return true;
            return false;
        }

    }
}
