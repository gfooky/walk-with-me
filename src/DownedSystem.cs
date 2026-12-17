using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using NodeCanvas.StateMachines;
using Odaclick.TWD.Agents;
using Odaclick.TWD.Agents.Components.Graphics;
using Odaclick.TWD.Agents.Players;
using Odaclick.TWD.Agents.Players.Components;
using UnityEngine;

namespace TWDLocalCoop
{
    /// <summary>What happens when a player's health reaches zero while their partner is still standing.</summary>
    public enum DownedMode
    {
        /// <summary>The player stays down until the partner revives them (or a checkpoint is reached).</summary>
        Revive,
        /// <summary>The player stays down until the next checkpoint or the end of the level.</summary>
        Checkpoint,
        /// <summary>The player gets back up automatically after a delay.</summary>
        AutoRespawn,
    }

    /// <summary>
    /// "Downed" state for co-op. Instead of letting a player die (which would start the game's
    /// own death flow and game over), lethal damage is intercepted: the player is left at 1 HP,
    /// their FSM is paused, and they lie on the floor, invulnerable and invisible to enemies.
    /// When every player is down, P1 is killed for real so the game shows its normal game over.
    /// </summary>
    internal static class Downed
    {
        private class State
        {
            public float downSince;
            public float reviveProgress;
        }

        private static readonly Dictionary<PlayerController, State> _downed = new Dictionary<PlayerController, State>();

        private static readonly MethodInfo FsmGetter = AccessTools.PropertyGetter(typeof(BaseAgentController), "_Fsm");
        private static readonly MethodInfo HealthSetter = AccessTools.PropertySetter(typeof(PlayerStats), nameof(PlayerStats.CurrentHealthDataSource));

        /// <summary>Set while we deliberately let a player die (the "everyone is down" game over).</summary>
        internal static bool AllowDeath;

        /// <summary>MonoBehaviour used to run coroutines (the CoopManager).</summary>
        internal static MonoBehaviour Host;

        internal static bool IsDowned(PlayerController pc) => pc != null && _downed.ContainsKey(pc);

        internal static bool IsDowned(BaseAgentController agent) => agent is PlayerController pc && IsDowned(pc);

        internal static bool AnyDowned => _downed.Count > 0;

        internal static IEnumerable<PlayerController> DownedPlayers => _downed.Keys.Where(p => p != null);

        internal static float ReviveProgress(PlayerController pc) =>
            pc != null && _downed.TryGetValue(pc, out var s) ? Mathf.Clamp01(s.reviveProgress / Mathf.Max(0.1f, Plugin.ReviveTime.Value)) : 0f;

        internal static float TimeDown(PlayerController pc) =>
            pc != null && _downed.TryGetValue(pc, out var s) ? Time.time - s.downSince : 0f;

        /// <summary>Is <paramref name="pc"/> standing (in the level, alive and not downed)?</summary>
        internal static bool IsStanding(PlayerController pc) =>
            pc != null && pc.Stats != null && pc.Stats.IsAlive && !IsDowned(pc);

        /// <summary>The other co-op player, or null.</summary>
        internal static PlayerController PartnerOf(PlayerController pc)
        {
            var p1 = CoopState.GetP1();
            var p2 = CoopState.P2;
            if (p2 == null) return null;
            if (pc == p1) return p2;
            if (pc == p2) return p1;
            return null;
        }

        // ------------------------------------------------------------------
        // Lethal damage interception (called from the PlayerStats health setter)
        // ------------------------------------------------------------------

        /// <summary>
        /// Called when a player's health is about to be set to zero or less.
        /// Returns true if the death was turned into "downed" (the caller keeps the player at 1 HP).
        /// </summary>
        internal static bool TryInterceptLethal(PlayerController pc)
        {
            if (AllowDeath || pc == null || CoopState.P2 == null) return false;
            if (pc != CoopState.P2 && pc != CoopState.GetP1()) return false;
            if (IsDowned(pc)) return true;

            GoDown(pc);
            return true;
        }

        private static void GoDown(PlayerController pc)
        {
            _downed[pc] = new State { downSince = Time.time };

            // Immediate effects, so nothing else hurts or targets the player this frame.
            pc.Stats.IsInvulnerable = true;
            pc.isDetectable = false;
            pc.Input.active = false;
            pc.Input.ClearInputs();

            string who = CoopState.IsP2(pc) ? "P2" : "P1";
            switch (Plugin.DownedModeSetting.Value)
            {
                case DownedMode.Revive: CoopManager.Notify($"{who} is down! Hold Interact next to {who} to revive."); break;
                case DownedMode.Checkpoint: CoopManager.Notify($"{who} is down until the next checkpoint."); break;
                default: CoopManager.Notify($"{who} is down! Back in {Plugin.RespawnDelay.Value:0}s."); break;
            }

            Host.StartCoroutine(DownSequence(pc));

            if (!IsStanding(PartnerOf(pc)))
                Host.StartCoroutine(EveryoneDown());
        }

        private static IEnumerator DownSequence(PlayerController pc)
        {
            // Let the current hit finish processing, then freeze the character's logic.
            yield return null;
            if (pc == null || !IsDowned(pc)) yield break;

            PauseFsm(pc);
            pc.Stats.AddSpeedMultiplier(0f);

            var g = pc.Graphics;
            if (g != null && g.ClipExists(ObjectAnimationsSO.ClipIdentifier.HIT_KNOCK_DOWN))
            {
                g.PlayAnimation(ObjectAnimationsSO.ClipIdentifier.HIT_KNOCK_DOWN);
                yield return new WaitForSeconds(Mathf.Clamp(g.GetCurrentAnimationLength(), 0.2f, 1.5f));
            }
            if (pc != null && IsDowned(pc) && g != null)
            {
                if (g.ClipExists(ObjectAnimationsSO.ClipIdentifier.FLOOR_LOOP))
                    g.PlayAnimation(ObjectAnimationsSO.ClipIdentifier.FLOOR_LOOP);
                else if (g.ClipExists(ObjectAnimationsSO.ClipIdentifier.DEATH_START))
                    g.PlayAnimation(ObjectAnimationsSO.ClipIdentifier.DEATH_START);
            }
        }

        /// <summary>Nobody is left standing: kill P1 for real so the game runs its own game over.</summary>
        private static IEnumerator EveryoneDown()
        {
            CoopManager.Notify("Everyone is down!");
            yield return new WaitForSeconds(1.5f);

            var p1 = CoopState.GetP1();
            if (p1 == null || !IsDowned(p1)) yield break;
            if (IsStanding(PartnerOf(p1))) yield break; // revived in the meantime

            Plugin.Log.LogInfo("All players are down: triggering game over.");
            Clear(p1, resumeFsm: true);
            AllowDeath = true;
            p1.PlayerStats.MurderPlayer();
        }

        // ------------------------------------------------------------------
        // Revive
        // ------------------------------------------------------------------

        /// <summary>Gets a downed player back up, optionally next to <paramref name="near"/>.</summary>
        internal static void Revive(PlayerController pc, PlayerController near = null)
        {
            if (pc == null || !IsDowned(pc)) return;

            if (near != null && near != pc)
                CoopManager.TeleportNear(pc, near);

            float hp = pc.Stats.baseStats.TotalHealth * Mathf.Clamp(Plugin.ReviveHealthPercent.Value, 0.05f, 1f);
            HealthSetter.Invoke(pc.PlayerStats, new object[] { hp });

            Clear(pc, resumeFsm: false);
            Host.StartCoroutine(GetUpSequence(pc));

            CoopManager.Notify($"{(CoopState.IsP2(pc) ? "P2" : "P1")} is back up!");
        }

        internal static void ReviveAll(PlayerController near)
        {
            foreach (var pc in DownedPlayers.ToList())
                Revive(pc, near != pc ? near : null);
        }

        private static IEnumerator GetUpSequence(PlayerController pc)
        {
            var g = pc.Graphics;
            if (g != null && g.ClipExists(ObjectAnimationsSO.ClipIdentifier.FLOOR_END))
            {
                g.PlayAnimation(ObjectAnimationsSO.ClipIdentifier.FLOOR_END);
                yield return new WaitForSeconds(Mathf.Clamp(g.GetCurrentAnimationLength(), 0.2f, 1.5f));
            }
            if (pc == null) yield break;

            ResumeFsm(pc);
            pc.Stats.RemoveSpeedMultiplier(0f);
            pc.Input.active = !Odaclick.TWD.InGameSequences.InGameSequence.IGS_PLAYING;

            // Short grace period before the player can be hit again.
            yield return new WaitForSeconds(1.5f);
            if (pc != null && !IsDowned(pc)) pc.Stats.IsInvulnerable = false;
        }

        /// <summary>Removes the downed state. With <paramref name="resumeFsm"/>, also unfreezes the character right away.</summary>
        private static void Clear(PlayerController pc, bool resumeFsm)
        {
            _downed.Remove(pc);
            pc.isDetectable = true;
            if (resumeFsm)
            {
                ResumeFsm(pc);
                pc.Stats.RemoveSpeedMultiplier(0f);
                pc.Stats.IsInvulnerable = false;
                pc.Input.active = true;
            }
        }

        /// <summary>Forget a player without touching it (it was destroyed or removed).</summary>
        internal static void Forget(PlayerController pc)
        {
            if (pc != null) _downed.Remove(pc);
        }

        // ------------------------------------------------------------------
        // Per-frame logic (called by CoopManager.Update)
        // ------------------------------------------------------------------

        internal static void Tick()
        {
            // Drop destroyed players (scene change).
            foreach (var dead in _downed.Keys.Where(k => k == null).ToList())
                _downed.Remove(dead);

            foreach (var pc in _downed.Keys.ToList())
            {
                var state = _downed[pc];
                var partner = PartnerOf(pc);
                if (!IsStanding(partner)) { state.reviveProgress = 0f; continue; }

                switch (Plugin.DownedModeSetting.Value)
                {
                    case DownedMode.Revive:
                    {
                        bool inRange = Vector3.Distance(pc.transform.position, partner.transform.position) <= Plugin.ReviveRange.Value;
                        bool holding = partner.Input != null && partner.Input.isInteractActionHold;
                        if (inRange && holding) state.reviveProgress += Time.deltaTime;
                        else state.reviveProgress = Mathf.Max(0f, state.reviveProgress - Time.deltaTime * 2f);

                        if (state.reviveProgress >= Plugin.ReviveTime.Value) Revive(pc);
                        break;
                    }
                    case DownedMode.AutoRespawn:
                        if (Time.time - state.downSince >= Plugin.RespawnDelay.Value) Revive(pc, partner);
                        break;
                    case DownedMode.Checkpoint:
                        break; // handled by the SaveCheckpointProgress patch
                }
            }
        }

        /// <summary>Called right before the game saves a checkpoint (checkpoint zones, scene changes, level end).</summary>
        internal static void OnCheckpoint()
        {
            if (!AnyDowned) return;
            var standing = new[] { CoopState.GetP1(), CoopState.P2 }.FirstOrDefault(IsStanding);
            if (standing == null) return;
            Plugin.Log.LogInfo("Checkpoint reached: reviving downed players.");
            ReviveAll(standing);
        }

        // ------------------------------------------------------------------
        // FSM helpers
        // ------------------------------------------------------------------

        private static FSMOwner GetFsm(PlayerController pc)
        {
            try { return FsmGetter.Invoke(pc, null) as FSMOwner; }
            catch { return null; }
        }

        private static void PauseFsm(PlayerController pc)
        {
            var fsm = GetFsm(pc);
            if (fsm != null) fsm.PauseBehaviour();
        }

        private static void ResumeFsm(PlayerController pc)
        {
            var fsm = GetFsm(pc);
            if (fsm != null && fsm.behaviour != null) fsm.behaviour.Resume();
        }
    }
}
