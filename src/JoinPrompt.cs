using System;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Odaclick.TWD.Services;
using Odaclick.TWD.Services.UI;
using Rewired;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace WalkWithMe
{
    /// <summary>
    /// "Press any button on Player 2's controller": asks which controller is P2's, no matter who
    /// opened the pause menu or with what. The game stays frozen while it is open.
    /// </summary>
    internal static class JoinPrompt
    {
        private static readonly MethodInfo UIContentGetter = AccessTools.PropertyGetter(typeof(UIService), "_UIContent");

        private static GameObject _root;
        private static Action<Joystick> _onChosen;
        private static Joystick _chosen;
        private static bool _cancelled;
        private static int _openedAt;

        internal static bool IsOpen => _root != null;

        /// <param name="style">A label of the game's own menus, to copy the font from.</param>
        internal static void Open(TMP_Text style, Action<Joystick> onChosen)
        {
            if (IsOpen) return;
            _root = CreateOverlay("WalkWithMe_JoinPrompt");
            if (_root == null) return;

            AddText(_root, style, "Press any button on\nPlayer 2's controller", 56f, 30f, Color.white);
            AddText(_root, style, "Cancel: B / Circle on a controller, or Esc", 26f, -130f, new Color(1f, 1f, 1f, 0.6f));

            _onChosen = onChosen;
            _chosen = null;
            _cancelled = false;
            _openedAt = Time.frameCount;
            CharacterPicker.Freeze();
        }

        /// <summary>A dark screen over everything, to put a question on.</summary>
        internal static GameObject CreateOverlay(string name)
        {
            var parent = UIContentGetter.Invoke(ServiceLocator.Get<UIService>(), null) as RectTransform;
            if (parent == null) return null;

            var root = new GameObject(name, typeof(RectTransform));
            root.layer = parent.gameObject.layer;
            Stretch((RectTransform)root.transform, parent);
            var canvas = root.AddComponent<Canvas>();
            canvas.overrideSorting = true;
            canvas.sortingOrder = 5000;
            root.AddComponent<Image>().color = new Color(0f, 0f, 0f, 0.88f);
            return root;
        }

        /// <summary>Called every frame by CoopManager.</summary>
        internal static void Tick()
        {
            if (!IsOpen) return;
            CharacterPicker.Freeze();
            if (Time.frameCount <= _openedAt + 1) return; // the press that picked the menu option

            if (_chosen == null && !_cancelled)
            {
                if (EscapeHeld) _cancelled = true;
                foreach (var joy in ReInput.controllers.Joysticks)
                {
                    if (!joy.GetAnyButtonDown()) continue;
                    if (IsCancel(joy)) _cancelled = true;
                    else _chosen = joy;
                    break;
                }
            }
            if (_chosen == null && !_cancelled) return;

            // Move on once the button is released, so the same press doesn't act on what comes next.
            if (AnyButtonHeld) return;

            var joystick = _cancelled ? null : _chosen;
            var callback = _onChosen;
            Object.Destroy(_root);
            _root = null;
            _onChosen = null;
            if (joystick != null && ReInput.controllers.Joysticks.Contains(joystick))
            {
                CharacterPicker.PlayUiSound(Odaclick.TWD.Audio.UiSounds.SELECT);
                callback?.Invoke(joystick);
            }
            else
            {
                CharacterPicker.Unfreeze();
            }
        }

        internal static bool AnyButtonHeld => EscapeHeld || ReInput.controllers.Joysticks.Any(j => j.GetAnyButton());

        private static bool EscapeHeld => ReInput.controllers.Keyboard != null && ReInput.controllers.Keyboard.GetKey(KeyCode.Escape);

        private static bool IsCancel(Joystick joy)
        {
            var pad = joy.GetTemplate<IGamepadTemplate>();
            return pad != null && pad.actionBottomRow2 != null && pad.actionBottomRow2.value;
        }

        internal static void AddText(GameObject root, TMP_Text style, string text, float size, float y, Color color)
        {
            var go = new GameObject("Text", typeof(RectTransform));
            go.layer = root.layer;
            Stretch((RectTransform)go.transform, root.transform);
            ((RectTransform)go.transform).anchoredPosition = new Vector2(0f, y);
            var label = go.AddComponent<TextMeshProUGUI>();
            if (style != null)
            {
                label.font = style.font;
                label.fontSharedMaterial = style.fontSharedMaterial;
            }
            label.text = text;
            label.fontSize = size;
            label.color = color;
            label.alignment = TextAlignmentOptions.Center;
            label.raycastTarget = false;
        }

        private static void Stretch(RectTransform rt, Transform parent)
        {
            rt.SetParent(parent, false);
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;
        }
    }
}
