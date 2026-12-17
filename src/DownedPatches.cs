using System.Reflection;
using HarmonyLib;
using Odaclick.TWD.Agents;
using Odaclick.TWD.Agents.Components;
using Odaclick.TWD.Agents.Players;
using Odaclick.TWD.LevelComponents.ZoneTriggers;
using Odaclick.TWD.Services.DataPersistence;
using Odaclick.TWD.Services.SceneNames;
using UnityEngine;

namespace TWDLocalCoop
{
    // ---------------------------------------------------------------------
    // A downed player can't be hit, seen or shot at.
    // ---------------------------------------------------------------------

    [HarmonyPatch(typeof(AgentHitbox), nameof(AgentHitbox.TakeDamage))]
    internal static class AgentHitbox_IgnoreDowned
    {
        private static bool Prefix(AgentHitbox __instance, ref bool __result)
        {
            if (!Downed.AnyDowned) return true;
            if (!Downed.IsDowned(__instance.GetComponentInParent<PlayerController>())) return true;
            __result = false;
            return false;
        }
    }

    [HarmonyPatch(typeof(AgentDetection), "CheckAgentInVision")]
    internal static class AgentDetection_IgnoreDowned
    {
        private static bool Prefix(BaseAgentController agent, ref bool __result)
        {
            if (!Downed.IsDowned(agent)) return true;
            __result = false;
            return false;
        }
    }

    [HarmonyPatch(typeof(BaseAgentController), nameof(BaseAgentController.CanBeShot), MethodType.Getter)]
    internal static class BaseAgentController_CanBeShot
    {
        private static bool Prefix(BaseAgentController __instance, ref bool __result)
        {
            if (!Downed.IsDowned(__instance)) return true;
            __result = false;
            return false;
        }
    }

    // ---------------------------------------------------------------------
    // While downed, skip the character's per-frame logic so movement/graphics
    // updates don't override the floor animation.
    // ---------------------------------------------------------------------

    [HarmonyPatch(typeof(PlayerController), "Update")]
    internal static class PlayerController_UpdateDowned
    {
        private static bool Prefix(PlayerController __instance) => !Downed.IsDowned(__instance);
    }

    [HarmonyPatch(typeof(PlayerController), "FixedUpdate")]
    internal static class PlayerController_FixedUpdateDowned
    {
        private static bool Prefix(PlayerController __instance) => !Downed.IsDowned(__instance);
    }

    // ---------------------------------------------------------------------
    // Checkpoints revive downed players (all modes). Runs BEFORE the save, so
    // the checkpoint stores the revived health instead of the 1 HP "downed" value.
    // ---------------------------------------------------------------------

    [HarmonyPatch(typeof(SlotSaveData), nameof(SlotSaveData.SaveCheckpointProgress))]
    internal static class SlotSaveData_CheckpointRevive
    {
        private static void Prefix() => Downed.OnCheckpoint();
    }

    // ---------------------------------------------------------------------
    // Checkpoint zones ignore actors, so P2 couldn't reach a checkpoint while P1
    // is down. Let P2 trigger them on behalf of the team (saved as P1).
    // ---------------------------------------------------------------------

    [HarmonyPatch(typeof(ZoneTrigger), "OnTriggerEnter")]
    internal static class ZoneTrigger_P2Checkpoints
    {
        private static readonly AccessTools.FieldRef<ZoneTrigger, bool> TriggerOnlyOnce =
            AccessTools.FieldRefAccess<ZoneTrigger, bool>("_triggerOnlyOnce");
        private static readonly AccessTools.FieldRef<ZoneTrigger, bool> IsTriggered =
            AccessTools.FieldRefAccess<ZoneTrigger, bool>("_isTriggered");
        private static readonly MethodInfo OnPlayerEnter = AccessTools.Method(typeof(ZoneTrigger), "OnPlayerEnter");

        private static bool Prefix(ZoneTrigger __instance, Collider other)
        {
            if (!(__instance is CheckpointZoneTrigger)) return true;
            if (!other.TryGetComponent<PlayerController>(out var pc) || !CoopState.IsP2(pc)) return true;

            var p1 = CoopState.GetP1();
            if (p1 == null || (TriggerOnlyOnce(__instance) && IsTriggered(__instance))) return false;

            Plugin.Log.LogInfo("P2 reached a checkpoint.");
            OnPlayerEnter.Invoke(__instance, new object[] { p1 });
            return false;
        }
    }
}
