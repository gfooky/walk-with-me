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

namespace WalkWithMe
{
    /// <summary>
    /// Adds "Add Player 2" / "Remove Player 2" to the game's pause menu. It is an explicit choice:
    /// whoever switches from keyboard to controller while playing solo never adds P2 by accident.
    /// "Add AI Partner" does the same for people playing alone: the AI (P2Brain) plays P2.
    /// Anyone can pick them: the next screen asks for a button press on P2's controller (JoinPrompt),
    /// then P2 picks a character on the character selection screen (CharacterPicker).
    /// </summary>
    [HarmonyPatch(typeof(UIMenuGamePause), "OnEnable")]
    internal static class PauseMenu_CoopButton
    {
        private const string Name = "WalkWithMe_JoinButton";
        private const string AiName = "WalkWithMe_AiButton";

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
        private static GameObject _aiRow;

        // Prefix: the button must be in the list (and active or not) before the game builds the navigation.
        private static void Prefix(UIMenuGamePause __instance)
        {
            try
            {
                if (_button == null) Build(__instance);
                if (_button == null) return;

                var manager = CoopManager.Instance;
                bool coop = manager != null && manager.CoopEnabled;
                bool canJoin = Plugin.PauseMenuJoin.Value && CoopManager.GameplayReady && ReInput.isReady;
                _row.SetActive(coop || canJoin);
                if (_label != null) _label.text = !coop ? "Add Player 2" : P2Brain.Enabled ? "Remove AI Partner" : "Remove Player 2";
                if (_aiRow != null) _aiRow.SetActive(!coop && canJoin);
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
            _aiRow = CloneRow(template, AiName, afterResume + 1, out var aiButton, out var aiLabel);
            if (aiLabel != null) aiLabel.text = "Add AI Partner";
            foreach (var b in new[] { _button, aiButton })
            {
                b.OnSelected.AddListener(s => HandleAnySelection.Invoke(menu, new object[] { s }));
                b.OnCancelled.AddListener(() => HandleAnyCancel.Invoke(menu, null));
            }
            _button.OnSubmitted.AddListener(_ => OnSubmit(menu, ai: false));
            aiButton.OnSubmitted.AddListener(_ => OnSubmit(menu, ai: true));

            // Right after "Resume" in the navigation order.
            var buttons = (List<UIGenericButton>)ButtonsGetter.Invoke(menu, null);
            buttons.Insert(buttons.IndexOf(resume) + 1, _button);
            buttons.Insert(buttons.IndexOf(_button) + 1, aiButton);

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

        private static void OnSubmit(UIMenuGamePause menu, bool ai)
        {
            var manager = CoopManager.Instance;
            if (manager == null) return;

            if (manager.CoopEnabled)
            {
                Close.Invoke(menu, null);
                manager.Leave();
                return;
            }

            if (CharacterPicker.UnlockedCharacters().Count == 0)
            {
                CoopManager.Notify("No other character is unlocked yet.");
                return;
            }

            // Close the pause menu, ask for P2's controller, then P2 picks a character (the game stays frozen).
            // The AI needs no controller: straight to the characters.
            Close.Invoke(menu, null);
            if (ai) PickCharacter(manager, null);
            else JoinPrompt.Open(_label, joy => PickCharacter(manager, joy));
        }

        private static void PickCharacter(CoopManager manager, Joystick joy)
        {
            // Menus only listen to player 0, and a second controller may not be assigned to it.
            var p1 = ReInput.players.GetPlayer(0);
            bool borrowed = joy != null && !p1.controllers.ContainsController(joy);
            if (borrowed) p1.controllers.AddController(joy, true);
            void GiveUp() { if (borrowed) p1.controllers.RemoveController(joy); }

            if (!CharacterPicker.Open((character, skin) => manager.Join(joy, character, skin), GiveUp, joy == null ? "AI PARTNER" : "PLAYER 2"))
            {
                GiveUp();
                CharacterPicker.Unfreeze();
            }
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
