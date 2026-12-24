using System;
using System.Reflection;
using BepInEx;
using BepInEx.Logging;
using HarmonyLib;

namespace OculusAuth
{
    [BepInPlugin("com.toxic.OculusAuth", "Oculus/RiftAuth", "0.2.0")]
    public class Plugin : BaseUnityPlugin
    {
        internal static Plugin Instance;
        private void Awake()
        {
            Plugin.Instance = this;
            OculusAPI.CoroutineRunner = this;
            Harmony harmony = new Harmony("com.toxic.OculusAuth");
            harmony.PatchAll();
            OculusAuthFlow.ApplyOptionalPatches(harmony);
            Logger.LogInfo("OculusAuth loaded");
        }
    }
}
