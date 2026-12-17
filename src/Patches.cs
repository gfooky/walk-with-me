using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using NodeCanvas.Framework;
using Odaclick.TWD.AI.FSMNodes.Actions.Services;
using Odaclick.TWD.Agents.Components;
using Odaclick.TWD.Agents.Components.Stats;
using Odaclick.TWD.Agents.Enemies;
using Odaclick.TWD.Agents.Enemies.Components;
using Odaclick.TWD.Agents.Players;
using Odaclick.TWD.Agents.Players.Components;
using Odaclick.TWD.Services;
using Odaclick.TWD.Services.DataPersistence;
using UnityEngine;

namespace TWDLocalCoop
{
    /// <summary>Global coop state, queried by the patches.</summary>
    internal static class CoopState
    {
        /// <summary>Player 2's PlayerController (null when there is no P2).</summary>
        internal static PlayerController P2;

        internal static bool IsP2(PlayerController pc) => pc != null && P2 != null && pc == P2;

        internal static bool IsP2(Component c)
        {
            if (c == null || P2 == null) return false;
            var t = c.transform;
            return t == P2.transform || t.IsChildOf(P2.transform);
        }

        /// <summary>
        /// Replaces PlayerController.isActor reads in gameplay methods:
        /// P2 is an "actor" for save/HUD/camera purposes, but NOT for input, damage and detection.
        /// </summary>
        public static bool IsCutsceneActor(PlayerController pc) => pc.isActor && !IsP2(pc);

        /// <summary>The main player (null in the menu or while loading).</summary>
        internal static PlayerController GetP1()
        {
            try
            {
                var pc = ServiceLocator.Get<Odaclick.TWD.Services.CharacterSelection.CharacterSelectionService>()?.PlayerObject;
                return pc != null ? pc : null;
            }
            catch { return null; }
        }
    }

    internal static class Patches
    {
        private static readonly FieldInfo IsActorField = AccessTools.Field(typeof(PlayerController), nameof(PlayerController.isActor));
        private static readonly MethodInfo IsCutsceneActorMethod = AccessTools.Method(typeof(CoopState), nameof(CoopState.IsCutsceneActor));

        // Methods where the "isActor" check blocks something P2 needs to do.
        private static readonly (Type type, string method)[] ActorCheckTargets =
        {
            (typeof(PlayerInput), "OnEnable"),                       // register the input actions
            (typeof(PlayerInput), nameof(PlayerInput.OnUpdate)),     // read the controller
            (typeof(AgentDetection), "CheckAgentInVision"),          // enemies can see P2
            (typeof(AgentHitbox), nameof(AgentHitbox.TakeDamage)),   // P2 can take damage
            (typeof(EnemyController), nameof(EnemyController.Hear)), // enemies can hear P2
            (typeof(EnemyOpportunityAttack), "OnTriggerEnter"),      // opportunity attacks on P2
            (typeof(PlayerInteraction), nameof(PlayerInteraction.OnFixedUpdate)), // P2 scans for interactables
        };

        internal static void Apply(Harmony harmony)
        {
            var transpiler = new HarmonyMethod(AccessTools.Method(typeof(Patches), nameof(ActorCheckTranspiler)));
            foreach (var (type, name) in ActorCheckTargets)
            {
                var target = AccessTools.Method(type, name);
                if (target == null)
                {
                    Plugin.Log.LogError($"Method not found: {type.Name}.{name} (did the game update?)");
                    continue;
                }
                harmony.Patch(target, transpiler: transpiler);
            }

            harmony.PatchAll(typeof(Patches).Assembly);

            int count = 0;
            foreach (var m in harmony.GetPatchedMethods()) count++;
            Plugin.Log.LogInfo($"Harmony: {count} game methods patched.");
        }

        // Harmony re-runs transpilers whenever another patch is added to the same method,
        // so this can log more than once per method.
        private static IEnumerable<CodeInstruction> ActorCheckTranspiler(IEnumerable<CodeInstruction> instructions, MethodBase original)
        {
            int replaced = 0;
            foreach (var ins in instructions)
            {
                if (ins.opcode == OpCodes.Ldfld && ins.operand is FieldInfo f && f == IsActorField)
                {
                    // swap in place: keeps the original instruction's labels and exception blocks
                    ins.opcode = OpCodes.Call;
                    ins.operand = IsCutsceneActorMethod;
                    replaced++;
                    yield return ins;
                }
                else
                {
                    yield return ins;
                }
            }
            string name = $"{original.DeclaringType?.Name}.{original.Name}";
            if (replaced == 0) Plugin.Log.LogWarning($"No isActor read replaced in {name}");
            else Plugin.Log.LogDebug($"Patch isActor: {name} ({replaced}x)");
        }
    }

    // ---------------------------------------------------------------------
    // P2 health kept out of the save (the stock PlayerStats reads/writes health
    // straight from the save slot, even for actors).
    // ---------------------------------------------------------------------

    [HarmonyPatch(typeof(PlayerStats), nameof(PlayerStats.CurrentHealthDataSource), MethodType.Getter)]
    internal static class PlayerStats_HealthGet
    {
        internal static readonly AccessTools.FieldRef<AgentStats, float> CurrentHealth =
            AccessTools.FieldRefAccess<AgentStats, float>("_currentHealth");

        private static bool Prefix(PlayerStats __instance, ref float __result)
        {
            if (!CoopState.IsP2(__instance)) return true;
            __result = CurrentHealth(__instance);
            return false;
        }
    }

    [HarmonyPatch(typeof(PlayerStats), nameof(PlayerStats.CurrentHealthDataSource), MethodType.Setter)]
    internal static class PlayerStats_HealthSet
    {
        private static bool Prefix(PlayerStats __instance, ref float value)
        {
            // Co-op: lethal damage puts the player in the "downed" state instead of killing them.
            if (value <= 0f && __instance.IsAlive && Downed.TryInterceptLethal(__instance.GetComponent<PlayerController>()))
                value = 1f;

            if (!CoopState.IsP2(__instance)) return true;
            PlayerStats_HealthGet.CurrentHealth(__instance) = value;
            __instance.OnHealthPercentageChanged?.Invoke(__instance.HealthRatio);
            return false;
        }
    }

    /// <summary>OnInitialized writes maxHP to the save: keep P1's value intact.</summary>
    [HarmonyPatch(typeof(PlayerStats), "OnInitialized")]
    internal static class PlayerStats_OnInitialized
    {
        private static void Prefix(PlayerStats __instance, out float __state)
        {
            __state = -1f;
            if (!CoopState.IsP2(__instance)) return;
            try { __state = ServiceLocator.Get<DataPersistenceService>().CurrentSlot.CurrentProgress.stats.maxHP; }
            catch { /* no save loaded */ }
        }

        private static void Postfix(PlayerStats __instance, float __state)
        {
            if (__state < 0f || !CoopState.IsP2(__instance)) return;
            try { ServiceLocator.Get<DataPersistenceService>().CurrentSlot.CurrentProgress.stats.maxHP = __state; }
            catch { }
        }
    }

    /// <summary>
    /// Cutscene actors swap their animations to match P1's character;
    /// P2 must keep its own character.
    /// </summary>
    [HarmonyPatch(typeof(PlayerActorCharacterReplacement), "OnInitialized")]
    internal static class ActorReplacement_Skip
    {
        private static bool Prefix(PlayerActorCharacterReplacement __instance) => !CoopState.IsP2(__instance);
    }

    /// <summary>
    /// P2 dying doesn't trigger game over while P1 is still standing: CoopManager respawns P2.
    /// (Normally P2 goes "downed" instead of dying; this covers instant kills.)
    /// </summary>
    [HarmonyPatch(typeof(ShowGameOver), "OnExecute")]
    internal static class ShowGameOver_SkipForP2
    {
        private static readonly MethodInfo EndAction = AccessTools.Method(typeof(ActionTask), "EndAction", new[] { typeof(bool) });

        private static bool Prefix(ShowGameOver __instance)
        {
            var agent = __instance.agent;
            if (agent == null) return true;
            var pc = agent.GetComponentInParent<PlayerController>();
            if (!CoopState.IsP2(pc)) return true;
            if (!Downed.IsStanding(CoopState.GetP1())) return true; // nobody left: real game over

            Plugin.Log.LogInfo("P2 died: game over skipped.");
            EndAction?.Invoke(__instance, new object[] { true });
            return false;
        }
    }
}
