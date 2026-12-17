using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Odaclick.TWD.Agents.Players;
using Odaclick.TWD.Services;
using Odaclick.TWD.Services.CharacterSelection;
using Odaclick.TWD.UI;
using Odaclick.TWD.UI.Menu.GamePause;
using Rewired;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.Localization;
using UnityEngine.Localization.Components;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace TWDLocalCoop
{
    /// <summary>
    /// Adds "Join as Player 2" / "Leave co-op" to the game's pause menu. Pressing Start on a
    /// controller already pauses the game, so joining is an explicit choice there: whoever
    /// switches from keyboard to controller while playing solo just resumes and nothing happens.
    /// The controller that confirms "Join as Player 2" becomes P2's, then P2 picks a character
    /// on the character selection screen (CharacterPicker).
    /// </summary>
    [HarmonyPatch(typeof(UIMenuGamePause), "OnEnable")]
    internal static class PauseMenu_CoopButton
    {
        private const string Name = "TWDLocalCoop_JoinButton";

        private static readonly AccessTools.FieldRef<UIMenuGamePause, UIGenericButton> ResumeButton =
            AccessTools.FieldRefAccess<UIMenuGamePause, UIGenericButton>("_resumeButton");
        private static readonly AccessTools.FieldRef<UIMenuGamePause, UIGenericButton> SettingsButton =
            AccessTools.FieldRefAccess<UIMenuGamePause, UIGenericButton>("_settingsButton");
        private static readonly AccessTools.FieldRef<UIMenuGamePause, UIGenericButton> QuitButton =
            AccessTools.FieldRefAccess<UIMenuGamePause, UIGenericButton>("_quitToDesktopButton");
        private static readonly MethodInfo ButtonsGetter = AccessTools.PropertyGetter(typeof(UIMenuGamePause), "_Buttons");
        private static readonly MethodInfo Close = AccessTools.Method(typeof(UIMenuGamePause), "Close");
        private static readonly MethodInfo HandleAnySelection = AccessTools.Method(typeof(UIMenuGamePause), "HandleAnySelection");
        private static readonly MethodInfo HandleAnyCancel = AccessTools.Method(typeof(UIMenuGamePause), "HandleAnyCancel");

        private static Transform _container;
        private static UIGenericButton _button;
        private static GameObject _row;
        private static TMP_Text _label;

        // Prefix: the button must be in the list (and active or not) before the game builds the navigation.
        private static void Prefix(UIMenuGamePause __instance)
        {
            try
            {
                if (_button == null) Build(__instance);
                if (_button == null) return;

                var manager = CoopManager.Instance;
                bool coop = manager != null && manager.CoopEnabled;
                bool canJoin = Plugin.PauseMenuJoin.Value && CoopManager.GameplayReady && ReInput.isReady && ReInput.controllers.joystickCount > 0;
                _row.SetActive(coop || canJoin);
                if (_label != null) _label.text = coop ? "Leave co-op" : "Join as Player 2";
            }
            catch (System.Exception e)
            {
                Plugin.Log.LogError($"Could not add the co-op button to the pause menu: {e}");
            }
        }

        private static void Build(UIMenuGamePause menu)
        {
            var resume = ResumeButton(menu);
            var settings = SettingsButton(menu);
            var quit = QuitButton(menu);
            if (resume == null || settings == null || quit == null) return;

            // Some buttons sit inside wrapper objects: clone the whole row under the menu's list container.
            _container = CommonParent(resume.transform, quit.transform);
            var template = RowUnder(settings.transform, _container);
            if (_container == null || template == null) return;
            int afterResume = RowUnder(resume.transform, _container).GetSiblingIndex() + 1;

            _row = CloneRow(template, Name, afterResume, out _button, out _label);
            _button.OnSelected.AddListener(s => HandleAnySelection.Invoke(menu, new object[] { s }));
            _button.OnCancelled.AddListener(() => HandleAnyCancel.Invoke(menu, null));
            _button.OnSubmitted.AddListener(_ => OnSubmit(menu));

            // Right after "Resume" in the navigation order.
            var buttons = (List<UIGenericButton>)ButtonsGetter.Invoke(menu, null);
            buttons.Insert(buttons.IndexOf(resume) + 1, _button);

            Plugin.Log.LogInfo("Co-op button added to the pause menu.");
        }

        private static GameObject CloneRow(Transform template, string name, int siblingIndex, out UIGenericButton button, out TMP_Text label)
        {
            var row = Object.Instantiate(template.gameObject, _container);
            row.name = name;
            row.transform.SetSiblingIndex(siblingIndex);
            button = row.GetComponentInChildren<UIGenericButton>(true);
            foreach (var lse in row.GetComponentsInChildren<LocalizeStringEvent>(true)) lse.enabled = false;
            label = row.GetComponentsInChildren<TMP_Text>(true).FirstOrDefault();
            return row;
        }

        private static void OnSubmit(UIMenuGamePause menu)
        {
            var manager = CoopManager.Instance;
            if (manager == null) return;

            if (manager.CoopEnabled)
            {
                Close.Invoke(menu, null);
                manager.Leave();
                return;
            }

            // The controller that pressed confirm becomes P2's.
            var last = ReInput.players.GetPlayer(0).controllers.GetLastActiveController();
            if (!(last is Joystick joy))
            {
                CoopManager.Notify("Confirm with the controller that Player 2 will use.");
                return;
            }
            // Close the pause menu and open P2's character selection (the game stays frozen).
            Close.Invoke(menu, null);
            CharacterPicker.Open((character, skin) => manager.Join(joy, character, skin), null);
        }

        private static Transform CommonParent(Transform a, Transform b)
        {
            for (var p = a.parent; p != null; p = p.parent)
                if (b.IsChildOf(p)) return p;
            return null;
        }

        private static Transform RowUnder(Transform t, Transform container)
        {
            while (t != null && t.parent != container) t = t.parent;
            return t;
        }
    }
}
