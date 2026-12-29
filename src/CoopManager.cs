using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Odaclick.TWD.Agents.Components.Stats;
using Odaclick.TWD.Agents.Players;
using Odaclick.TWD.Agents.Players.Components;
using Odaclick.TWD.Cameras;
using Odaclick.TWD.InGameSequences;
using Odaclick.TWD.Services;
using Odaclick.TWD.Services.Camera;
using Odaclick.TWD.Services.CharacterSelection;
using Odaclick.TWD.Services.SceneNames;
using Rewired;
using UnityEngine;
using UnityEngine.SceneManagement;

using PlayerController = Odaclick.TWD.Agents.Players.PlayerController;

namespace WalkWithMe
{
    /// <summary>Drives the Player 2 lifecycle: spawn, camera, leash, death and HUD.</summary>
    internal class CoopManager : MonoBehaviour
    {
        private static readonly AccessTools.FieldRef<PlayerInput, Player> InputPlayer =
            AccessTools.FieldRefAccess<PlayerInput, Player>("_player");
        private static readonly AccessTools.FieldRef<PlayerInput, List<InputBufferSystem>> InputBuffer =
            AccessTools.FieldRefAccess<PlayerInput, List<InputBufferSystem>>("_inputBuffer");
        private static readonly AccessTools.FieldRef<MultiCameraService, Transform> CameraTarget =
            AccessTools.FieldRefAccess<MultiCameraService, Transform>("_target");

        private bool _coopEnabled;
        private bool _busy;
        private bool _p2WasInIgs;
        private bool _diagnosticsLogged;
        private float _respawnAt = -1f;
        private PlayableCharacter _p2Character = PlayableCharacter.NONE;
        private int _p2Skin;
        private Player _p2Rewired;
        private Transform _cameraTarget;
        private PlayerController _lastP1;
        private static string _status = "";
        private static float _statusUntil;

        private static PlayerController P2 => CoopState.P2;

        internal static CoopManager Instance { get; private set; }

        internal bool CoopEnabled => _coopEnabled;

        /// <summary>Called from the pause menu: start co-op with this controller for P2, or the AI partner if null.</summary>
        internal void Join(Joystick joy, PlayableCharacter character = PlayableCharacter.NONE, int skin = 0)
        {
            if (_coopEnabled) return;
            P2Brain.Enabled = joy == null;
            CoopInput.PreferredJoystick = joy;
            if (character != PlayableCharacter.NONE) _p2Character = character;
            _p2Skin = skin;
            Toggle(GetP1());
        }

        /// <summary>Called from the pause menu: P2 leaves.</summary>
        internal void Leave()
        {
            if (_coopEnabled) Toggle(GetP1());
        }

        internal static bool GameplayReady => IsGameplayReady(GetP1());

        internal static PlayerController P1 => GetP1();

        /// <summary>Characters P2 can play: every playable character except P1's.</summary>
        internal static IEnumerable<PlayableCharacter> SelectableCharacters()
        {
            var css = TryService<CharacterSelectionService>();
            var p1 = GetP1();
            return AllCharacters.Where(c => (p1 == null || c != p1.character) && css?.playableCharacters?.GetPlayer(c) != null);
        }

        private void Awake()
        {
            Instance = this;
            var go = new GameObject("WalkWithMe_CameraTarget");
            go.transform.SetParent(transform, false);
            _cameraTarget = go.transform;
            Downed.Host = this;
        }

        // ------------------------------------------------------------------
        // Safe access to game services (they may not exist in the main menu)
        // ------------------------------------------------------------------

        private static T TryService<T>() where T : BaseService
        {
            try { return ServiceLocator.Get<T>(); } catch { return null; }
        }

        private static PlayerController GetP1()
        {
            var pc = TryService<CharacterSelectionService>()?.PlayerObject;
            return pc != null ? pc : null; // treat destroyed Unity objects as null
        }

        private static bool IsGameplayReady(PlayerController p1)
        {
            if (p1 == null || p1.Stats == null || !p1.Stats.IsAlive) return false;
            if (!CameraStartingPointSnap.IS_SNAP_READY) return false;
            var scenes = TryService<SceneManagerService>();
            if (scenes != null && (scenes.IsLoadingScene || scenes.IsCompletingLevel)) return false;
            return true;
        }

        // ------------------------------------------------------------------
        // Main loop
        // ------------------------------------------------------------------

        private void Update()
        {
            var p1 = GetP1();
            PartnerPrompt.Tick();
            JoinPrompt.Tick();
            CharacterPicker.Tick();

            // New level / reloaded checkpoint: a fresh P1 exists, so a pending game over is done.
            if (p1 != null && p1 != _lastP1)
            {
                _lastP1 = p1;
                Downed.AllowDeath = false;
            }

            if (!_diagnosticsLogged && p1 != null && ReInput.isReady)
            {
                _diagnosticsLogged = true;
                CoopInput.LogDiagnostics();
            }


            P2NumberLock.Tick();

            if (!_coopEnabled || _busy) return;

            HandlePause(p1);
            P2Dialogue.Tick(TryService<Odaclick.TWD.Services.UI.UIService>(), _p2Rewired);

            bool p2Alive = P2 != null;
            bool igs = InGameSequence.IGS_PLAYING;

            // P2 is gone (scene change) or died and the respawn delay has elapsed.
            if (!p2Alive && IsGameplayReady(p1) && !igs && Time.time >= _respawnAt)
            {
                StartCoroutine(SpawnP2(p1));
                return;
            }
            if (!p2Alive) return;

            // Cutscenes: get everyone up, freeze P2, and bring it back next to P1 when they end.
            if (igs != _p2WasInIgs)
            {
                _p2WasInIgs = igs;
                if (igs && Downed.AnyDowned) Downed.ReviveAll(p1);
                P2.Input.active = !igs;
                if (igs) P2.Input.ClearInputs();
                else if (p1 != null) TeleportNear(P2, p1);
            }

            // P2 normally goes "downed" instead of dying; this covers instant kills.
            if (P2.Stats.IsDead)
            {
                StartCoroutine(HandleP2Death());
                return;
            }

            Downed.Tick();
            FinishLostVault(P2);
            if (_teleportAfterVault && !P2.Vault.isVaulting)
            {
                _teleportAfterVault = false;
                if (p1 != null) TeleportNear(P2, p1);
            }

            // Leash: the shared camera opens up when the players separate (SharedZoom), so P2 is only
            // brought back when too far away AND the camera can no longer show both. Disabled while
            // someone is down, so the standing player can reach a checkpoint or fight on their own.
            bool lost = !igs && !Downed.AnyDowned && p1 != null
                && Vector3.Distance(p1.transform.position, P2.transform.position) > Plugin.LeashDistance.Value
                && !(IsOnScreen(p1) && IsOnScreen(P2));
            _lostFor = lost ? _lostFor + Time.deltaTime : 0f;
            if (_lostFor > LostGrace)
            {
                _lostFor = 0f;
                TeleportNear(P2, p1);
            }
        }

        private const float LostGrace = 1f;
        private float _lostFor;

        private static bool IsOnScreen(PlayerController pc)
        {
            var cam = Camera.main;
            if (cam == null) return true;
            var v = cam.WorldToViewportPoint(pc.transform.position + Vector3.up);
            return v.z > 0f && v.x > 0f && v.x < 1f && v.y > 0f && v.y < 1f;
        }

        private void LateUpdate()
        {
            P2Hud.Tick(_coopEnabled ? P2 : null);
            GameHud.Tick(_coopEnabled, P2);
            P2FindPlayer.Tick(_coopEnabled ? P2 : null);
            var cam = TryService<MultiCameraService>();
            if (cam == null) return;
            var p1 = GetP1();
            if (p1 == null || p1.CustomCameraTarget == null) return;

            var p1Target = p1.CustomCameraTarget.transform;
            bool useShared = _coopEnabled && P2 != null && !InGameSequence.IGS_PLAYING;

            if (useShared)
            {
                SharedZoom.Attach(cam.currentCamera != null ? cam.currentCamera : SharedZoom.ActiveCamera());
                // Follow whoever is standing; the midpoint when both are.
                float weight = Plugin.CameraP2Weight.Value;
                if (Downed.IsDowned(p1) && !Downed.IsDowned(P2)) weight = 1f;
                else if (Downed.IsDowned(P2) && !Downed.IsDowned(p1)) weight = 0f;
                _cameraTarget.position = Vector3.Lerp(p1Target.position, P2.transform.position, weight);
                _cameraTarget.rotation = p1Target.rotation;
                if (CameraTarget(cam) != _cameraTarget)
                {
                    cam.SetNewTarget(_cameraTarget);
                    cam.SetTargetForAllCameras();
                }
            }
            else if (CameraTarget(cam) == _cameraTarget)
            {
                cam.SetNewTarget(p1Target);
                cam.SetTargetForAllCameras();
            }
        }

        // ------------------------------------------------------------------
        // Join / leave / switch character
        // ------------------------------------------------------------------

        private void Toggle(PlayerController p1)
        {
            if (_busy) return;
            if (_coopEnabled)
            {
                _coopEnabled = false;
                if (Downed.IsDowned(p1)) Downed.Revive(p1);
                DespawnP2();
                _lentJoystick = null; // ReleaseJoystick hands it to P1 for good
                CoopInput.ReleaseJoystick(_p2Rewired);
                _p2Rewired = null;
                P2Brain.Enabled = false;
                Notify("P2 left.");
                return;
            }

            if (!IsGameplayReady(p1)) { Notify("Start a level before calling P2."); return; }
            _coopEnabled = true;
            _respawnAt = -1f;
            StartCoroutine(SpawnP2(p1));
        }

        private static readonly PlayableCharacter[] AllCharacters =
            Enum.GetValues(typeof(PlayableCharacter)).Cast<PlayableCharacter>().Where(c => c != PlayableCharacter.NONE).ToArray();

        private static PlayableCharacter NextCharacter(PlayableCharacter current, PlayableCharacter p1Character)
        {
            var css = TryService<CharacterSelectionService>();
            int start = Array.IndexOf(AllCharacters, current);
            for (int i = 1; i <= AllCharacters.Length; i++)
            {
                var c = AllCharacters[(start + i + AllCharacters.Length) % AllCharacters.Length];
                if (c == p1Character) continue;
                if (css?.playableCharacters?.GetPlayer(c) != null) return c;
            }
            return p1Character;
        }

        // ------------------------------------------------------------------
        // Spawn
        // ------------------------------------------------------------------

        private IEnumerator SpawnP2(PlayerController p1)
        {
            _busy = true;
            try
            {
                var css = TryService<CharacterSelectionService>();
                if (css == null || p1 == null) yield break;

                if (_p2Character == PlayableCharacter.NONE || _p2Character == p1.character)
                    _p2Character = NextCharacter(_p2Character, p1.character);

                var prefab = css.playableCharacters.GetPlayer(_p2Character);
                if (prefab == null) { Notify($"Prefab for {_p2Character} not found."); _coopEnabled = false; yield break; }

                if (_p2Rewired == null)
                {
                    _p2Rewired = CoopInput.GetP2Player();
                    if (P2Brain.Enabled) CoopInput.UseNoController(_p2Rewired);
                    else if (!CoopInput.AssignJoystick(_p2Rewired))
                    {
                        Notify("Connect a controller for P2.");
                        _p2Rewired = null;
                        _coopEnabled = false;
                        yield break;
                    }
                }

                Vector3 pos = SpawnPositionNear(p1);

                // Instantiate under an inactive parent so we can flag it as an actor BEFORE Awake runs.
                var holder = new GameObject("WalkWithMe_SpawnHolder");
                holder.SetActive(false);
                var p2 = Instantiate(prefab, pos, p1.transform.rotation, holder.transform);
                p2.name = $"CoopP2_{_p2Character}";
                p2.isActor = true;
                InputPlayer(p2.Input) = _p2Rewired;
                CoopState.P2 = p2;

                if (p1.transform.parent != null) p2.transform.SetParent(p1.transform.parent, true);
                else
                {
                    p2.transform.SetParent(null, true);
                    SceneManager.MoveGameObjectToScene(p2.gameObject, p1.gameObject.scene);
                }
                Destroy(holder);

                // Wait for Awake/Start and the components' Initialize calls.
                yield return null;
                yield return null;
                if (p2 == null) yield break;

                // PlayerInput.OnEnable ran before Initialize (no _MainController yet):
                // toggle it so the actions get registered, now with the isActor patch in place.
                InputBuffer(p2.Input)?.Clear();
                p2.Input.enabled = false;
                p2.Input.enabled = true;
                p2.Input.active = !InGameSequence.IGS_PLAYING;
                _p2WasInIgs = InGameSequence.IGS_PLAYING;

                // Full health, independent from the save file.
                var stats = p2.PlayerStats;
                PlayerStats_HealthGet.CurrentHealth(stats) = stats.baseStats.TotalHealth;
                stats.OnHealthPercentageChanged?.Invoke(stats.HealthRatio);

                P2Gear.Restore(p2);

                p2.Movement.TryTeleportToPosition(pos);
                if (p2.PlayerSkin != null) p2.PlayerSkin.ReplaceSkin(_p2Skin);

                Plugin.Log.LogInfo($"P2 spawned as {_p2Character} (health {stats.CurrentHealthDataSource}/{stats.baseStats.TotalHealth}, faction {p2.faction}).");
                Notify(P2Brain.Enabled ? $"{_p2Character} is with you." : $"P2 joined as {_p2Character}.");
            }
            finally
            {
                _busy = false;
            }
        }

        private static Vector3 SpawnPositionNear(PlayerController p1)
        {
            var t = p1.transform;
            return t.position - t.forward * 1.2f + t.right * 1.2f;
        }

        // ------------------------------------------------------------------
        // Pause: P2 can pause with Start, and both players can use the pause menu
        // ------------------------------------------------------------------

        private const int PauseAction = 18; // Rewired action the game reads for pause

        /// <summary>P2's controller, lent to Rewired player 0 while the pause menu is open.</summary>
        private Joystick _lentJoystick;

        private static readonly AccessTools.FieldRef<Odaclick.TWD.Services.UI.UIService, Odaclick.TWD.UI.Menu.GamePause.UIMenuGamePause> PauseMenuField =
            AccessTools.FieldRefAccess<Odaclick.TWD.Services.UI.UIService, Odaclick.TWD.UI.Menu.GamePause.UIMenuGamePause>("_menuPause");

        private void HandlePause(PlayerController p1)
        {
            var ui = TryService<Odaclick.TWD.Services.UI.UIService>();
            if (ui == null) return;
            // Not through ui.MenuPause: in a level where the menu wasn't used yet, that creates it already open.
            var menu = PauseMenuField(ui);
            bool open = menu != null && menu.gameObject.activeInHierarchy;
            bool canOpen = menu == null || menu.AllowInput;

            // P2 presses Start: open the game's pause menu, like P1's Start does.
            if (!open && _lentJoystick == null && P2 != null && _p2Rewired != null && CoopInput.P2Joystick != null
                && !InGameSequence.IGS_PLAYING && !CharacterPicker.IsOpen && canOpen && IsGameplayReady(p1)
                && _p2Rewired.GetButtonDown(PauseAction))
            {
                LendJoystick();
                ui.MenuPause.gameObject.SetActive(true);
                open = true;
            }

            // A downed P1's own logic is frozen, pause button included: do it here.
            if (!open && _lentJoystick == null && Downed.IsDowned(p1)
                && !InGameSequence.IGS_PLAYING && !CharacterPicker.IsOpen && canOpen && IsGameplayReady(p1)
                && CoopInput.P1.GetButtonDown(PauseAction))
            {
                ui.MenuPause.gameObject.SetActive(true);
                open = true;
            }

            // The menu only listens to Rewired player 0: lend it P2's controller while it is open.
            if (open && _lentJoystick == null && CoopInput.P2Joystick != null) LendJoystick();
            else if (!open && _lentJoystick != null) ReturnJoystick();
        }

        private void LendJoystick()
        {
            var joy = CoopInput.P2Joystick;
            if (joy == null) return;
            var p0 = ReInput.players.GetPlayer(0);
            p0.controllers.AddController(joy, true);

            // Match the map state P1's controllers have right now (UI maps on while the menu is open).
            var enabledCategories = new HashSet<int>(p0.controllers.maps.GetAllMaps()
                .Where(m => m.enabled && !(m.controllerType == ControllerType.Joystick && m.controllerId == joy.id))
                .Select(m => m.categoryId));
            foreach (var map in p0.controllers.maps.GetMaps(ControllerType.Joystick, joy.id) ?? Enumerable.Empty<ControllerMap>())
                map.enabled = enabledCategories.Contains(map.categoryId);

            _lentJoystick = joy;
        }

        private void ReturnJoystick()
        {
            var joy = _lentJoystick;
            _lentJoystick = null;
            GiveBackJoystick(joy);
        }

        /// <summary>Returns P2's controller after it was lent to Rewired player 0 for a menu.</summary>
        internal void GiveBackJoystick(Joystick joy)
        {
            if (!_coopEnabled || _p2Rewired == null || joy == null || !ReInput.controllers.Joysticks.Contains(joy)) return;
            CoopInput.PreferredJoystick = joy;
            CoopInput.AssignJoystick(_p2Rewired);
            if (P2 != null && P2.Input != null) P2.Input.ClearInputs(); // don't carry the menu's last press into gameplay
        }

        private static readonly AccessTools.FieldRef<Odaclick.TWD.Agents.Components.AgentVault, Vector3> VaultTarget =
            AccessTools.FieldRefAccess<Odaclick.TWD.Agents.Components.AgentVault, Vector3>("_vaultTargetPos");
        private const float MaxVaultTime = 3f;
        private static bool _teleportAfterVault;
        private float _vaultingSince = -1f;

        /// <summary>
        /// A vault moves the character in a straight line until it reaches the other side. If something
        /// moves it meanwhile it never does, and flies out of the level: put it on the other side.
        /// </summary>
        private void FinishLostVault(PlayerController pc)
        {
            if (pc.Vault == null || !pc.Vault.isVaulting) { _vaultingSince = -1f; return; }
            if (_vaultingSince < 0f) _vaultingSince = Time.time;
            if (Time.time - _vaultingSince < MaxVaultTime || !pc.Vault.isMoving) return;
            _vaultingSince = Time.time;
            pc.transform.position = VaultTarget(pc.Vault);
        }

        internal static void TeleportNear(PlayerController p2, PlayerController p1)
        {
            // Not in the middle of a vault (see FinishLostVault): as soon as it lands.
            if (p2 == P2 && p2.Vault != null && p2.Vault.isVaulting) { _teleportAfterVault = true; return; }
            var pos = SpawnPositionNear(p1);
            if (!p2.Movement.TryTeleportToPosition(pos))
                p2.Movement.TryTeleportToPosition(p1.transform.position);
        }

        private void DespawnP2()
        {
            if (P2 != null)
            {
                P2Gear.Carry(P2);
                Downed.Forget(P2);
                Destroy(P2.gameObject);
            }
            CoopState.P2 = null;
        }

        private IEnumerator HandleP2Death()
        {
            _busy = true;
            Notify($"P2 is down! Back in {Plugin.RespawnDelay.Value:0}s.");
            yield return new WaitForSeconds(3f);
            DespawnP2();
            _respawnAt = Time.time + Mathf.Max(0f, Plugin.RespawnDelay.Value - 3f);
            _busy = false;
        }

        // ------------------------------------------------------------------
        // Simple HUD (IMGUI)
        // ------------------------------------------------------------------

        internal static void Notify(string msg, PlayerController at = null)
        {
            Plugin.Log.LogInfo(msg);
            // Game-style floating text over the player it is about; overlay only as a fallback.
            if (GameHud.ShowMessage(msg, at ?? P2 ?? GetP1())) return;
            _status = msg;
            _statusUntil = Time.unscaledTime + 4f;
        }

        private GUIStyle _style;

        private void OnGUI()
        {
            if (_style == null)
                _style = new GUIStyle(GUI.skin.box) { fontSize = 18, alignment = TextAnchor.MiddleLeft, padding = new RectOffset(12, 12, 6, 6) };

            // P2's health and weapons are shown by P2Hud (copies of the game's HUD).
            if (Time.unscaledTime < _statusUntil)
                GUI.Box(new Rect((Screen.width - 520) / 2f, 20f, 520, 34), _status, _style);

            // P2's interaction hint and downed prompts are drawn by GameHud with the game's HUD.
        }

        private GUIStyle _downedStyle;

        /// <summary>Label, revive progress bar and hint above each downed player.</summary>
        private void DrawDownedPlayers()
        {
            if (!Downed.AnyDowned || InGameSequence.IGS_PLAYING) return;
            var cam = Camera.main;
            if (cam == null) return;
            if (_downedStyle == null)
                _downedStyle = new GUIStyle(GUI.skin.box) { fontSize = 16, alignment = TextAnchor.MiddleCenter, wordWrap = true };

            foreach (var pc in Downed.DownedPlayers)
            {
                Vector3 sp = cam.WorldToScreenPoint(pc.transform.position + Vector3.up * 1.6f);
                if (sp.z <= 0f) continue;
                string who = CoopState.IsP2(pc) ? "P2" : "P1";
                string partner = CoopState.IsP2(pc) ? "P1" : "P2";

                string text;
                switch (Plugin.DownedModeSetting.Value)
                {
                    case DownedMode.Revive: text = $"{who} DOWN\n{partner}: hold Interact to revive"; break;
                    case DownedMode.Checkpoint: text = $"{who} DOWN\nuntil next checkpoint"; break;
                    default:
                        float left = Mathf.Max(0f, Plugin.RespawnDelay.Value - Downed.TimeDown(pc));
                        text = $"{who} DOWN\nback in {left:0}s"; break;
                }

                var rect = new Rect(sp.x - 120f, Screen.height - sp.y - 30f, 240f, 48f);
                GUI.Box(rect, text, _downedStyle);

                float progress = Downed.ReviveProgress(pc);
                if (progress > 0f)
                {
                    var bg = new Rect(rect.x, rect.yMax + 2f, rect.width, 8f);
                    GUI.DrawTexture(bg, Texture2D.whiteTexture, ScaleMode.StretchToFill, false, 0, new Color(0f, 0f, 0f, 0.6f), 0, 0);
                    GUI.DrawTexture(new Rect(bg.x, bg.y, bg.width * progress, bg.height), Texture2D.whiteTexture, ScaleMode.StretchToFill, false, 0, new Color(0.3f, 0.85f, 0.3f), 0, 0);
                }
            }
        }

        private GUIStyle _promptStyle;

        /// <summary>Prompt above P2's head when there is something to interact with.</summary>
        private void DrawP2InteractionPrompt()
        {
            if (!_coopEnabled || P2 == null || P2.Interaction == null || InGameSequence.IGS_PLAYING) return;
            var target = P2.Interaction.selectedInteractable;
            if (target == null || (target as UnityEngine.Object) == null) return;

            var cam = Camera.main;
            if (cam == null) return;
            Vector3 sp = cam.WorldToScreenPoint(P2.transform.position + Vector3.up * 2.3f);
            if (sp.z <= 0f) return;

            string verb;
            switch (P2.Interaction.GetInteractableType(target))
            {
                case InteractionType.PICK: verb = "pick up"; break;
                case InteractionType.SEARCH: verb = "search"; break;
                default: verb = "use"; break;
            }

            if (_promptStyle == null)
                _promptStyle = new GUIStyle(GUI.skin.box) { fontSize = 16, alignment = TextAnchor.MiddleCenter };
            var rect = new Rect(sp.x - 70f, Screen.height - sp.y - 16f, 140f, 30f);
            GUI.Box(rect, $"P2: {verb}", _promptStyle);
        }
    }
}
