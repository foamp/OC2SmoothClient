using System.Reflection;
using HarmonyLib;
using OC2SmoothClient.Core;
using OC2SmoothClient.Runtime;
using Team17.Online.Multiplayer.Messaging;
using UnityEngine;

namespace OC2SmoothClient.Patches
{
    /// <summary>
    /// Compresses BasicLerp's hardcoded +100ms interpolation buffer down to ~25ms whenever the host
    /// has confirmed high-frequency tick broadcasting (30-50Hz), cutting ~60-70ms of remote visual lag
    /// on teammates, moving platforms, and thrown items without causing jitter.
    /// </summary>
    [HarmonyPatch]
    internal static class ClientLerpPatches
    {
        private static readonly FieldInfo BasicLerpInitialisedField =
            AccessTools.Field(typeof(BasicLerp), "m_bInitialPositionSet");

        private static readonly FieldInfo BasicLerpLastTimeField =
            AccessTools.Field(typeof(BasicLerp), "m_fLastMessageTime");

        private static readonly FieldInfo BasicLerpTimeField =
            AccessTools.Field(typeof(BasicLerp), "m_fLerpTime");

        [HarmonyPatch(typeof(BasicLerp), "ReceiveServerUpdate")]
        [HarmonyPrefix]
        private static void BasicLerp_ReceiveServerUpdate_Prefix(BasicLerp __instance, out float __state)
        {
            __state = -1f;
            if (!SmoothSessionManager.IsClientFastLerpActive || __instance == null)
            {
                return;
            }
            if (BasicLerpInitialisedField == null || BasicLerpLastTimeField == null)
            {
                return;
            }
            if ((bool)BasicLerpInitialisedField.GetValue(__instance))
            {
                __state = (float)BasicLerpLastTimeField.GetValue(__instance);
            }
        }

        [HarmonyPatch(typeof(BasicLerp), "ReceiveServerUpdate")]
        [HarmonyPostfix]
        private static void BasicLerp_ReceiveServerUpdate_Postfix(BasicLerp __instance, float __state)
        {
            if (__state < 0f || !SmoothSessionManager.IsClientFastLerpActive || __instance == null || BasicLerpTimeField == null)
            {
                return;
            }

            float dt = Time.time - __state;
            if (dt > 0.002f && dt < 0.5f)
            {
                float currentLerp = (float)BasicLerpTimeField.GetValue(__instance);
                float nextLerp = AdaptiveLerpMath.ComputeNextLerpTime(currentLerp, dt, 0.025f);
                BasicLerpTimeField.SetValue(__instance, nextLerp);
            }
        }
    }
}
