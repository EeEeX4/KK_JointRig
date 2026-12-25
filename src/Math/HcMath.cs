using System;
using UnityEngine;

namespace KK_KneeRig
{
    // Independent multipliers on the original deltas. Identity must be bit exact.
    internal struct KneeFrontGains
    {
        internal float Shelf, Size, Slide, Depth, Spin, Width, SurfaceFit;

        internal static KneeFrontGains Identity()
        {
            KneeFrontGains g = new KneeFrontGains();
            g.Shelf = g.Size = g.Slide = g.Depth = g.Spin = g.Width = 1f;
            g.SurfaceFit = 0f;
            return g;
        }

        internal bool Same(KneeFrontGains g)
        {
            return SurfaceFit == g.SurfaceFit && Shelf == g.Shelf && Size == g.Size && Slide == g.Slide
                && Depth == g.Depth && Spin == g.Spin && Width == g.Width;
        }

        // Equivalent to shifting the eccentric pivot by p: translation += p - Qp.
        // Use the actual bend axis, preserving bind poses and all garment slots.
        internal void FitSurface(ref HcDeltasV10 d, Quaternion qF, float scale)
        {
            if (!(SurfaceFit > 0f && d.F > 45f && d.F < 99f)) return;
            float gate = SurfaceFit * HcMath.Smoother01(HcMath.Clamp01((d.F - 45f) / 40f))
                * HcMath.Smoother01(HcMath.Clamp01((99f - d.F) / 14f));
            float slide = gate * HcMath.Smoother01(HcMath.Clamp01((d.F - 65f) / 30f));

            d.T3Dz *= 1f - gate * 0.48f;
            Vector3 offset = new Vector3(0f, -0.0025f, -0.001f) * (scale * slide);
            Vector3 delta = offset - qF * offset;
            d.KfDxIso = delta.x;
            d.KfDyIso = d.KfDyIso * (1f + 0.075f * slide) + delta.y;
            d.KfDzIso += delta.z;
        }

        internal void Apply(ref HcDeltasV10 d)
        {
            if (Size != 1f && d.T3Iso > 0f)
                d.T3Dz = (d.T3Dz / d.T3Iso) * (1f + Size * (d.T3Iso - 1f));
            d.T3Dz *= Shelf;
            d.KfDyIso *= Slide;
            d.KfDzIso *= Depth;
            d.RotF *= Spin;
            if (Width != 1f) d.T3Sx = 1f + (d.T3Sx - 1f) * Width;
        }
    }

    // Per-side bind-space posterior envelope. Sample only the body, never clothing.
    internal sealed class KneeEnvelope
    {
        private readonly System.Collections.Generic.List<float> upper = new System.Collections.Generic.List<float>();
        private readonly System.Collections.Generic.List<float> lower = new System.Collections.Generic.List<float>();
        internal int UpperCount { get { return upper.Count; } }
        internal int LowerCount { get { return lower.Count; } }
        internal float Upper, Lower;

        // Sample the load-bearing cross section in the body bind frame.
        // Cloth and the two sides each consume their own side's body profile.
        private float minX = float.MaxValue, maxX = float.MinValue, depth;
        private float center, lateral, posterior, pressure;
        private int samples;

        internal void MeasureSection(Vector3 point, float y, float pool)
        {
            if (pool < 0.15f || Mathf.Abs(y) > 0.025f || Mathf.Abs(point.x) > 0.085f
                || Mathf.Abs(point.z) > 0.10f) return;
            minX = Mathf.Min(minX, point.x);
            maxX = Mathf.Max(maxX, point.x);
            depth = Mathf.Max(depth, -point.z);
            samples++;
        }

        internal void SealSection(float calfDepth)
        {
            float width = maxX - minX;
            if (samples < 8 || width < 0.05f || depth < 0.035f || minX >= 0f || maxX <= 0f) return;
            center = 0.5f * (minX + maxX);
            lateral = 90f / width;
            posterior = 66.75f / depth;
            pressure = HcMath.Smooth01((calfDepth - 1.30f) / 1.35f);
        }

        // A single smooth weight field over the knee cross section. Each control
        // gives the thigh/calf transfer and its change with calf depth. Fit on posed
        // triangles using signed area, adjacent normal continuity and displacement.
        // Rows run proximal, columns posterior to anterior at 20 mm intervals.
        private static readonly Vector4[] Transfer = {
            // y = -40 mm
            new Vector4(-0.040537f, -0.080140f,  0.017355f, -0.114688f),
            new Vector4( 0.070475f, -0.234983f, -0.074717f,  0.003763f),
            new Vector4(-0.060208f,  0.132739f,  0.016805f, -0.141417f),
            new Vector4( 0.011351f, -0.001805f, -0.021403f,  0.027281f),
            new Vector4( 0.011441f,  0.003541f,  0.009744f,  0.013133f),
            // y = -20 mm
            new Vector4(-0.222719f, -0.009604f, -0.255873f,  0.072302f),
            new Vector4( 0.082177f, -0.098962f, -0.191932f,  0.138479f),
            new Vector4(-0.042798f, -0.065485f,  0.041970f, -0.008071f),
            new Vector4( 0.010324f,  0.012879f, -0.044537f, -0.067273f),
            new Vector4( 0.022974f,  0.015903f,  0.015326f,  0.014576f),
            // y = 0 mm
            new Vector4(-0.062578f, -0.035418f,  0.095463f,  0.142013f),
            new Vector4( 0.151496f, -0.142912f,  0.036487f,  0.094425f),
            new Vector4( 0.030545f, -0.062111f, -0.004403f, -0.042684f),
            new Vector4( 0.025346f, -0.000490f,  0.006233f,  0.000437f),
            new Vector4(-0.002686f, -0.042361f, -0.020938f, -0.049310f),
            // y = 20 mm
            new Vector4(-0.025592f, -0.014513f,  0.025736f,  0.185082f),
            new Vector4( 0.037347f,  0.055471f,  0.036314f,  0.065097f),
            new Vector4(-0.150606f,  0.147387f, -0.151416f,  0.100213f),
            new Vector4( 0.017834f, -0.004158f,  0.012711f,  0.029734f),
            new Vector4( 0.021846f,  0.030761f,  0.007250f,  0.020856f),
            // y = 40 mm
            new Vector4(-0.069926f,  0.013753f,  0.134051f,  0.123482f),
            new Vector4(-0.055356f,  0.046569f,  0.073223f,  0.060353f),
            new Vector4(-0.057988f, -0.060639f, -0.060995f,  0.023174f),
            new Vector4(-0.006884f, -0.022125f, -0.032001f, -0.016570f),
            new Vector4( 0.029584f, -0.003864f,  0.012278f, -0.024980f),
            // y = 60 mm
            new Vector4(-0.251015f,  0.020760f,  0.014262f,  0.191334f),
            new Vector4(-0.405542f,  0.206628f, -0.109752f,  0.090028f),
            new Vector4(-0.011559f,  0.122565f,  0.001857f,  0.018775f),
            new Vector4(-0.019705f,  0.073918f, -0.024378f,  0.067451f),
            new Vector4( 0.005246f, -0.018177f,  0.003589f, -0.016263f),
        };

        private static float Basis(float distance)
        {
            float a = Mathf.Abs(distance);
            if (a >= 2f) return 0f;
            if (a < 1f) return (4f + a * a * (3f * a - 6f)) / 6f;
            float t = 2f - a;
            return t * t * t / 6f;
        }

        internal bool TransferAt(Vector3 p, float yStd, float gain, out Vector2 move)
        {
            move = Vector2.zero;
            if (lateral == 0f) return false;
            float x = Mathf.Abs(p.x - center) * lateral, y = yStd * 1000f, z = p.z * posterior;
            // The central contact strip, deepest rear surface and patella retain
            // the original solve. Use a soft boundary in all three dimensions.
            if (x <= 12f || Mathf.Abs(y) >= 72f || z <= -60f || z >= 22f) return false;
            float mask = HcMath.Smooth01((x - 12f) / 12f) * HcMath.Smooth01((z + 60f) / 6f)
                * HcMath.Smooth01((22f - z) / 25f) * HcMath.Smooth01((72f - Mathf.Abs(y)) / 36f);
            Vector4 d = Vector4.zero;
            for (int r = 0; r < 6; r++)
            {
                float wy = Basis(y * 0.05f + 2f - r);
                if (wy <= 0f) continue;
                for (int c = 0; c < 5; c++)
                    d += Transfer[r * 5 + c] * (wy * Basis(z * 0.05f + 3f - c));
            }
            move = new Vector2(d.x + pressure * d.z, d.y + pressure * d.w) * (mask * gain);
            return true;
        }

        internal void Sample(float x, float y, float z, float pool)
        {
            if (pool < 0.15f || Mathf.Abs(x) > 0.042f || z >= -0.012f || z < -0.120f) return;
            if (y >= 0.015f && y <= 0.095f) upper.Add(-z);
            if (y <= -0.015f && y >= -0.095f) lower.Add(-z);
        }

        internal void Finish()
        {
            upper.Sort();
            lower.Sort();
            if (UpperCount < 4 || LowerCount < 4) return;
            Upper = upper[(UpperCount - 1) * 9 / 10];
            Lower = lower[(LowerCount - 1) * 9 / 10];
        }

        // Extend the rear pad along its local Y and advance its pivot toward
        // the thigh. Fade before deep flex so the existing tuck stays intact.
        internal void Apply(ref HcDeltasV10 d, float iso, float thighZ, float calfZ, float gain, bool rearSupport = true)
        {
            if (!(Upper > 0f && Lower > 0f && gain > 0f && d.F > 50f && d.F < 115f)) return;
            float a = Upper * thighZ, b = Lower * calfZ;
            float fullness = HcMath.Clamp((a + b) / 0.120f, 0.75f, 1.30f);
            float balance = HcMath.Clamp((b - a) / (a + b), -0.25f, 0.25f);
            float on = HcMath.Smoother01(HcMath.Clamp01((d.F - 55f + 12f * (fullness - 1f)) / 37f));
            float off = HcMath.Smoother01(HcMath.Clamp01((115f - d.F) / 10f));
            float k = gain * on * off;
            d.KbSy += 0.30f * k;
            d.KbDyIso += 0.0075f * iso * k * fullness * (1f + balance);
            d.RotB += 7f * k / fullness;

            if (!rearSupport) return;
            // Bias the proximal end outwards, rotating around the rear pivot
            // so support tapers towards the calf instead of filling the crease.
            float support = k * HcMath.Smoother01(HcMath.Clamp01((d.F - 60f) / 28f));
            // Let the existing deep-flex tuck take over after a right angle.
            support *= HcMath.Smoother01(HcMath.Clamp01((106f - d.F) / 14f));
            d.RotB -= 19f * support;
            d.KbDzIso -= 0.006f * iso * support / fullness;
            d.KbDyIso += 0.009f * iso * support;
        }
    }

    /// <summary>
    /// v1.0 "Clean" deltas for one geometric flexion angle -- 1:1 with
    /// `hc_v10_clean.deltas_v10` (Step-1c final).
    ///
    /// `KfDyIso` / `KfDzIso` / `KbDyIso` / `KbDzIso` are already scaled by the rig's
    /// isotropic lever (`IsoMult = L_iso / 0.4513`), exactly like
    /// `hc_v10_clean.HarnessV10.drive` applies `d["kf_dy"] * io`.
    ///
    /// `T3Dz` / `T3Sx` already carry UPGRADE 6a: for an ABMX fat card
    /// (`girth > T3_GIRTH_MIN`) the anterior thigh push is multiplied by that card's
    /// own front/lateral flesh ratio (`rz_hip ** T3_KZ`) and the lateral support by
    /// `rx_hip ** T3_KSX`.  A girth-1.0 card keeps the v0.8.0 numbers bit-for-bit, and
    /// every term still multiplies `f60`, so 0 deg stays exactly 0.
    /// </summary>
    internal struct HcDeltasV10
    {
        public float Ramp;
        public float F;
        public float F90;
        public float F60;
        public float P90;
        public float SatU;
        public float RotF;
        public float RotB;
        public float KfDyBase;
        public float KfDzBase;
        public float KbDyBase;
        public float KbDzBase;
        public float KfDxIso;
        public float KfDyIso;
        public float KfDzIso;
        public float KbDyIso;
        public float KbDzIso;
        public float KbSx;
        public float KbSy;
        public float KbSz;
        public float Drop;
        public float Leg01Sx;
        public float Leg01Sz;
        public float FSx;
        public float T3Dz;
        public float T3Sx;
        /// <summary>`girth_gate(girth, rz_hip, rx_hip)` -- smooth "fuller than the hip".</summary>
        public float T3Gate;
        /// <summary>`(1 / bridge_Y) ** T3_KSY` -- the bridge-Y dent model of the push.</summary>
        public float T3KIso;
        /// <summary>`t3_iso_scale(k_iso, rz_hip, gate, sz_t3)` -- 1.00 on a stock card.</summary>
        public float T3Iso;
    }

    /// <summary>
    /// v1.0.2 Batch 2 + Batch 3 pure deltas from relative hip &amp; ankle rotations --
    /// 1:1 with `hc_v10_clean.compound_limb_deltas`.
    /// </summary>
    internal struct HcCompoundDeltas
    {
        public float TwHipRaw;
        public float TwHipLim;
        public Quaternion QTw1;
        public Quaternion QTw2;
        public Quaternion QTw3;

        public float TwAnkRaw;
        public float TwAnkLim;
        public float SwAnkX;
        public float SwAnkZ;
        public Quaternion QLeg02;
        public Quaternion QLeg03;

        public float HipLiftDeg;
        public float DeepHipU;
        public float Th00Rx;
        public float Th00Dy;
        public float Th00Rz;
        public float Th00Sy;
    }

    /// <summary>
    /// Numeric core of KK_KneeRig v1.0.2 "HC Thigh-Conservation" (Batch 1 + Batch 2 +
    /// Batch 3), shared verbatim by the runtime (HcRig / HcSkin / RigDriver) and the
    /// offline C# harness (`hc_pure_rig/v10_stage2_cs_harness.cs`).
    /// </summary>
    internal static class HcMath
    {
        // ------------------------------------------------------------------
        // Geometry (unchanged -- the HC ratio table)
        // ------------------------------------------------------------------
        internal const float StdThighLen = 0.4513f;      // HC_L_THIGH: ratio reference
        internal const float NormThighLen = 0.46f;       // KK_L_THIGH: metric normaliser

        internal const float UpF = 0.06428f;             // KB_KneeF rest lift  / legLen
        internal const float FrontF = 0.07248f;          // KB_KneeF rest front / legLen
        internal const float UpB = 0.07470f;             // KB_KneeB rest lift  / legLen
        internal const float BackB = 0.06650f;           // KB_KneeB rest back  / legLen
        internal const float Leg01BackRatio = 0.02593f;  // posterior off-axis calf lever

        // ------------------------------------------------------------------
        // v1.0.2 Batch 1 -- True HC Thigh-Conservation Kinematics & 3-D Field
        // ------------------------------------------------------------------
        internal const float RampStart = 2.0f;           // girth / weight gate onset (deg)
        internal const float RampSpan = 16.0f;           // C^2 quintic ramp span (full at 18 deg)

        internal const float RotFLin = 0.60000f;         // True HC linear patellar spin per degree
        internal const float RotBLin = 0.23000f;         // True HC low-spin popliteal pad
        internal const float SatFrom = 145.0f;
        internal const float SatK = 0.0f;

        internal const float KfDyF90 = -0.00032f;
        internal const float KfDyP90 = -0.00020f;
        internal const float KfDzF90 = -0.00010f;
        internal const float KfDzP90 = 0.0f;

        internal const float KbDyF90 = 0.00055f;         // 0..90 deg backward popliteal depth support
        internal const float KbDyP90 = -0.00025f;        // >90 deg fold centering
        internal const float KbDzF90 = -0.00056f;        // 0..90 deg downward thigh-bottom support
        internal const float KbDzP90 = 0.00090f;         // >90 deg crisp HC upward tuck

        internal const float KbSxP90 = -0.00200f;
        // Generalized mid-flexion (18..112 deg) ABMX compensation on KB_KneeBPivot + rear pool boost
        internal const float KbMidF0 = 18.0f;
        internal const float KbMidFUp = 38.0f;
        internal const float KbMidFDn0 = 80.0f;
        internal const float KbMidFDn = 32.0f;
        internal const float KbMidKLo = 0.01f;
        internal const float KbMidKSpan = 0.06f;
        internal const float KbMidKMax = 0.55f;
        internal const float KbMidDyK = -0.002f;
        internal const float KbMidDzK = -0.005f;
        internal const float KbMidDzRz = -0.010f;
        internal const float KbMidSyK = 0.17f;
        internal const float KbMidSzK = 0.13f;
        internal const float KbMidSzRz = 0.23f;
        internal const float KbBoostYLo = -0.055f;
        internal const float KbBoostYFadeLo = 0.042f;
        internal const float KbBoostYHi = 0.112f;
        internal const float KbBoostYFadeHi = 0.062f;
        internal const float KbBoostZ0 = 0.005f;
        internal const float KbBoostZSpan = 0.030f;
        internal const float KbBoostK = 0.17f;
        internal const float KbBoostRz = 0.55f;
        internal const float KbBoostMax = 0.66f;
        internal const float T3DzP60 = 0.00030f;         // True HC >62 deg gentle anterior push
        internal const float T3SxP90 = 0.00400f;
        internal const float Leg01SxP90 = 0.00200f;

        internal const float DropStart = 88.0f;          // True HC >88 deg ankle-pivot calf drop
        internal const float DropSpan = 77.0f;
        internal const float DropPow = 1.35f;
        internal const float DropBase = 6.15f;
        internal const float GirthPow = 0.50f;

        internal const float GirthLo = 0.85f;
        internal const float GirthHi = 1.65f;

        internal const float AlphaDf = 0.95f;            // KB_KneeF (front / knee cap)
        internal const float AlphaDb = 0.90f;            // KB_KneeB (rear / popliteal)

        internal const float KneeClamp = 0.95f;          // hard cap on kf + kb

        internal const float T3GirthMin = 1.02f;
        internal const float T3Kz = 1.20f;
        internal const float T3Ksx = 0.00f;
        internal const float T3Ksy = 1.00f;
        internal const float T3SzRef = 0.90f;
        internal const float T3Ksz = 0.65f;

        internal const float L1Clear = 1.00f;
        internal const float L1Y0 = 0.005f;
        internal const float L1Span = 0.020f;

        internal const float BaseULo = -0.015f;
        internal const float BaseUHi = 0.015f;

        // True HC >62 deg distal thigh onset (0..62 deg strictly 0.0 mm)
        internal const float T3DzF0 = 62.0f;
        internal const float T3DzF1 = 100.0f;
        internal const float T3DzFull = 90.0f;

        internal const float T3GateLo = 1.00f;
        internal const float T3GateHi = 1.02f;

        internal const float T3SxF0 = 90.0f;
        internal const float T3SxP60 = 0.00400f;

        // ------------------------------------------------------------------
        // Garment band transfer (`o_socks_high01` & over-knee garments)
        // ------------------------------------------------------------------
        internal const float GmBandLo = -0.190f;
        internal const float GmBandHi = 0.170f;
        internal const float GmBandR2 = 0.040f;
        internal const float GmNear = 0.025f;
        internal const float GmLegW = 0.150f;
        internal const float GmSkipThigh = 0.100f;
        internal const float GmSockCalf = 0.150f;
        internal const float GmBodyLo = -0.200f;
        internal const float GmBodyHi = 0.220f;
        internal const int GmSlots = 4;

        internal const int GarmentSkipFar = 0;
        internal const int GarmentSockBand = 1;
        internal const int GarmentKneeGarment = 2;

        internal const float KfTrim = 0.06f;
        internal const float KfWinLo = 0.025f;
        internal const float KfWinHi = 0.075f;
        internal const float KfWinRamp = 0.020f;
        internal const float KfWinRampHi = 0.020f;

        internal const float StraightBendDeg = 2.0f;

        // ------------------------------------------------------------------
        // Weight-field grid & 3-D circumferential parameters
        // ------------------------------------------------------------------
        internal const float WY0 = -0.16f;
        internal const float WStep = 0.010f;

        internal const float ZBlend = 0.034f;
        internal const float ZBlendMid = 0.034f;
        internal const float ZBlendLatAdd = 0.022f;

        internal const float RingLo = -0.155f;
        internal const float RingHi = 0.165f;
        internal const float RingFade = 0.030f;

        internal const float LatXMid = 0.0065f;
        internal const float LatHalfW = 0.0462f;
        internal const float LatU0 = 0.22f;
        internal const float LatUSpan = 0.68f;
        internal const float LatKfDrop = 0.38f;
        internal const float LatKbDrop = 0.0f;
        internal const float LatYLo = -0.035f;
        internal const float LatYHi = 0.085f;
        internal const float LatYFade = 0.030f;

        // ------------------------------------------------------------------
        // v1.0.2 Batch 2 -- Singularity-Free Thigh Untwist & Ankle Distribution
        // ------------------------------------------------------------------
        internal const float XzyCzLo = 0.15f;
        internal const float XzyCzSpan = 0.25f;
        internal const float ThighTwLim = 170.0f;
        internal const float ThighTwR1 = -0.78f;
        internal const float ThighTwR2 = -0.53f;
        internal const float ThighTwR3 = -0.27f;

        internal const float AnkTwLim = 60.0f;
        internal const float AnkSwLim = 35.0f;
        internal const float CalfTwR2 = 0.36f;
        internal const float CalfTwR3 = 0.75f;
        internal const float CalfSwX3 = 0.05f;
        internal const float CalfSwZ3 = 0.10f;

        // ------------------------------------------------------------------
        // v1.0.2 Batch 3 -- Twist-Invariant Deep-Hip (>80 deg) Relief
        // ------------------------------------------------------------------
        internal const float DeepHipThr = 80.0f;
        internal const float DeepHipRamp = 12.0f;
        internal const float DeepHipSat = 55.0f;
        internal const float DeepHipDz = -0.00026f;
        internal const float DeepHipDy = -0.00020f;
        internal const float DeepHipSy = 0.00110f;
        internal const float DeepHipMidT2 = 0.50f;
        internal const float DeepHipSagLo = 0.15f;
        internal const float DeepHipSagSpan = 0.35f;

        private const double RadToDegD = 57.29577951308232;
        private const double DegToRadD = 0.017453292519943295;

        private static readonly float[] KfFront = new float[]
        {
            0f, 0f, 0f, 0f, 0f, 0.002f, 0.006f, 0.015f, 0.030f, 0.052f,
            0.082f, 0.120f, 0.170f, 0.240f, 0.320f, 0.4360f, 0.5423f, 0.6040f,
            0.6213f, 0.5965f, 0.5300f, 0.4374f, 0.3400f, 0.2456f, 0.1695f, 0.1080f,
            0.0682f, 0.0445f, 0.0277f, 0.0178f, 0.0105f, 0.0052f, 0.0015f, 0.0002f, 0f
        };

        private static readonly float[] KbFront = new float[]
        {
            0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f,
            0f, 0f, 0.0001f, 0.0004f, 0.0005f, 0.0004f, 0.0001f, 0f, 0f, 0.0004f,
            0.0013f, 0.0021f, 0.0013f, 0.0004f, 0f, 0f, 0f, 0f, 0f, 0f,
            0f, 0f, 0f, 0f, 0f
        };

        private static readonly float[] L1Front = new float[]
        {
            1f, 1f, 1f, 1f, 1f, 1f, 1f, 1f, 1f, 1f,
            1f, 1f, 0.9982f, 0.9899f, 0.9679f, 0.9234f, 0.8393f, 0.6974f, 0.5130f,
            0.3293f, 0.1820f, 0.0954f, 0.0518f, 0.0282f, 0.0134f, 0.0043f, 0.0005f,
            0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f
        };

        private static readonly float[] KfBack = new float[]
        {
            0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f,
            0f, 0f, 0f, 0.0009f, 0.0021f, 0.0031f, 0.0026f, 0.0032f, 0.0038f,
            0.0051f, 0.0057f, 0.0047f, 0.0024f, 0f, 0f, 0f, 0f, 0f, 0f, 0f,
            0f, 0f, 0f, 0f, 0f
        };

        /// <summary>KB_BACK_V102 -- True-HC faithful rear popliteal cushion (peak 0.390).</summary>
        private static readonly float[] KbBackV102 = new float[]
        {
            0.00000f, 0.00200f, 0.00800f, 0.01500f, 0.02400f, 0.03400f, 0.05200f,
            0.06800f, 0.08500f, 0.10500f, 0.12800f, 0.13500f, 0.15500f, 0.18000f,
            0.21500f, 0.26200f, 0.32000f, 0.36800f, 0.39000f, 0.38200f, 0.35000f,
            0.29538f, 0.22359f, 0.14872f, 0.08718f, 0.04308f, 0.01641f, 0.00410f,
            0.00000f, 0.00000f, 0.00000f, 0.00000f, 0.00000f, 0.00000f, 0.00000f
        };

        /// <summary>L1_BACK_V102 -- True-HC faithful rear calf share (0.945..1.00 below joint).</summary>
        private static readonly float[] L1BackV102 = new float[]
        {
            1.00000f, 1.00000f, 1.00000f, 1.00000f, 1.00000f, 1.00000f, 1.00000f,
            1.00000f, 1.00000f, 1.00000f, 1.00000f, 1.00000f, 0.99950f, 0.99600f,
            0.98800f, 0.97400f, 0.94500f, 0.84000f, 0.70500f, 0.54000f, 0.41000f,
            0.28000f, 0.17500f, 0.09800f, 0.04800f, 0.01900f, 0.00500f, 0.00080f,
            0.00000f, 0.00000f, 0.00000f, 0.00000f, 0.00000f, 0.00000f, 0.00000f
        };

        private static readonly float[] KfGainFront = new float[]
        {
            0.0821419375f, -0.05f, 0.03f,
            -0.0672586875f, 0.0f, 0.022f,
            0.1805656875f, 0.042f, 0.03f
        };

        private static readonly float[] KbGainFront = new float[]
        {
            -0.016149088125f, 0.02f, 0.04f
        };

        private static readonly float[] L1GainFront = new float[]
        {
            0.130349375f, 0.0f, 0.045f
        };

        // ------------------------------------------------------------------
        // scalar helpers -- 1:1 with abmx_real_sim
        // ------------------------------------------------------------------
        internal static float Clamp(float v, float lo, float hi)
        {
            if (v < lo) return lo;
            if (v > hi) return hi;
            return v;
        }

        internal static float Clamp01(float v)
        {
            if (v < 0f) return 0f;
            if (v > 1f) return 1f;
            return v;
        }

        internal static float Smooth01(float t)
        {
            t = Clamp01(t);
            return t * t * (3f - 2f * t);
        }

        /// <summary>C2 quintic on [0,1].</summary>
        internal static float Smoother01(float t)
        {
            t = Clamp01(t);
            return t * t * t * (t * (t * 6f - 15f) + 10f);
        }

        /// <summary>abmx_real_sim.spline: quintic lookup on a uniform 10 mm grid.</summary>
        internal static float Spline(float[] table, float y)
        {
            int n = table.Length;
            float u = (y - WY0) / WStep;
            if (u <= 0f) return table[0];
            if (u >= n - 1) return table[n - 1];
            int i = (int)Math.Floor((double)u);
            if (i < 0) i = 0;
            if (i > n - 2) i = n - 2;
            float f = u - i;
            float a = table[i];
            float b = table[i + 1];
            return a + (b - a) * Smoother01(f);
        }

        /// <summary>abmx_real_sim.gain_mul: 1 + sum_k g_k exp(-0.5 ((y-mu)/sigma)^2).</summary>
        internal static float GainMul(float y, float[] triples)
        {
            float m = 1f;
            for (int i = 0; i + 2 < triples.Length; i += 3)
            {
                float g = triples[i];
                if (g == 0f) continue;
                float mu = triples[i + 1];
                float sig = triples[i + 2];
                if (Mathf.Abs(sig) < 1e-9f) continue;
                double t = ((double)y - (double)mu) / (double)sig;
                m += g * (float)Math.Exp(-0.5 * t * t);
            }
            return m;
        }

        internal static float Frontness(float z, float zBlend)
        {
            float zb = zBlend > 1e-6f ? zBlend : ZBlendMid;
            return Smooth01(0.5f + z / (2f * zb));
        }

        /// <summary>Ring gate of the weight field (1 inside, 0 outside).</summary>
        internal static float RingGate(float y)
        {
            float g = Smooth01((y - RingLo) / RingFade);
            float hi = Smooth01((RingHi - y) / RingFade);
            if (hi < g) g = hi;
            if (g > 1f) g = 1f;
            return g;
        }

        /// <summary>Longitudinal normalisation into the standard 0.46 m metric space.</summary>
        internal static float StdY(float y, float tlen)
        {
            if (tlen < 0.05f) return y;
            return y * (NormThighLen / tlen);
        }

        internal static float LatYGate(float y)
        {
            float lo = Smoother01(Clamp01((y - LatYLo) / LatYFade));
            float hi = Smoother01(Clamp01((LatYHi - y) / LatYFade));
            return lo < hi ? lo : hi;
        }

        /// <summary>`lat_bounds(side_is_left, tlen)` of `hc_v10_clean`.</summary>
        internal static void LatBounds(bool isLeft, float tlen, out float xMid, out float xHw)
        {
            float tl = tlen >= 0.05f ? tlen : NormThighLen;
            float ratio = tl / NormThighLen;
            float sgn = isLeft ? 1f : -1f;
            xMid = sgn * LatXMid * ratio;
            xHw = LatHalfW * ratio;
            if (xHw < 0.015f) xHw = 0.015f;
        }

        // ------------------------------------------------------------------
        // v1.0 curves
        // ------------------------------------------------------------------

        /// <summary>`girth_ramp`: 0 up to 2 deg, 1 from 18 deg, C2 in between.</summary>
        internal static float GirthRamp(float flex)
        {
            return Smoother01(Clamp01((flex - RampStart) / RampSpan));
        }

        /// <summary>`l1_fade`: 1.0 at the knee, 0.0 above it -- no calf weight on the
        /// front thigh (UPGRADE 6b).  C2 on both ends and it starts at y = +5 mm, so
        /// the knee cap itself is untouched.</summary>
        internal static float L1Fade(float y)
        {
            return 1f - L1Clear * Smoother01(Clamp01((y - L1Y0) / L1Span));
        }

        /// <summary>`kf_shelf`: smooth 0..1 window over y = +25..+75 mm (C2 both ends).</summary>
        internal static float KfShelf(float y)
        {
            return Smoother01(Clamp01((y - KfWinLo) / KfWinRamp))
                 * Smoother01(Clamp01((KfWinHi - y) / KfWinRampHi));
        }

        /// <summary>
        /// `base_split_u` (FIX 1a): C2 0..1 ramp, stock kneeF/kneeB budget calf side ->
        /// thigh side.  `BASE_U_LO/HI` are +-15 mm, so the knee joint itself sits at 0.5.
        /// </summary>
        internal static float BaseSplitU(float y)
        {
            return Smoother01(Clamp01((y - BaseULo) / (BaseUHi - BaseULo)));
        }

        /// <summary>
        /// `host_baseline`: the continuous no-engine host split of the pool (C2 in y).
        ///
        /// At gate = 0 the two knee-engine bones must own *nothing*, and the stock knee
        /// budget has to live somewhere continuous.  `BaseSplitU` sends it to
        /// `cf_s_leg01` below the knee and to `cf_s_thigh03` above it -- exactly the
        /// v1.0.0 `gate &lt;= 0` limit, but reached smoothly.
        /// </summary>
        internal static void HostBaseline(float y, float wT3, float wL1, float wKf0,
            float wKb0, out float t3, out float l1)
        {
            float knee0 = wKf0 + wKb0;
            float u = BaseSplitU(y);
            t3 = wT3 + knee0 * u;
            l1 = wL1 + knee0 * (1f - u);
        }

        /// <summary>`t3_dz_profile` (FIX 3a): C2 0..1 ramp, exactly 0 at f &lt;= 20 deg.</summary>
        internal static float T3DzProfile(float f)
        {
            return Smoother01(Clamp01((f - T3DzF0) / T3DzF1));
        }

        /// <summary>
        /// `t3_size_scale`: `(sz(thigh03) / T3_SZ_REF) ** T3_KSZ` -- the *absolute*
        /// thigh-socket size.  A girth-1.0 card (0.88-0.92 world) sits at 1.00, the
        /// 2026-11-17 live card (1.3395) at 1.22.
        /// </summary>
        internal static float T3SizeScale(float szT3)
        {
            return (float)Math.Pow((double)(Mathf.Max(szT3, 1e-6f) / T3SzRef), (double)T3Ksz);
        }

        /// <summary>
        /// `t3_iso_scale` (FIX 2c): front-push multiplier, the *same* at 90 and at 150 deg.
        ///
        ///   kSy          1 / bridge_Y -- the bridge matrix's Y squash (the 90 deg dent)
        ///   rzHip^T3KZ   the card's own front/lateral flesh ratio, the 150 deg model
        ///   szT3         world sz(cf_s_thigh03) -> absolute thigh-size factor
        ///   gate         smooth girth gate, so a standard card stays at exactly 1.0
        ///
        /// v1.0.1 blended the two models over 90..150 deg; the smooth `max()` of the two
        /// is used for every flex instead, and `T3DzProfile` keeps the pose ramp.
        /// </summary>
        internal static float T3IsoScale(float kSy, float rzHip, float gate, float szT3)
        {
            float k150 = (float)Math.Pow((double)rzHip, (double)T3Kz);
            k150 *= T3SizeScale(szT3);
            float k = kSy > k150 ? kSy : k150;
            return 1f + (k - 1f) * gate;
        }

        // Posterior taper in normalized bind space. Recycle thigh/calf weights
        // without changing the pool total or the two helper slots.
        internal static void RearTaper(float y, float z, float rzHip, ref float t3, ref float l1, float gain = 1f, bool crease = false, bool contour = false)
        {
            // Redistribute only existing posterior shares. The first window
            // spans the distal thigh, the second the upper calf ridge.
            if (contour && l1 > 0f && z < -0.015f)
            {
                float rear = gain * Smoother01(Clamp01((-z - 0.015f) / 0.043f));
                float thigh = Smoother01(Clamp01((y + 0.028f) / 0.049f))
                            * Smoother01(Clamp01((0.052f - y) / 0.032f));
                float calf = Smoother01(Clamp01((y + 0.162f) / 0.052f))
                           * Smoother01(Clamp01((-0.041f - y) / 0.069f));
                float shift = l1 * rear * (0.049f * thigh + 0.012f * calf);
                t3 += shift;
                l1 -= shift;
            }
            if (y <= 0.024f || y >= 0.150f || z >= -0.010f || t3 <= 0f) return;
            float g = Smoother01(Clamp01((rzHip - 1f) / 0.32f));
            float back = gain * Smoother01(Clamp01((-z - 0.010f) / 0.038f));
            float keep = (0.0072f + (crease ? 0.0711f : 0.0071f) * g) * l1 * back
                * Smoother01(Clamp01((y - 0.024f) / 0.050f))
                * Smoother01(Clamp01((0.115f - y) / 0.040f));
            float tail = (0.0054f + (crease ? 0.0097f : 0.0087f) * g) * t3
                * Smoother01(Clamp01((y - 0.068f) / 0.040f))
                * Smoother01(Clamp01((0.150f - y) / 0.042f))
                * back;
            t3 += keep - tail;
            l1 += tail - keep;
        }

        // Keep the calf closer to the thigh as the crease closes. Restore most
        // of the original ankle-pivot travel gradually as flexion gets deeper.
        internal static void CreaseMotion(ref HcDeltasV10 d, float iso, float gain, float rzHip)
        {
            float hold = Smoother01(Clamp01((d.F - 35f) / 50f))
                       * Smoother01(Clamp01((135f - d.F) / 40f));
            float g = Smoother01(Clamp01((rzHip - 1f) / 0.32f));
            d.KbDyIso -= 0.0065f * g * iso * gain * hold;
            d.KbDzIso -= (0.0015f + 0.00162f * g) * iso * gain * hold;
            float release = Smoother01(Clamp01((d.F - 100f) / 60f));
            d.Drop *= 1f - gain * (0.60f - 0.48f * release);
            d.Leg01Sz += gain * 0.025f * Smoother01(Clamp01((d.F - 80f) / 45f));
        }

        // Integrate smoothstep over 80..100 degrees. Outside this interval the
        // original two lines are unchanged. Match value, velocity and curvature.
        internal static void SmoothRearMotion(ref HcDeltasV10 d, float iso, float scaleL,
            float gain, float rzHip)
        {
            if (gain <= 0f || d.F <= 30f) return;
            float x = Clamp01((d.F - 80f) / 20f);
            float delta = 20f * x * x * x * (1f - 0.5f * x) - Mathf.Min(d.P90, 10f);
            float blend = iso * gain;
            d.KbDyIso += (KbDyP90 - KbDyF90) * delta * scaleL * blend;
            d.KbDzIso += (KbDzP90 - KbDzF90) * delta * scaleL * blend;
            d.KbSx += KbSxP90 * delta * gain;
            d.Leg01Sx += Leg01SxP90 * delta * gain;

            // Distribute the crease along the thigh instead of stacking the
            // distal rings at the same height. Preserve the rear depth at 90.
            float g = Smoother01(Clamp01((rzHip - 1f) / 0.32f));
            float enter = Smoother01(Clamp01((d.F - 30f) / 56f));
            float deep = Smoother01(Clamp01((d.F - 102f) / 53f));
            float mid = Smoother01(Clamp01((d.F - 60f) / 30f))
                      * Smoother01(Clamp01((120f - d.F) / 30f));
            d.KbDyIso -= (0.0155f - 0.0045f * g) * enter * (1f - .35f * deep) * blend;
            d.KbDzIso += (0.0020f * enter - 0.0047f * mid) * blend;
            d.Leg01Sz += 0.012f * gain * Smoother01(Clamp01((d.F - 70f) / 45f));
        }

        internal static void RearMotion(ref HcDeltasV10 d, float iso, float rzHip)
        {
            float g = Smoother01(Clamp01((rzHip - 1f) / 0.32f));
            float on = Smoother01(Clamp01((d.F - 15f) / 80f));
            float late = Smoother01(Clamp01((d.F - 75f) / 65f));
            d.KbDyIso += iso * on * (0.00231f + 0.00969f * g);
            d.KbDzIso += iso * (on * (-0.00250f + 0.00672f * g)
                + late * (-0.00311f + 0.00324f * g));
        }

        /// <summary>
        /// `kb_midflex_abmx`: generalized mid-flexion (18..102 deg) ABMX compensation
        /// on KB_KneeBPivot for compressed-bridge / big-knee cards (`1 / dfY - 1`),
        /// matching `hc_v10_clean.kb_midflex_abmx` 1:1.
        /// </summary>

        internal static float KbKneeEff(float bridgeFScaleY)
        {
            float dfY = bridgeFScaleY > 1e-4f ? bridgeFScaleY : 1e-4f;
            float kKnee = Mathf.Max(0f, 1f / dfY - 1f);
            float kGate = Smoother01(Clamp01((kKnee - KbMidKLo) / KbMidKSpan));
            return (kKnee < KbMidKMax ? kKnee : KbMidKMax) * kGate;
        }

        internal static void KbMidflexAbmx(float f, float scaleL, float rzHip,
            float bridgeFScaleY, out float addDy, out float addDz,
            out float kbSy, out float kbSz)
        {
            float kEff = KbKneeEff(bridgeFScaleY);
            float on = Smoother01(Clamp01((f - KbMidF0) / KbMidFUp));
            float off = 1f - Smoother01(Clamp01((f - KbMidFDn0) / KbMidFDn));
            float wMid = on * off;
            if (wMid * kEff <= 1e-9f)
            {
                addDy = 0f;
                addDz = 0f;
                kbSy = 1f;
                kbSz = 1f;
                return;
            }
            float wk = kEff * wMid;
            float rzEx = rzHip > 1f ? rzHip - 1f : 0f;
            addDy = KbMidDyK * wk * scaleL;
            addDz = (KbMidDzK + KbMidDzRz * rzEx) * wk * scaleL;
            kbSy = 1f + KbMidSyK * wk;
            kbSz = 1f + (KbMidSzK + KbMidSzRz * rzEx) * wk;
        }

        /// <summary>
        /// `girth_gate` (FIX 3b): smooth 0..1 "this card is fuller than its hip bone".
        ///
        /// v1.0.0 switched on `girth &gt; 1.02` only; a smooth max of `girth` / `rz_hip` /
        /// `rx_hip` keeps a standard card (1.0018 / 1.0026 / 0.9863) at ~0.018 instead of
        /// a hard switch.
        /// </summary>
        internal static float GirthGate(float girth, float rzHip, float rxHip)
        {
            float span = Mathf.Max(T3GateHi - T3GateLo, 1e-9f);
            float g = Smoother01(Clamp01((girth - T3GateLo) / span));
            float r = Smoother01(Clamp01((rzHip - T3GateLo) / span));
            float x = Smoother01(Clamp01((rxHip - T3GateLo) / span));
            float m = g > r ? g : r;
            return m > x ? m : x;
        }

        /// <summary>
        /// `garment_verdict` (FIX 2), 1:1 with `hc_v10_clean.garment_verdict`.
        ///
        ///   skip_far       bra / top / skirt / pants: not a knee garment at all
        ///   sock_band      high calf sock: band-only transfer, stock weights elsewhere
        ///   knee_garment   over-knee / thigh-wrapping cloth: full analytic field
        /// </summary>
        internal static int GarmentVerdict(float preMaxThigh, float preMaxCalf)
        {
            if (preMaxThigh >= GmSkipThigh) return GarmentKneeGarment;
            if (preMaxCalf >= GmSockCalf) return GarmentSockBand;
            return GarmentSkipFar;
        }

        /// <summary>
        /// `garment_band_hit`: true where a garment vertex may borrow the body's weights.
        /// </summary>
        internal static bool GarmentBandHit(float yStd, float x, float z, float wLeg)
        {
            if (yStd < GmBandLo || yStd > GmBandHi) return false;
            if ((x * x + z * z) >= GmBandR2) return false;
            return wLeg >= GmLegW;
        }

        /// <summary>`calf_drop`: the PURE ankle-pivot spin angle (deg).</summary>
        internal static float CalfDrop(float flex, float ratio)
        {
            if (flex <= DropStart) return 0f;
            float t = Clamp01((flex - DropStart) / DropSpan);
            float r = Clamp(ratio, GirthLo, GirthHi);
            return DropBase * (float)Math.Pow((double)t, (double)DropPow)
                * (float)Math.Pow((double)r, (double)GirthPow);
        }

        /// <summary>
        /// `girth_ratio`: ABMX leg-girth multiplier of CalfDrop --
        /// `raw = (0.60*sz(thigh03) + 0.40*sz(leg01)) / sy(thigh00)` clamped to
        /// [0.85, 1.65].  v1.0 uses the RAW clamped value (the v0.9.0 legacy
        /// `1 + (raw-1)*0.50` map is gone), which is exactly what
        /// `calf_drop(..., girth)` consumes in `hc_v10_clean.py:276`.
        /// </summary>
        internal static float GirthRatioV10(float szT3, float szL1, float syHip)
        {
            if (syHip < 1e-6f) return 1f;
            return Clamp((0.60f * szT3 + 0.40f * szL1) / syHip, GirthLo, GirthHi);
        }

        /// <summary>
        /// `shares_3d`: v1.0.2 3-D circumferential knee-engine shares `(kf, kb, l1_rel)`,
        /// 1:1 with `hc_v10_clean.shares_3d`.
        /// </summary>
        internal static void Shares3D(float x, float yStd, float zStd, float xMid, float xHw,
            float bridgeFScaleY, float rzHip,
            out float kf, out float kb, out float l1)
        {
            float hw = xHw > 1e-6f ? xHw : 0.015f;
            float uRaw = Mathf.Abs(x - xMid) / hw;
            float uLat = Smoother01(Clamp01((uRaw - LatU0) / LatUSpan));

            float zEff = ZBlendMid + ZBlendLatAdd * uLat;
            float fr = Frontness(zStd, zEff);
            float back = 1f - fr;
            float shelf = KfShelf(yStd);

            float kf0 = Spline(KfFront, yStd) * GainMul(yStd, KfGainFront) * fr
                        * (1f - KfTrim * shelf)
                      + Spline(KfBack, yStd) * back;
            float kb0 = Spline(KbFront, yStd) * GainMul(yStd, KbGainFront) * fr
                      + Spline(KbBackV102, yStd) * back;
            float kEff = KbKneeEff(bridgeFScaleY);
            if (kEff > 1e-6f && zStd < -KbBoostZ0)
            {
                float wz = Smoother01(Clamp01((-zStd - KbBoostZ0) / KbBoostZSpan));
                float wy = Smoother01(Clamp01((yStd - KbBoostYLo) / KbBoostYFadeLo))
                         * Smoother01(Clamp01((KbBoostYHi - yStd) / KbBoostYFadeHi));
                float rzEx = rzHip > 1f ? rzHip - 1f : 0f;
                float bAmt = (KbBoostK + KbBoostRz * rzEx) * kEff * wz * wy * back;
                if (bAmt > 0f) kb0 = Clamp(kb0 + bAmt, 0f, KbBoostMax);
            }
            float l1Rel = Spline(L1Front, yStd) * GainMul(yStd, L1GainFront) * fr * L1Fade(yStd)
                        + Spline(L1BackV102, yStd) * back;

            kf0 = Clamp(kf0, 0f, 0.92f);
            kb0 = Clamp(kb0, 0f, 0.92f);
            if (kf0 + kb0 > KneeClamp)
            {
                float sc = KneeClamp / (kf0 + kb0);
                kf0 *= sc;
                kb0 *= sc;
            }
            l1Rel = Clamp01(l1Rel);

            float yg = LatYGate(yStd);
            float latW = uLat * yg;
            float rem0 = 1f - kf0 - kb0;
            if (rem0 < 0f) rem0 = 0f;
            float l1Abs = rem0 * l1Rel;

            kf = kf0 * (1f - LatKfDrop * latW * fr);
            kb = kb0 * (1f - LatKbDrop * latW);
            float remNew = 1f - kf - kb;
            if (remNew < 0f) remNew = 0f;
            l1 = remNew > 1e-9f ? Clamp01(l1Abs / remNew) : 0f;
        }

        /// <summary>
        /// `pool_target_v102`: 3-D pool target weights of ONE vertex, 1:1 with
        /// `hc_v10_clean.pool_target_v102`.
        /// </summary>
        internal static bool PoolTargetV102(float x, float yStd, float zStd, float xMid, float xHw,
            float wT3, float wL1, float wKf0, float wKb0, float bridgeFScaleY, float rzHip,
            out float t3, out float l1, out float kf, out float kb)
        {
            t3 = 0f;
            l1 = 0f;
            kf = 0f;
            kb = 0f;
            float pool = wT3 + wL1 + wKf0 + wKb0;
            if (pool <= 1e-9f) return false;

            float baseT3, baseL1;
            HostBaseline(yStd, wT3, wL1, wKf0, wKb0, out baseT3, out baseL1);
            float g = RingGate(yStd);
            if (g <= 0f)
            {
                t3 = baseT3;
                l1 = baseL1;
                return true;
            }

            float skf, skb, sl1;
            Shares3D(x, yStd, zStd, xMid, xHw, bridgeFScaleY, rzHip, out skf, out skb, out sl1);
            float nkf = pool * skf;
            float nkb = pool * skb;
            float rest = pool - nkf - nkb;
            if (rest < 0f) rest = 0f;
            float nl1 = rest * sl1;
            float nt3 = rest - nl1;

            kf = nkf * g;
            kb = nkb * g;
            l1 = baseL1 + (nl1 - baseL1) * g;
            t3 = baseT3 + (nt3 - baseT3) * g;
            return true;
        }

        /// <summary>
        /// `deltas_v10`: every helper delta of one flexion angle, plus the UPGRADE 6a
        /// girth-adaptive scaling of the anterior thigh push.
        ///
        /// `girthRatio` is the RAW clamped ABMX ratio (0.85 .. 1.65); `rzHip` /
        /// `rxHip` are `sz(thigh03)/sz(thigh00)` and `sx(thigh03)/sx(thigh00)` of the
        /// card -- the "how much fuller is the ABMX thigh socket than the hip bone
        /// carrying it" ratio that the hip's lossy scale was eating.
        /// </summary>
        /// <summary>
        /// `deltas_v10` + `HarnessV10.drive`: every helper delta of one flexion angle.
        ///
        /// `bridgeFScaleY` is the Y column norm of the body's 3-D bridge `D_F` (the
        /// measured cause of the 90 deg dent: DX4 0.7263 -&gt; 1.377x, a girth-1.0 card
        /// 0.9989 -&gt; 1.000x) and `szT3` the world `sz(cf_s_thigh03)` (the absolute
        /// thigh-socket size).  Both feed `T3IsoScale`; `girthRatio` / `rzHip` / `rxHip`
        /// feed `GirthGate`, which decides whether the term runs at all.
        ///
        /// `T3Dz` already carries `t3_iso_scale` and `T3DzProfile(d.F)` -- exactly what
        /// `drive()` does after `deltas_v10()`, so RigDriver can write it straight onto
        /// `cf_d_thigh03`.  Every term still multiplies `T3DzProfile`, which is exactly 0
        /// below 20 deg, so 0 / 1.5 / 2 deg stay bit-exact.
        /// </summary>
        internal static HcDeltasV10 DeltasV10(float flex, float ramp, float scaleL,
            float isoMult, float girthRatio, float rzHip, float rxHip,
            float bridgeFScaleY, float szT3)
        {
            HcDeltasV10 d = new HcDeltasV10();
            d.Ramp = ramp;
            d.F = flex * ramp;
            d.F90 = Mathf.Min(d.F, 90f);
            d.F60 = Mathf.Max(d.F - 60f, 0f);
            d.FSx = Mathf.Max(d.F - T3SxF0, 0f);
            d.P90 = Mathf.Max(d.F - 90f, 0f);
            d.SatU = Mathf.Max(d.F - SatFrom, 0f);

            // `deltas_v10` scales all four levers by scale_l (metres), then `drive()`
            // multiplies by iso_mult -- both factors, in that order.
            d.KfDyBase = (KfDyF90 * d.F90 + KfDyP90 * d.P90) * scaleL;
            d.KfDzBase = (KfDzF90 * d.F90 + KfDzP90 * d.P90) * scaleL;
            d.KbDyBase = (KbDyF90 * d.F90 + KbDyP90 * d.P90) * scaleL;
            d.KbDzBase = (KbDzF90 * d.F90 + KbDzP90 * d.P90) * scaleL;
            float kbAddDy, kbAddDz, kbSy, kbSz;
            KbMidflexAbmx(d.F, scaleL, rzHip, bridgeFScaleY,
                out kbAddDy, out kbAddDz, out kbSy, out kbSz);
            d.KbDyBase += kbAddDy;
            d.KbDzBase += kbAddDz;

            d.RotF = RotFLin * d.F + SatK * d.SatU * d.SatU;
            d.RotB = RotBLin * d.F;

            d.KfDyIso = d.KfDyBase * isoMult;
            d.KfDzIso = d.KfDzBase * isoMult;
            d.KbDyIso = d.KbDyBase * isoMult;
            d.KbDzIso = d.KbDzBase * isoMult;

            d.KbSx = Mathf.Max(0.5f, 1f + KbSxP90 * d.P90);
            d.KbSy = kbSy;
            d.KbSz = kbSz;
            d.Drop = CalfDrop(flex, girthRatio);
            d.Leg01Sz = 1f;
            d.Leg01Sx = 1f + Leg01SxP90 * d.P90;

            // FIX 2c: the same smooth `max(bridge-Y, girth)` model at every flex, gated
            // by a smooth girth / rz_hip / rx_hip max (no `girth > 1.02` switch any more).
            d.T3Gate = GirthGate(girthRatio, rzHip, rxHip);
            d.T3KIso = (float)Math.Pow(1.0 / (double)Mathf.Max(bridgeFScaleY, 1e-6f),
                (double)T3Ksy);
            d.T3Iso = T3IsoScale(d.T3KIso, rzHip, d.T3Gate, szT3);
            d.T3Dz = T3DzP60 * T3DzFull * T3DzProfile(d.F) * scaleL * d.T3Iso;

            // `d["t3_sx"] = 1 + (d["t3_sx"] - 1) * (rx_hip ** T3_KSX)`; T3_KSX is 0, so
            // the lateral support keeps its v1.0.0 timing and value at 150 deg.
            d.T3Sx = 1f + (T3SxP60 * d.FSx) * (float)Math.Pow((double)rxHip, (double)T3Ksx);
            return d;
        }

        // ------------------------------------------------------------------
        // Batch 2 & Batch 3 Pure Quaternion / Joint Decomposers
        // ------------------------------------------------------------------

        /// <summary>
        /// `swing_twist_y_deg`: singularity-free decomposition `q = q_swing * q_twist_y`
        /// around local `[0, 1, 0]`, 1:1 with `hc_v10_clean.swing_twist_y_deg`.
        /// </summary>
        internal static void SwingTwistYDeg(Quaternion q,
            out float twistYDeg, out float swingXDeg, out float swingZDeg)
        {
            Quaternion qn = QuatNorm(q.x, q.y, q.z, q.w);
            if (qn.w < 0f)
            {
                qn.x = -qn.x; qn.y = -qn.y; qn.z = -qn.z; qn.w = -qn.w;
            }
            double qy = (double)qn.y;
            double qw = (double)qn.w;
            double twLen = Math.Sqrt(qy * qy + qw * qw);
            Quaternion qt;
            if (twLen > 1e-8)
                qt = new Quaternion(0f, (float)(qy / twLen), 0f, (float)(qw / twLen));
            else
                qt = Quaternion.identity;
            if (qt.w < 0f)
            {
                qt.y = -qt.y; qt.w = -qt.w;
            }
            twistYDeg = (float)(2.0 * Math.Atan2((double)qt.y, (double)qt.w) * RadToDegD);

            Quaternion qsRaw = QuatMul(qn, QuatInv(qt));
            Quaternion qs = QuatNorm(qsRaw.x, qsRaw.y, qsRaw.z, qsRaw.w);
            if (qs.w < 0f)
            {
                qs.x = -qs.x; qs.y = -qs.y; qs.z = -qs.z; qs.w = -qs.w;
            }
            double sx = (double)qs.x;
            double sz = (double)qs.z;
            double swNorm = Math.Sqrt(sx * sx + sz * sz);
            double swAng = 2.0 * Math.Atan2(swNorm, (double)qs.w) * RadToDegD;
            if (swNorm > 1e-8)
            {
                swingXDeg = (float)(swAng * (sx / swNorm));
                swingZDeg = (float)(swAng * (sz / swNorm));
            }
            else
            {
                swingXDeg = 0f;
                swingZDeg = 0f;
            }
        }

        /// <summary>
        /// Femoral shaft twist: pure `SwingTwistYDeg` up to 135 deg lift (preserving all M-leg /
        /// wide-abduction counter-twist), smoothly transitioning to pole-back parallel-transport
        /// twist over 135..160 deg overhead lift so 160..180 deg poses never hit the north-pole
        /// singularity or wrap onto a wrong-sign corkscrew branch.
        /// </summary>
        internal static float AnatomicalThighTwistDeg(Quaternion qHipRel)
        {
            Quaternion qn = QuatNorm(qHipRel.x, qHipRel.y, qHipRel.z, qHipRel.w);
            float twSt, unusedX, unusedZ;
            SwingTwistYDeg(qn, out twSt, out unusedX, out unusedZ);

            double x = qn.x, y = qn.y, z = qn.z, w = qn.w;
            double dy = -(1.0 - 2.0 * (x * x + z * z));
            double negDy = -dy;
            if (negDy > 1.0) negDy = 1.0;
            else if (negDy < -1.0) negDy = -1.0;
            float liftDeg = (float)(Math.Acos(negDy) * RadToDegD);
            if (liftDeg <= 135f)
                return twSt;

            double dx = -2.0 * (x * y - w * z);
            double dz = -2.0 * (y * z + w * x);
            double denom = 1.0 + dz;
            if (denom < 1e-5)
                return twSt;

            double xx = 1.0 - 2.0 * (y * y + z * z);
            double xy = 2.0 * (x * y + w * z);
            double xz = 2.0 * (x * z - w * y);
            double zx = 2.0 * (x * z + w * y);
            double zy = 2.0 * (y * z - w * x);
            double zz = 1.0 - 2.0 * (x * x + y * y);
            double xrX = 1.0 - (dx * dx) / denom;
            double xrY = -(dx * dy) / denom;
            double xrZ = -dx;
            float twPb = (float)(Math.Atan2(
                zx * xrX + zy * xrY + zz * xrZ,
                xx * xrX + xy * xrY + xz * xrZ) * RadToDegD);

            float wOver = Smooth01((liftDeg - 135f) / 25f);
            float diff = twPb - twSt;
            while (diff > 180f) diff -= 360f;
            while (diff < -180f) diff += 360f;
            return twSt + wOver * diff;
        }

        /// <summary>
        /// `hip_anterior_lift_deg`: twist-invariant sagittal anterior hip flexion angle.
        /// </summary>
        internal static float HipAnteriorLiftDeg(Quaternion qHipRel)
        {
            Quaternion qn = QuatNorm(qHipRel.x, qHipRel.y, qHipRel.z, qHipRel.w);
            double x = qn.x, y = qn.y, z = qn.z, w = qn.w;
            double x2 = x + x, z2 = z + z;
            double xx = x * x2, zz = z * z2, yz = y * z2, wx = w * x2;
            double r11 = 1.0 - (xx + zz);
            double r21 = yz + wx;
            double dy = -r11;
            double dz = -r21;
            if (dz <= 0.0 && dy <= 0.0) return 0f;
            double sagNorm = Math.Sqrt(dy * dy + dz * dz);
            if (sagNorm < 1e-6) return 0f;
            double dzPos = dz > 0.0 ? dz : 0.0;
            float ang = (float)(Math.Atan2(dzPos, -dy) * RadToDegD);
            float sagGate = Smoother01(Clamp01(((float)sagNorm - DeepHipSagLo) / DeepHipSagSpan));
            return ang * sagGate;
        }

        /// <summary>
        /// `compound_limb_deltas`: Batch 2 + Batch 3 pure deltas, 1:1 with
        /// `hc_v10_clean.compound_limb_deltas`.
        /// </summary>
        internal static HcCompoundDeltas CompoundLimbDeltas(
            Quaternion qHipRel, Quaternion qAnkRel, float scaleL,
            float twHRaw)
        {
            HcCompoundDeltas c = new HcCompoundDeltas();

            c.TwHipRaw = twHRaw;
            if (Mathf.Abs(twHRaw) < 1e-7f)
            {
                c.TwHipLim = 0f;
                c.QTw1 = Quaternion.identity;
                c.QTw2 = Quaternion.identity;
                c.QTw3 = Quaternion.identity;
            }
            else
            {
                // Pure SwingTwistY counter-twist (linear to 110 deg, smooth tanh cap at 150 deg):
                // preserves full plump hip-thigh transition on 155309 while eliminating the 134 deg yXzy cliff.
                float twHLim = SoftClampHipWaist(twHRaw, 110f, 150f);
                c.TwHipLim = twHLim;
                Vector3 yAxis = new Vector3(0f, 1f, 0f);
                c.QTw1 = AxisAngle(ThighTwR1 * twHLim, yAxis);
                c.QTw2 = AxisAngle(ThighTwR2 * twHLim, yAxis);
                c.QTw3 = AxisAngle(ThighTwR3 * twHLim, yAxis);
            }

            float twARaw, swAx, swAz;
            SwingTwistYDeg(qAnkRel, out twARaw, out swAx, out swAz);
            c.TwAnkRaw = twARaw;
            c.SwAnkX = swAx;
            c.SwAnkZ = swAz;
            if (Mathf.Abs(twARaw) < 1e-7f && Mathf.Abs(swAx) < 1e-7f && Mathf.Abs(swAz) < 1e-7f)
            {
                c.TwAnkLim = 0f;
                c.QLeg02 = Quaternion.identity;
                c.QLeg03 = Quaternion.identity;
            }
            else
            {
                float twALim = (float)((double)AnkTwLim
                    * Math.Tanh((double)twARaw / (double)AnkTwLim));
                c.TwAnkLim = twALim;
                Vector3 yAxis = new Vector3(0f, 1f, 0f);
                c.QLeg02 = Mathf.Abs(twALim) >= 1e-7f
                    ? AxisAngle(CalfTwR2 * twALim, yAxis)
                    : Quaternion.identity;
                float axE = (float)((double)AnkSwLim
                    * Math.Tanh((double)swAx / (double)AnkSwLim)) * CalfSwX3;
                float azE = (float)((double)AnkSwLim
                    * Math.Tanh((double)swAz / (double)AnkSwLim)) * CalfSwZ3;
                Quaternion qx = Mathf.Abs(axE) >= 1e-7f
                    ? AxisAngle(axE, new Vector3(1f, 0f, 0f))
                    : Quaternion.identity;
                Quaternion qz = Mathf.Abs(azE) >= 1e-7f
                    ? AxisAngle(azE, new Vector3(0f, 0f, 1f))
                    : Quaternion.identity;
                Quaternion qy = Mathf.Abs(twALim) >= 1e-7f
                    ? AxisAngle(CalfTwR3 * twALim, yAxis)
                    : Quaternion.identity;
                Quaternion q3 = QuatMul(QuatMul(qx, qz), qy);
                c.QLeg03 = QuatNorm(q3.x, q3.y, q3.z, q3.w);
            }

            float lift = HipAnteriorLiftDeg(qHipRel);
            c.HipLiftDeg = lift;
            float uRaw = lift - DeepHipThr;
            if (uRaw <= 1e-7f)
            {
                c.DeepHipU = 0f;
                c.Th00Rx = 0f;
                c.Th00Dy = 0f;
                c.Th00Rz = 0f;
                c.Th00Sy = 1f;
            }
            else
            {
                float gate = Smoother01(Clamp01(uRaw / DeepHipRamp));
                float uEff = (float)((double)DeepHipSat
                    * Math.Tanh((double)uRaw / (double)DeepHipSat)) * gate;
                if (uEff <= 1e-6f)
                {
                    c.DeepHipU = 0f;
                    c.Th00Rx = 0f;
                    c.Th00Dy = 0f;
                    c.Th00Rz = 0f;
                    c.Th00Sy = 1f;
                }
                else
                {
                    c.DeepHipU = uEff;
                    double radUn = -(double)twHRaw * DegToRadD;
                    double dzMag = (double)DeepHipDz * (double)uEff * (double)scaleL;
                    c.Th00Rx = (float)(Math.Sin(radUn) * dzMag);
                    c.Th00Rz = (float)(Math.Cos(radUn) * dzMag);
                    c.Th00Dy = DeepHipDy * uEff * scaleL;
                    c.Th00Sy = 1f + DeepHipSy * uEff;
                }
            }
            return c;
        }

        // ------------------------------------------------------------------
        // 3-D thigh -> calf bridge (UPGRADE 5)
        // ------------------------------------------------------------------

        /// <summary>Column norms of the upper 3x3 -- exactly what `trs()` multiplies.</summary>
        internal static Vector3 ColumnNorms(Matrix4x4 m)
        {
            return new Vector3(
                new Vector3(m.m00, m.m10, m.m20).magnitude,
                new Vector3(m.m01, m.m11, m.m21).magnitude,
                new Vector3(m.m02, m.m12, m.m22).magnitude);
        }

        /// <summary>
        /// `decompose_trs`: (pos, quat, col_norms) of a 4x4 assumed to be T @ R @ S.
        ///
        /// The rotation comes from the polar decomposition, so the 0.0045 shear residual
        /// of DX4 is measured (and dropped) instead of polluting the quaternion; the
        /// scale is the column norm, i.e. exactly what `Trs` multiplies, so
        /// `Trs(pos, quat, col)` reproduces `d` up to that residual.
        /// </summary>
        internal static void DecomposeTrs(Matrix4x4 d, out Vector3 pos, out Quaternion rot,
            out Vector3 colScale)
        {
            pos = new Vector3(d.m03, d.m13, d.m23);
            colScale = ColumnNorms(d);
            rot = PolarRotation(d);
        }

        /// <summary>Shortest-arc slerp: t = 0 -&gt; a, t = 1 -&gt; b (unit quaternions).</summary>
        internal static Quaternion QuatSlerp(Quaternion a, Quaternion b, float t)
        {
            if (t <= 0f) return a;
            if (t >= 1f) return b;
            float bx = b.x, by = b.y, bz = b.z, bw = b.w;
            double d = (double)a.x * bx + (double)a.y * by + (double)a.z * bz + (double)a.w * bw;
            if (d < 0.0)
            {
                bx = -bx; by = -by; bz = -bz; bw = -bw;
                d = -d;
            }
            if (d > 1.0) d = 1.0;
            if (d > 0.9995)
            {
                float lx = a.x * (1f - t) + bx * t;
                float ly = a.y * (1f - t) + by * t;
                float lz = a.z * (1f - t) + bz * t;
                float lw = a.w * (1f - t) + bw * t;
                return QuatNorm(lx, ly, lz, lw);
            }
            double th = Math.Acos(d);
            double s = Math.Sin(th);
            double c0 = Math.Sin((1.0 - (double)t) * th) / s;
            double c1 = Math.Sin((double)t * th) / s;
            return QuatNorm((float)(c0 * a.x + c1 * bx), (float)(c0 * a.y + c1 * by),
                (float)(c0 * a.z + c1 * bz), (float)(c0 * a.w + c1 * bw));
        }

        /// <summary>`bridge_trs`: the ramped TRS of a bridge matrix -- identity at
        /// a = 0, exact at a = 1.</summary>
        internal static void BridgeTrs(Vector3 pos, Quaternion rot, Vector3 col, float a,
            out Vector3 outPos, out Quaternion outRot, out Vector3 outScale)
        {
            if (a <= 1e-9f)
            {
                outPos = Vector3.zero;
                outRot = Quaternion.identity;
                outScale = Vector3.one;
                return;
            }
            outPos = pos * a;
            outRot = QuatSlerp(Quaternion.identity, rot, a);
            outScale = Vector3.one + (col - Vector3.one) * a;
        }

        // ------------------------------------------------------------------
        // quaternions / matrices (managed, identical to the verifier)
        // ------------------------------------------------------------------

        /// <summary>Managed quaternion normalisation.</summary>
        internal static Quaternion QuatNorm(float x, float y, float z, float w)
        {
            double n = Math.Sqrt((double)x * x + (double)y * y + (double)z * z + (double)w * w);
            if (n <= 1e-12) return Quaternion.identity;
            float inv = (float)(1.0 / n);
            return new Quaternion(x * inv, y * inv, z * inv, w * inv);
        }

        /// <summary>Managed Quaternion.Inverse (Unity's is an engine ECall).</summary>
        internal static Quaternion QuatInv(Quaternion q)
        {
            float n = q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w;
            if (n < 1e-12f) return Quaternion.identity;
            float inv = 1f / n;
            return new Quaternion(-q.x * inv, -q.y * inv, -q.z * inv, q.w * inv);
        }

        /// <summary>`abmx_real_sim.q_mul` -- Hamilton product, same component order.</summary>
        internal static Quaternion QuatMul(Quaternion a, Quaternion b)
        {
            return new Quaternion(
                a.w * b.x + a.x * b.w + a.y * b.z - a.z * b.y,
                a.w * b.y - a.x * b.z + a.y * b.w + a.z * b.x,
                a.w * b.z + a.x * b.y - a.y * b.x + a.z * b.w,
                a.w * b.w - a.x * b.x - a.y * b.y - a.z * b.z);
        }

        /// <summary>Managed Quaternion.AngleAxis.</summary>
        internal static Quaternion AxisAngle(float deg, Vector3 axis)
        {
            float n = Mathf.Sqrt(axis.x * axis.x + axis.y * axis.y + axis.z * axis.z);
            if (n < 1e-12f) return Quaternion.identity;
            float half = deg * 0.0174532924f * 0.5f;
            float sn = (float)Math.Sin(half);
            float cs = (float)Math.Cos(half);
            float inv = sn / n;
            return new Quaternion(axis.x * inv, axis.y * inv, axis.z * inv, cs);
        }

        /// <summary>Managed Quaternion.Euler (Unity's ZXY intrinsic order): q = qY qX qZ.</summary>
        internal static Quaternion Euler(float x, float y, float z)
        {
            Quaternion qx = AxisAngle(x, new Vector3(1f, 0f, 0f));
            Quaternion qy = AxisAngle(y, new Vector3(0f, 1f, 0f));
            Quaternion qz = AxisAngle(z, new Vector3(0f, 0f, 1f));
            return qy * qx * qz;
        }

        /// <summary>Managed Matrix4x4.TRS = T * R * S (Unity's is an engine ECall).</summary>
        internal static Matrix4x4 Trs(Vector3 pos, Quaternion q, Vector3 s)
        {
            float x = q.x, y = q.y, z = q.z, w = q.w;
            float x2 = x + x, y2 = y + y, z2 = z + z;
            float xx = x * x2, xy = x * y2, xz = x * z2;
            float yy = y * y2, yz = y * z2, zz = z * z2;
            float wx = w * x2, wy = w * y2, wz = w * z2;
            Matrix4x4 m = Matrix4x4.identity;
            m.m00 = (1f - (yy + zz)) * s.x;
            m.m10 = (xy + wz) * s.x;
            m.m20 = (xz - wy) * s.x;
            m.m01 = (xy - wz) * s.y;
            m.m11 = (1f - (xx + zz)) * s.y;
            m.m21 = (yz + wx) * s.y;
            m.m02 = (xz + wy) * s.z;
            m.m12 = (yz - wx) * s.z;
            m.m22 = (1f - (xx + yy)) * s.z;
            m.m03 = pos.x; m.m13 = pos.y; m.m23 = pos.z;
            m.m30 = 0f; m.m31 = 0f; m.m32 = 0f; m.m33 = 1f;
            return m;
        }

        /// <summary>
        /// Managed affine 4x4 inverse.  Unity 5.6's Matrix4x4.inverse is an engine
        /// internal call, so the offline verifier cannot use it -- and keeping one
        /// implementation means the plugin and the verifier invert matrices with the
        /// very same arithmetic.
        /// </summary>
        internal static Matrix4x4 Inverse(Matrix4x4 m)
        {
            double a = m.m00, b = m.m01, c = m.m02;
            double d = m.m10, e = m.m11, f = m.m12;
            double g = m.m20, h = m.m21, i = m.m22;
            double det = a * (e * i - f * h) - b * (d * i - f * g) + c * (d * h - e * g);
            Matrix4x4 r = Matrix4x4.identity;
            if (Math.Abs(det) < 1e-18) return r;
            double inv = 1.0 / det;
            double i00 = (e * i - f * h) * inv;
            double i01 = (c * h - b * i) * inv;
            double i02 = (b * f - c * e) * inv;
            double i10 = (f * g - d * i) * inv;
            double i11 = (a * i - c * g) * inv;
            double i12 = (c * d - a * f) * inv;
            double i20 = (d * h - e * g) * inv;
            double i21 = (b * g - a * h) * inv;
            double i22 = (a * e - b * d) * inv;
            double tx = m.m03, ty = m.m13, tz = m.m23;
            r.m00 = (float)i00; r.m01 = (float)i01; r.m02 = (float)i02;
            r.m10 = (float)i10; r.m11 = (float)i11; r.m12 = (float)i12;
            r.m20 = (float)i20; r.m21 = (float)i21; r.m22 = (float)i22;
            r.m03 = (float)(-(i00 * tx + i01 * ty + i02 * tz));
            r.m13 = (float)(-(i10 * tx + i11 * ty + i12 * tz));
            r.m23 = (float)(-(i20 * tx + i21 * ty + i22 * tz));
            r.m30 = 0f; r.m31 = 0f; r.m32 = 0f; r.m33 = 1f;
            return r;
        }

        /// <summary>
        /// Rotation of a (possibly scaled) 4x4 -- Unity 5.6's Matrix4x4 has no
        /// `.rotation`, and the columns must be orthonormalised first because ABMX cards
        /// carry non-uniform bone scale.
        /// </summary>
        internal static Quaternion MatrixRotation(Matrix4x4 m)
        {
            Vector3 c0 = new Vector3(m.m00, m.m10, m.m20);
            Vector3 c1 = new Vector3(m.m01, m.m11, m.m21);
            Vector3 c2 = new Vector3(m.m02, m.m12, m.m22);
            if (c0.sqrMagnitude < 1e-12f) c0 = Vector3.right;
            if (c1.sqrMagnitude < 1e-12f) c1 = Vector3.up;
            if (c2.sqrMagnitude < 1e-12f) c2 = Vector3.forward;
            c0.Normalize();
            c1.Normalize();
            c2.Normalize();
            c0 = c0 - Vector3.Dot(c0, c1) * c1;
            if (c0.sqrMagnitude < 1e-12f) c0 = Vector3.right;
            c0.Normalize();
            c2 = Vector3.Cross(c0, c1);
            if (c2.sqrMagnitude < 1e-12f) c2 = Vector3.forward;
            c2.Normalize();
            c1 = Vector3.Cross(c2, c0);
            c1.Normalize();

            float m00 = c0.x, m01 = c1.x, m02 = c2.x;
            float m10 = c0.y, m11 = c1.y, m12 = c2.y;
            float m20 = c0.z, m21 = c1.z, m22 = c2.z;

            float tr = m00 + m11 + m22;
            float qx, qy, qz, qw;
            if (tr > 0f)
            {
                float S = Mathf.Sqrt(tr + 1f) * 2f;
                qw = 0.25f * S;
                qx = (m21 - m12) / S;
                qy = (m02 - m20) / S;
                qz = (m10 - m01) / S;
            }
            else if (m00 > m11 && m00 > m22)
            {
                float S = Mathf.Sqrt(1f + m00 - m11 - m22) * 2f;
                qw = (m21 - m12) / S;
                qx = 0.25f * S;
                qy = (m01 + m10) / S;
                qz = (m02 + m20) / S;
            }
            else if (m11 > m22)
            {
                float S = Mathf.Sqrt(1f + m11 - m00 - m22) * 2f;
                qw = (m02 - m20) / S;
                qx = (m01 + m10) / S;
                qy = 0.25f * S;
                qz = (m12 + m21) / S;
            }
            else
            {
                float S = Mathf.Sqrt(1f + m22 - m00 - m11) * 2f;
                qw = (m10 - m01) / S;
                qx = (m02 + m20) / S;
                qy = (m12 + m21) / S;
                qz = 0.25f * S;
            }
            Quaternion q = new Quaternion(qx, qy, qz, qw);
            float n = Mathf.Sqrt(qx * qx + qy * qy + qz * qz + qw * qw);
            if (n > 1e-8f)
            {
                q.x = qx / n;
                q.y = qy / n;
                q.z = qz / n;
                q.w = qw / n;
            }
            if (q.w < 0f)
            {
                q.x = -q.x;
                q.y = -q.y;
                q.z = -q.z;
                q.w = -q.w;
            }
            return q;
        }

        /// <summary>
        /// Closest rotation to a (possibly sheared) affine matrix: Newton polar
        /// decomposition, A -&gt; (A + inv(A)^T) / 2, quadratic convergence, then the same
        /// quaternion extraction as MatrixRotation.
        ///
        /// MatrixRotation's column Gram-Schmidt is exact for a pure R*S but NOT for a
        /// sheared matrix -- and bindpose chains do carry shear once ABMX gives a parent
        /// a non-uniform scale while the child is rotated.
        /// </summary>
        internal static Quaternion PolarRotation(Matrix4x4 m)
        {
            double a00 = m.m00, a01 = m.m01, a02 = m.m02;
            double a10 = m.m10, a11 = m.m11, a12 = m.m12;
            double a20 = m.m20, a21 = m.m21, a22 = m.m22;
            for (int it = 0; it < 10; it++)
            {
                double det = a00 * (a11 * a22 - a12 * a21)
                           - a01 * (a10 * a22 - a12 * a20)
                           + a02 * (a10 * a21 - a11 * a20);
                if (Math.Abs(det) < 1e-18) break;
                double inv = 1.0 / det;
                // n = inv(A) transposed
                double n00 = (a11 * a22 - a12 * a21) * inv;
                double n01 = (a12 * a20 - a10 * a22) * inv;
                double n02 = (a10 * a21 - a11 * a20) * inv;
                double n10 = (a02 * a21 - a01 * a22) * inv;
                double n11 = (a00 * a22 - a02 * a20) * inv;
                double n12 = (a01 * a20 - a00 * a21) * inv;
                double n20 = (a01 * a12 - a02 * a11) * inv;
                double n21 = (a02 * a10 - a00 * a12) * inv;
                double n22 = (a00 * a11 - a01 * a10) * inv;
                double d00 = 0.5 * (a00 + n00), d01 = 0.5 * (a01 + n01), d02 = 0.5 * (a02 + n02);
                double d10 = 0.5 * (a10 + n10), d11 = 0.5 * (a11 + n11), d12 = 0.5 * (a12 + n12);
                double d20 = 0.5 * (a20 + n20), d21 = 0.5 * (a21 + n21), d22 = 0.5 * (a22 + n22);
                double delta = Math.Abs(d00 - a00) + Math.Abs(d01 - a01) + Math.Abs(d02 - a02)
                             + Math.Abs(d10 - a10) + Math.Abs(d11 - a11) + Math.Abs(d12 - a12)
                             + Math.Abs(d20 - a20) + Math.Abs(d21 - a21) + Math.Abs(d22 - a22);
                a00 = d00; a01 = d01; a02 = d02;
                a10 = d10; a11 = d11; a12 = d12;
                a20 = d20; a21 = d21; a22 = d22;
                if (delta < 1e-12) break;
            }
            Matrix4x4 ortho = Matrix4x4.identity;
            ortho.m00 = (float)a00; ortho.m10 = (float)a10; ortho.m20 = (float)a20;
            ortho.m01 = (float)a01; ortho.m11 = (float)a11; ortho.m21 = (float)a21;
            ortho.m02 = (float)a02; ortho.m12 = (float)a12; ortho.m22 = (float)a22;
            ortho.m03 = 0f; ortho.m13 = 0f; ortho.m23 = 0f;
            // the matrix is already orthonormal, so MatrixRotation's Gram-Schmidt is a no-op
            return MatrixRotation(ortho);
        }

        /// <summary>World axis scale of a bone: column norms of its local-to-world
        /// matrix.  Unlike Transform.lossyScale this stays exact under any 3-D world
        /// rotation combined with non-uniform parent scale -- which is why HcRig reads
        /// the ABMX girth this way (the value never depends on the pose).</summary>
        internal static Vector3 MatrixAxisScale(Matrix4x4 m)
        {
            return ColumnNorms(m);
        }

        /// <summary>
        /// The knee-bend axis in a bone's local frame, taken from the *pose itself*
        /// (cross product of the thigh axis and the calf direction) so that a 3-D
        /// composite pose needs no per-side hand-tuned axis at all.
        /// </summary>
        internal static bool BendAxisLocal(Vector3 hipPos, Vector3 kneePos, Vector3 anklePos,
            Quaternion spaceRot, out Vector3 axisLocal)
        {
            axisLocal = Vector3.zero;
            Vector3 uThigh = hipPos - kneePos;
            Vector3 calf = anklePos - kneePos;
            if (uThigh.sqrMagnitude < 1e-10f || calf.sqrMagnitude < 1e-10f) return false;
            uThigh.Normalize();
            calf.Normalize();
            Vector3 straight = -uThigh;
            Vector3 axisWorld = Vector3.Cross(straight, calf);
            if (axisWorld.sqrMagnitude < 1e-8f) return false;
            axisWorld.Normalize();
            axisLocal = QuatInv(spaceRot) * axisWorld;
            if (axisLocal.sqrMagnitude < 1e-8f) return false;
            axisLocal.Normalize();
            return true;
        }

        /// <summary>
        /// `rot_of(axis, deg)` of `hc_v10_clean.drive`: identity when the axis is not
        /// usable or the angle is below 1e-6, otherwise a rotation about that local axis.
        /// </summary>
        internal static Quaternion RotOf(bool hasAxis, Vector3 axisLocal, float deg)
        {
            if (!hasAxis) return Quaternion.identity;
            if (Mathf.Abs(deg) < 1e-6f) return Quaternion.identity;
            if (axisLocal.sqrMagnitude < 1e-12f) return Quaternion.identity;
            return AxisAngle(deg, axisLocal);
        }

        // ------------------------------------------------------------------
        // Phase 3: Hip / Glutes (`cf_d_siri_L/R`) & Waist / Spine
        // (`cf_s_waist01`, `cf_s_spine01`, `cf_s_spine02`) Pure-Bone Math
        // ------------------------------------------------------------------

        internal struct HcHipSiriDeltas
        {
            public float FlexDeg;
            public float ExtDeg;
            public float AbdDeg;
            public float LiftDeg;
            public float RawAbdDeg, RawFlexDeg;
            public float PosteriorLoad;
            public Vector3 PosOffset;
            public Quaternion RotDelta;
            public Vector3 ScaleMult;
            public Vector3 Thigh1PosOffset;
            public Vector3 Thigh1ScaleMult;
            public Vector3 LegSPosOffset;
            public Quaternion LegSRotDelta;
            public Vector3 LegSScaleMult;
        }

        internal struct HcWaistSpineDeltas
        {
            public float BendDeg;
            public float TwistDeg;
            public Vector3 WaistPos;
            public Quaternion WaistRot;
            public Vector3 WaistScale;
            public Vector3 Spine1Pos;
            public Quaternion Spine1Rot;
            public Vector3 Spine1Scale;
            public Vector3 Spine2Pos;
            public Quaternion Spine2Rot;
            public Vector3 Spine2Scale;
        }

        private static float SoftClampHipWaist(float x, float start, float cap)
        {
            float ax = x >= 0f ? x : -x;
            if (ax <= start) return x;
            float span = cap - start;
            if (span <= 1e-6f) return x >= 0f ? start : -start;
            float y = start + span * (float)Math.Tanh((ax - start) / span);
            return x >= 0f ? y : -y;
        }

        internal static void SwingTwistYDecomp(Quaternion q, out float twDeg, out Quaternion qSwing)
        {
            float ny = Mathf.Sqrt(q.y * q.y + q.w * q.w);
            if (ny < 1e-12f)
            {
                twDeg = 0f;
                qSwing = q;
                return;
            }
            float ty = q.y / ny;
            float tw = q.w / ny;
            if (tw < 0f) { ty = -ty; tw = -tw; }
            twDeg = 2f * Mathf.Atan2(ty, tw) * Mathf.Rad2Deg;
            Quaternion qTwInv = new Quaternion(0f, -ty, 0f, tw);
            qSwing = QuatMul(q, qTwInv);
            if (qSwing.w < 0f)
                qSwing = new Quaternion(-qSwing.x, -qSwing.y, -qSwing.z, -qSwing.w);
        }

        internal static void SwingXZAnglesDeg(Quaternion qSwing, out float rxDeg, out float rzDeg)
        {
            Quaternion q = QuatNorm(qSwing.x, qSwing.y, qSwing.z, qSwing.w);
            if (q.w < 0f) q = new Quaternion(-q.x, -q.y, -q.z, -q.w);
            float s = Mathf.Sqrt(Mathf.Max(0f, q.x * q.x + q.y * q.y + q.z * q.z));
            if (s < 1e-9f)
            {
                rxDeg = 0f;
                rzDeg = 0f;
                return;
            }
            float ang = 2f * Mathf.Atan2(s, q.w) * Mathf.Rad2Deg;
            rxDeg = ang * (q.x / s);
            rzDeg = ang * (q.z / s);
        }

        /// <summary>
        /// Singularity-free anatomical hip angle decomposition directly from the thigh axis
        /// `d = qThighRel * (0, -1, 0)` in pelvis space. Unlike SwingXZ (which collapses rx
        /// into rz when lift > 90 deg with abduction, e.g. reporting flex=44/abd=140 at 146 deg
        /// high-knee lift), this returns true flexion, extension, abduction, and adduction
        /// across 0..170 deg with 0 deg bit-exact identity.
        /// </summary>
        internal static void DecomposeHipAnglesGeom(
            Quaternion qThighRel, bool isLeft,
            out float rawFlex, out float rawExt, out float rawAbd, out float rawAdd, out float liftDeg)
        {
            Quaternion q = QuatNorm(qThighRel.x, qThighRel.y, qThighRel.z, qThighRel.w);
            // Column 1 of R(q) is q * (0, 1, 0); thigh axis is -col1 = q * (0, -1, 0).
            float dx = -2f * (q.x * q.y - q.w * q.z);
            float dy = -(1f - 2f * (q.x * q.x + q.z * q.z));
            float dz = -2f * (q.y * q.z + q.w * q.x);

            float cosLift = -dy;
            if (cosLift > 1f) cosLift = 1f;
            else if (cosLift < -1f) cosLift = -1f;
            liftDeg = Mathf.Acos(cosLift) * Mathf.Rad2Deg;

            if (liftDeg < 1e-3f)
            {
                rawFlex = 0f; rawExt = 0f; rawAbd = 0f; rawAdd = 0f;
                return;
            }

            float side = isLeft ? -1f : 1f;
            float sx = side * dx;
            if (sx > 1f) sx = 1f;
            else if (sx < -1f) sx = -1f;
            rawAbd = sx > 0f ? Mathf.Asin(sx) * Mathf.Rad2Deg : 0f;
            rawAdd = sx < 0f ? Mathf.Asin(-sx) * Mathf.Rad2Deg : 0f;

            float latAtten = Mathf.Sqrt(Mathf.Max(0f, 1f - 0.65f * sx * sx));
            float wAbove = Smooth01((dy + 0.18f) / 0.36f);

            // Above-horizontal branch: smoothly relaxes lateral attenuation only at high lift (dy > 0.10)
            float sagLen = Mathf.Sqrt(dy * dy + dz * dz);
            float dyPos = dy > 0f ? dy : 0f;
            // Near a lateral split the sagittal projection vanishes.
            // Normalizing it (or assuming full forward flexion at zero)
            // causes a one-frame pitch spike. Match length and slope at
            // the boundary and smoothly lose direction at the pole.
            const float sagLimit = 0.12f;
            float sagDen = sagLen < sagLimit
                ? 0.5f * (sagLimit + sagLen * sagLen / sagLimit) : sagLen;
            float fwdMix = Clamp01((dz + 0.55f * dyPos) / sagDen);
            float hiBlend = Smooth01((dy - 0.10f) / 0.45f);
            float effAtten = latAtten + (1f - latAtten) * hiBlend;
            float flexAbove = liftDeg * (0.80f + 0.20f * fwdMix) * effAtten;

            // Below-horizontal branch: smooth across dy = 0 (zero cliff when abducted leg crosses horizontal!)
            float dyDenom = -dy > 0.05f ? -dy : 0.05f;
            float flexBelow = 0f;
            float extBelow = 0f;
            if (dz > 0f)
            {
                float adjFlex = Mathf.Atan2(dz, dyDenom) * Mathf.Rad2Deg * latAtten;
                flexBelow = adjFlex < liftDeg ? adjFlex : liftDeg;
            }
            else if (dz < 0f)
            {
                float adjExt = Mathf.Atan2(-dz, dyDenom) * Mathf.Rad2Deg * Smooth01(-dy / 0.35f) * latAtten;
                extBelow = adjExt < liftDeg ? adjExt : liftDeg;
            }

            rawFlex = flexBelow + wAbove * (flexAbove - flexBelow);
            rawExt = extBelow * (1f - wAbove);
        }

        /// <summary>
        /// Pure-bone glute/hip follower for `cf_d_siri_L/R` (upstream of DynamicBone
        /// `cf_j_siri_L/R`, zero mesh weight edits, 0 deg bit-exact identity).
        /// </summary>
        internal static HcHipSiriDeltas ComputeHipSiriDeltas(Quaternion qThighRel, bool isLeft)
        {
            HcHipSiriDeltas h = new HcHipSiriDeltas();
            h.RotDelta = Quaternion.identity;
            h.ScaleMult = Vector3.one;
            h.Thigh1ScaleMult = Vector3.one;
            h.LegSRotDelta = Quaternion.identity;
            h.LegSScaleMult = Vector3.one;

            float rawFlex, rawExt, rawAbd, rawAdd, liftDeg;
            DecomposeHipAnglesGeom(qThighRel, isLeft, out rawFlex, out rawExt, out rawAbd, out rawAdd, out liftDeg);

            float side = isLeft ? -1f : 1f;
            float flex = SoftClampHipWaist(rawFlex, 85f, 130f);
            float ext = SoftClampHipWaist(rawExt, 35f, 60f);
            float abd = SoftClampHipWaist(rawAbd, 40f, 65f);
            float add = SoftClampHipWaist(rawAdd, 25f, 45f);

            if (flex < 1e-3f && ext < 1e-3f && abd < 1e-3f && add < 1e-3f)
                return h;

            float uFl = flex / 90f;
            float uEx = ext / 40f;
            float uAb = abd / 50f;
            // Smoothly bound combined flex+abduction magnitude for glute position/scale
            // so extreme compound lifts do not over-inflate the glute.
            float combNorm = Mathf.Sqrt(uFl * uFl + uAb * uAb);
            float combScale = combNorm > 1.15f ? (1.15f / combNorm) : 1f;
            float uAbC = uAb * combScale;
            float abdDamp = 1f / (1f + 0.45f * uAb * uAb);

            float uLin = flex / 165f;
            if (uLin > 1f) uLin = 1f;
            float uMon = (0.70f * uLin + 0.30f * uLin * uLin) * abdDamp;
            // The posterior pole follows the thigh less than the fold.
            // Use the thigh direction only: rolling a held leg must not pump
            // the glute. Combine support in a bounded envelope, rather than
            // adding a full lateral correction to a full forward correction.
            float lateral = Smooth01((rawAbd - 14f) / 68f);
            float forward = Smooth01((rawFlex - 48f) / 42f);
            float deep = Smooth01((rawFlex - 90f) / 45f);
            float support = lateral + (1f - lateral) * forward;
            // At a wide split the fold opens laterally. Turn the anchor
            // with the thigh rather than pulling the whole medial patch back.
            float split = Smooth01((rawAbd - 48f) / 40f);
            float posterior = (0.014f - 0.001f * split) * lateral + (1f - lateral) * forward
                * (0.007f + 0.004f * Smooth01(rawAbd / 32f) - 0.003f * deep);

            Quaternion qN = QuatNorm(qThighRel.x, qThighRel.y, qThighRel.z, qThighRel.w);
            float dx = -2f * (qN.x * qN.y - qN.w * qN.z);
            float dy = -(1f - 2f * (qN.x * qN.x + qN.z * qN.z));
            float dz = -2f * (qN.y * qN.z + qN.w * qN.x);

            float anchor, load, follow;
            PosteriorSupport(dx, dy, dz, deep, out anchor, out load, out follow);
            h.PosteriorLoad = load;
            // As the posterior contact rolls, its vertical projection shortens.
            // Restore the lost height for an effective 65 mm support radius.
            float drop = follow > 0f ? 0.065f * (1f - Mathf.Cos(follow * Mathf.Deg2Rad)) : 0f;
            float sRx = -62f * uMon * (1f - 0.12f * (deep + anchor)) + 0.18f * ext - 2f * split - follow;
            float sRz = side * (0.10f * abd - 0.06f * add + 3.5f * split);
            float sRy = side * (-0.02f * flex * combScale + 0.02f * abd * combScale - 4.5f * split);
            Quaternion qSiri = QuatMul(
                AxisAngle(sRy, Vector3.up),
                QuatMul(AxisAngle(sRz, Vector3.forward), AxisAngle(sRx, Vector3.right)));

            h.FlexDeg = flex;
            h.ExtDeg = ext;
            h.AbdDeg = abd;
            h.LiftDeg = liftDeg;
            h.RawAbdDeg = rawAbd;
            h.RawFlexDeg = rawFlex;
            h.RotDelta = QuatNorm(qSiri.x, qSiri.y, qSiri.z, qSiri.w);
            h.PosOffset = new Vector3(
                side * (0.003f * uMon + 0.005f * uAbC + (0.004f - 0.003f * split) * lateral),
                -0.012f * uMon + 0.004f * uEx + 0.001f * uAbC + 0.008f * support + 0.025f * anchor - 0.012f * load - 0.001f * split - drop,
                -0.006f * uMon - 0.004f * uEx - posterior - 0.003f * (deep - anchor));
            h.ScaleMult = new Vector3(
                1f + 0.10f * uMon * (1f - 0.60f * deep) + 0.03f * uAbC,
                1f + 0.12f * uMon * (1f - 0.90f * anchor) + 0.05f * load + 0.03f * uEx,
                1f + 0.18f * uMon * (1f - 0.72f * anchor) + 0.03f * uEx);
            // Match HC: cf_d_thigh01 has zero artificial bulge or extra twist;
            // extra external roll here compounded with ThighTwR1 to 42+ deg in M-leg
            // and sharpened the outer hip-thigh crease against stationary waist02.
            h.Thigh1PosOffset = Vector3.zero;
            h.Thigh1ScaleMult = Vector3.one;

            // Exact 1:1 Koikatsu ExpressionBone.enableLegL/R formula for cf_s_leg_L/R
            // (decompiled directly from Assembly-CSharp.dll), giving identical silky anterior
            // hip-to-thigh curve while softly capping yUp above ~120 deg lift to avoid extreme
            // deep-lift overshoot. Zero displacement at rest (d = (0, -1, 0) -> offset = 0, scale = 1).
            const float legDm = 3.85f; // close to vanilla 4.0 while preventing extreme >140 deg overshoot
            float vx = -legDm * dx;
            float dy8 = legDm * (dy + 1f);
            float vz = -legDm * dz;
            float yUpRaw = dy > 0f ? (legDm * dy) : 0f;
            // Smoothly cap yUp only above ~110 deg (yUpRaw > 1.20 -> soft cap 2.20) so 90..125 deg
            // forward lifts keep vanilla's smooth unfolded anterior-lateral hip bridge (no diagonal
            // outline crease) while still preventing extreme 148 deg vertical overshoot.
            float yUp = SoftClampHipWaist(yUpRaw, 1.20f, 2.20f);
            float absVz = vz < 0f ? -vz : vz;

            // Position offsets relative to rest BaseLegSPos (L=(-0.1,0.1,0), R=(+0.1,0.1,0))
            float legOffX = isLeft
                ? -(0.2f * vx + 0.06f * (1.1f * absVz - dy8)) * 0.1f
                : -(0.2f * vx - 0.06f * (1.1f * absVz - dy8)) * 0.1f;
            float legOffY = (0.4f * dy8 + (isLeft ? 0.2f : -0.2f) * vx + 0.6f * yUp) * 0.1f;
            float legOffZ = (-0.2f * vz + (isLeft ? 0.05f : -0.05f) * vx - 0.4f * yUp) * 0.1f;

            // Exact ConvertRotation.RotationOrder.zyx (enum 5 -> Rx * Ry * Rz)
            float legRx = 6f * vz + (isLeft ? -2f : 2f) * vx - 5f * yUp;
            float legRy = -12f * vx + (isLeft ? -3f : 3f) * vz;
            float legRz = -vx;

            float legSx = 1f + 0.2f * absVz;
            float legSy = 1f + 0.4f * yUp;
            float legSz = 1f + 0.3f * absVz + 0.3f * yUp;

            Quaternion qLeg = QuatMul(
                AxisAngle(legRx, Vector3.right),
                QuatMul(AxisAngle(legRy, Vector3.up), AxisAngle(legRz, Vector3.forward)));

            h.LegSRotDelta = QuatNorm(qLeg.x, qLeg.y, qLeg.z, qLeg.w);
            h.LegSScaleMult = new Vector3(legSx, legSy, legSz);
            h.LegSPosOffset = new Vector3(legOffX, legOffY, legOffZ);
            return h;
        }

        /// <summary>
        /// Pure-bone leaf skin volume-preservation & twist/bend distribution on
        /// `cf_s_waist01`, `cf_s_spine01`, and `cf_s_spine02` (zero effect on upper-body
        /// / shoulder / arm / head IK targets, 0 deg bit-exact identity).
        /// </summary>
        internal static HcWaistSpineDeltas ComputeWaistSpineDeltas(
            Quaternion qSp1Rel, Quaternion qSp2Rel, Quaternion qSp3Rel)
        {
            HcWaistSpineDeltas d = new HcWaistSpineDeltas();
            d.WaistRot = Quaternion.identity; d.WaistScale = Vector3.one;
            d.Spine1Rot = Quaternion.identity; d.Spine1Scale = Vector3.one;
            d.Spine2Rot = Quaternion.identity; d.Spine2Scale = Vector3.one;

            float tw1, rx1, rz1, tw2, rx2, rz2, tw3, rx3, rz3;
            Quaternion sw1, sw2, sw3;
            SwingTwistYDecomp(qSp1Rel, out tw1, out sw1); SwingXZAnglesDeg(sw1, out rx1, out rz1);
            SwingTwistYDecomp(qSp2Rel, out tw2, out sw2); SwingXZAnglesDeg(sw2, out rx2, out rz2);
            SwingTwistYDecomp(qSp3Rel, out tw3, out sw3); SwingXZAnglesDeg(sw3, out rx3, out rz3);

            tw1 = SoftClampHipWaist(tw1, 55f, 85f);
            tw2 = SoftClampHipWaist(tw2, 55f, 85f);
            tw3 = SoftClampHipWaist(tw3, 55f, 85f);
            rx1 = SoftClampHipWaist(rx1, 45f, 75f);
            rx2 = SoftClampHipWaist(rx2, 45f, 75f);
            rx3 = SoftClampHipWaist(rx3, 45f, 75f);
            rz1 = SoftClampHipWaist(rz1, 40f, 65f);
            rz2 = SoftClampHipWaist(rz2, 40f, 65f);
            rz3 = SoftClampHipWaist(rz3, 40f, 65f);

            float totMag = Mathf.Abs(tw1) + Mathf.Abs(tw2) + Mathf.Abs(tw3)
                + Mathf.Abs(rx1) + Mathf.Abs(rx2) + Mathf.Abs(rx3)
                + Mathf.Abs(rz1) + Mathf.Abs(rz2) + Mathf.Abs(rz3);
            if (totMag < 1e-3f)
                return d;

            d.BendDeg = Mathf.Sqrt((rx1 + rx2 + rx3) * (rx1 + rx2 + rx3) + (rz1 + rz2 + rz3) * (rz1 + rz2 + rz3));
            d.TwistDeg = tw1 + tw2 + tw3;

            // 1) cf_s_waist01 (lower waist bridge)
            Quaternion wq = QuatMul(
                AxisAngle(0.35f * tw1, Vector3.up),
                QuatMul(AxisAngle(0.25f * rz1, Vector3.forward), AxisAngle(0.25f * rx1, Vector3.right)));
            float wCos = Mathf.Cos(0.45f * Mathf.Abs(tw1) * Mathf.Deg2Rad);
            float wRad = 1f / (wCos > 0.84f ? wCos : 0.84f);
            float wBend = Mathf.Sqrt(rx1 * rx1 + rz1 * rz1) / 45f;
            d.WaistRot = QuatNorm(wq.x, wq.y, wq.z, wq.w);
            d.WaistScale = new Vector3(wRad * (1f + 0.05f * wBend), 1f, wRad * (1f + 0.06f * wBend));
            d.WaistPos = new Vector3(-0.004f * (rz1 / 45f), 0f, 0.005f * (rx1 / 45f));

            // 2) cf_s_spine01 (mid-waist leaf)
            Quaternion s1q = QuatMul(
                AxisAngle(0.22f * (tw2 - tw1), Vector3.up),
                QuatMul(AxisAngle(0.18f * (rz2 - rz1), Vector3.forward), AxisAngle(0.18f * (rx2 - rx1), Vector3.right)));
            float twEff1 = 0.5f * (Mathf.Abs(tw1) + Mathf.Abs(tw2));
            float s1Cos = Mathf.Cos(0.50f * twEff1 * Mathf.Deg2Rad);
            float s1Rad = 1f / (s1Cos > 0.80f ? s1Cos : 0.80f);
            float b1Fwd = (rx1 + rx2 > 0f ? rx1 + rx2 : 0f) / 70f;
            float b1Bck = (rx1 + rx2 < 0f ? -(rx1 + rx2) : 0f) / 60f;
            float b1Sid = Mathf.Abs(rz1 + rz2) / 60f;
            d.Spine1Rot = QuatNorm(s1q.x, s1q.y, s1q.z, s1q.w);
            d.Spine1Scale = new Vector3(
                s1Rad * (1f + 0.06f * b1Sid + 0.04f * (b1Fwd + b1Bck)),
                1f,
                s1Rad * (1f + 0.12f * b1Fwd + 0.10f * b1Bck + 0.04f * b1Sid));
            d.Spine1Pos = new Vector3(-0.008f * ((rz1 + rz2) / 60f), 0f, 0.010f * b1Fwd - 0.008f * b1Bck);

            // 3) cf_s_spine02 (upper-waist / lower-rib leaf)
            Quaternion s2q = QuatMul(
                AxisAngle(0.18f * (tw3 - tw2), Vector3.up),
                QuatMul(AxisAngle(0.14f * (rz3 - rz2), Vector3.forward), AxisAngle(0.14f * (rx3 - rx2), Vector3.right)));
            float twEff2 = 0.5f * (Mathf.Abs(tw2) + Mathf.Abs(tw3));
            float s2Cos = Mathf.Cos(0.45f * twEff2 * Mathf.Deg2Rad);
            float s2Rad = 1f / (s2Cos > 0.82f ? s2Cos : 0.82f);
            float b2Fwd = (rx2 + rx3 > 0f ? rx2 + rx3 : 0f) / 70f;
            float b2Bck = (rx2 + rx3 < 0f ? -(rx2 + rx3) : 0f) / 60f;
            float b2Sid = Mathf.Abs(rz2 + rz3) / 60f;
            d.Spine2Rot = QuatNorm(s2q.x, s2q.y, s2q.z, s2q.w);
            d.Spine2Scale = new Vector3(
                s2Rad * (1f + 0.05f * b2Sid + 0.03f * (b2Fwd + b2Bck)),
                1f,
                s2Rad * (1f + 0.09f * b2Fwd + 0.08f * b2Bck + 0.03f * b2Sid));
            d.Spine2Pos = new Vector3(-0.006f * ((rz2 + rz3) / 60f), 0f, 0.007f * b2Fwd - 0.006f * b2Bck);

            return d;
        }

        // Clothing needs only the effective angle. Left/right flips the
        // lateral component, but flex attenuation depends on its square.
        internal static float HipLiftAngle(Quaternion relative)
        {
            float flex, extension, abduction, adduction, lift;
            DecomposeHipAnglesGeom(relative, false, out flex, out extension, out abduction, out adduction, out lift);
            return lift > flex ? lift : flex;
        }

        // Continuous fit to a fixed pelvis-space posterior sector. The
        // coefficients are calibrated offline; no live surface sampling.
        private static void PosteriorSupport(float dx, float dy, float dz, float deep,
            out float anchor, out float load, out float follow)
        {
            // Control the pelvic anchor and the residual surface from one swing.
            // At the reference pose (104 deg lift, 20 deg abduction) the
            // sagittal thigh is 15.1 deg above horizontal. Roll does not enter.
            // Fade with lateral reach only as the sagittal plane loses leverage.
            float frontPlane = Smooth01(2f * (1f - Mathf.Abs(dx)));
            // Signed sagittal pitch distinguishes continued lift from lowering.
            float pitch = dy > 0f ? Mathf.Atan2(dy, dz) * Mathf.Rad2Deg : 0f;
            const float referencePitch = 15.1f;
            float span = Clamp01((pitch - referencePitch) / (90f - referencePitch));
            // Ease the endpoints over the first and last 5% of travel.
            float edge = Mathf.Min(span, 1f - span);
            if (edge < 0.05f)
            {
                float t = edge * 20f;
                float eased = edge * t * (2f - t);
                span = span < 0.5f ? eased : 1f - eased;
            }
            // Beyond vertical the surface is already at its calibrated limit.
            // Keep its load, carry further swing on the glute, then release
            // towards rear horizontal where the extension solver takes over.
            follow = 0f;
            if (pitch > 90f)
            {
                float travel = pitch - 90f;
                frontPlane *= Smooth01((90f - travel) / 60f);
                float t = Clamp01(travel / 4f);
                follow = frontPlane * SoftClampHipWaist(travel, 30f, 40f) * t * (2f - t);
            }
            load = frontPlane * span * (0.74f + 0.26f * span);

            // The old upper limit lifted the entire glute by 25 mm while
            // tapering all its axes. Limit that travel near the reference,
            // retaining the wide-split response and the authored rest pose.
            anchor = deep + frontPlane * (SoftClampHipWaist(deep, 0.155f, 0.24f) - deep);
        }

        // Extension still uses the measured contact transfer. Forward
        // flexion is solved in the pose above, independent of garment state.
        internal static void PreserveHipContact(ref HcHipSiriDeltas h, float contactLoad, float ramp)
        {
            // Full contact transfers about 8% of the glute influence.
            // Cross-section and offset together recover ~40 units at 45 deg.
            float load = Mathf.Clamp(contactLoad / 0.080f, 0f, 1.1f);
            float loss = 1.46f * h.ExtDeg * ramp * load;
            float response = 40f + 0.4f * Mathf.Max(0f, 44f - h.ExtDeg);
            float k = Mathf.Clamp01(0.60f * loss / response);
            if (!(k > 0f)) return;
            h.PosOffset.z -= 0.0012f * k;
            h.Thigh1ScaleMult.x *= 1f + 0.012f * k;
            h.Thigh1ScaleMult.z *= 1f + 0.015f * k;
            h.Thigh1PosOffset.y -= 0.00225f * k;
            h.Thigh1PosOffset.z -= 0.00138f * k;
        }

        // Signed transfer to thigh01, measured in its canonical bind frame.
        // Ratio is local to the glute/thigh pair; neither the waist nor the
        // crotch is a source. Taper away from the rear crease and leg root.
        internal static void PosteriorTransfer(Vector3 q, bool left, float glute, float thigh,
            out float stretch, out float compression)
        {
            stretch = compression = 0f;
            float pair = glute + thigh;
            if (pair <= 0.14f || glute <= 0f || thigh <= 0f) return;
            float mask = Smooth01((-q.z - 0.016f) / 0.055f)
                * Smooth01((0.005f - q.y) / 0.067f)
                * Smooth01((q.y + 0.192f) / 0.060f)
                * Smooth01((pair - 0.14f) / 0.45f);
            if (mask <= 0f) return;
            float share = thigh / pair;
            float available = mask * pair * share * (1f - share);
            float bias = share - 0.5f;
            stretch = -1.25f * bias * available;

            // Extension compresses the inner and outer parts differently.
            // A smooth quadratic fit in lateral position, height and share
            // redistributes the fold without pinning it to a topology.
            float x = Mathf.Clamp((left ? -q.x : q.x) / 0.065f, -1f, 1f);
            float y = Mathf.Clamp((q.y + 0.090f) / 0.040f, -2f, 2f);
            float z = Mathf.Clamp((q.z + 0.060f) / 0.024f, -1f, 1f);
            float tilt = 0.25f + y * (0.26f - 0.49f * y)
                + x * (0.035f - 0.055f * x + 0.086f * y)
                + z * (0.045f - 0.15f * y - 0.13f * x - 0.035f * z);
            // Fade on the upper rear contour. Retain the natural fold
            // without applying a separate push to separate the surfaces.
            float rear = Smooth01((-q.z - 0.076f) / 0.022f);
            float upper = Smooth01((q.y + 0.075f) / 0.025f);
            available *= 1f - 0.5f * rear * upper;
            compression = available * (tilt - bias * (4.22f - 2.2f * x - 2.91f * bias + 1.16f * z));
        }
    }
}
