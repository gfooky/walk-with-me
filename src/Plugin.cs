using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace TWDLocalCoop
{
    [BepInPlugin(Guid, Name, Version)]
    public class Plugin : BaseUnityPlugin
    {
        public const string Guid = "twd.localcoop";
        public const string Name = "TWD Local Coop";
        public const string Version = "0.2.0";

        internal static ManualLogSource Log;

        internal static ConfigEntry<KeyCode> ToggleKey;
        internal static ConfigEntry<KeyCode> CycleCharacterKey;
        internal static ConfigEntry<float> LeashDistance;
        internal static ConfigEntry<float> RespawnDelay;
        internal static ConfigEntry<float> CameraP2Weight;
        internal static ConfigEntry<bool> ShowHud;

        private void Awake()
        {
            Log = Logger;

            ToggleKey = Config.Bind("Controls", "ToggleP2", KeyCode.F8, "Spawns or removes Player 2.");
            CycleCharacterKey = Config.Bind("Controls", "CycleP2Character", KeyCode.F9, "Switches Player 2's character (respawns P2).");
            LeashDistance = Config.Bind("Gameplay", "LeashDistance", 16f, "If P2 gets farther than this from P1 (meters), P2 is teleported next to P1.");
            RespawnDelay = Config.Bind("Gameplay", "P2RespawnDelay", 8f, "Seconds until P2 comes back after dying.");
            CameraP2Weight = Config.Bind("Camera", "P2Weight", 0.5f, "0 = camera follows P1 only, 0.5 = midpoint between both players.");
            ShowHud = Config.Bind("HUD", "ShowP2Hud", true, "Shows P2's health in the corner of the screen.");

            Patches.Apply(new Harmony(Guid));

            var go = new GameObject("TWDLocalCoop_Manager");
            DontDestroyOnLoad(go);
            go.hideFlags = HideFlags.HideAndDontSave;
            go.AddComponent<CoopManager>();

            Log.LogInfo($"{Name} {Version} loaded. {ToggleKey.Value} = toggle P2, {CycleCharacterKey.Value} = cycle P2 character.");
        }
    }
}
