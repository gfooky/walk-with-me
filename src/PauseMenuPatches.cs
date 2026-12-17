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
    /// The controller that confirms "Join as Player 2" becomes P2's; the menu then turns into a
    /// character list (the game's own localized names) to pick P2's character.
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

        // Character picker
        private class PickerRow
        {
            public PlayableCharacter character; // NONE = "Back"
            public GameObject row;
            public UIGenericButton button;
        }
        private static readonly List<PickerRow> _picker = new List<PickerRow>();
        private static readonly Dictionary<GameObject, bool> _hiddenRows = new Dictionary<GameObject, bool>();
        private static bool _picking;
        private static Joystick _pendingJoystick;

        // Prefix: the button must be in the list (and active or not) before the game builds the navigation.
        private static void Prefix(UIMenuGamePause __instance)
        {
            try
            {
                if (_button == null) Build(__instance);
                if (_button == null) return;

                ExitPicker(select: false);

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

            // Picker rows: one per character plus "Back". Hidden until "Join as Player 2".
            _picker.Clear();
            var css = ServiceLocator.Get<CharacterSelectionService>();
            var characters = new[] { PlayableCharacter.RICK, PlayableCharacter.MICHONNE, PlayableCharacter.DARYL, PlayableCharacter.NEGAN, PlayableCharacter.NONE };
            int index = afterResume + 1;
            foreach (var c in characters)
            {
                var pr = new PickerRow { character = c };
                pr.row = CloneRow(template, $"TWDLocalCoop_Pick{c}", index++, out pr.button, out var text);
                var name = c == PlayableCharacter.NONE ? null : LocalizedName(css, c);
                var lse = pr.row.GetComponentInChildren<LocalizeStringEvent>(true);
                if (name != null && lse != null)
                {
                    lse.enabled = true; // use the game's own translated character name
                    lse.StringReference = name;
                }
                else if (text != null)
                {
                    text.text = c == PlayableCharacter.NONE ? "Back" : c.ToString();
                }

                pr.button.OnSelected.AddListener(s => HandleAnySelection.Invoke(menu, new object[] { s }));
                pr.button.OnCancelled.AddListener(() => ExitPicker(select: true));
                var captured = pr;
                pr.button.OnSubmitted.AddListener(_ => OnPick(menu, captured.character));
                pr.row.SetActive(false);
                _picker.Add(pr);
            }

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

        private static LocalizedString LocalizedName(CharacterSelectionService css, PlayableCharacter c)
        {
            if (css == null) return null;
            switch (c)
            {
                case PlayableCharacter.RICK: return css.rickName;
                case PlayableCharacter.MICHONNE: return css.michonneName;
                case PlayableCharacter.DARYL: return css.darylName;
                case PlayableCharacter.NEGAN: return css.neganName;
                default: return null;
            }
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
            EnterPicker(joy);
        }

        private static void EnterPicker(Joystick joy)
        {
            _pendingJoystick = joy;
            _picking = true;

            // Hide the regular rows, remembering which were visible.
            _hiddenRows.Clear();
            var pickerRows = new HashSet<GameObject>(_picker.Select(p => p.row));
            foreach (Transform child in _container)
            {
                if (pickerRows.Contains(child.gameObject)) continue;
                _hiddenRows[child.gameObject] = child.gameObject.activeSelf;
                child.gameObject.SetActive(false);
            }

            var available = new HashSet<PlayableCharacter>(CoopManager.SelectableCharacters());
            var visible = new List<UIGenericButton>();
            foreach (var p in _picker)
            {
                bool show = p.character == PlayableCharacter.NONE || available.Contains(p.character);
                p.row.SetActive(show);
                if (show) visible.Add(p.button);
            }

            // Vertical wrap-around navigation between the picker rows.
            for (int i = 0; i < visible.Count; i++)
            {
                var nav = visible[i].Navigation;
                nav.mode = Navigation.Mode.Explicit;
                nav.selectOnUp = visible[(i - 1 + visible.Count) % visible.Count].Selectable;
                nav.selectOnDown = visible[(i + 1) % visible.Count].Selectable;
                nav.selectOnLeft = null;
                nav.selectOnRight = null;
                visible[i].Navigation = nav;
            }
            if (visible.Count > 0 && EventSystem.current != null)
                EventSystem.current.SetSelectedGameObject(visible[0].gameObject);
        }

        private static void ExitPicker(bool select)
        {
            if (!_picking) return;
            _picking = false;
            _pendingJoystick = null;
            foreach (var p in _picker) if (p.row != null) p.row.SetActive(false);
            foreach (var kv in _hiddenRows) if (kv.Key != null) kv.Key.SetActive(kv.Value);
            _hiddenRows.Clear();
            if (select && _button != null && EventSystem.current != null)
                EventSystem.current.SetSelectedGameObject(_button.gameObject);
        }

        private static void OnPick(UIMenuGamePause menu, PlayableCharacter character)
        {
            if (character == PlayableCharacter.NONE)
            {
                ExitPicker(select: true);
                return;
            }
            var joy = _pendingJoystick;
            ExitPicker(select: false);
            Close.Invoke(menu, null);
            CoopManager.Instance?.Join(joy, character);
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
