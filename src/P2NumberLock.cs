using System;
using System.Linq;
using HarmonyLib;
using Odaclick.TWD.Agents;
using Odaclick.TWD.InGameSequences;
using Odaclick.TWD.Services;
using Odaclick.TWD.Services.UI;
using Odaclick.TWD.UI.Menu.GamePause;
using Odaclick.TWD.UI.Menu.Inventory;
using Odaclick.TWD.UI.Menu.NumberLock;
using Odaclick.TWD.Utilities;
using Rewired;
using UnityEngine;
using UnityEngine.Events;
using PlayerController = Odaclick.TWD.Agents.Players.PlayerController;

namespace TWDLocalCoop
{
    /// <summary>
    /// Number locks opened by P2 are operated by P2. The game's menus only listen to Rewired player 0
    /// (P1), so P2's controller is lent to it with nothing but the menu buttons enabled, while P1's
    /// own controls stay in gameplay: P1 can keep fighting while P2 enters the code.
    /// </summary>
    internal static class P2NumberLock
    {
        private const int UICategory = 3;
        private const float ReleaseTimeout = 1f;

        private static UIMenuNumberLock _menu;
        private static PlayerController _p2;
        private static Joystick _joystick;
        private static bool _lent;
        private static float _closedAt = -1f; // >= 0: closed, waiting for P2 to let go of the button

        /// <summary>P2 has a number lock open.</summary>
        internal static bool Open => _menu != null && _closedAt < 0f;

        internal static void Begin(UIMenuNumberLock menu, PlayerController p2)
        {
            Finish();
            if (CoopInput.P2Joystick == null) return;
            _menu = menu;
            _p2 = p2;
            _joystick = CoopInput.P2Joystick;

            // Opening the menu switched P1 to menu controls: undo it (this also drops the state it saved).
            Helpers.Input.RestorePreviousActiveMaps();

            // The menu closes when P1 is hit; make that P2.
            var p1 = CoopState.GetP1();
            if (p1 != null) p1.Hitbox.onTakeDamage.RemoveListener(GameCancel(menu));
            p2.Hitbox.onTakeDamage.AddListener(CloseMenu);

            p2.Input.active = false;
            p2.Input.ClearInputs();
        }

        /// <summary>Called every frame by CoopManager.</summary>
        internal static void Tick()
        {
            if (_joystick == null) return;

            if (Open && (_p2 == null || !_menu.gameObject.activeInHierarchy || InGameSequence.IGS_PLAYING || Downed.IsDowned(_p2)))
                CloseMenu();
            if (_menu == null && _closedAt < 0f) _closedAt = Time.unscaledTime; // destroyed by a scene change

            // Hand the controller over only between button presses, so the press that opened the lock
            // doesn't confirm a code, and the one that closed it doesn't become an attack.
            bool released = !_joystick.GetAnyButton();
            if (_closedAt >= 0f)
            {
                if (released || Time.unscaledTime - _closedAt > ReleaseTimeout) Finish();
            }
            else if (!_lent && released)
            {
                ReInput.players.GetPlayer(0).controllers.AddController(_joystick, true);
                _lent = true;
            }
            ApplyMaps();
        }

        /// <summary>The lent controller only ever has the menu buttons; P1's own controls never do.</summary>
        internal static void ApplyMaps()
        {
            if (!_lent && !Open) return;
            foreach (var map in ReInput.players.GetPlayer(0).controllers.maps.GetAllMaps())
            {
                if (IsLent(map)) map.enabled = Open && map.categoryId == UICategory;
                else if (map.categoryId == UICategory) map.enabled = false;
            }
        }

        /// <summary>Keeps the lent controller out of the state the game saves for P1 (e.g. while aiming).</summary>
        internal static void HideLentMaps()
        {
            if (!_lent) return;
            foreach (var map in ReInput.players.GetPlayer(0).controllers.maps.GetAllMaps().Where(IsLent))
                map.enabled = false;
        }

        private static bool IsLent(ControllerMap map) =>
            _lent && map.controllerType == ControllerType.Joystick && map.controllerId == _joystick.id;

        internal static void CloseMenu()
        {
            if (Open) _menu.Show(false);
        }

        /// <summary>The menu started closing (solved, cancelled or interrupted).</summary>
        internal static void OnClosed()
        {
            if (!Open) return;
            _closedAt = Time.unscaledTime;
            if (_p2 != null) _p2.Hitbox.onTakeDamage.RemoveListener(CloseMenu);
            ApplyMaps();
        }

        /// <summary>Gives everything back to P2.</summary>
        internal static void Finish()
        {
            if (_joystick == null) return;
            CloseMenu();
            var joystick = _joystick;
            bool lent = _lent;
            var p2 = _p2;
            _menu = null;
            _p2 = null;
            _joystick = null;
            _lent = false;
            _closedAt = -1f;

            if (lent) CoopManager.Instance.GiveBackJoystick(joystick);
            if (p2 != null && !Downed.IsDowned(p2))
            {
                p2.Input.ClearInputs();
                p2.Input.active = !InGameSequence.IGS_PLAYING;
            }
        }

        private static readonly System.Reflection.MethodInfo CancelMethod = AccessTools.Method(typeof(UIMenuNumberLock), "HandleAnyCancel");

        private static UnityAction GameCancel(UIMenuNumberLock menu) =>
            (UnityAction)Delegate.CreateDelegate(typeof(UnityAction), menu, CancelMethod);

        internal static bool IsOpenMenu(UIMenuNumberLock menu) => Open && menu == _menu;
    }

    [HarmonyPatch(typeof(InteractableNumberLock), "Interact")]
    internal static class NumberLock_OpenedByP2
    {
        // While P2 is on a lock, P1 keeps playing and could open another one over it.
        private static bool Prefix() => !P2NumberLock.Open;

        private static void Postfix(BaseAgentController __0, bool __runOriginal)
        {
            if (!__runOriginal || !(__0 is PlayerController pc) || !CoopState.IsP2(pc)) return;
            var menu = ServiceLocator.Get<UIService>().NumberLock;
            if (menu.gameObject.activeInHierarchy && menu.AllowInput) P2NumberLock.Begin(menu, pc);
        }
    }

    [HarmonyPatch(typeof(UIMenuNumberLock), nameof(UIMenuNumberLock.Show))]
    internal static class NumberLock_ClosedForP2
    {
        /// <summary>P1's controls were never taken: the menu must not "restore" them.</summary>
        internal static bool SkipRestore;

        private static void Prefix(UIMenuNumberLock __instance, bool show) => SkipRestore = !show && P2NumberLock.IsOpenMenu(__instance);

        private static void Finalizer(UIMenuNumberLock __instance)
        {
            if (!SkipRestore) return;
            SkipRestore = false;
            P2NumberLock.OnClosed();
        }
    }

    // The game's input-map switches apply to every controller of player 0, including the lent one.

    [HarmonyPatch(typeof(Helpers.Input), nameof(Helpers.Input.RestorePreviousActiveMaps))]
    internal static class InputMaps_Restore
    {
        private static bool Prefix() => !NumberLock_ClosedForP2.SkipRestore;
        private static void Postfix() => P2NumberLock.ApplyMaps();
    }

    [HarmonyPatch(typeof(Helpers.Input), nameof(Helpers.Input.SetUniqueMap))]
    internal static class InputMaps_SetUnique
    {
        private static void Postfix() => P2NumberLock.ApplyMaps();
    }

    [HarmonyPatch(typeof(Helpers.Input), nameof(Helpers.Input.SaveCurrentActiveMaps))]
    internal static class InputMaps_Save
    {
        private static void Prefix() => P2NumberLock.HideLentMaps();
        private static void Postfix() => P2NumberLock.ApplyMaps();
    }

    /// <summary>The number lock forces menu controls on P1 every frame unless they are already on.</summary>
    [HarmonyPatch(typeof(Helpers.Input), nameof(Helpers.Input.IsUniqueMapActive))]
    internal static class InputMaps_IsUnique
    {
        private static bool Prefix(int mapCategoryId, ref bool __result)
        {
            if (!P2NumberLock.Open || mapCategoryId != 3) return true;
            __result = true;
            return false;
        }
    }

    // P1 can open these while P2 is on a lock: close the lock first, both need the menu controls.

    [HarmonyPatch(typeof(UIMenuGamePause), "OnEnable")]
    internal static class PauseMenu_ClosesP2Lock
    {
        [HarmonyPriority(Priority.First)]
        private static void Prefix() => P2NumberLock.Finish();
    }

    [HarmonyPatch(typeof(UIMenuInventory), "OnEnable")]
    internal static class InventoryMenu_ClosesP2Lock
    {
        private static void Prefix() => P2NumberLock.Finish();
    }
}
