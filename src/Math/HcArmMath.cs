using System;
using UnityEngine;

namespace KK_KneeRig
{
    /// <summary>
    /// Pure-bone arm kinematics deltas matching calibrated TrueHC (`HC_ArmProbe` +
    /// `HC_ArmMeshes`) and KK stock/garment fit (`scratch/fit_arm_math.py`).
    /// Covers upper-arm counter-twist, eccentric elbow olecranon/cubital pair +
    /// distal forearm crease sink, and wrist-cuff/forearm twist-swing distribution.
    /// Does NOT touch shoulder/clavicle (`cf_j_shoulder*` stays owned by game).
    /// </summary>
    internal struct HcArmDeltas
    {
        public float FlexDeg;
        public float Ramp;
        public float RotF;
        public float DxF;
        public float DzF;
        public float RotB;
        public float DxB;
        public float DzB;
        public float SxB;
        public float SzB;
        public float SideExpansion;
        public float RotFa0;

        public float ArmTwRaw;
        public float ArmTwLim;
        public Quaternion QArmD1;
        public Quaternion QArmD2;
        public Quaternion QArmD3;

        public float HandTwRaw;
        public float HandTwLim;
        public float HandSwY;
        public float HandSwZ;
        public Quaternion QFaD2;
        public Quaternion QWrD;
        public Quaternion QHandD;
    }

    /// <summary>
    /// Stage A/B singularity-free pure-bone Shoulder deltas for `cf_d_shoulder02_L/R`
    /// calibrated against TrueHC (`HC_ArmProbe` + `HC_ArmMeshes`) and KK/ABMX meshes
    /// (`scratch/test_abmx_and_rib_fix.py`). Eliminates HC's Euler gimbal-lock flip at
    /// `arm_rz=-90` and avoids KK's native `+6 cm` trapezius floating shrug while
    /// preserving `cf_j_arm00` invariance (`0.000 mm` distal drift).
    /// </summary>
    internal struct HcShoulderDeltas
    {
        public float ElevDeg;
        public float AdductDeg;
        public float SwYDeg;
        public float TwDeg;
        public float ShXDeg;
        public float ShYDeg;
        public float ShZDeg;
        public Quaternion QShParent;
        public Vector3 PivOff;
        public Vector3 Trans;
        public Vector3 LocalPosOffset;
    }

    internal struct HcAxillaDeltas
    {
        public float ElevDeg;
        public float Ramp;
        public float FoldRelief, ForwardSwing;
        public Quaternion QAxLoc;
        public Vector3 PushLoc;
        public Vector3 ScaleLoc;
    }

    // Per-arm bind-space landmarks. Same matcher and constraint in the Studio
    // driver and the offline rig. No vertex indices are assumed across bodies.
    internal sealed partial class HcElbowProfile
    {
        // Three upper rim points, four forearm points from shaft to fold,
        // then the upper shaft and the adjacent lateral fold edge.
        // Coordinates in mm in the forearm bind frame, mirrored on the left.
        private static readonly Vector3[] Reference = {
            new Vector3(-27.67f,-0.52f,29.08f), new Vector3(-10.51f,-4.70f,29.79f),
            new Vector3(2.90f,-8.00f,29.83f), new Vector3(70.13f,-10.93f,31.25f),
            new Vector3(50.13f,-7.98f,31.12f), new Vector3(31.30f,-5.10f,30.52f),
            new Vector3(16.30f,-2.29f,29.97f), new Vector3(-80.71f,-5.24f,32.94f),
            new Vector3(17.54f,-11.72f,30.16f),
            new Vector3(32.98f,-15.39f,29.94f), new Vector3(15.14f,6.77f,25.92f),
            new Vector3(29.15f,5.50f,27.77f), new Vector3(47.22f,3.37f,29.06f),
            new Vector3(18.15f,-21.60f,25.62f), new Vector3(52.19f,-18.94f,28.21f),
            new Vector3(34.03f,-24.76f,23.35f), new Vector3(26.94f,15.18f,22.30f),
            new Vector3(44.11f,13.75f,23.68f)
        };
        internal const int Count = 18;
        internal readonly int[] Index = new int[Count];
        internal readonly Vector3[] Bind = new Vector3[Count];
        internal readonly Vector3[] Point = new Vector3[Count];
        internal readonly float[] Weight = new float[Count];
        private readonly float[] error = new float[Count];

        // The shaft tangent can still break at the next row after the pivot has
        // exhausted its safe travel. Let that row follow the forearm a little
        // more. Neither helper's contribution nor the upper rim changes.
        internal int Arm = -1, Fore = -1;
        // Three pairs straddling the transverse diameter as the bend plane
        // rolls. Keep these separate from the deep-contact stencil: a body
        // missing a lateral row can still use the original fold and tip.
        private static readonly Vector3[] Rim = {
            new Vector3(2.72f,-29.02f,-0.12f), new Vector3(0.23f,25.96f,3.67f),
            new Vector3(1.74f,-26.07f,-10.37f), new Vector3(0.77f,22.80f,11.90f),
            new Vector3(3.41f,-24.52f,19.46f), new Vector3(-4.42f,13.55f,-23.94f)
        };
        internal readonly int[] RimIndex = new int[Rim.Length];
        internal readonly Vector3[] RimBind = new Vector3[Rim.Length];
        private readonly float[] rimError = new float[Rim.Length];
        internal bool HasArm3;
        // Local stencil in landmark order. Only the three inner forearm
        // samples (5,9,11) transfer weight. Missing side rows leave BM intact.
        private static readonly int[] Faces = {
            5,8,9, 4,5,9, 6,8,5, 10,6,11, 11,6,5, 12,11,5, 4,12,5,
            9,8,13, 14,4,9, 15,9,13, 14,9,15, 11,12,17, 16,11,17, 11,16,10
        };
        internal int SampleCount = 9;
        internal int[] Band = new int[0];
        private readonly Vector3[] delta = new Vector3[Count];
        private readonly Vector3[] posed = new Vector3[Count];

        internal void SetAxis(int i, Vector3 axis, float weight)
        {
            delta[i] = axis * Share(i, weight);
        }

        private static float Share(int i, float donor)
        {
            float factor = i == 5 ? 1f : i == 9 ? 0.65f : i == 11 ? 0.55f : 0f;
            return Mathf.Min(factor, 0.8f * donor / 0.022f);
        }

        // Limit the rotation and area loss of each small triangle bordering
        // the crease. Bound the quadratic term of the displaced normal too.
        private float SurfaceLimit(float amount, Vector3 shift, float mm)
        {
            if (SampleCount < Count || !(amount > 0f)) return 0f;
            for (int i = 4; i < Count; i++)
                posed[i] = (Point[i] - Point[4] + shift * (Weight[i] - Weight[4])) / mm;
            for (int i = 0; i < Faces.Length; i += 3)
            {
                int j = Faces[i], k = Faces[i + 1], l = Faces[i + 2];
                Vector3 ab = posed[k] - posed[j], ac = posed[l] - posed[j];
                Vector3 u = (delta[k] - delta[j]) / mm, v = (delta[l] - delta[j]) / mm;
                Vector3 n = Vector3.Cross(ab, ac);
                float area = n.magnitude;
                if (!(area > 0.01f)) return 0f;
                Vector3 dn = Vector3.Cross(u, ac) + Vector3.Cross(ab, v);
                float along = Vector3.Dot(n, dn) / area;
                float across = (dn - n * (along / area)).magnitude;
                float error = Vector3.Cross(u, v).magnitude * amount;
                float cost = Mathf.Max((error - along) / 0.55f, (across + error) / 0.42f + error - along);
                if (cost > 0f) amount = Mathf.Min(amount, area / cost);
            }
            return amount;
        }
        private readonly int[] indices = new int[4];
        private readonly float[] weights = new float[4];
        internal float Transfer;

        internal BoneWeight Adjust(int vertex, BoneWeight bw, float amount)
        {
            int n = Array.IndexOf(Band, vertex);
            if (n < 0 || amount <= 0f || Arm < 0 || Fore < 0) return bw;
            indices[0] = bw.boneIndex0; indices[1] = bw.boneIndex1;
            indices[2] = bw.boneIndex2; indices[3] = bw.boneIndex3;
            weights[0] = bw.weight0; weights[1] = bw.weight1;
            weights[2] = bw.weight2; weights[3] = bw.weight3;
            int donor = -1, receiver = -1;
            for (int k = 0; k < 4; k++)
            {
                if (weights[k] <= 0f) continue;
                if (indices[k] == Arm) donor = k;
                if (indices[k] == Fore) receiver = k;
            }
            if (donor < 0 || receiver < 0) return bw;
            float take = amount * Share(n == 0 ? 5 : n == 1 ? 9 : 11, weights[donor]);
            weights[donor] -= take;
            weights[receiver] += take;
            return HcArmMath.PackTop4(indices, weights, 4);
        }

        private float Residual(Vector3 a, Vector3 b, Vector3 c, float side, float slope, float mm, float fade)
        {
            float ex = (b.x - a.x) * side, ez = b.z - a.z;
            float len = Mathf.Sqrt(ex * ex + ez * ez);
            if (!(len > 5f * mm && ez < -0.4f * len)) return 0f;
            Vector3 axis = delta[5];
            float dx = axis.x * side, dz = axis.z;
            float gain = (ez * dx - ex * dz) / len;
            float roomGain = slope * dz - dx;
            if (!(gain > 25f * mm && roomGain > 0f)) return 0f;
            float gap = (ex * (c.z - b.z) - ez * (c.x - b.x) * side) / len;
            float room = (c.x - a.x) * side - slope * (c.z - a.z);
            // Stop before either the incoming tangent or the forearm shaft
            // would reverse sign. Allow the two sides of the crease to overlap.
            float amount = Mathf.Min((gap - 0.22f * mm) / gain, (room - 0.12f * mm) / roomGain);
            amount = Mathf.Min(amount, 1.8f * mm / axis.magnitude);
            return amount > 0f ? Mathf.Min(amount, 0.022f) * fade : 0f;
        }

        // A central posterior landmark, independent of the inner fold band.
        // Predict its current radius from LBS, not from an assumed bend curve.
        internal int TipIndex = -1;
        internal Vector3 TipBind;
        private float tipError = 9f;
        private float tipDepth;
        internal float TipDepth { get { return tipDepth; } }
        internal float FoldDepth { get; private set; }

        internal Vector3 SupportTip(Vector3 point, float influence, Vector3 dir,
            Vector3 pivot, float im, float isoZ, Matrix4x4 arm3, Matrix4x4 foreRest, bool left)
        {
            if (!(im > 0.05f && isoZ > 0.05f && influence > 0.35f && dir.z > 0f)) return Vector3.zero;
            float angle = Mathf.Atan2(dir.z, dir.x);
            float degrees = angle * Mathf.Rad2Deg;
            float fade = HcMath.Smooth01((degrees - 38f) / 39f)
                * (1f - 0.55f * HcMath.Smooth01((degrees - 124f) / 26f))
                * (1f - HcMath.Smooth01((Mathf.Abs(dir.y) - 0.06f) / 0.32f));
            if (!(fade > 0f)) return Vector3.zero;

            // Estimate straight-arm depth from the stock posterior row.
            // Its upper and forearm shares scale separately under ABMX.
            float upper = HcMath.MatrixAxisScale(arm3).z;
            float fore = HcMath.MatrixAxisScale(foreRest).z;
            float radius = tipDepth * (0.35f + 0.17f * upper + 0.48f * fore) / isoZ;
            if (!(radius > 0.008f && radius < 0.075f)) return Vector3.zero;
            Vector3 origin = pivot - new Vector3(0f, 0f, HcArmMath.PivotElbOffF * im);
            Vector3 tip = point - origin;
            tip.y = 0f;
            Vector3 normal = new Vector3((left ? -1f : 1f) * Mathf.Sin(0.5f * angle),
                0f, -Mathf.Cos(0.5f * angle));
            float h = Vector3.Dot(tip, normal);
            float target = 0.91f * radius;
            float deficit = target * target - tip.sqrMagnitude;
            if (!(h > 0.25f * radius && deficit > 0f)) return Vector3.zero;

            // Intersect the outward ray with the desired radius. Keep a
            // soft travel limit so a deep fold never turns into a beak.
            float step = Mathf.Sqrt(h * h + deficit) - h;
            float travel = HcArmMath.SoftClampRange(step, 0.066f * radius, 0.11f * radius);
            return normal * (fade * travel * HcMath.Smooth01(step / (0.02f * radius)) / influence);
        }

        // Both helpers initially have identical bind and posed matrices.
        // Trade part of the broad compensation for a local crest, tapering
        // the latter if the current sample already projects far enough.
        internal Vector3 TipCrest(Vector3 point, float influence, Vector3 dir,
            Vector3 pivot, float im, float isoZ, Matrix4x4 arm3, Matrix4x4 foreRest, bool left,
            ref Vector3 broad)
        {
            if (!(influence > 0.24f && im > 0.05f && isoZ > 0.05f && dir.z > 0f)) return Vector3.zero;
            float angle = Mathf.Atan2(dir.z, dir.x);
            float degrees = angle * Mathf.Rad2Deg;
            float fade = HcMath.Smooth01((degrees - 38f) / 42f)
                * (1f - 0.42f * HcMath.Smooth01((degrees - 120f) / 30f))
                * (1f - HcMath.Smooth01((Mathf.Abs(dir.y) - 0.06f) / 0.32f));
            if (!(fade > 0f)) return Vector3.zero;
            float radius = tipDepth * (0.35f + 0.17f * HcMath.MatrixAxisScale(arm3).z
                + 0.48f * HcMath.MatrixAxisScale(foreRest).z) / isoZ;
            if (!(radius > 0.008f && radius < 0.075f)) return Vector3.zero;
            Vector3 tip = point - pivot + new Vector3(0f, 0f, HcArmMath.PivotElbOffF * im);
            tip.y = 0f;
            Vector3 normal = new Vector3((left ? -1f : 1f) * Mathf.Sin(0.5f * angle), 0f, -Mathf.Cos(0.5f * angle));
            if (!(Vector3.Dot(tip, normal) > 0.25f * radius)) return Vector3.zero;
            float headroom = 1f - HcMath.Smooth01((tip.magnitude / radius - 0.91f) / 0.12f);
            broad *= 0.70f;
            return normal * (Mathf.Min(0.00185f, 0.063f * radius) * fade * headroom / influence);
        }

        internal HcElbowProfile()
        {
            for (int i = 0; i < Count; i++) { Index[i] = -1; error[i] = 16f; }
            for (int i = 0; i < Rim.Length; i++) { RimIndex[i] = -1; rimError[i] = 9f; }
        }

        internal void Match(int v, Vector3 bind, Vector3 frame, bool left)
        {
            if (Mathf.Abs(frame.x) < 0.008f && Mathf.Abs(frame.y) > 0.010f)
            {
                Vector3 sample = frame * 1000f;
                if (left) sample.x = -sample.x;
                for (int i = 0; i < Rim.Length; i++)
                {
                    float r = (sample - Rim[i]).sqrMagnitude;
                    if (r < rimError[i]) { rimError[i] = r; RimIndex[i] = v; RimBind[i] = bind; }
                }
            }
            if (frame.z < -0.026f && Mathf.Abs(frame.x) < 0.005f)
            {
                Vector3 refTip = new Vector3(left ? -0.9f : 0.9f, 2f, -30.3f);
                float err = (frame * 1000f - refTip).sqrMagnitude;
                if (err < tipError)
                {
                    tipError = err;
                    TipIndex = v;
                    TipBind = bind;
                    tipDepth = -frame.z;
                }
                return;
            }
            if (frame.z < 0.018f || frame.z > 0.037f || Mathf.Abs(frame.y) > 0.029f) return;
            int first = frame.z < 0.024f || Mathf.Abs(frame.y) > 0.016f ? 9 : 0;
            Vector3 p = frame * 1000f;
            if (left) p.x = -p.x;
            for (int i = first; i < Count; i++)
            {
                float d = (p - Reference[i]).sqrMagnitude;
                if (d < error[i])
                {
                    Index[i] = v; Bind[i] = bind; error[i] = d;
                    if (i == 2) FoldDepth = frame.z;
                }
            }
        }

        internal bool Complete()
        {
            for (int i = 0; i < 9; i++) if (Index[i] < 0) return false;
            for (int i = 9; i < Count; i++) if (Index[i] < 0) return true;
            for (int i = 0; i < Count; i++)
                for (int j = 0; j < i; j++) if (Index[i] == Index[j]) return true;
            SampleCount = Count;
            Band = new int[] { Index[5], Index[9], Index[11] };
            return true;
        }

        // Project the local FK direction into the isotropic bend plane.
        internal static Vector3 Direction(Quaternion local, Vector3 iso, bool left)
        {
            Vector3 v = local * (left ? Vector3.left : Vector3.right);
            if (iso.x <= 0.05f || iso.z <= 0.05f) return Vector3.zero;
            return new Vector3((left ? -v.x : v.x) / iso.x, v.y, v.z / iso.z);
        }

        // Solve one bounded translation of the B pivot. All measurements are
        // in the current skin, expressed in right-handed reference-arm units.
        internal Vector3 Solve(Vector3 dir, float im, bool left)
        {
            Transfer = 0f;
            if (!(im > 0.05f && dir.z > 0f)) return Vector3.zero;
            float angle = Mathf.Atan2(dir.z, dir.x) * Mathf.Rad2Deg;
            if (!(angle > 110.2f && angle < 129.8f)) return Vector3.zero;
            float fade = HcMath.Smooth01((angle - 110.2f) / 5f)
                * HcMath.Smooth01((129.8f - angle) / 5f)
                * (1f - HcMath.Smooth01((Mathf.Abs(dir.y) - 0.06f) / 0.32f));
            float side = left ? -1f : 1f;
            float mm = 0.001f * im;
            Vector3 a = Point[3], b = Point[4], c = Point[5];
            float top = Mathf.Max(Point[0].z, Mathf.Max(Point[1].z, Point[2].z));
            fade *= HcMath.Smooth01(((b.z - top) / mm + 2.0f) / 4.5f);
            if (!(fade > 0f)) return Vector3.zero;
            float ex = (b.x - a.x) * side, ez = b.z - a.z;
            float fx = (c.x - b.x) * side, fz = c.z - b.z;
            float len = Mathf.Sqrt(ex * ex + ez * ez);
            if (!(len > 5f * mm && ez < -0.4f * len)) return Vector3.zero;

            // Signed distance of C to AB. Differentiate the moving tangent,
            // including the smaller influence of B on its two anchor rows.
            float gap = (ex * fz - ez * fx) / len;
            float lever = (fx * ex + fz * ez) / (len * len);
            float gain = (Weight[5] - Weight[4] - lever * (Weight[4] - Weight[3])) * (-ez / len);
            if (!(gain > 0.05f && gap > 0.16f * mm)) return Vector3.zero;
            // Spend part of the residual on the vertical component. This rotates
            // the segment CB towards AB without requiring the entire rim to
            // advance. Only use it on an exposed crease with upper-arm support.
            float support = HcMath.Smooth01((Point[1].z - Point[0].z) / mm + 0.9f);
            float open = HcMath.Smooth01((b.z - top) / (2.4f * mm));
            float depth = Mathf.Min(0.78f * mm, (gap - 0.16f * mm) * 2.6f) * support * open;
            float travel = Mathf.Min(7.25f * mm, (gap - 0.16f * mm) / gain - depth * ex / (-ez));
            Vector3 anchor = a;
            for (int i = 0; i < 9; i++)
            {
                posed[i] = Point[i];
                posed[i].z -= Weight[i] * depth;
            }
            a = posed[3];

            // Guard the shaft and the next two rings against overshoot. The
            // crease itself may overlap, so this is not a separation test.
            float slope = dir.x / dir.z;
            for (int i = 4; i <= 6; i++)
            {
                float w = Weight[i] - Weight[3];
                if (w <= 0.001f) continue;
                float room = (posed[i].x - a.x) * side - slope * (posed[i].z - a.z);
                float margin = (i == 4 ? 0.30f : i == 5 ? 0.16f : 0.45f) * mm;
                travel = Mathf.Min(travel, (Mathf.Max(room, 0f) + margin) / w);
            }
            // An upper-arm row can own the silhouette even when C is
            // recessed. Bound both edges that lead into the forearm.
            float plane = posed[7].z + 3.35f * mm;
            for (int i = 0; i < 3; i++)
            {
                int j = i == 0 ? 1 : 2;
                int k = i == 0 ? 2 : i == 1 ? 6 : 8;
                float rise = posed[k].z - posed[j].z;
                if (rise <= 0.1f * mm) continue;
                float t = Mathf.Clamp01((plane - posed[j].z) / rise);
                float w = Weight[j] + t * (Weight[k] - Weight[j]) - Weight[3];
                if (w <= 0.001f) continue;
                Vector3 h = posed[j] + (posed[k] - posed[j]) * t;
                float room = (h.x - a.x) * side - slope * (h.z - a.z);
                float limit = (Mathf.Max(room, 0f) + 0.24f * mm) / w;
                float expose = HcMath.Smooth01((posed[k].z - plane) / (1.65f * mm) + 1f);
                travel -= expose * Mathf.Max(0f, travel - limit);
            }
            if (!(travel >= 0f && travel < 0.1f && depth >= 0f)) return Vector3.zero;
            Vector3 shift = new Vector3(-side * travel * fade, 0f, -depth * fade);
            Transfer = Residual(anchor + shift * Weight[3], b + shift * Weight[4],
                c + shift * Weight[5], side, slope, mm, fade);
            Transfer = SurfaceLimit(Transfer, shift, mm);
            return shift;
        }
    }

    /// <summary>
    /// Stateless numeric core for multi-part Arm / Elbow / Forearm / Wrist kinematics and
    /// 3-D weight fields.  1:1 with `scratch/fit_arm_math.py`; contains zero ConfigEntry
    /// reads so it executes identically inside Unity runtime and the offline C# harness.
    /// </summary>
    internal static class HcArmMath
    {
        internal const float NormArmLen = 0.25300f;
        internal const float HcBoneArmLen = 0.21750f;
        internal const float HcToKkArm = NormArmLen / HcBoneArmLen; // 1.1632184f
        // KK arm cross-section radius (~28.5mm) is 0.80x of HC (~35.5mm at matched length);
        // radial/crease bone displacements scale with arm girth so the bent elbow never bloats.
        internal const float ArmGirthToHc = 0.80f;

        internal const float RampStart = 2.0f;
        // Share the longer positive ramp between the bridge and all skin
        // rows. Keep extension on its original calibration.
        internal const float RampSpan = 22.0f;

        internal const float PivotElbOffF = -0.025f * HcToKkArm; // -0.02908046 m (-Z outer olecranon)
        internal const float PivotElbOffB = +0.030f * HcToKkArm; // +0.03489655 m (+Z inner crease)

        internal const float ElbRingLo = -0.075f;
        internal const float ElbRingHi = 0.075f;
        internal const float ElbRingFade = 0.025f;
        internal const float ElbCleanLo = -0.175f;
        internal const float ElbCleanHi = 0.225f;

        internal const float ZBlendElb = 0.022f;
        internal const float MaxElbHelperSum = 0.92f;
        internal const float GmNear = 0.060f;
        internal const float AlphaBridge = 1.0f;

        internal const float UpperArmTwLim = 145.0f;
        internal const float WristTwLim = 130.0f;
        internal const float WristSwLim = 75.0f;

        // HC Dual-Bone Shoulder Split:
        // 1) Stock `cf_d_shoulder02_L/R` acts as HC `cf_s_shoulder01` (medial clavicle / collarbone):
        //    gentle elevation/swing so collarbone, bra-straps, and collars never hump or clip.
        internal const float NormClavLen = 0.09401f;
        internal const float ShldKx = 0.08f;
        internal const float ShldKy = 0.30f;
        internal const float ShldKzUp = 0.26f;
        internal const float ShldKzDn = 0.00f;
        internal const float ShldPivMed = 0.072f;
        internal const float ShldPivY = -0.004f;
        internal const float ShldTransXUp = 0.001f;
        internal const float ShldTransYUp = 0.008f;
        internal const float ShldClampStart = 85.0f;
        internal const float ShldClampCap = 110.0f;
        internal const float ShldTwStart = 80.0f;
        internal const float ShldTwCap = 115.0f;

        // 2) Virtual `KB_Deltoid_L/R` acts as HC `cf_j_shoulder02` (outer deltoid / shoulder cap):
        //    placed near the acromion (`-20mm` medial, `+10mm` up from `cf_j_arm00`) with gentle
        //    anatomical acromion lift (`+16mm` Y, `+5mm` X at 90 deg) to cancel cosine drop on top
        //    of the shoulder, splitting `cf_s_shoulder02` across `sX in [-35mm, 0mm]`.
        internal const float AxRampStart = 2.0f;
        internal const float AxRampSpan = 8.0f;
        internal const float AxElevSpan = 88.0f;
        internal const float DeltPivMed = -0.020f;
        internal const float DeltPivY = 0.010f;
        internal const float DeltKzUp = 0.54f;
        internal const float DeltKy = 0.52f;
        internal const float DeltKx = 0.22f;
        internal const float DeltPushIn = 0.005f;
        internal const float DeltPushY = 0.016f;
        internal const float DeltPushZ = 0.000f;
        internal const float DeltScaleYDrop = 0.00f;
        internal const float DeltScaleZDrop = 0.00f;
        internal const float DeltXLo = -0.035f;
        internal const float DeltXHi = 0.000f;

        // 18 samples over s_std = -0.080 .. +0.090 m, step 0.010 m (calibrated in fit_arm_math.py).
        internal static readonly float[] TblEfOuter = new float[] {
            0.000f, 0.000f, 0.000f, 0.002f, 0.012f, 0.090f, 0.285f, 0.490f, 0.625f,
            0.650f, 0.560f, 0.370f, 0.170f, 0.055f, 0.015f, 0.000f, 0.000f, 0.000f
        };

        internal static readonly float[] TblEfInner = new float[] {
            0.000f, 0.000f, 0.000f, 0.000f, 0.000f, 0.000f, 0.008f, 0.016f, 0.022f,
            0.016f, 0.008f, 0.002f, 0.000f, 0.000f, 0.000f, 0.000f, 0.000f, 0.000f
        };

        internal static readonly float[] TblEbInner = new float[] {
            0.002f, 0.015f, 0.045f, 0.085f, 0.255f, 0.300f, 0.375f, 0.413f, 0.451f,
            0.477f, 0.465f, 0.401f, 0.289f, 0.165f, 0.080f, 0.025f, 0.005f, 0.000f
        };

        internal static readonly float[] TblEbOuter = new float[] {
            0.000f, 0.000f, 0.000f, 0.000f, 0.000f, 0.002f, 0.004f, 0.005f, 0.005f,
            0.005f, 0.003f, 0.001f, 0.000f, 0.000f, 0.000f, 0.000f, 0.000f, 0.000f
        };

        internal static readonly float[] TblFaOuter = new float[] {
            1.000f, 1.000f, 1.000f, 1.000f, 1.000f, 1.000f, 0.990f, 0.975f, 0.935f,
            0.800f, 0.560f, 0.260f, 0.050f, 0.000f, 0.000f, 0.000f, 0.000f, 0.000f
        };

        internal static readonly float[] TblFaInner = new float[] {
            1.000f, 1.000f, 1.000f, 1.000f, 0.977f, 0.955f, 0.850f, 0.788f, 0.616f,
            0.441f, 0.263f, 0.099f, 0.003f, 0.000f, 0.000f, 0.000f, 0.000f, 0.000f
        };

        private static float SplineElb(float[] tbl, float s)
        {
            float u = (s + 0.080f) / 0.010f;
            if (u <= 0f) return tbl[0];
            int last = tbl.Length - 1;
            if (u >= last) return tbl[last];
            int i = (int)u;
            float t = u - i;
            t = t * t * (3f - 2f * t);
            return tbl[i] * (1f - t) + tbl[i + 1] * t;
        }

        internal static float GirthRamp(float flexDeg)
        {
            float af = Mathf.Abs(flexDeg);
            if (flexDeg < 0f) return HcMath.Smoother01((af - RampStart) / 7f);
            return HcMath.Smooth01((af - RampStart) / RampSpan);
        }

        internal static float ElbowRingGate(float sStd)
        {
            float lo = HcMath.Smooth01((sStd - ElbRingLo) / ElbRingFade);
            float hi = HcMath.Smooth01((ElbRingHi - sStd) / ElbRingFade);
            return lo < hi ? lo : hi;
        }

        internal static float SoftClamp(float x, float lim)
        {
            if (lim <= 1e-6f) return 0f;
            return (float)(lim * Math.Tanh(x / lim));
        }

        internal static float SoftClampRange(float x, float start, float cap)
        {
            float ax = x >= 0f ? x : -x;
            if (ax <= start) return x;
            float over = ax - start;
            float span = cap - start;
            if (span <= 1e-6f) return x >= 0f ? start : -start;
            float y = start + span * (float)Math.Tanh(over / span);
            return x >= 0f ? y : -y;
        }

        internal static Vector3 QuatRotVec(Quaternion q, Vector3 v)
        {
            Quaternion p = new Quaternion(v.x, v.y, v.z, 0f);
            Quaternion r = HcMath.QuatMul(q, HcMath.QuatMul(p, HcMath.QuatInv(q)));
            return new Vector3(r.x, r.y, r.z);
        }

        /// <summary>
        /// Signed anatomical forward flexion angle (+ = palm toward chest/+Z,
        /// - = hyperextension toward -Z) from relative local rotation of cf_j_forearm01.
        /// Projected onto XZ flexion plane so slight axial twist or carry angle is immune
        /// to gimbal singularity.
        /// </summary>
        internal static float ComputeElbowFlexDeg(Quaternion qRelForearm, bool isLeft)
        {
            Vector3 restDir = isLeft ? Vector3.left : Vector3.right;
            Vector3 v = qRelForearm * restDir;
            float fwd = isLeft ? -v.x : v.x;
            float ang = Mathf.Atan2(v.z, fwd) * Mathf.Rad2Deg;
            return HcMath.Clamp(ang, -160f, 160f);
        }

        /// <summary>
        /// Singularity-free twist around local bone X axis in [-180, 180] deg
        /// plus residual YZ swing (`q = qSwing * qTwistX`).
        /// </summary>
        internal static void SwingTwistXDeg(Quaternion q, out float twDeg, out Quaternion qSwing)
        {
            float nx = Mathf.Sqrt(q.x * q.x + q.w * q.w);
            if (nx < 1e-12f)
            {
                twDeg = 0f;
                qSwing = q;
                return;
            }
            float tx = q.x / nx;
            float tw = q.w / nx;
            if (tw < 0f) { tx = -tx; tw = -tw; }
            twDeg = 2f * Mathf.Atan2(tx, tw) * Mathf.Rad2Deg;
            Quaternion qTwInv = new Quaternion(-tx, 0f, 0f, tw);
            qSwing = HcMath.QuatMul(q, qTwInv);
            if (qSwing.w < 0f)
                qSwing = new Quaternion(-qSwing.x, -qSwing.y, -qSwing.z, -qSwing.w);
        }

        /// <summary>
        /// Extract `(ry, rz)` in degrees from a residual swing quaternion via quaternion log map.
        /// </summary>
        internal static void SwingYzAnglesDeg(Quaternion qSwing, out float ryDeg, out float rzDeg)
        {
            Quaternion q = HcMath.QuatNorm(qSwing.x, qSwing.y, qSwing.z, qSwing.w);
            if (q.w < 0f) q = new Quaternion(-q.x, -q.y, -q.z, -q.w);
            float s = Mathf.Sqrt(Mathf.Max(0f, q.x * q.x + q.y * q.y + q.z * q.z));
            if (s < 1e-9f)
            {
                ryDeg = 0f;
                rzDeg = 0f;
                return;
            }
            float ang = 2f * Mathf.Atan2(s, q.w) * Mathf.Rad2Deg;
            ryDeg = ang * (q.y / s);
            rzDeg = ang * (q.z / s);
        }

        /// <summary>
        /// Pure 3-D circumferential elbow shares `(wArm, wFa, wEf, wEb)` summing to 1.0.
        /// Coordinates are in elbow-centered standard arm frame (`x` = mesh X, `y` = mesh Y,
        /// `z` = anterior +Z).
        /// </summary>
        internal static void Shares3DElbow(float x, float y, float z, float armLen, bool isLeft,
            out float wArm, out float wFa, out float wEf, out float wEb)
        {
            float al = armLen >= 0.05f ? armLen : NormArmLen;
            float scale = NormArmLen / al;
            float sStd = (isLeft ? x : -x) * scale;
            float zStd = z * scale;

            float fr = HcMath.Smooth01((zStd + ZBlendElb) / (2f * ZBlendElb)); // 1=inner +Z, 0=outer -Z
            float back = 1f - fr;

            float ef = SplineElb(TblEfOuter, sStd) * back + SplineElb(TblEfInner, sStd) * fr;
            float eb = SplineElb(TblEbInner, sStd) * fr + SplineElb(TblEbOuter, sStd) * back;
            float efEb = ef + eb;
            if (efEb > MaxElbHelperSum)
            {
                float k = MaxElbHelperSum / efEb;
                ef *= k;
                eb *= k;
                efEb = MaxElbHelperSum;
            }
            float rem = 1f - efEb;
            float faFrac = SplineElb(TblFaOuter, sStd) * back + SplineElb(TblFaInner, sStd) * fr;
            wFa = rem * faFrac;
            wArm = rem * (1f - faFrac);
            wEf = ef;
            wEb = eb;
        }

        private static readonly int[] _workIdx = new int[10];
        private static readonly float[] _workWt = new float[10];

        // Several sleeve rings can share a nearest body sample. Evaluate the
        // inside crease at the cloth position and taper back to the transfer
        // toward the shaft and the sides. Only used during skin construction.
        internal static BoneWeight InnerSleeveTarget(BoneWeight nearest, Vector3 p, Vector3 sample,
            float armLen, bool isLeft, int arm, int forearm, int front, int back)
        {
            if (arm < 0 || forearm < 0 || front < 0 || back < 0) return nearest;
            float scale = NormArmLen / armLen;
            float blend = HcMath.Smooth01((p.z * scale - 0.010f) / 0.014f)
                * HcMath.Smooth01((0.056f - Mathf.Abs(p.x) * scale) / 0.024f)
                * HcMath.Smooth01(((isLeft ? p.x : -p.x) * scale + 0.006f) / 0.018f)
                * HcMath.Smooth01(((p.z - sample.z) * scale - 0.003f) / 0.004f);
            if (blend <= 0f) return nearest;

            float a, f, ef, eb;
            Shares3DElbow(p.x, p.y, p.z, armLen, isLeft, out a, out f, out ef, out eb);
            int n = 0;
            float keep = 1f - blend;
            AccumSlot(_workIdx, _workWt, ref n, nearest.boneIndex0, nearest.weight0 * keep);
            AccumSlot(_workIdx, _workWt, ref n, nearest.boneIndex1, nearest.weight1 * keep);
            AccumSlot(_workIdx, _workWt, ref n, nearest.boneIndex2, nearest.weight2 * keep);
            AccumSlot(_workIdx, _workWt, ref n, nearest.boneIndex3, nearest.weight3 * keep);
            AccumSlot(_workIdx, _workWt, ref n, arm, a * blend);
            AccumSlot(_workIdx, _workWt, ref n, forearm, f * blend);
            AccumSlot(_workIdx, _workWt, ref n, front, ef * blend);
            AccumSlot(_workIdx, _workWt, ref n, back, eb * blend);
            return PackTop4(_workIdx, _workWt, n);
        }

        // Reserve one of the four influences for the shaft duplicate. Any
        // small opposing elbow tail is merged before the stock ramp, so the
        // actual split at full weight is position neutral. Keep twist, other
        // plugins' bones and large contributors intact.
        internal static bool SplitRidge(ref BoneWeight row, Vector3 p, bool left,
            int upper, int fore, int front, int back, int ridge, out BoneWeight split)
        {
            split = row;
            float x = left ? -p.x : p.x;
            if (p.z >= -0.004f || x <= 0.00165f || x >= 0.100f) return false;
            float r = Mathf.Sqrt(p.z * p.z + p.y * p.y);
            float h = -p.z / r;
            // Pick up the first row past the tip gradually, then span the
            // wider next two rows. A single late ramp leaves a flat spot.
            float start = x - 0.00165f;
            float rise = 0.36f * HcMath.Smooth01(start / 0.008f)
                + 0.64f * HcMath.Smooth01(start / 0.020f);
            float share = 0.5f * h * h * h * h * rise
                * HcMath.Smooth01((0.051f - x) / 0.027f);
            // Carry the taper past the wide gap between the next two rings.
            // Keep the new part close to the posterior midline, off the rims.
            bool distal = x >= 0.051f;
            if (x > 0.035f)
                share += 0.26f * h * h * h * h * h * HcMath.Smooth01((x - 0.035f) / 0.013f)
                    * HcMath.Smooth01((0.100f - x) / 0.043f);
            if (share < 0.001f) return false;
            int n = 0, tail = -1;
            float shaft = 0f;
            bool hasFront = false;
            for (int k = 0; k < 4; k++)
            {
                int j = k == 0 ? row.boneIndex0 : k == 1 ? row.boneIndex1 : k == 2 ? row.boneIndex2 : row.boneIndex3;
                float a = k == 0 ? row.weight0 : k == 1 ? row.weight1 : k == 2 ? row.weight2 : row.weight3;
                if (a <= 0f) continue;
                if (j == fore) { shaft += a; continue; }
                if (j == front) hasFront = true;
                if (((j == upper && a < 0.022f) || (j == back && a < 0.006f)
                    || (distal && j == front && a < 0.0015f))
                    && (tail < 0 || a < _workWt[tail])) tail = n;
                AccumSlot(_workIdx, _workWt, ref n, j, a);
            }
            if (shaft < 0.15f) return false;
            if (n > 2)
            {
                if (tail < 0) return false;
                float transfer = _workWt[tail];
                // Only merge a negligible opposing elbow tail on the shaft.
                // Never evict a twist, wrist or external bone to fit the split.
                if (distal ? transfer >= 0.0015f : !hasFront) return false;
                --n;
                _workIdx[tail] = _workIdx[n];
                _workWt[tail] = _workWt[n];
                if (distal) shaft += transfer;
                else AccumSlot(_workIdx, _workWt, ref n, front, transfer);
            }
            AccumSlot(_workIdx, _workWt, ref n, fore, shaft);
            if (!distal) row = PackTop4(_workIdx, _workWt, n);
            share = Mathf.Min(share, shaft * 0.9f);
            for (int k = 0; k < n; k++)
                if (_workIdx[k] == fore) _workWt[k] -= share;
            AccumSlot(_workIdx, _workWt, ref n, ridge, share);
            split = PackTop4(_workIdx, _workWt, n);
            return true;
        }

        // Share the outer carrier between the broad bend and the olecranon.
        // Only trade the tiny opposing helper tail. Never drop a shaft bone
        // or an unrelated fourth influence to make space.
        internal static BoneWeight SplitTip(BoneWeight w, Vector3 p, bool left, int front, int back, int tip,
            bool separateRidge)
        {
            if (tip < 0 || p.z >= -0.021f) return w;
            float x = (left ? -p.x : p.x) - 0.001f;
            // Bring the last two upper-arm rows onto the crest together.
            // Keep the same footprint and the original fallback without a ridge.
            float longitudinal = x < 0f
                ? (0.019f + x) / (separateRidge ? 0.011f : 0.019f)
                : 1f - x / 0.021f;
            float band = HcMath.Smooth01(longitudinal)
                * HcMath.Smooth01(1f - Mathf.Abs(p.y - 0.002f) / 0.022f)
                * HcMath.Smooth01((-p.z - 0.021f) / 0.006f);
            if (band < 0.008f) return w;
            int n = 0;
            float f = 0f, b = 0f;
            for (int k = 0; k < 4; k++)
            {
                float a = k == 0 ? w.weight0 : k == 1 ? w.weight1 : k == 2 ? w.weight2 : w.weight3;
                int j = k == 0 ? w.boneIndex0 : k == 1 ? w.boneIndex1 : k == 2 ? w.boneIndex2 : w.boneIndex3;
                if (j == front) f += a;
                else if (j == back) b += a;
                else AccumSlot(_workIdx, _workWt, ref n, j, a);
            }
            if (b > 0.006f || f < 0.12f || n > 2) return w;
            float share = f * band * 0.85f;
            AccumSlot(_workIdx, _workWt, ref n, front, f + b - share);
            AccumSlot(_workIdx, _workWt, ref n, tip, share);
            return PackTop4(_workIdx, _workWt, n);
        }

        internal static bool ComputeElbowWeightTarget(
            float x, float y, float z, float armLen, bool isLeft,
            int[] srcIdx, float[] srcWt,
            int armFallbackIdx, int arm1Idx, int arm2Idx, int arm3Idx,
            int fa1Idx, int fa2Idx, int efOrigIdx, int ebOrigIdx,
            int fIdx, int bIdx,
            out BoneWeight fullBw, int[] poolBones = null, float[] poolTargets = null)
        {
            fullBw = new BoneWeight();
            float al = armLen >= 0.05f ? armLen : NormArmLen;
            float scale = NormArmLen / al;
            float sVal = (isLeft ? x : -x) * scale;
            if (sVal < ElbCleanLo || sVal > ElbCleanHi) return false;
            float rCross = Mathf.Sqrt(y * y + z * z) * scale;
            if (rCross > 0.095f) return false;

            float g = ElbowRingGate(sVal);
            float wPool = 0f;
            float wStA = 0f, wStF = 0f, wStEf = 0f, wStEb = 0f;
            for (int k = 0; k < 4; k++)
            {
                int idx = srcIdx[k];
                float wt = srcWt[k];
                if (wt <= 1e-6f) continue;
                if (idx == armFallbackIdx) { wPool += wt; wStA += wt; }
                else if (idx == fa1Idx) { wPool += wt; wStF += wt; }
                else if (efOrigIdx >= 0 && idx == efOrigIdx) { wPool += wt; wStEf += wt; }
                else if (ebOrigIdx >= 0 && idx == ebOrigIdx) { wPool += wt; wStEb += wt; }
            }

            int n = 0;
            int[] outIdx = _workIdx;
            float[] outWt = _workWt;

            if (g > 1e-4f && wPool > 0.02f)
            {
                float a, f, ef, eb;
                Shares3DElbow(x, y, z, al, isLeft, out a, out f, out ef, out eb);

                // The outer carrier is still prominent a ring or two down
                // the forearm. Let those rows turn with the shaft sooner.
                // Use the local bind radius so this mirrors and scales with
                // the mesh. Keep the crest, inner rows and lateral rims out.
                if (sVal < 0f && z < 0f && rCross > 0.008f && ef > 0f)
                {
                    float distal = -sVal / rCross;
                    // Carry the transition a little farther over the crest.
                    // A short ramp here creases the next row in oblique
                    // flexion. Fade to zero with zero slope at the sides.
                    float posterior = -z * scale / rCross;
                    float span = 0.80f + 0.13f * HcMath.Smooth01((posterior - 0.82f) / 0.18f);
                    float band = HcMath.Smooth01((distal - 0.06f) / span)
                        * HcMath.Smooth01((1.75f - distal) / 0.55f)
                        * posterior * posterior;
                    // A small counterweight on the existing upper-arm slot
                    // limits axial slide in deep bends. Never create a new
                    // influence at the expense of the forearm twist bone.
                    float release = ef * band;
                    float upper = 0.05f * release * HcMath.Smooth01(a / 0.007f);
                    a += upper;
                    f += 0.60f * release;
                    ef -= 0.60f * release + upper;
                }

                for (int k = 0; k < 4; k++)
                {
                    int idx = srcIdx[k];
                    float wt = srcWt[k];
                    if (wt <= 1e-6f) continue;
                    if (idx == armFallbackIdx || idx == fa1Idx
                        || (efOrigIdx >= 0 && idx == efOrigIdx)
                        || (ebOrigIdx >= 0 && idx == ebOrigIdx))
                        continue;
                    AccumSlot(outIdx, outWt, ref n, idx, wt);
                }

                AccumSlot(outIdx, outWt, ref n, armFallbackIdx, (1f - g) * wStA + g * wPool * a);
                AccumSlot(outIdx, outWt, ref n, fa1Idx, (1f - g) * wStF + g * wPool * f);
                float wf = g * wPool * ef;
                if (wf > 1e-6f) AccumSlot(outIdx, outWt, ref n, fIdx, wf);
                else if ((1f - g) * wStEf > 1e-6f && efOrigIdx >= 0)
                    AccumSlot(outIdx, outWt, ref n, efOrigIdx, (1f - g) * wStEf);

                float wb = g * wPool * eb;
                if (wb > 1e-6f) AccumSlot(outIdx, outWt, ref n, bIdx, wb);
                else if ((1f - g) * wStEb > 1e-6f && ebOrigIdx >= 0)
                    AccumSlot(outIdx, outWt, ref n, ebOrigIdx, (1f - g) * wStEb);
            }
            else
            {
                // Outside active elbow ring: recycle stray cross-joint bleed from
                // cf_s_elbo / cf_s_elboback / opposite segment onto rigid shaft owners.
                bool changed = false;
                for (int k = 0; k < 4; k++)
                {
                    int idx = srcIdx[k];
                    float wt = srcWt[k];
                    if (wt <= 1e-6f) continue;
                    if (sVal >= 0f && (idx == fa1Idx
                        || (efOrigIdx >= 0 && idx == efOrigIdx)
                        || (ebOrigIdx >= 0 && idx == ebOrigIdx)))
                    {
                        int dst = armFallbackIdx;
                        if (arm2Idx >= 0 && sVal > 0.110f) dst = arm2Idx;
                        if (arm1Idx >= 0 && sVal > 0.195f) dst = arm1Idx;
                        AccumSlot(outIdx, outWt, ref n, dst, wt);
                        changed = true;
                    }
                    else if (sVal < 0f && ((arm3Idx >= 0 && idx == arm3Idx)
                        || (efOrigIdx >= 0 && idx == efOrigIdx)
                        || (ebOrigIdx >= 0 && idx == ebOrigIdx)))
                    {
                        int dst = fa1Idx;
                        if (fa2Idx >= 0 && sVal < -0.105f) dst = fa2Idx;
                        AccumSlot(outIdx, outWt, ref n, dst, wt);
                        changed = true;
                    }
                    else
                    {
                        AccumSlot(outIdx, outWt, ref n, idx, wt);
                    }
                }
                if (!changed) return false;
            }

            CopyPoolTargets(poolBones, poolTargets, outIdx, outWt, n);
            fullBw = PackTop4(outIdx, outWt, n);
            return fullBw.weight0 > 1e-6f;
        }

        private static void CopyPoolTargets(int[] poolBones, float[] poolTargets,
            int[] indices, float[] weights, int count)
        {
            if (poolTargets == null) return;
            Array.Clear(poolTargets, 0, poolTargets.Length);
            for (int i = 0; i < poolBones.Length; i++)
                for (int j = 0; j < count; j++)
                    if (indices[j] == poolBones[i]) poolTargets[i] += weights[j];
        }

        private static void AccumSlot(int[] idx, float[] wt, ref int n, int b, float w)
        {
            if (b < 0 || w <= 1e-7f) return;
            for (int i = 0; i < n; i++)
            {
                if (idx[i] == b) { wt[i] += w; return; }
            }
            if (n < idx.Length)
            {
                idx[n] = b;
                wt[n] = w;
                n++;
            }
        }

        internal static BoneWeight PackTop4(int[] idx, float[] wt, int n)
        {
            for (int i = 1; i < n; i++)
            {
                int bi = idx[i];
                float bw = wt[i];
                int j = i - 1;
                while (j >= 0 && wt[j] < bw) { idx[j + 1] = idx[j]; wt[j + 1] = wt[j]; j--; }
                idx[j + 1] = bi;
                wt[j + 1] = bw;
            }
            int keep = n > 4 ? 4 : n;
            float tot = 0f;
            for (int k = 0; k < keep; k++) tot += wt[k];
            float inv = tot > 1e-9f ? (1f / tot) : 0f;
            BoneWeight res = new BoneWeight();
            if (keep > 0) { res.boneIndex0 = idx[0]; res.weight0 = wt[0] * inv; }
            if (keep > 1) { res.boneIndex1 = idx[1]; res.weight1 = wt[1] * inv; }
            if (keep > 2) { res.boneIndex2 = idx[2]; res.weight2 = wt[2] * inv; }
            if (keep > 3) { res.boneIndex3 = idx[3]; res.weight3 = wt[3] * inv; }
            return res;
        }

        // In the helper frame X runs down the arm, Z points into the
        // conventional fold. The swing alone defines the direction of the
        // forearm. Leave the axial component on the original forearm chain.
        internal static float ElbowPlane(Quaternion relative, Quaternion local, bool left,
            Vector3 iso, out Vector3 inward)
        {
            inward = Vector3.forward;
            float planar = DrivenElbowFlex(relative, local, left);
            if (planar <= 0f || iso.y <= 0.05f || iso.z <= 0.05f) return planar;
            float twist;
            Quaternion swing;
            SwingTwistXDeg(relative, out twist, out swing);
            Vector3 v = swing * (left ? Vector3.left : Vector3.right);
            // No azimuth is defined at extension. Preserve ordinary bends,
            // small carry angles and the hyperextension path exactly.
            float side = Mathf.Abs(v.y);
            if (side <= 0.045f || v.z <= 0f) return planar;
            float mix = HcMath.Smooth01((side - 0.045f) / 0.18f)
                * HcMath.Smooth01(v.z / 0.16f);
            float transverse = Mathf.Sqrt(v.y * v.y + v.z * v.z);
            float flex = Mathf.Atan2(transverse, left ? -v.x : v.x) * Mathf.Rad2Deg;
            // In deep contact the original fold weights already bridge both
            // segments. Rolling their full travel sideways pinches the cross
            // section, especially with thick arms. Ease back into that fit.
            float follow = 1f - 0.90f * HcMath.Smooth01((flex - 92f) / 28f);
            float azimuth = Mathf.Atan2(v.y * iso.z, v.z * iso.y) * mix * follow;
            inward = new Vector3(0f, Mathf.Sin(azimuth), Mathf.Cos(azimuth));
            // The contact curves were calibrated in projected degrees. Ease
            // their input back with the plane, but cap that bias so a nearly
            // lateral forearm cannot look like full flexion to the solver.
            float drive = flex + (1f - follow) * Mathf.Clamp(planar - flex, 0f, 5f);
            return planar + (Mathf.Min(drive, 160f) - planar) * mix;
        }

        // Helper weights are painted around the original Z fold. As the hinge
        // tilts, the lateral rings carry more of the bend but get less support
        // from those weights. Spread the two pivots along the bend bisector
        // and retain some transverse width. Never move the forearm itself.
        internal static void SupportObliqueElbow(ref HcArmDeltas d, Vector3 inward,
            float im, float isoZ, Matrix4x4 upper, Matrix4x4 fore)
        {
            if (inward.y == 0f || d.FlexDeg <= 12f || im <= 0.05f || isoZ <= 0.05f) return;
            float depth = (HcMath.MatrixAxisScale(upper).z + HcMath.MatrixAxisScale(fore).z)
                / (2f * im * isoZ);
            if (depth <= 0.05f) return;
            float bend = HcMath.Smooth01((d.FlexDeg - 12f) / 45f);
            float tilt = inward.y * inward.y;
            // Smoothly bound the correction even for nearly sideways FK poses.
            float gain = bend * (2.8f * tilt / (1f + 0.8f * tilt));
            d.SideExpansion = 0.16f * gain;
            float support = NormArmLen * im * Mathf.Clamp(depth, 0.65f, 1.40f) * gain;
            float half = d.FlexDeg * (0.5f * Mathf.Deg2Rad);
            float axial = support * Mathf.Sin(half);
            float radial = support * Mathf.Cos(half);
            d.DxF -= 0.011f * axial;
            d.DzF -= 0.011f * radial;
            // The KK arm's +Y half is shallower in the bind frame on both
            // sides. Bias only the inner support, leaving the tip symmetric.
            float inner = 0.013f * (1f + inward.y);
            d.DxB += inner * axial;
            d.DzB += inner * radial;
        }

        internal static float DrivenElbowFlex(Quaternion relative, Quaternion local, bool left)
        {
            float flex = ComputeElbowFlexDeg(relative, left);
            // Studio's straight FK pose can be ~2.5 degrees behind mesh rest.
            // Fade only this small extension near zero, retaining hyperextension.
            if (flex < 0f)
                flex *= HcMath.Smooth01(Mathf.Abs(ComputeElbowFlexDeg(local, left)) / 4f);
            return flex;
        }

        // Upper-arm anterior depth relative to bone length, in the same
        // isotropic frame as the two elbow pivots. Uniform resizing cancels.
        internal static void ShapeInnerElbow(ref HcArmDeltas d, float im, float isoZ, Matrix4x4 arm3)
        {
            if (d.FlexDeg <= 12f || im <= 0.05f || isoZ <= 0.05f) return;
            float depth = HcMath.MatrixAxisScale(arm3).z / (isoZ * im);
            float girth = HcMath.Smooth01((depth - 0.90f) / 0.20f);
            float compact = HcMath.Smooth01((depth - 1.08f) / 0.34f);
            float bend = HcMath.Smooth01((d.FlexDeg - 12f) / 77f);
            float contact = compact * HcMath.Smooth01((d.FlexDeg - 52f) / 59f);
            float deep = HcMath.Smooth01((d.FlexDeg - 88f) / 40f);

            // Share the bend over several rings before contact. As the arm
            // closes, rotate the support into the forearm to retain thickness.
            d.DxB += im * ((0.0025f + 0.001f * girth) * bend + 0.0008f * contact
                - (0.0045f + 0.007f * compact) * deep);
            d.DzB += im * (-(0.008f + 0.001f * girth) * bend + 0.008f * contact
                + (0.005f + 0.010f * compact) * deep);
            d.RotB += -7.5f * bend + 11f * contact + (17f + 2f * compact) * deep;

            // Spread the forearm-side turn on slender arms. Fade out before
            // deep contact so the inner edge does not rise through the biceps.
            float slender = (1f - girth) * HcMath.Smooth01((d.FlexDeg - 66f) / 28f)
                * (1f - HcMath.Smooth01((d.FlexDeg - 95f) / 24f));
            // On short, thick arms the rings close earlier. Shorten only the
            // inner pivot's axial span and roll its support toward the forearm.
            float fold = HcMath.Smooth01((depth - 1.14f) / 0.28f)
                * HcMath.Smooth01((d.FlexDeg - 103f) / 16f);
            float roll = fold * HcMath.Smooth01((d.FlexDeg - 119f) / 27f);
            d.DxB += im * (0.006f * slender - 0.00375f * fold + 0.00325f * roll);
            d.DzB += im * (0.00255f * slender + 0.00072f * fold + 0.00158f * roll);
            d.RotB += 1.8f * slender + 17.75f * fold - 9.05f * roll;
            d.SxB += 0.09f * slender - 0.152f * fold + 0.034f * roll;
            d.SzB += 0.12f * slender + 0.203f * fold - 0.301f * roll;
        }


        // Fit on the 5 x 5 x 5 synthetic grid. Each row is the intercept,
        // upper-depth slope and forearm-depth slope for one output.
        // Within each bend band: dx (mm), dz (mm), roll (deg), sx, sz.
        private static readonly float[,] InnerResponse = new float[,] {
            { 2.517f, 0.384f, 2.135f }, { -1.304f, 0.733f, -0.398f },
            { -8.045f, 1.270f, -2.439f }, { -0.059f, 0.0081f, 0.0641f },
            { -0.0014f, -0.0092f, 0.0013f },

            { 1.151f, -0.579f, 1.447f }, { 0.219f, 1.068f, 0.298f },
            { -2.353f, 2.973f, -0.675f }, { 0.0386f, 0.0082f, 0.0753f },
            { 0.0287f, -0.0044f, 0.0146f },

            { 2.580f, 0.800f, 2.937f }, { 0.002f, 0.852f, 1.517f },
            { 2.628f, 2.268f, 0.886f }, { -0.0216f, 0.0147f, 0.0988f },
            { -0.016f, -0.0084f, 0.0426f },

            // Contact onset, compression and deep fold.
            { 1.0772f, -1.4133f, 1.1425f },
            { -0.7669f, 0.0662f, 0.3719f },
            { 2.0847f, 0.012f, -2.2509f },
            { 0.0031f, -0.0052f, 0.0581f },
            { -0.0393f, -0.016f, -0.02f },
            { 1.363f, -4.6885f, 2.6177f },
            { 2.5933f, -5.4221f, 1.8521f },
            { -3.917f, -2.828f, 3.934f },
            { 0.0151f, -0.0082f, 0.0162f },
            { 0.5508f, -0.0707f, 0.1688f },
            { 0.9366f, 4.8357f, 0.3341f },
            { 1.7917f, 0.6346f, 0.842f },
            { -6.6082f, -1.9073f, 6.4927f },
            { -0.0122f, 0.0342f, -0.0122f },
            { -0.1911f, -0.3656f, 0.2117f },

            // Last 15 rows use the two slope columns as independent
            // weights for thick limbs and axially shortened shape bones.
            { 0f, 2.6727f, -2.5788f },
            { 0f, 4.4265f, -1.2961f },
            { 0f, 8.0487f, -0.6869f },
            { 0f, -0.0052f, -0.019f },
            { 0f, -0.4443f, 0.0213f },
            { 0f, -6.2686f, -4.1452f },
            { 0f, -3.1722f, 0.1911f },
            { 0f, -0.9232f, 9.1167f },
            { 0f, 0.0331f, -0.0599f },
            { 0f, 0.4447f, 0.0883f },
            { 0f, 6.9699f, -1.4778f },
            { 0f, 1.4175f, 0.1011f },
            { 0f, -9.4873f, 0.8043f },
            { 0f, -0.0016f, 0.0157f },
            { 0f, -0.5853f, -0.0955f }
        };

        private static float Response(int row, float u, float f)
        {
            return InnerResponse[row, 0] + u * InnerResponse[row, 1] + f * InnerResponse[row, 2];
        }

        private static void ApplyInnerBand(ref HcArmDeltas d, int row, float gain, float im, float u, float f)
        {
            if (gain <= 0f) return;
            float mm = 0.001f * im * gain;
            d.DxB += mm * Response(row, u, f);
            d.DzB += mm * Response(row + 1, u, f);
            d.RotB += gain * Response(row + 2, u, f);
            d.SxB += gain * Response(row + 3, u, f);
            d.SzB += gain * Response(row + 4, u, f);
        }

        // Both inputs are rest transforms in arm00 space. Use the same
        // length normalization so that resizing a character cancels out.
        internal static void BalanceInnerElbow(ref HcArmDeltas d, float im, float isoZ,
            Matrix4x4 arm3, Matrix4x4 forearmRest)
        {
            float a = d.FlexDeg;
            if (a <= 18f || im <= 0.05f || isoZ <= 0.05f) return;
            Vector3 upperScale = HcMath.MatrixAxisScale(arm3);
            float upper = upperScale.z / (isoZ * im);
            float fore = HcMath.MatrixAxisScale(forearmRest).z / (isoZ * im);
            if (upper <= 0.05f || fore <= 0.05f) return;
            float u = Mathf.Clamp((upper - 1f) * 2.5f, -1f, 1f);
            float f = Mathf.Clamp((fore - 1f) * 2.5f, -1f, 1f);
            float mean = 0.5f * (upper + fore);
            float early = HcMath.Smooth01((mean - 1.01f) / 0.33f);
            float release = 1f - HcMath.Smooth01((a - 108f + 18f * early) / (22f - early));
            // Preserve the established deep-contact support. Taper the
            // right-angle term on slender arms where it can sharpen a ridge.
            float gain = 0.8f * release;
            float enter = HcMath.Smooth01((a - 18f) / 33f);
            float middle = HcMath.Smooth01((a - 47f) / 36f);
            float late = HcMath.Smooth01((a - 80f) / 30f);
            float width = 0.12f + 0.88f * HcMath.Smooth01((mean - 0.83f) / 0.19f);
            ApplyInnerBand(ref d, 0, gain * (enter - middle), im, u, f);
            ApplyInnerBand(ref d, 5, gain * (middle - late) * width, im, u, f);
            ApplyInnerBand(ref d, 10, gain * late, im, u, f);

            // Earlier contact for thicker limbs. Keep a crease and allow overlap.
            float t = a + 4f * HcMath.Smooth01((mean - 0.96f) / 0.44f);
            // Axial stretch of arm03 can pull the first forearm rings
            // inwards before contact. Thickness alone cannot predict the
            // direction of the turn on the forearm side of the crease.
            float taper = 0f;
            if (a > 100f && a < 119f)
            {
                taper = HcMath.Smooth01((upperScale.x - 1f) / 0.115f)
                    * HcMath.Smooth01((fore * isoZ * im - 0.80f) / 0.11f)
                    * HcMath.Smooth01((upper - fore - 0.04f) / 0.14f)
                    * (1f - HcMath.Smooth01((fore - 0.95f) / 0.13f))
                    * (1f - HcMath.Smooth01((upper - 1.20f) / 0.28f))
                    * HcMath.Smooth01((a - 100f) / 8f)
                    * (1f - HcMath.Smooth01((a - 109f) / 10f));
                // Share the correction between travel and the two pivot
                // axes so the exposed faces do not fold around a short X axis.
                d.DxB += im * taper * 0.004f;
                d.DzB -= im * taper * 0.00032f;
                d.RotB += taper * 5.65f;
                d.SxB -= taper * 0.092f;
                d.SzB -= taper * 0.118f;
            }
            // Keep the last exposed forearm rings moving together as the
            // early taper releases. Shift the interval with arm aspect ratio.
            float aspect = isoZ * im;
            float phase = a + Mathf.Clamp(25f * (aspect - 1f), -5f, 5f);
            // Spread the late support over the surrounding poses. With a
            // six-degree onset the inner rim accelerates just as the outer
            // stroke starts to relax, then snaps back on release.
            if (phase > 105f && phase < 131f)
            {
                float enterLate = HcMath.Smooth01((phase - 105f) / 14f);
                float stretch = HcMath.Smooth01((upperScale.x - 1f) / 0.11f);
                float room = 1f - HcMath.Smooth01((mean - 1.06f) / 0.25f);
                float neutral = 0.2f + 0.2f * HcMath.Smooth01((fore * aspect - 0.88f) / 0.12f);
                float scale = room * HcMath.Smooth01((aspect - 0.81f) / 0.16f);
                float gainLate = (neutral + (1f - neutral) * stretch) * scale
                    * HcMath.Smooth01((fore * aspect - 0.78f) / 0.13f)
                    * enterLate
                    * (1f - HcMath.Smooth01((phase - 115f) / 15f));
                d.DxB += im * gainLate * 0.0085f;
                d.DzB += im * gainLate * 0.00045f;
                d.RotB += gainLate * 2.1f;
                d.SxB -= gainLate * 0.041f;
                d.SzB += gainLate * 0.115f;

                // Predicted inward distance to the incoming tangent (reference mm).
                // Subtract the stroke already applied, leaving a small crease.
                float gap = 1.76f + 0.7f * (upperScale.z - 1f) + 7.5f * (fore * aspect - 1f)
                    + 2.2f * (aspect - 1f) + 12.4f * (upperScale.x - 1f) + 0.116f * (phase - 117.5f);
                float window = enterLate * (1f - HcMath.Smooth01((phase - 115f) / 16f));
                float budget = Mathf.Max(0f, (gap - 0.32f) * 5.4f * window - 8.5f * gainLate);
                // On long, narrow arms slide along the crease. The room for
                // motion normal to the forearm increases as the arm closes.
                float full = HcMath.Smooth01((fore * aspect - 0.94f) / 0.13f)
                    * HcMath.Smooth01((upper - 0.78f) / 0.15f);
                float clearance = Mathf.Max(full, HcMath.Smooth01((upper - 0.85f) / 0.18f));
                float close = HcMath.Smooth01((phase - 107f) / 12f);
                float limit = 1.5f + 4.5f * close + 2f * full;
                // The early taper already rotates and retracts the lever.
                // Cross-fade its remaining stroke, including ABMX axial stretch.
                float available = (1f - taper) * (1f - taper);
                float advance = scale * clearance * available * Mathf.Min(budget, window * limit);
                float slide = scale * (1f - clearance) * Mathf.Min(budget, 4f * window);
                // Unwind the short lever as the two forearm rings converge.
                float unwind = HcMath.Smooth01((upper - fore - 0.04f) / 0.14f) * advance;
                d.DxB += im * (advance + 0.15f * slide) * 0.001f;
                d.DzB -= im * (slide * 0.00068f + unwind * 0.00006f);
                d.RotB -= 0.4f * slide + 0.55f * unwind;
                d.SxB -= 0.009f * slide;
                d.SzB -= 0.033f * slide + 0.013f * unwind;
            }
            if (t <= 105f) return;
            float touch = HcMath.Smooth01((t - 105f) / 19f);
            float squeeze = HcMath.Smooth01((t - 120f) / 23f);
            float fold = HcMath.Smooth01((t - 134f) / 21f);
            float before = d.SzB;
            float thick = HcMath.Smooth01((Mathf.Min(upper, fore) - 1.46f) / 0.24f);
            // Some sliders shorten the mesh along the bone separately from arm length.
            float shortened = HcMath.Smooth01((0.98f - upperScale.x) / 0.12f)
                * HcMath.Smooth01((Mathf.Min(upper, fore) - 1.20f) / 0.20f);
            float strength = 0.68f * (1f - thick) * (1f - shortened);
            ApplyInnerBand(ref d, 15, strength * (touch - squeeze), im, u, f);
            ApplyInnerBand(ref d, 20, strength * (squeeze - fold), im, u, f);
            ApplyInnerBand(ref d, 25, strength * fold, im, u, f);
            if (thick > 0f || shortened > 0f)
            {
                float wide = 0.60f * thick * (1f - shortened);
                float narrow = 0.46f * shortened;
                float delayed = HcMath.Smooth01((t - 113f) / 12f);
                ApplyInnerBand(ref d, 30, 1f, im, wide * (touch - squeeze), narrow * (delayed - squeeze));
                ApplyInnerBand(ref d, 35, squeeze - fold, im, wide, narrow);
                ApplyInnerBand(ref d, 40, fold, im, wide, narrow);
            }
            d.SzB = before + Mathf.Clamp(d.SzB - before, -0.14f, 0.23f);

            // Keep both inner profiles full into contact. A long diagonal B axis
            // pulls the forearm rings inward while its upper end digs into the
            // biceps. Shorten that lever and restore travel lost in deep release.
            // On compact arms the lever is already short and the upper side
            // needs more lift instead. Let the two profiles overlap.
            float stout = HcMath.Smooth01((Mathf.Min(upper, fore) - 1.02f) / 0.38f);
            float support = HcMath.Smooth01((t - 105f) / (22f - 11f * stout));
            // The crease is buried once contact is established. Release the
            // extra travel to avoid pushing a ridge through the folded skin.
            support *= 1f - HcMath.Smooth01((t - 128f + 7f * stout) / 17f);
            d.DxB += im * support * (0.0065f - 0.0015f * stout);
            d.DzB += im * support * (0.0056f + 0.0033f * stout);
            d.RotB += support * (10f * stout - 4f);
            d.SxB -= support * (0.27f - 0.37f * stout);

            // A narrow forearm reaches the upper profile later. Retain the
            // forearm side of the inner pivot through that transition without
            // lifting the upper rim. Fade once the contact hides these rings.
            float thin = 1f - HcMath.Smooth01((mean - 0.90f) / 0.11f);
            thin *= 1f - HcMath.Smooth01((fore - 0.95f) / 0.12f);
            if (thin > 0f && a > 116f && a < 143f)
            {
                // On short or radially reduced meshes the same depth/length
                // ratio can put the rim outside the shaft earlier in the bend.
                float delay = 5f * HcMath.Smooth01((0.89f - fore * isoZ * im) / 0.10f)
                    + 2f * HcMath.Smooth01((1f - isoZ * im) / 0.14f);
                float reach = thin * Mathf.Min(1f, fore / 0.88f)
                    * HcMath.Smooth01((a - 116f - delay) / (13f - 0.6f * delay))
                    * (1f - HcMath.Smooth01((a - 132f) / 11f));
                // Carry the upper rim through contact with rotation instead
                // of pulling the last two upper rings down together.
                // A fuller forearm already covers that rim earlier.
                float rim = (1f - HcMath.Smooth01((fore - upper) / 0.15f))
                    * (1f - HcMath.Smooth01((isoZ * im - 1.09f) / 0.22f))
                    * (1f - HcMath.Smooth01((a - 128f) / 9f));
                d.DxB += im * reach * (0.0062f + rim * 0.0044f);
                d.DzB += im * reach * (rim * 0.00172f - 0.00145f);
                d.RotB += reach * (rim * 8.2f - 1.2f);
                d.SxB -= reach * (0.097f - rim * 0.063f);
                d.SzB += reach * rim * 0.11f;
            }
        }

        // Integrated smoothstep over +/- 8 degrees. Keep the calibrated
        // slopes and positions outside the transition window.
        private static float SmoothHinge(float offset)
        {
            if (offset <= -8f) return 0f;
            if (offset >= 8f) return offset;
            float t = (offset + 8f) / 16f;
            return 16f * t * t * t * (1f - 0.5f * t);
        }

        internal static HcArmDeltas ComputeArmDeltas(
            float flexDeg, float isoMult, Quaternion qArmRel, Quaternion qHandRel)
        {
            HcArmDeltas d = new HcArmDeltas();
            d.FlexDeg = flexDeg;
            d.Ramp = GirthRamp(flexDeg);

            float im = isoMult > 0.05f ? isoMult : 1f;
            float sc = HcToKkArm * ArmGirthToHc * im * 0.001f;

            if (flexDeg >= 0f)
            {
                // Soft-saturate past 135 deg (max HC calibration angle) so extreme 145..165 deg
                // flexion does not overshoot KB_ElboF above the bone axis.
                float fEff = flexDeg <= 135f
                    ? flexDeg
                    : (135f + 12f * (float)Math.Tanh((flexDeg - 135f) / 12f));
                float d90 = SmoothHinge(fEff - 90f);
                float d50 = SmoothHinge(fEff - 50f);

                d.RotF = 0.20f * (fEff - d90) + 0.80f * d90;
                // Keep olecranon outward travel proportional to KK arm radius past 90 deg
                // (old -0.50 slope over-extended KB_ElboF to +41 mm at 162 deg, forming a pointy beak).
                d.DxF = (-0.20f * (fEff - d90) - 0.22f * d90) * sc;
                d.DzF = (-0.03f * (fEff - d50) + 0.37f * d50) * sc;

                // Exact HC offline cf_d_elboback kinematics scaled by ArmGirthToHc (0.80) for KK's
                // slimmer arm radius, with smooth saturation past 135 deg.
                float fB = flexDeg <= 135f
                    ? flexDeg
                    : (135f + 18f * (float)Math.Tanh((flexDeg - 135f) / 18f));
                float d45b = SmoothHinge(fB - 45f);
                float d90b = SmoothHinge(fB - 90f);

                d.RotB = 0.25f * fB;
                d.DxB = (0.60f * (fB - d45b) + 0.99f * (d45b - d90b) + 1.19f * d90b) * sc;
                d.DzB = 0.72f * (0.60f * (fB - d45b) + 0.45f * (d45b - d90b) + 0.30f * d90b) * sc;
                // The wider inner support needs less travel once the two
                // segments overlap. Keep the mid-flex response unchanged.
                float release = im * HcMath.Smoother01((flexDeg - 96f) / 39f);
                d.DxB -= 0.010f * release;
                d.DzB -= 0.016f * release;
                d.SxB = 1f;
                d.SzB = 1f;

                d.RotFa0 = 0.025f * d90;
            }
            else
            {
                float ad = -flexDeg;
                d.RotF = -0.20f * ad;
                d.DxF = (+0.20f * ad) * sc;
                d.DzF = (+0.03f * ad) * sc;

                d.RotB = -0.25f * ad;
                d.DxB = (-0.50f * ad) * sc;
                d.DzB = (-0.60f * ad) * sc;
                d.SxB = 1f;
                d.SzB = 1f;

                d.RotFa0 = 0f;
            }

            // Upper arm singularity-free counter-twist (-0.80 / -0.50 / -0.20)
            Quaternion unusedSw;
            SwingTwistXDeg(qArmRel, out d.ArmTwRaw, out unusedSw);
            d.ArmTwLim = SoftClamp(d.ArmTwRaw, UpperArmTwLim);
            d.QArmD1 = HcMath.AxisAngle(-0.80f * d.ArmTwLim, Vector3.right);
            d.QArmD2 = HcMath.AxisAngle(-0.50f * d.ArmTwLim, Vector3.right);
            d.QArmD3 = HcMath.AxisAngle(-0.20f * d.ArmTwLim, Vector3.right);

            // Forearm twist & wrist swing distribution
            Quaternion hSw;
            SwingTwistXDeg(qHandRel, out d.HandTwRaw, out hSw);
            d.HandTwLim = SoftClamp(d.HandTwRaw, WristTwLim);
            float rawRy, rawRz;
            SwingYzAnglesDeg(hSw, out rawRy, out rawRz);
            d.HandSwY = SoftClamp(rawRy, WristSwLim);
            d.HandSwZ = SoftClamp(rawRz, WristSwLim);

            d.QFaD2 = HcMath.AxisAngle(0.48f * d.HandTwLim, Vector3.right);
            d.QWrD = HcMath.QuatMul(
                HcMath.Euler(0f, 0.08f * d.HandSwY, 0.08f * d.HandSwZ),
                HcMath.AxisAngle(0.85f * d.HandTwLim, Vector3.right));
            d.QHandD = HcMath.Euler(0f, 0.40f * d.HandSwY, 0.40f * d.HandSwZ);
            return d;
        }

        // The shoulder and axilla consume the same post-clavicle pose. Keep
        // raw yaw/twist for the ramp and their limited values for rotation.
        internal static void SolveShoulder(Quaternion relative, Quaternion restArmRot,
            float clavScale, float isoMult, bool isLeft, bool supportFold,
            out HcShoulderDeltas shoulder, out HcAxillaDeltas axilla)
        {
            float tw, sy, sz;
            Quaternion swing;
            SwingTwistXDeg(relative, out tw, out swing);
            SwingYzAnglesDeg(swing, out sy, out sz);
            float sign = isLeft ? -1f : 1f;
            float up = sign * sz;
            float elev = up > 0f ? SoftClampRange(up, ShldClampStart, ShldClampCap) : 0f;
            float yaw = SoftClampRange(sy, ShldClampStart, ShldClampCap);
            float twist = SoftClampRange(tw, ShldTwStart, ShldTwCap);
            shoulder = new HcShoulderDeltas();
            shoulder.QShParent = Quaternion.identity;
            if (!(Mathf.Abs(tw) < 1e-4f && Mathf.Abs(sy) < 1e-4f && Mathf.Abs(sz) < 1e-4f))
            {
                float adduct = up < 0f ? SoftClampRange(-up, 60f, 90f) : 0f;
                shoulder = ComputeShoulderDeltas(restArmRot, clavScale, sign, supportFold,
                    elev, adduct, yaw, twist);
            }
            axilla = ComputeAxillaDeltas(isoMult, sign, elev, sy, tw, yaw, twist);
        }

        private static HcShoulderDeltas ComputeShoulderDeltas(Quaternion restArmRot,
            float clavScale, float sideSign, bool supportFold, float elev, float adduct,
            float syC, float twC)
        {
            HcShoulderDeltas s = new HcShoulderDeltas();
            float kzDeg = sideSign * (ShldKzUp * elev - ShldKzDn * adduct);
            float kyDeg = ShldKy * syC;
            // On a low reach, the outer cap follows the deltoid helper.
            // Limit yaw on the chest-side anchor as the arm drops so it
            // does not drag the anterior rib-cage inward with the humerus.
            if (supportFold && adduct > 0f)
                kyDeg *= 1f - 0.42f * HcMath.Smooth01(adduct / 40f)
                    * HcMath.Smooth01((Mathf.Abs(syC) - 5f) / 25f);
            float kxDeg = ShldKx * twC;

            // Exact rotation order Ry(ky) * Rz(kz) * Rx(kx) matching calibrated Stage A model.
            Quaternion qShLoc = HcMath.QuatMul(
                HcMath.AxisAngle(kyDeg, Vector3.up),
                HcMath.QuatMul(
                    HcMath.AxisAngle(kzDeg, Vector3.forward),
                    HcMath.AxisAngle(kxDeg, Vector3.right)));

            Quaternion rNorm = HcMath.QuatNorm(restArmRot.x, restArmRot.y, restArmRot.z, restArmRot.w);
            Quaternion rInv = HcMath.QuatInv(rNorm);
            Quaternion qShParent = HcMath.QuatMul(rNorm, HcMath.QuatMul(qShLoc, rInv));
            qShParent = HcMath.QuatNorm(qShParent.x, qShParent.y, qShParent.z, qShParent.w);

            float cs = clavScale > 0.3f ? clavScale : 1f;
            Vector3 pivOffLoc = new Vector3(-sideSign * ShldPivMed * cs, ShldPivY * cs, 0f);
            Vector3 transLoc = new Vector3(
                -sideSign * ShldTransXUp * cs * (elev / 90f),
                ShldTransYUp * cs * (elev / 90f),
                0f);

            // Apply sternoclavicular medial pivot ONLY to Z-elevation (prevents Ry horizontal
            // arm reach from swinging cf_d_shoulder02 ±52 mm away from cf_j_arm00).
            Quaternion qElvParent = HcMath.QuatMul(rNorm, HcMath.QuatMul(HcMath.AxisAngle(kzDeg, Vector3.forward), rInv));
            qElvParent = HcMath.QuatNorm(qElvParent.x, qElvParent.y, qElvParent.z, qElvParent.w);

            Vector3 pivOff = QuatRotVec(rNorm, pivOffLoc);
            Vector3 trans = QuatRotVec(rNorm, transLoc);
            Vector3 rotPiv = QuatRotVec(qElvParent, pivOff);

            s.ElevDeg = elev;
            s.AdductDeg = adduct;
            s.SwYDeg = syC;
            s.TwDeg = twC;
            s.ShXDeg = kxDeg;
            s.ShYDeg = kyDeg;
            s.ShZDeg = kzDeg;
            s.QShParent = qShParent;
            s.PivOff = pivOff;
            s.Trans = trans;
            s.LocalPosOffset = pivOff - rotPiv + trans;
            return s;
        }

        /// <summary>
        /// Pure-managed shortest-arc quaternion SLERP (no Unity icall dependency so
        /// standalone C# verification harness matches Unity runtime bit-for-bit).
        /// </summary>
        internal static Quaternion QuatSlerp(Quaternion a, Quaternion b, float t)
        {
            Quaternion qa = HcMath.QuatNorm(a.x, a.y, a.z, a.w);
            Quaternion qb = HcMath.QuatNorm(b.x, b.y, b.z, b.w);
            float dot = qa.x * qb.x + qa.y * qb.y + qa.z * qb.z + qa.w * qb.w;
            if (dot < 0f)
            {
                qb = new Quaternion(-qb.x, -qb.y, -qb.z, -qb.w);
                dot = -dot;
            }
            if (dot > 0.9995f)
            {
                return HcMath.QuatNorm(
                    qa.x + t * (qb.x - qa.x),
                    qa.y + t * (qb.y - qa.y),
                    qa.z + t * (qb.z - qa.z),
                    qa.w + t * (qb.w - qa.w));
            }
            if (dot > 1f) dot = 1f;
            float th0 = Mathf.Acos(dot);
            float sinTh0 = Mathf.Sin(th0);
            float th = th0 * t;
            float w0 = Mathf.Sin(th0 - th) / sinTh0;
            float w1 = Mathf.Sin(th) / sinTh0;
            return HcMath.QuatNorm(
                w0 * qa.x + w1 * qb.x,
                w0 * qa.y + w1 * qb.y,
                w0 * qa.z + w1 * qb.z,
                w0 * qa.w + w1 * qb.w);
        }

        internal static float AxillaRampFromElev(float elevDeg)
        {
            if (elevDeg <= AxRampStart) return 0f;
            return HcMath.Smooth01((elevDeg - AxRampStart) / AxRampSpan);
        }

        /// <summary>
        /// Compute idempotent Scapulohumeral Rhythm auto-clavicle rotation `qClav` for
        /// `cf_j_shoulder_L/R` when raising the arm overhead (`szUp > 10 deg`). Respects
        /// any manual FK clavicle raise already present on `baseSh` so it never double-raises.
        /// At 90 deg arm raise with strength=1.0, raises clavicle by ~26 deg (matching real
        /// anatomy & manual FK R.Clavicle=+25.7 deg). Strictly identity for `szUp <= 10 deg`.
        /// </summary>
        internal static Quaternion ComputeAutoClavicleDelta(
            Quaternion baseSh, Quaternion baseArm, Quaternion restArm, bool isLeft, float strength)
        {
            if (strength <= 1e-4f) return Quaternion.identity;
            Quaternion qArmRel = HcMath.QuatMul(HcMath.QuatInv(restArm), baseArm);
            float tw, sy, sz;
            Quaternion qSw;
            SwingTwistXDeg(qArmRel, out tw, out qSw);
            SwingYzAnglesDeg(qSw, out sy, out sz);

            float sideSign = isLeft ? -1f : 1f;
            float szUp = sideSign * sz;
            if (szUp <= 10.0f) return Quaternion.identity;

            float u = HcMath.Smooth01((szUp - 10.0f) / 20.0f);
            float targetDeg = SoftClampRange((szUp - 10.0f) * 0.325f, 26.0f, 34.0f) * u * strength;

            // Subtract any manual FK clavicle elevation already set by the user on cf_j_shoulder.
            float shTw, shSy, shSz;
            Quaternion shSw;
            SwingTwistXDeg(baseSh, out shTw, out shSw);
            SwingYzAnglesDeg(shSw, out shSy, out shSz);
            float manualUp = sideSign * shSz;
            float addDeg = targetDeg - (manualUp > 0f ? manualUp : 0f);
            if (addDeg <= 1e-4f) return Quaternion.identity;

            return HcMath.AxisAngle(sideSign * addDeg, Vector3.forward);
        }

        private static HcAxillaDeltas ComputeAxillaDeltas(float isoMult, float sideSign,
            float elev, float sy, float tw, float syC, float twC)
        {
            HcAxillaDeltas a = new HcAxillaDeltas();
            a.QAxLoc = Quaternion.identity;
            a.ScaleLoc = Vector3.one;

            float driveDeg = elev;
            float absSy = sy >= 0f ? sy : -sy;
            float absTw = tw >= 0f ? tw : -tw;
            if (absSy > driveDeg) driveDeg = absSy;
            if (absTw > driveDeg) driveDeg = absTw;
            if (driveDeg <= AxRampStart)
                return a;

            float ramp = AxillaRampFromElev(driveDeg);
            float gElev = elev > AxRampStart ? HcMath.Smooth01((elev - AxRampStart) / AxElevSpan) : 0f;
            float im = isoMult > 0.3f ? isoMult : 1f;

            // HC cf_j_shoulder02 pure Swing-Twist rotation (0.00x on arm-down szUp <= 0).
            float kzDeg = sideSign * DeltKzUp * elev;
            float kyDeg = DeltKy * syC;
            float kxDeg = DeltKx * twC;
            Quaternion qDelt = HcMath.QuatMul(
                HcMath.AxisAngle(kyDeg, Vector3.up),
                HcMath.QuatMul(
                    HcMath.AxisAngle(kzDeg, Vector3.forward),
                    HcMath.AxisAngle(kxDeg, Vector3.right)));

            a.ElevDeg = elev;
            a.Ramp = ramp;
            // Preserve support overhead. Ease through the first degrees of
            // yaw/twist independently of the helper activation ramp.
            a.FoldRelief = HcMath.Smooth01((Mathf.Max(absSy, absTw) - 5f) / 23f)
                * (1f - HcMath.Smooth01(elev / 24f));
            // Mirrored forward component for the PSD. Keep bone relief unchanged.
            a.ForwardSwing = HcMath.Smooth01((-sideSign * sy - 5f) / 23f);
            a.QAxLoc = HcMath.QuatNorm(qDelt.x, qDelt.y, qDelt.z, qDelt.w);
            a.PushLoc = new Vector3(sideSign * DeltPushIn * gElev * im, DeltPushY * gElev * im, DeltPushZ * gElev * im);
            a.ScaleLoc = new Vector3(1f, 1f - DeltScaleYDrop * gElev, 1f - DeltScaleZDrop * gElev);
            return a;
        }

        // Coordinates are measured in the same canonical bind frame as the
        // lateral split. Sleeves and replacement bodies need no vertex IDs.
        internal static float AxillaFoldMask(float px, float py, bool isLeft)
        {
            float lower = HcMath.Smooth01((-py - 0.004f) / 0.048f);
            float medial = 1f - HcMath.Smooth01((isLeft ? -px : px) / 0.032f);
            return 0.88f * lower * medial;
        }

        /// <summary>
        /// Analytic C1-smooth HC dual-bone lateral split (`cf_s_shoulder02` -> `KB_Deltoid_L/R`).
        /// Splits ONLY `cf_s_shoulder02` weight laterally across `sX in [-35mm, 0mm]` in
        /// `cf_j_arm00` rest frame so medial collarbone (`sX <= -35mm`) stays 100% on
        /// `cf_s_shoulder02` (HC `shoulder01`) while outer deltoid & sleeve caps move smoothly
        /// with `KB_Deltoid` (HC `shoulder02`). Strictly 0.000mm at rest and arm-down.
        /// </summary>
        internal static bool ComputeAxillaWeightTarget(
            float px, float py, float pz, float armLen, bool isLeft,
            int[] srcIdx, float[] srcWt,
            int arm1Idx, int arm2Idx, int sh2Idx, int sp3Idx, int sp2Idx,
            int fa1Idx, int efOrigIdx, int ebOrigIdx,
            int axIdx,
            out BoneWeight fullBw, int[] poolBones = null, float[] poolTargets = null)
        {
            fullBw = new BoneWeight();
            if (sh2Idx < 0) return false;

            float al = armLen >= 0.05f ? armLen : NormArmLen;
            float scale = NormArmLen / al;
            float sX = (isLeft ? -px : px) * scale;
            if (sX <= DeltXLo) return false;

            float wSh2 = 0f;
            float wSumOrig = 0f;
            for (int k = 0; k < 4; k++)
            {
                int idx = srcIdx[k];
                float wt = srcWt[k];
                if (wt <= 1e-6f) continue;
                wSumOrig += wt;
                if ((fa1Idx >= 0 && idx == fa1Idx)
                    || (efOrigIdx >= 0 && idx == efOrigIdx)
                    || (ebOrigIdx >= 0 && idx == ebOrigIdx))
                {
                    return false;
                }
                if (idx == sh2Idx) wSh2 += wt;
            }
            if (wSh2 < 1e-4f || wSumOrig <= 1e-6f) return false;

            float gLat = HcMath.Smooth01((sX - DeltXLo) / (DeltXHi - DeltXLo));
            float wDelt = wSh2 * gLat;
            if (wDelt < 1e-4f) return false;

            int cnt = 0;
            for (int k = 0; k < 4; k++)
            {
                int idx = srcIdx[k];
                float wt = srcWt[k];
                if (wt <= 1e-6f) continue;
                if (idx == sh2Idx)
                {
                    float wKeep = wt * (1f - gLat);
                    if (wKeep > 1e-6f) AccumSlot(_workIdx, _workWt, ref cnt, idx, wKeep);
                }
                else
                {
                    AccumSlot(_workIdx, _workWt, ref cnt, idx, wt);
                }
            }
            AccumSlot(_workIdx, _workWt, ref cnt, axIdx, wDelt);

            CopyPoolTargets(poolBones, poolTargets, _workIdx, _workWt, cnt);
            fullBw = PackTop4(_workIdx, _workWt, cnt);
            return true;
        }
    }
}
