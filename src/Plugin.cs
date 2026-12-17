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
        public const string Version = "0.3.0";

        internal static ManualLogSource Log;

        internal static ConfigEntry<KeyCode> ToggleKey;
        internal static ConfigEntry<KeyCode> CycleCharacterKey;
        internal static ConfigEntry<float> LeashDistance;
        internal static ConfigEntry<float> RespawnDelay;
        internal static ConfigEntry<DownedMode> DownedModeSetting;
        internal static ConfigEntry<float> ReviveTime;
        internal static ConfigEntry<float> ReviveRange;
        internal static ConfigEntry<float> ReviveHealthPercent;
        internal static ConfigEntry<bool> PauseMenuJoin;
        internal static ConfigEntry<bool> FriendlyFire;
        internal static ConfigEntry<float> FriendlyFireDamage;
        internal static ConfigEntry<float> CameraP2Weight;
        internal static ConfigEntry<bool> ShowHud;

        private void Awake()
        {
            Log = Logger;

            ToggleKey = Config.Bind("Controls", "ToggleP2", KeyCode.F8, "Spawns or removes Player 2.");
            CycleCharacterKey = Config.Bind("Controls", "CycleP2Character", KeyCode.F9, "Switches Player 2's character (respawns P2).");
            LeashDistance = Config.Bind("Gameplay", "LeashDistance", 16f, "If P2 gets farther than this from P1 (meters), P2 is teleported next to P1.");
            DownedModeSetting = Config.Bind("Gameplay", "DownedMode", DownedMode.Revive,
                "What happens when a player runs out of health while the other one is still standing. " +
                "Revive: the partner holds Interact next to them to get them back up. " +
                "Checkpoint: they stay down until the next checkpoint or the end of the level. " +
                "AutoRespawn: they get back up by themselves after RespawnDelay seconds. " +
                "In every mode, checkpoints revive downed players, and it's game over only when both players are down.");
            ReviveTime = Config.Bind("Gameplay", "ReviveTime", 3f, "Seconds the partner must hold Interact to revive (Revive mode).");
            ReviveRange = Config.Bind("Gameplay", "ReviveRange", 1.8f, "How close (meters) the partner must be to revive (Revive mode).");
            ReviveHealthPercent = Config.Bind("Gameplay", "ReviveHealthPercent", 0.35f, "Fraction of max health a revived player gets back (0.05 - 1).");
            PauseMenuJoin = Config.Bind("Controls", "PauseMenuJoin", true,
                "Shows \"Join as Player 2\" in the pause menu: pause with the second controller and confirm it there to join. " +
                "Turn off if you always play solo.");
            FriendlyFire = Config.Bind("Gameplay", "FriendlyFire", false,
                "If true, players can hurt each other with melee, explosions and stray bullets. Aim assist never locks on to the partner.");
            FriendlyFireDamage = Config.Bind("Gameplay", "FriendlyFireDamage", 0.5f,
                "Damage multiplier for hits between players when FriendlyFire is on (1 = full damage).");
            RespawnDelay = Config.Bind("Gameplay", "RespawnDelay", 8f, "Seconds until a downed player gets back up (AutoRespawn mode).");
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
