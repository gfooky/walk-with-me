using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using DG.Tweening;
using HarmonyLib;
using Odaclick.TWD.Agents.Players;
using Odaclick.TWD.Services;
using Odaclick.TWD.Services.DataPersistence;
using Odaclick.TWD.Services.SceneNames;
using Odaclick.TWD.Services.UI;
using Odaclick.TWD.UI.Menu.CharacterSelection;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.Localization.Components;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace WalkWithMe
{
    /// <summary>
    /// Player 2's character selection, built from the game's own character selection screen
    /// (the one shown before the Walker Pit and missions). The screen's menu logic (which loads
    /// a level) is removed; only its card piles are kept: portraits, titles, skins, animations.
    /// The game stays frozen while it is open.
    /// </summary>
    internal static class CharacterPicker
    {
        private static readonly MethodInfo UIContentGetter = AccessTools.PropertyGetter(typeof(UIService), "_UIContent");

        private static GameObject _root;
        private static List<UICharacterSelectionPile> _piles;
        private static Action<PlayableCharacter, int> _onPick;
        private static Action _onCancel;

        internal static bool IsOpen => _root != null;

        internal static bool IsPickerPile(UICharacterSelectionPile pile) =>
            _root != null && pile != null && pile.transform.IsChildOf(_root.transform);

        /// <summary>Characters unlocked in the save (in any unlocked mission), minus P1's.</summary>
        internal static HashSet<PlayableCharacter> UnlockedCharacters()
        {
            var result = new HashSet<PlayableCharacter>();
            try
            {
                var slot = ServiceLocator.Get<DataPersistenceService>().CurrentSlot;
                var scenes = ServiceLocator.Get<SceneManagerService>();
                foreach (SceneManagerService.LevelID level in Enum.GetValues(typeof(SceneManagerService.LevelID)))
                {
                    SceneManagerService.LevelInfo info = null;
                    try { if (slot.IsMissionUnlocked(level)) info = scenes.GetLevelInfo(level); }
                    catch { }
                    if (info == null) continue;
                    foreach (var c in slot.GetPlayableCharactersForLevel(info)) result.Add(c);
                }
                var current = scenes.CurrentLevelInfo;
                if (current != null)
                    foreach (var c in slot.GetPlayableCharactersForLevel(current)) result.Add(c);
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"Could not read unlocked characters: {e.Message}");
            }
            result.Remove(PlayableCharacter.NONE);
            var p1 = CoopManager.P1;
            if (p1 != null) result.Remove(p1.character);
            return result;
        }

        internal static bool Open(Action<PlayableCharacter, int> onPick, Action onCancel, string title = "PLAYER 2")
        {
            if (IsOpen) return true;
            var allowed = UnlockedCharacters();
            if (allowed.Count == 0)
            {
                CoopManager.Notify("No other character is unlocked yet.");
                return false;
            }

            var prefab = Resources.Load<UIMenuCharacterSelection>("MenuCharacterSelection");
            var uiContent = UIContentGetter.Invoke(ServiceLocator.Get<UIService>(), null) as RectTransform;
            if (prefab == null || uiContent == null)
            {
                Plugin.Log.LogError("Character selection screen not found.");
                return false;
            }

            // Instantiate inactive and strip the menu component before anything runs: it loads levels.
            var holder = new GameObject("WalkWithMe_PickerHolder");
            holder.SetActive(false);
            var menu = Object.Instantiate(prefab, holder.transform);
            var piles = menu.cardPiles.Where(p => p != null).ToList();
            var header = menu.missionName;
            if (menu.missionID != null) menu.missionID.gameObject.SetActive(false);
            if (menu.missionSeparator != null) menu.missionSeparator.SetActive(false);
            Object.DestroyImmediate(menu);

            _root = piles.Count > 0 ? FindRoot(holder.transform, piles[0].transform) : null;
            if (_root == null) { Object.Destroy(holder); return false; }
            _root.name = "WalkWithMe_P2CharacterSelection";
            _root.transform.SetParent(uiContent, false);
            _root.transform.SetAsLastSibling();
            Object.Destroy(holder);

            if (header != null)
            {
                header.enabled = false;
                var tmp = header.GetComponent<TMP_Text>();
                if (tmp != null) tmp.text = title;
            }

            _onPick = onPick;
            _onCancel = onCancel;
            _piles = new List<UICharacterSelectionPile>();
            foreach (var pile in piles)
            {
                bool show = allowed.Contains(pile.character);
                pile.gameObject.SetActive(show);
                if (!show) continue;
                _piles.Add(pile);
                var captured = pile;
                pile.OnSubmitted.AddListener(_ => Pick(captured));
                pile.OnCancelled.AddListener(Cancel);
                pile.OnSelected.AddListener(OnPileSelected);
            }

            _root.SetActive(true);
            foreach (var pile in _piles) pile.EnabledForThisLevel = true;
            _piles = _piles.Where(p => p.Selectable.IsInteractable()).ToList();
            if (_piles.Count == 0)
            {
                CoopManager.Notify("No other character is unlocked yet.");
                Close();
                return false;
            }

            // Left/right between piles, like the game's screen.
            for (int i = 0; i < _piles.Count; i++)
            {
                var nav = _piles[i].Selectable.navigation;
                nav.mode = Navigation.Mode.Explicit;
                nav.selectOnLeft = _piles[(i - 1 + _piles.Count) % _piles.Count].Selectable;
                nav.selectOnRight = _piles[(i + 1) % _piles.Count].Selectable;
                nav.selectOnUp = null;
                nav.selectOnDown = null;
                _piles[i].Selectable.navigation = nav;
            }

            foreach (var pile in _piles) pile.Enter();
            EventSystem.current?.SetSelectedGameObject(_piles[0].gameObject);
            Freeze();
            return true;
        }

        /// <summary>Keeps the game frozen while the screen is open (called every frame by CoopManager).</summary>
        internal static void Tick()
        {
            if (!IsOpen) return;
            Freeze();
            // Keep focus on a pile if something else grabbed it.
            var selected = EventSystem.current?.currentSelectedGameObject;
            if (_piles != null && _piles.Count > 0 && (selected == null || !selected.transform.IsChildOf(_root.transform)))
                EventSystem.current?.SetSelectedGameObject(_piles[0].gameObject);
        }

        // Rewired map categories the game uses: 0 = gameplay, 3 = menus (UI navigation/confirm/back).
        private const int GameplayMaps = 0;
        private const int UIMaps = 3;

        internal static void Freeze()
        {
            Time.timeScale = 0f;
            // Menus enable the UI maps when they open. Our copy has no menu component, and the pause
            // menu restores the gameplay maps when it finishes closing (after we open): keep UI maps on.
            if (!Odaclick.TWD.Utilities.Helpers.Input.IsUniqueMapActive(UIMaps))
                Odaclick.TWD.Utilities.Helpers.Input.SetUniqueMap(UIMaps);
            var p1 = CoopManager.P1;
            if (p1 != null && p1.Input != null)
            {
                p1.Input.active = false;
                p1.Input.ClearInputs();
            }
        }

        private static void OnPileSelected(UICharacterSelectionPile selected)
        {
            PlayUiSound(Odaclick.TWD.Audio.UiSounds.SELECT);
            // Draw the selected pile on top, like the game does.
            foreach (var pile in _piles) if (pile != selected) pile.transform.SetAsLastSibling();
            selected.transform.SetAsLastSibling();
        }

        // Through reflection: the direct call needs FMOD's assemblies at compile time.
        private static readonly MethodInfo PlayAudioEvent = AccessTools.GetDeclaredMethods(typeof(Odaclick.TWD.Services.Audio.AudioService))
            .FirstOrDefault(m => m.Name == "PlayAudioEvent" && m.GetParameters().Length >= 2
                && m.GetParameters()[1].ParameterType == typeof(Odaclick.TWD.Audio.UiSounds));

        internal static void PlayUiSound(Odaclick.TWD.Audio.UiSounds sound)
        {
            try
            {
                if (PlayAudioEvent == null) return;
                var ps = PlayAudioEvent.GetParameters();
                var args = new object[ps.Length];
                args[0] = Odaclick.TWD.Audio.SoundType.UI;
                args[1] = sound;
                for (int i = 2; i < ps.Length; i++) args[i] = ps[i].HasDefaultValue ? ps[i].DefaultValue : null;
                PlayAudioEvent.Invoke(ServiceLocator.Get<Odaclick.TWD.Services.Audio.AudioService>(), args);
            }
            catch { }
        }

        private static void Pick(UICharacterSelectionPile pile)
        {
            var character = pile.character;
            int skin = pile.SkinIndex;
            var callback = _onPick;
            Close();
            callback?.Invoke(character, skin);
        }

        private static void Cancel()
        {
            var callback = _onCancel;
            Close();
            callback?.Invoke();
        }

        internal static void Close()
        {
            if (_root != null) Object.Destroy(_root);
            _root = null;
            _piles = null;
            _onPick = null;
            _onCancel = null;
            EventSystem.current?.SetSelectedGameObject(null);
            Unfreeze();
        }

        internal static void Unfreeze()
        {
            Odaclick.TWD.Utilities.Helpers.Input.SetUniqueMap(GameplayMaps);
            Time.timeScale = 1f;
            var p1 = CoopManager.P1;
            if (p1 != null && p1.Input != null) p1.Input.active = true;
        }

        /// <summary>The direct child of <paramref name="holder"/> that contains the piles.</summary>
        private static GameObject FindRoot(Transform holder, Transform t)
        {
            while (t != null && t.parent != holder) t = t.parent;
            return t != null ? t.gameObject : null;
        }
    }

    /// <summary>The game is frozen (timeScale 0) while P2 picks: run the piles' card tweens on unscaled time.</summary>
    [HarmonyPatch(typeof(UICharacterSelectionPile), "MoveAndFade")]
    internal static class CharacterPile_UnscaledTweens
    {
        private static readonly AccessTools.FieldRef<UICharacterSelectionPile, Sequence> CurrentSequence =
            AccessTools.FieldRefAccess<UICharacterSelectionPile, Sequence>("_currentSequence");

        private static void Postfix(UICharacterSelectionPile __instance)
        {
            if (!CharacterPicker.IsPickerPile(__instance)) return;
            CurrentSequence(__instance)?.SetUpdate(UpdateType.Normal, true);
        }
    }
}
