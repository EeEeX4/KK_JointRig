using System;
using UnityEngine;

namespace KK_KneeRig
{
    // Bind body first and gate clothing on success. The joint edit owns the
    // region and its lifetime, including release during a partial rebuild.
    internal sealed class JointPsd
    {
        private const string KneeL = "KK_KneeRig_PSD_Popliteal_v1_L";
        private const string KneeR = "KK_KneeRig_PSD_Popliteal_v1_R";
        private const string AxL = "KK_KneeRig_PSD_Axilla_v1_L";
        private const string AxR = "KK_KneeRig_PSD_Axilla_v1_R";
        private const string FitL = "KK_KneeRig_PSD_Axilla_Fit_v1_L";
        private const string FitR = "KK_KneeRig_PSD_Axilla_Fit_v1_R";
        private static readonly PoseChannel.Field FitField = ShoulderFit;
        private PoseChannel _fit;
        private static readonly PoseChannel.Field KneeField = Posterior;
        private static readonly PoseChannel.Field ShoulderField = Shoulder;
        private PoseChannel _channel;
        private bool _ready;
        internal static bool Owns(string key)
        {
            return key == KneeL || key == KneeR || key == AxL || key == AxR || key == FitL || key == FitR;
        }

        internal void Bind(HcSkin.Edit edit, Vector3[] verts, Matrix4x4 frame,
            bool left, bool knee, bool body, bool cloth, float anchor = 0f)
        {
            if (!body && (!_ready || !cloth)) return;
            if (_channel == null)
                _channel = new PoseChannel(knee ? (left ? KneeL : KneeR) : (left ? AxL : AxR));
            if (left) frame = Matrix4x4.Scale(new Vector3(-1f,1f,1f)) * frame;
            try
            {
                bool ok = _channel.Bind(edit, verts, frame, !body, knee ? KneeField : ShoulderField);
                if (body) _ready = ok;
                if (ok && !body && !knee && cloth && anchor > 0f)
                {
                    // A small shoulder-to-arm offset puts the garment peak too
                    // close to the torso. Keep the gain per binding so the
                    // same garment can be worn by another character.
                    float amount = HcMath.Smooth01((0.010f - anchor) / 0.007f);
                    if (amount > 0f)
                    {
                        if (_fit == null) _fit = new PoseChannel(left ? FitL : FitR);
                        _fit.Bind(edit, verts, frame, true, FitField, amount);
                    }
                }
            }
            catch (Exception ex)
            {
                KneeRigPlugin.Log.LogWarning("[JointPsd] skip " + edit.MeshName + " " + ex.Message);
            }
        }

        // Compact C1 window. Use mesh bind coordinates, independent of current
        // non-uniform scale and of the pose in which clothes were equipped.
        private static float Bell(float d, float span)
        {
            return 1f - HcMath.Smooth01(Mathf.Abs(d) / span);
        }

        // Taper above and below the crease. No motion of the front of the
        // knee, narrow side edges or bottom of the fold.
        private static Vector3 Posterior(Vector3 p, bool garment)
        {
            if (p.z >= -0.021f || p.z <= -0.108f || Mathf.Abs(p.x) >= 0.052f)
                return Vector3.zero;
            float mask = Bell(p.x, 0.052f) * Bell(p.z + 0.066f, 0.042f);
            float upper = Bell(p.y - 0.044f, 0.038f);
            float lower = Bell(p.y + 0.033f, 0.034f);
            float push = mask * (0.00072f * upper + 0.00043f * lower);
            return new Vector3(0f, 0f, -(garment ? 1.10f : 1f) * push);
        }

        // The shoulder frame includes the current clavicle solution. Fill the
        // hollow on the torso side; fade before the collar and the arm shaft.
        private static Vector3 Shoulder(Vector3 p, bool garment)
        {
            float w = Bell(p.x + 0.003f, 0.031f) * Bell(p.y + 0.048f, 0.045f)
                    * Bell(p.z, 0.064f);
            return new Vector3(0.00168f, -0.00046f, 0f) * (w * (garment ? 1.07f : 1f));
        }

        // Difference from the original garment response. Widen toward the
        // sleeve without extending support beyond the outer arm seam.
        private static Vector3 ShoulderFit(Vector3 p, bool garment)
        {
            float fade = 1f - HcMath.Smooth01((p.x - 0.014f) / 0.014f);
            float wide = Bell(p.x - 0.003f, 0.031f) * Bell(p.y + 0.048f, 0.052f)
                       * Bell(p.z, 0.069f);
            Vector3 target = new Vector3(0.00168f, -0.00046f, 0f) * (1.07f * wide);
            return (target - Shoulder(p, true)) * fade;
        }

        internal void Knee(float flex, float gain)
        {
            if (!_ready) return;
            float support = HcMath.Smooth01((flex - 33f) / 60f)
                          * (1f - HcMath.Smooth01((flex - 110f) / 42f));
            _channel.Drive(support * gain);
        }

        // Pose response is independent of the source of position control.
        internal static float AxillaResponse(HcAxillaDeltas pose)
        {
            // Never feed a pose-space residual back into the hand IK or FK.
            float lift = HcMath.Smooth01((pose.ElevDeg - 8f) / 45f);
            // Keep the old fold relief for twist and backward swing only.
            // A forward reach persists through low lift. Blend the larger
            // signal across a narrow band without adding two corrections.
            float front = pose.ForwardSwing;
            float fade = 1f - HcMath.Smooth01(pose.ElevDeg / 24f);
            float other = Mathf.Max(0f, pose.FoldRelief - front * fade);
            float support = lift + 0.76f * other * (1f - lift);
            float reach = 0.40f * front;
            float band = 0.12f * front;
            float response = Mathf.Max(support, reach);
            float overlap = band - Mathf.Abs(support - reach);
            if (overlap > 0f) response += 0.25f * overlap * overlap / band;
            return response;
        }

        // Body, garment and fit residual use the same effective weight.
        internal static float AxillaWeight(float response, float surfaceGain, float clavicle)
        {
            return response * (0.89f + 0.11f * clavicle) * surfaceGain;
        }

        internal void Axilla(HcAxillaDeltas pose, float surfaceGain, float clavicle)
        {
            if (!_ready) return;
            float response = AxillaResponse(pose);
            float weight = AxillaWeight(response, surfaceGain, clavicle);
            _channel.Drive(weight);
            if (_fit != null) _fit.Drive(weight);
        }

        internal void Release()
        {
            if (_channel != null) _channel.Release();
            if (_fit != null) _fit.Release();
            _ready = false;
        }
    }
}
