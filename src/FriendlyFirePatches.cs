using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Odaclick.TWD.Agents;
using Odaclick.TWD.Agents.Components;
using Odaclick.TWD.Agents.Players;
using Odaclick.TWD.DamageSystem;
using Odaclick.TWD.Items.Weapons.Ranged;

namespace TWDLocalCoop
{
    /// <summary>
    /// Optional friendly fire between P1 and P2. Both players share the PLAYER faction, and
    /// melee/explosion hitboxes and bullets skip anyone of the attacker's faction. While a
    /// co-op player is attacking, the faction checks in those two places see the partner as
    /// a different faction, so stray hits land. Aim assist still ignores the partner, so you
    /// never lock on to each other.
    /// </summary>
    internal static class FriendlyFire
    {
        /// <summary>Not a real faction: what the partner looks like during a co-op player's attack.</summary>
        private const Faction PartnerFaction = (Faction)100;

        /// <summary>Agent whose melee hitbox or shot is being processed right now.</summary>
        internal static BaseAgentController Attacker;

        internal static bool Enabled => Plugin.FriendlyFire.Value && CoopState.P2 != null;

        internal static bool ArePartners(BaseAgentController a, BaseAgentController b)
        {
            if (a == null || b == null || a == b || CoopState.P2 == null) return false;
            var p1 = CoopState.GetP1();
            var p2 = CoopState.P2;
            return (a == p1 && b == p2) || (a == p2 && b == p1);
        }

        /// <summary>Replaces BaseAgentController.Faction reads inside the attack code.</summary>
        public static Faction ApparentFaction(BaseAgentController agent)
        {
            if (Enabled && ArePartners(Attacker, agent)) return PartnerFaction;
            return agent.Faction;
        }

        private static readonly MethodInfo FactionGetter = AccessTools.PropertyGetter(typeof(BaseAgentController), nameof(BaseAgentController.Faction));
        private static readonly MethodInfo ApparentFactionMethod = AccessTools.Method(typeof(FriendlyFire), nameof(ApparentFaction));

        internal static IEnumerable<CodeInstruction> ReplaceFactionReads(IEnumerable<CodeInstruction> instructions, MethodBase original)
        {
            int replaced = 0;
            foreach (var ins in instructions)
            {
                if ((ins.opcode == System.Reflection.Emit.OpCodes.Callvirt || ins.opcode == System.Reflection.Emit.OpCodes.Call)
                    && Equals(ins.operand, FactionGetter))
                {
                    ins.opcode = System.Reflection.Emit.OpCodes.Call;
                    ins.operand = ApparentFactionMethod;
                    replaced++;
                }
                yield return ins;
            }
            if (replaced == 0) Plugin.Log.LogWarning($"Friendly fire: no faction read found in {original?.DeclaringType?.Name}.{original?.Name}");
        }
    }

    // Melee, explosions and other hitboxes.
    [HarmonyPatch(typeof(Hitbox), "CheckHit")]
    internal static class Hitbox_FriendlyFire
    {
        private static readonly AccessTools.FieldRef<Hitbox, BaseAgentController> Owner =
            AccessTools.FieldRefAccess<Hitbox, BaseAgentController>("_owner");

        private static void Prefix(Hitbox __instance, out BaseAgentController __state)
        {
            __state = FriendlyFire.Attacker;
            FriendlyFire.Attacker = Owner(__instance);
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase original) =>
            FriendlyFire.ReplaceFactionReads(instructions, original);

        private static void Finalizer(BaseAgentController __state) => FriendlyFire.Attacker = __state;
    }

    // Bullets (including pierce: the partner no longer blocks or gets skipped by shots).
    [HarmonyPatch(typeof(RangedWeaponSO), nameof(RangedWeaponSO.Shoot))]
    internal static class RangedWeaponSO_FriendlyFire
    {
        private static void Prefix(BaseAgentController shootingAgent, out BaseAgentController __state)
        {
            __state = FriendlyFire.Attacker;
            FriendlyFire.Attacker = shootingAgent;
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase original) =>
            FriendlyFire.ReplaceFactionReads(instructions, original);

        private static void Finalizer(BaseAgentController __state) => FriendlyFire.Attacker = __state;
    }

    // Scale (or block) damage between partners.
    [HarmonyPatch(typeof(AgentHitbox), nameof(AgentHitbox.TakeDamage))]
    internal static class AgentHitbox_FriendlyFireDamage
    {
        private static bool Prefix(AgentHitbox __instance, ref BaseDamage damage, ref bool __result)
        {
            if (CoopState.P2 == null || damage == null) return true;
            var target = __instance.GetComponentInParent<PlayerController>();
            var attacker = damage.agentSource != null ? damage.agentSource : FriendlyFire.Attacker;
            if (!FriendlyFire.ArePartners(attacker, target)) return true;

            if (!Plugin.FriendlyFire.Value)
            {
                __result = false;
                return false;
            }
            damage = damage.DmgMultiplier(UnityEngine.Mathf.Max(0f, Plugin.FriendlyFireDamage.Value));

            // The hit reaction only plays when hitstunDamage beats the target's HitstunArmor.
            // Player attacks are tuned against enemies (and scaled down above), so they rarely
            // beat a player's armor: make every hit between partners make the target flinch.
            if (damage.healthDamage > 0f)
                damage.hitstunDamage = UnityEngine.Mathf.Max(damage.hitstunDamage, target.Stats.baseStats.HitstunArmor + 0.01f);
            return true;
        }
    }
}
