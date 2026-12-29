using System.Collections.Generic;
using HarmonyLib;
using Odaclick.TWD.Agents;
using Odaclick.TWD.Agents.Components.Graphics;
using Odaclick.TWD.Agents.Enemies;
using Odaclick.TWD.Agents.Players.Components;
using Odaclick.TWD.InGameSequences;
using Odaclick.TWD.Services;
using Odaclick.TWD.Services.EnemyManager;
using Odaclick.TWD.Utilities;
using UnityEngine;

using PlayerController = Odaclick.TWD.Agents.Players.PlayerController;

namespace WalkWithMe
{
    /// <summary>
    /// The AI partner: plays Player 2 when there is nobody to hold a second controller.
    /// It only presses P2's buttons (the PlayerInput fields the controller would fill), so it is bound
    /// by the same rules as a person: same speed, combos, cooldowns and damage.
    /// Doors, items and locks stay with P1.
    /// </summary>
    internal static class P2Brain
    {
        // Following
        private const float FollowSide = 1.8f;      // where it stands, to the side of P1...
        private const float FollowDepth = 0.5f;     // ...and slightly behind
        private const float FollowStart = 1.6f;     // starts walking when this far from that spot
        private const float FollowStop = 0.4f;
        private const float RunStart = 6f;
        private const float RunStop = 3f;
        private const float StuckTime = 3f;         // wants to move but doesn't: brought next to P1

        // Fighting
        private const float MaxFromP1 = 9f;         // doesn't chase enemies farther than this from P1
        private const float AttackReachX = 1.6f;
        private const float AttackReachZ = 0.6f;
        private const float StandOffX = 1.15f;
        private const float TooCloseX = 0.4f;       // walks out of the enemy instead of punching from inside it
        private const float MaxDownWait = 5f;

        // Healing
        private const float LowHealth = 0.35f;
        private const float SafeHealDistance = 2.8f;
        private const float RetreatTime = 3f;

        private static readonly AccessTools.FieldRef<PlayerInput, float> MoveX =
            AccessTools.FieldRefAccess<PlayerInput, float>("_moveHorizontal");
        private static readonly AccessTools.FieldRef<PlayerInput, float> MoveZ =
            AccessTools.FieldRefAccess<PlayerInput, float>("_moveVertical");
        private static readonly AccessTools.FieldRef<PlayerInput, float> AimX =
            AccessTools.FieldRefAccess<PlayerInput, float>("_aimHorizontal");
        private static readonly AccessTools.FieldRef<PlayerInput, float> AimZ =
            AccessTools.FieldRefAccess<PlayerInput, float>("_aimVertical");

        /// <summary>A button press held for a moment, like a person's.</summary>
        private struct Press
        {
            private float _until, _nextAt;
            internal bool Down => Time.time < _until;
            internal bool Ready => Time.time >= _nextAt;
            internal void Tap(float hold, float cooldown)
            {
                _until = Time.time + hold;
                _nextAt = _until + cooldown;
            }
            internal void Release() => _until = 0f;
        }

        /// <summary>P2 is (or will be) played by the AI.</summary>
        internal static bool Enabled { get; set; }

        /// <summary>Where the AI wants to walk; the game's own pathfinding takes it there.</summary>
        internal static Vector3? Goal { get; private set; }

        private static PlayerController _me;
        private static EnemyController _target;
        private static float _retargetAt;
        private static Press _light, _heavy, _weapon, _special, _dodge, _heal, _crouch, _struggle;
        private static Vector3 _dodgeDirection;
        private static int _hits, _comboLength;
        private static float _restUntil;
        private static bool _healing;
        private static bool _healStarted;
        private static float _healingUntil;
        private static float _retreatUntil, _nextRetreatAt;
        private static Vector3 _retreatTo;
        private static float _targetDownSince = -1f;
        private static EnemyController _mark;           // enemy it is aiming at
        private static float _aimSince, _nextShotAt;
        private static bool _fired;
        private static EnemyController _cantReach;      // got stuck on the way to this one
        private static float _cantReachUntil;
        private static bool _following, _running;
        private static float _side = -1f;
        private static Vector3 _stuckAt;
        private static float _stuckSince;
        private static float _p1DownSince = -1f;

        // Attack each enemy is doing right now: decided once per attack whether (and when) to dodge it.
        private static readonly Dictionary<EnemyController, float> _dodgeAt = new Dictionary<EnemyController, float>();
        private static readonly List<EnemyController> _gone = new List<EnemyController>();

        internal static string Describe() =>
            $"goal={Goal} mark={(_mark != null ? _mark.name : "-")} target={(_target != null ? _target.name : "-")} healing={_healing} following={_following} running={_running}";

        private static void Reset(PlayerController me)
        {
            _me = me;
            _target = null;
            _retargetAt = 0f;
            _light = _heavy = _weapon = _special = _dodge = _heal = _crouch = _struggle = default;
            _hits = 0;
            _comboLength = 3;
            _restUntil = 0f;
            _healing = false;
            _retreatUntil = _nextRetreatAt = 0f;
            _following = _running = false;
            _stuckSince = Time.time;
            _p1DownSince = -1f;
            _targetDownSince = -1f;
            _mark = _cantReach = null;
            _nextShotAt = Time.time + 2f;
            _dodgeAt.Clear();
            Goal = null;
        }

        /// <summary>Fills P2's input for this frame.</summary>
        internal static void Think(PlayerController me)
        {
            if (_me != me) Reset(me);
            var input = me.Input;
            Goal = null;
            if (!input.active || Time.timeScale == 0f || InGameSequence.IGS_PLAYING) return;

            input.ClearInputs();
            var p1 = CoopState.GetP1();
            if (p1 == null || me.Stats == null || !me.Stats.IsAlive || Downed.IsDowned(me)) return;

            if (me.Grabbed != null && me.Grabbed.IsGrabbed)
            {
                if (_struggle.Ready) _struggle.Tap(0.07f, 0.09f);
                input.isGrabStruggleActionCalled = _struggle.Down;
                return;
            }

            bool p1Down = Downed.IsDowned(p1);
            if (!p1Down) _p1DownSince = -1f;
            else if (_p1DownSince < 0f) _p1DownSince = Time.time;

            var nearest = NearestThreat(me.transform.position, out float nearestDistance);
            ChooseTarget(me, p1);

            if (!Dodge(me, input)
                && !Revive(me, p1, p1Down, nearestDistance, input)
                && !Heal(me, p1, nearest, nearestDistance, input)
                && !Shoot(me, p1, nearestDistance, input)
                && !Fight(me, p1, input))
                Follow(me, p1, input);

            Walk(me, input);
            CheckStuck(me, p1);
        }

        // ------------------------------------------------------------------
        // Enemies
        // ------------------------------------------------------------------

        private static List<EnemyController> Enemies()
        {
            try { return ServiceLocator.Get<EnemyManagerService>().Enemies; }
            catch { return null; }
        }

        /// <summary>
        /// Enemies that already noticed someone. The others are left alone, so the AI never ruins
        /// P1's stealth: if P1 sneaks past or takes them out quietly, it waits.
        /// </summary>
        private static bool IsThreat(EnemyController e) =>
            e != null && e.isActiveAndEnabled && e.Stats != null && e.Stats.IsAlive && e.faction != Faction.PLAYER
            && !e.isLockedIntoInGameSequence
            && (e.CurrentDetectionState == EnemyController.DetectionState.AGGRESSIVE
                || (e.Engagement != null && e.Engagement.currentTarget is PlayerController && e.Engagement.Engaged));

        private static EnemyController NearestThreat(Vector3 from, out float distance)
        {
            distance = float.MaxValue;
            EnemyController best = null;
            var enemies = Enemies();
            if (enemies == null) return null;
            foreach (var e in enemies)
            {
                if (!IsThreat(e)) continue;
                float d = Flat(e.transform.position - from).magnitude;
                if (d >= distance) continue;
                distance = d;
                best = e;
            }
            return best;
        }

        private static void ChooseTarget(PlayerController me, PlayerController p1)
        {
            if (!IsThreat(_target)) { _target = null; _retargetAt = 0f; }
            if (Time.time < _retargetAt) return;
            _retargetAt = Time.time + 0.5f;

            var enemies = Enemies();
            if (enemies == null) return;

            bool p1Grabbed = p1.Grabbed != null && p1.Grabbed.IsGrabbed;
            NearestThreat(p1.transform.position, out float nearestToP1);
            EnemyController best = null;
            float bestScore = float.MaxValue;
            foreach (var e in enemies)
            {
                if (!IsThreat(e) || (e == _cantReach && Time.time < _cantReachUntil)) continue;
                float toP1 = Flat(e.transform.position - p1.transform.position).magnitude;
                float toMe = Flat(e.transform.position - me.transform.position).magnitude;
                if (toP1 > MaxFromP1 && (toMe > 2.5f || toP1 > MaxFromP1 + 3f)) continue;

                float score = Downed.IsDowned(p1) ? toP1 + toMe * 0.3f : toMe;        // clears the way to a downed P1
                if (e == _target) score -= 1.5f;                                      // don't flip-flop
                if (e.Engagement != null && e.Engagement.currentTarget == me) score -= 1f;
                if (e.Stats.KnockedDown) score += 8f;                                 // can't be hit for a few seconds
                if (p1Grabbed && toP1 < 1.5f) score -= 6f;                            // get it off P1
                else if (toP1 < 1.8f && toP1 <= nearestToP1 + 0.01f) score += 2.5f;   // P1 is on that one
                if (score >= bestScore) continue;
                if (!CanStand(me, e.transform.position)) continue;
                bestScore = score;
                best = e;
            }
            _target = best;
        }

        // ------------------------------------------------------------------
        // Dodge
        // ------------------------------------------------------------------

        private static bool Dodge(PlayerController me, PlayerInput input)
        {
            if (_dodge.Down) { Press2D(input, _dodgeDirection); input.isDodgeActionCalled = me.Roll.CanRoll; return true; }
            if (me.Roll != null && me.Roll.IsRolling) { Press2D(input, _dodgeDirection); return true; }

            var enemies = Enemies();
            if (enemies == null) return false;

            _gone.Clear();
            foreach (var known in _dodgeAt.Keys)
                if (known == null || known.Melee == null || !known.Melee.attackInExecution) _gone.Add(known);
            foreach (var g in _gone) _dodgeAt.Remove(g);

            foreach (var e in enemies)
            {
                if (!IsThreat(e) || e.Melee == null || !e.Melee.attackInExecution) continue;
                var away = Flat(me.transform.position - e.transform.position);
                float reach = Mathf.Max(1.9f, e.EnemyMelee != null ? e.EnemyMelee.MeleeDetectionDistance + 0.4f : 0f);
                if (Mathf.Abs(away.x) > Mathf.Min(reach, 4f) || Mathf.Abs(away.z) > 0.9f) continue;

                if (!_dodgeAt.TryGetValue(e, out float at))
                {
                    // Seen once per attack: it reacts like a person, late sometimes and not every time.
                    float chance = me.Stats.HealthRatio < LowHealth ? 0.8f : e.IsBossEnemy ? 0.7f : 0.5f;
                    at = Random.value < chance ? Time.time + Random.Range(0.1f, 0.28f) : float.MaxValue;
                    _dodgeAt[e] = at;
                }
                if (Time.time < at) continue;
                _dodgeAt[e] = float.MaxValue;
                if (me.Roll == null || !me.Roll.CanRoll || (me.Vault != null && me.Vault.canVault)) continue;

                var direction = new Vector3(Mathf.Abs(away.x) < 0.05f ? 1f : Mathf.Sign(away.x), 0f, 0f);
                if (!CanStand(me, me.transform.position + direction * 2f)) direction = -direction;
                _dodgeDirection = direction;
                _dodge.Tap(0.12f, 0.3f);
                StopHealing();
                Press2D(input, direction);
                input.isDodgeActionCalled = true;
                return true;
            }
            return false;
        }

        // ------------------------------------------------------------------
        // Revive P1
        // ------------------------------------------------------------------

        private static bool Revive(PlayerController me, PlayerController p1, bool p1Down, float threatDistance, PlayerInput input)
        {
            if (!p1Down || Plugin.DownedModeSetting.Value != DownedMode.Revive) return false;
            // Clear the area first, but not forever: in the arena they never stop coming.
            float clear = Time.time - _p1DownSince < 10f ? 2.6f : 1.4f;
            NearestThreat(p1.transform.position, out float threatToP1);
            if (_target != null && (threatToP1 < clear || threatDistance < 1.4f)) return false;

            StopHealing();
            var side = Mathf.Sign(me.transform.position.x - p1.transform.position.x);
            float distance = Flat(p1.transform.position - me.transform.position).magnitude;
            if (distance <= Mathf.Min(1.2f, Plugin.ReviveRange.Value * 0.8f)
                || (Downed.ReviveProgress(p1) > 0f && distance <= Plugin.ReviveRange.Value * 0.95f))
            {
                input.isInteractActionHold = true;
                return true;
            }
            Goal = p1.transform.position + new Vector3(side * 0.7f, 0f, 0f);
            _running = distance > 3f;
            return true;
        }

        // ------------------------------------------------------------------
        // Heal
        // ------------------------------------------------------------------

        private static bool Heal(PlayerController me, PlayerController p1, EnemyController threat, float threatDistance, PlayerInput input)
        {
            var healing = me.Healing;
            if (healing == null) return false;

            if (_healing)
            {
                bool interrupted = threatDistance < 1.6f || me.Stats.HealthRatio >= 0.95f || Time.time > _healingUntil;
                if (interrupted) { StopHealing(); return false; }
                // Attacks and stops have to finish first: keep pressing until it kneels down.
                bool started = me.Graphics.CurrentPlayingClip == ObjectAnimationsSO.ClipIdentifier.CROUCH_HEAL_START
                    || me.Graphics.CurrentPlayingClip == ObjectAnimationsSO.ClipIdentifier.CROUCH_HEAL_LOOP;
                _healStarted |= started;
                if (_healStarted && !started) { StopHealing(); return false; } // done, or knocked out of it
                input.isHealActionCalled = !started;
                input.isHealActionHold = true;
                return true;
            }

            // The medkits are shared: it only heals when it's in trouble, and the last one is P1's.
            if (me.Stats.HealthRatio > LowHealth || healing.MedkitCount < 2) return false;

            if (threatDistance > SafeHealDistance)
            {
                if (!_heal.Ready) return false;
                _healing = true;
                _healStarted = false;
                _healingUntil = Time.time + healing.totalHealingTime + 3f;
                _heal.Tap(0.15f, 2f);
                input.isHealActionCalled = true;
                input.isHealActionHold = true;
                return true;
            }

            // Too close to an enemy: step back for a moment, if there is a side with nobody on it.
            if (threat == null) return false;
            if (Time.time > _nextRetreatAt)
            {
                _nextRetreatAt = Time.time + 1f;
                float sign = me.transform.position.x >= threat.transform.position.x ? 1f : -1f;
                var spot = me.transform.position + new Vector3(sign * 4f, 0f, 0f);
                if (!SideIsClear(me, sign) || !CanStand(me, spot)) return false;
                _retreatTo = spot;
                _retreatUntil = Time.time + RetreatTime;
                _nextRetreatAt = _retreatUntil + 5f;
            }
            if (Time.time > _retreatUntil) return false;
            Goal = _retreatTo;
            _running = true;
            return true;
        }

        private static bool SideIsClear(PlayerController me, float sign)
        {
            foreach (var e in Enemies())
            {
                if (!IsThreat(e)) continue;
                float ahead = (e.transform.position.x - me.transform.position.x) * sign;
                if (ahead > -0.2f && ahead < 5f) return false;
            }
            return true;
        }

        private static void StopHealing()
        {
            _healing = false;
            _heal.Release();
        }

        // ------------------------------------------------------------------
        // Shoot
        // ------------------------------------------------------------------

        private const float AimTime = 0.6f;
        private const float MinShotDistance = 2.8f;
        private const float MaxShotDistance = 9f;

        /// <summary>
        /// Bullets are scarce, so the gun is only for enemies that fists don't answer: the ones
        /// shooting back from a distance and the ones it has no way to reach.
        /// </summary>
        private static bool Shoot(PlayerController me, PlayerController p1, float threatDistance, PlayerInput input)
        {
            var gun = me.Inventory != null ? me.Inventory.CurrentRangedWeapon : null;
            bool cornered = threatDistance < 1.8f;
            if (gun == null || gun.BulletAmount <= 0 || cornered || !IsThreat(_mark) || _mark.Stats.KnockedDown) _mark = null;
            if (gun == null || gun.BulletAmount <= 0 || cornered) return false;

            if (_mark == null)
            {
                if (Time.time < _nextShotAt) return false;
                _nextShotAt = Time.time + 0.4f;
                _mark = PickMark(me, p1);
                if (_mark == null) return false;
                _aimSince = Time.time;
                _fired = false;
            }

            StandUp(me, input);
            var direction = Flat(_mark.transform.position - me.transform.position).normalized;
            input.isAiming = true;
            AimX(input) = direction.x;
            AimZ(input) = direction.z;
            float aiming = Time.time - _aimSince;
            if (aiming >= AimTime && aiming < AimTime + 0.12f)
            {
                input.isShootActionCalled = true;
                _fired = true;
            }
            else if (aiming >= AimTime + 0.4f)
            {
                _mark = null;
                _nextShotAt = Time.time + (_fired ? Random.Range(1.5f, 3f) : 0.5f);
            }
            return true;
        }

        private static EnemyController PickMark(PlayerController me, PlayerController p1)
        {
            EnemyController best = null;
            float bestDistance = MaxShotDistance;
            var toP1 = Flat(p1.transform.position - me.transform.position);
            foreach (var e in Enemies())
            {
                if (!IsThreat(e) || e.Stats.KnockedDown) continue;
                var to = Flat(e.transform.position - me.transform.position);
                float distance = to.magnitude;
                if (distance < MinShotDistance || distance > bestDistance) continue;
                bool shooter = e.Inventory != null && e.Inventory.CurrentRangedWeapon != null;
                bool unreachable = (e == _cantReach && Time.time < _cantReachUntil) || !CanStand(me, e.transform.position);
                if (!shooter && !unreachable) continue;
                if (toP1.magnitude < distance && Vector3.Angle(toP1, to) < 12f) continue; // P1 is in the way
                best = e;
                bestDistance = distance;
            }
            return best;
        }

        // ------------------------------------------------------------------
        // Fight
        // ------------------------------------------------------------------

        private static bool Fight(PlayerController me, PlayerController p1, PlayerInput input)
        {
            if (_target == null) return false;
            var melee = me.PlayerMelee;
            if (melee == null) return false;
            StandUp(me, input);

            var to = Flat(_target.transform.position - me.transform.position);
            bool inReach = Mathf.Abs(to.x) <= AttackReachX && Mathf.Abs(to.z) <= AttackReachZ;
            _running = to.magnitude > RunStart || (_running && to.magnitude > RunStop);

            // Knocked down enemies can't be hit: it backs off a little and waits for them to get up,
            // or hits anyway if the game takes too long to say they did.
            if (!_target.Stats.KnockedDown) _targetDownSince = -1f;
            else if (_targetDownSince < 0f) _targetDownSince = Time.time;
            bool wait = _targetDownSince >= 0f && Time.time - _targetDownSince < MaxDownWait && !melee.attackInExecution;

            bool tooClose = Mathf.Abs(to.x) < TooCloseX && !melee.attackInExecution && _light.Ready;

            if (!inReach || wait || tooClose)
            {
                Goal = ApproachPoint(me, p1);
                return true;
            }

            // In reach: face it and fight.
            Press2D(input, new Vector3(Mathf.Abs(to.x) < 0.02f ? 0f : Mathf.Sign(to.x) * 0.01f, 0f, 0f));
            _running = false;

            if (melee.IsAdrenalineUnlocked && melee.adrenalineState == AdrenalineState.Full && _special.Ready
                && (_target.IsBossEnemy || ThreatsAround(me.transform.position, 3f) >= 2))
            {
                _special.Tap(0.15f, 3f);
            }
            else if (!_special.Down && Time.time >= _restUntil && _light.Ready && _heavy.Ready && _weapon.Ready)
            {
                bool finish = _hits >= _comboLength;
                if (finish && !melee.IsHeavyAttackInCooldown) _heavy.Tap(0.12f, 0.25f);
                else if (_hits == 0 && me.PlayerInventory != null && me.PlayerInventory.MeleeWeaponAvailable && Random.value < 0.5f)
                    _weapon.Tap(0.12f, 0.25f);
                else _light.Tap(0.12f, Random.Range(0.08f, 0.18f));

                if (finish)
                {
                    // Breathes between combos, so P1 still has something to hit.
                    _hits = 0;
                    _comboLength = Random.Range(2, 5);
                    _restUntil = Time.time + Random.Range(0.45f, 1f);
                }
                else _hits++;
            }

            input.isSpecialAttackCalled = _special.Down;
            input.isLightAttackActionCalled = _light.Down;
            input.isHeavyAttackActionCalled = _heavy.Down;
            input.isWeaponAttackCalled = _weapon.Down;
            return true;
        }

        /// <summary>A spot at arm's length of the target, on the side P1 isn't using.</summary>
        private static Vector3 ApproachPoint(PlayerController me, PlayerController p1)
        {
            var enemy = _target.transform.position;
            float offset = _targetDownSince >= 0f && Time.time - _targetDownSince < MaxDownWait ? StandOffX + 0.6f : StandOffX;
            float side = me.transform.position.x < enemy.x ? -1f : 1f;
            var spot = enemy + new Vector3(side * offset, 0f, 0f);
            var other = enemy + new Vector3(-side * offset, 0f, 0f);
            bool taken = Flat(p1.transform.position - spot).magnitude < 0.9f;
            if ((taken || !CanStand(me, spot)) && CanStand(me, other)) return other;
            return spot;
        }

        private static int ThreatsAround(Vector3 at, float radius)
        {
            int count = 0;
            var enemies = Enemies();
            if (enemies == null) return 0;
            foreach (var e in enemies)
                if (IsThreat(e) && Flat(e.transform.position - at).magnitude <= radius) count++;
            return count;
        }

        // ------------------------------------------------------------------
        // Follow P1
        // ------------------------------------------------------------------

        private static void Follow(PlayerController me, PlayerController p1, PlayerInput input)
        {
            _hits = 0;
            var toMe = Flat(me.transform.position - p1.transform.position);

            // Sneak when P1 sneaks.
            if (me.Input.isCrouching != p1.Input.isCrouching && _crouch.Ready) _crouch.Tap(0.1f, 0.9f);
            input.isCrouchActionCalled = _crouch.Down;

            // Stay on the side it already is; only change when P1 walks well past it.
            if (Mathf.Abs(toMe.x) > 1f) _side = Mathf.Sign(toMe.x);
            var spot = p1.transform.position + new Vector3(_side * FollowSide, 0f, -FollowDepth);
            if (!CanStand(me, spot)) spot = p1.transform.position + new Vector3(-_side * FollowSide, 0f, -FollowDepth);
            if (!CanStand(me, spot)) spot = p1.transform.position;

            float distance = Flat(spot - me.transform.position).magnitude;
            _following = distance > FollowStart || (_following && distance > FollowStop);
            if (!_following) { _running = false; return; }

            bool p1Runs = p1.PlayerMovement != null && p1.PlayerMovement.IsRunning;
            _running = distance > (p1Runs ? 2.5f : RunStart) || (_running && distance > (p1Runs ? 1f : RunStop));
            Goal = spot;
        }

        // ------------------------------------------------------------------
        // Movement
        // ------------------------------------------------------------------

        private static void Walk(PlayerController me, PlayerInput input)
        {
            if (Goal == null) return;
            var to = Flat(Goal.Value - me.transform.position);
            if (to.magnitude < 0.12f) { Goal = null; return; }
            Press2D(input, to.normalized);
            input.isRunActionHold = me.Vault != null && me.Vault.canVault
                ? ShouldVault(me, Goal.Value)
                : _running && !me.Input.isCrouching;
        }

        /// <summary>Stands up from sneaking (a fight started).</summary>
        private static void StandUp(PlayerController me, PlayerInput input)
        {
            if (me.Input.isCrouching && _crouch.Ready) _crouch.Tap(0.1f, 0.9f);
            input.isCrouchActionCalled = _crouch.Down;
        }

        /// <summary>Wants to get to P1 but can't (ledge, closed gap): brought next to them.</summary>
        private static void CheckStuck(PlayerController me, PlayerController p1)
        {
            bool blocked = Goal != null && Flat(me.transform.position - _stuckAt).magnitude < 0.5f
                && (me.PlayerMelee == null || !me.PlayerMelee.attackInExecution);
            if (!blocked)
            {
                _stuckAt = me.transform.position;
                _stuckSince = Time.time;
                return;
            }
            if (Time.time - _stuckSince < StuckTime) return;
            _stuckSince = Time.time;
            if (_target != null)
            {
                _cantReach = _target;
                _cantReachUntil = Time.time + 5f;
            }
            _target = null;
            _retargetAt = 0f;
            if (Flat(p1.transform.position - me.transform.position).magnitude > 4f || !CanStand(me, p1.transform.position)) CoopManager.TeleportNear(me, p1);
        }

        /// <summary>Can it walk there? (The game's check fails with an error where there is no ground at all.)</summary>
        private static bool CanStand(PlayerController me, Vector3 spot)
        {
            try { return Helpers.ValidateReachable(me.transform.position, spot); }
            catch (System.NullReferenceException) { return false; }
        }

        /// <summary>
        /// Running or dodging next to a ledge or window climbs over it: only when that leads to
        /// <paramref name="goal"/> and there is no way around.
        /// </summary>
        private static bool ShouldVault(PlayerController me, Vector3 goal)
        {
            var point = me.Vault != null && me.Vault.canVault ? me.Vault.closestVaultPoint : null;
            if (point == null || CanStand(me, goal)) return false;
            float across = point.transform.position.x + point.DestinationOffset.x - me.transform.position.x;
            return Mathf.Sign(across) == Mathf.Sign(goal.x - me.transform.position.x);
        }

        private static void Press2D(PlayerInput input, Vector3 direction)
        {
            MoveX(input) = direction.x;
            MoveZ(input) = direction.z;
        }

        private static Vector3 Flat(Vector3 v) => new Vector3(v.x, 0f, v.z);
    }

    /// <summary>The AI fills P2's input right after the game would read the controller.</summary>
    [HarmonyPatch(typeof(PlayerInput), nameof(PlayerInput.OnUpdate))]
    internal static class PlayerInput_BrainInput
    {
        private static bool _failed;

        private static void Postfix(PlayerInput __instance)
        {
            if (!P2Brain.Enabled || CoopState.P2 == null || __instance != CoopState.P2.Input) return;
            try { P2Brain.Think(CoopState.P2); }
            catch (System.Exception e)
            {
                if (!_failed) Plugin.Log.LogError($"AI partner: {e}");
                _failed = true;
            }
        }
    }

    /// <summary>
    /// A person steers around obstacles; the AI hands its destination to the game's own pathfinding
    /// (what enemies use) instead of pushing the stick straight at it.
    /// </summary>
    [HarmonyPatch(typeof(PlayerMovement), "HandleInput")]
    internal static class PlayerMovement_BrainPath
    {
        private static Vector3 _lastPosition;

        private static bool Prefix(PlayerMovement __instance)
        {
            if (!P2Brain.Enabled || P2Brain.Goal == null) return true;
            var me = CoopState.P2;
            if (me == null || __instance != me.PlayerMovement || !me.Input.enabled || !__instance.enabled || !me.Input.AnyMove) return true;
            if (!__instance.TryMoveToPosition(P2Brain.Goal.Value)) return true;

            // Look where it is really going, which on a detour isn't straight at the goal.
            var moved = me.transform.position - _lastPosition;
            _lastPosition = me.transform.position;
            moved.y = 0f;
            var look = me.Input.MoveDirection;
            if (moved.magnitude > 0.01f && moved.magnitude < 1f && Mathf.Abs(moved.x) > Mathf.Abs(moved.z) * 0.3f) look = moved.normalized;
            __instance.ForceLookDirection(look);
            __instance.lastMoveDirection = look;
            return false;
        }
    }

    /// <summary>Doors and items are P1's: the AI doesn't look for things to use.</summary>
    [HarmonyPatch(typeof(PlayerInteraction), nameof(PlayerInteraction.OnFixedUpdate))]
    internal static class PlayerInteraction_BrainSkip
    {
        private static bool Prefix(PlayerInteraction __instance) => !P2Brain.Enabled || !CoopState.IsP2(__instance);
    }
}
