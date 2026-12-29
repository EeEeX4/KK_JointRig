using System;
using BepInEx;
using BepInEx.Bootstrap;
using UnityEngine;

namespace KK_KneeRig
{
    // JellyPhysic 2.0.1 (IsvratEverythingJellyPhysic): its SoftBody engine watches
    // every changed BlendShape weight on o_body_a and rebuilds the whole body when
    // the weights settle. JointRig drives procedural BlendShapes on the body every
    // frame, so writing them while JellyPhysic is loaded creates a rebuild loop.
    // When present, only body BlendShape writes are suppressed; garment channels
    // and all bone/skin work are unchanged.
    internal static class JellyPhysicCompat
    {
        internal const string PluginId = "isvrat.kk.isvrateverythingjellyphysic";
        private static int _frame = -1;
        private static bool _present;

        internal static bool Present
        {
            get
            {
                int frame = Time.frameCount;
                if (frame == _frame) return _present;
                _frame = frame;
                try
                {
                    PluginInfo info;
                    _present = Chainloader.PluginInfos.TryGetValue(PluginId, out info)
                        && info != null && info.Instance != null;
                }
                catch (Exception) { _present = false; }
                return _present;
            }
        }

        internal static bool IsBody(SkinnedMeshRenderer smr)
        {
            return smr != null && string.Equals(smr.name, "o_body_a", StringComparison.OrdinalIgnoreCase);
        }
    }
}
