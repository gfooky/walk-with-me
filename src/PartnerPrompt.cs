using System;
using Odaclick.TWD.UI;
using Rewired;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace WalkWithMe
{
    /// <summary>
    /// "Who plays Player 2?": a friend or the AI. The two options are copies of a pause menu row, so
    /// they look, move and click like the rest of the game's menus. The game stays frozen while it is open.
    /// </summary>
    internal static class PartnerPrompt
    {
        private static GameObject _root;
        private static UIGenericButton[] _buttons;
        private static bool _cancelled;

        internal static bool IsOpen => _root != null;

        /// <param name="row">A row of the pause menu, to copy.</param>
        /// <param name="style">A label of the game's own menus, to copy the font from.</param>
        internal static void Open(GameObject row, TMP_Text style, Action onFriend, Action onAI)
        {
            if (IsOpen) return;
            _root = JoinPrompt.CreateOverlay("WalkWithMe_PartnerPrompt");
            if (_root == null) return;
            _root.AddComponent<GraphicRaycaster>(); // it has its own canvas: needed for the mouse

            JoinPrompt.AddText(_root, style, "Who plays Player 2?", 56f, 130f, Color.white);
            _cancelled = false;
            _buttons = new[]
            {
                AddOption(row, "A Friend", 20f, onFriend),
                AddOption(row, "AI Partner", -60f, onAI),
            };
            for (int i = 0; i < 2; i++)
            {
                var other = _buttons[1 - i].Selectable;
                _buttons[i].Navigation = new Navigation { mode = Navigation.Mode.Explicit, selectOnUp = other, selectOnDown = other };
            }
            CharacterPicker.Freeze();
            Focus();
        }

        private static UIGenericButton AddOption(GameObject row, string text, float y, Action onChosen)
        {
            var size = ((RectTransform)row.transform).rect.size;
            var copy = Object.Instantiate(row, _root.transform);
            copy.name = "Option " + text;
            copy.SetActive(true);
            var rt = (RectTransform)copy.transform;
            rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(0.5f, 0.5f);
            rt.sizeDelta = size;
            rt.anchoredPosition = new Vector2(0f, y);
            var label = copy.GetComponentInChildren<TMP_Text>(true);
            if (label != null)
            {
                label.text = text;
                label.alignment = TextAlignmentOptions.Center;
            }

            var button = copy.GetComponentInChildren<UIGenericButton>(true);
            button.OnSelected.AddListener(_ => CharacterPicker.PlayUiSound(Odaclick.TWD.Audio.UiSounds.SELECT));
            button.OnCancelled.AddListener(() => _cancelled = true);
            button.OnSubmitted.AddListener(_ =>
            {
                if (!IsOpen || _cancelled) return;
                Close();
                onChosen();
            });
            return button;
        }

        /// <summary>Called every frame by CoopManager.</summary>
        internal static void Tick()
        {
            if (!IsOpen) return;
            CharacterPicker.Freeze();
            if (_cancelled)
            {
                // Once the button is released, so the same press doesn't act in the game.
                if (JoinPrompt.AnyButtonHeld) return;
                Close();
                CharacterPicker.Unfreeze();
                return;
            }
            // The pause menu clears the selection when it finishes closing.
            var selected = EventSystem.current?.currentSelectedGameObject;
            if (selected == null || !selected.transform.IsChildOf(_root.transform)) Focus();
        }

        private static void Focus()
        {
            EventSystem.current?.SetSelectedGameObject(_buttons[0].gameObject);
            foreach (var b in _buttons) b.UpdateStatus();
        }

        private static void Close()
        {
            Object.Destroy(_root);
            _root = null;
            _buttons = null;
            EventSystem.current?.SetSelectedGameObject(null);
        }
    }
}
