using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Odaclick.TWD.Agents.Players;
using Odaclick.TWD.InGameSequences;
using Odaclick.TWD.LevelComponents.Interactables;
using Odaclick.TWD.Services;
using Odaclick.TWD.Services.UI;
using Odaclick.TWD.UI.HUD.FloatingText;
using Odaclick.TWD.UI.HUD.Interactables;
using UnityEngine;
using Object = UnityEngine.Object;

namespace WalkWithMe
{
    /// <summary>
    /// Co-op prompts drawn with the game's own HUD pieces instead of placeholder overlays:
    /// - P2's interaction hint: the game's interaction icon over the object P2 would use;
    /// - downed players: a label in the game's floating-text style over their head, plus the
    ///   game's progress ring while the partner revives them;
    /// - messages: the game's floating text, over the player they are about.
    /// </summary>
    internal static class GameHud
    {
        private static readonly AccessTools.FieldRef<BaseInteractable, Transform> Tracker =
            AccessTools.FieldRefAccess<BaseInteractable, Transform>("_tracker");
        private static readonly AccessTools.FieldRef<BaseInteractable, HUDInteractableUI> OwnHint =
            AccessTools.FieldRefAccess<BaseInteractable, HUDInteractableUI>("_uiInstance");
        private static readonly AccessTools.FieldRef<HUDFloatingTextPool, HUDFloatingText> FloatingTextPrefab =
            AccessTools.FieldRefAccess<HUDFloatingTextPool, HUDFloatingText>("_floatingTextPrefab");

        private static readonly Color DownColor = new Color(1f, 0.35f, 0.3f);
        private static readonly Color MessageColor = new Color(1f, 0.85f, 0.35f);

        // P2's interaction hint
        private static HUDInteractableUI _p2Hint;
        private static BaseInteractable _p2HintTarget;

        // Downed players: label + revive ring
        private static readonly Dictionary<PlayerController, HUDFloatingText> _labels = new Dictionary<PlayerController, HUDFloatingText>();
        private static readonly Dictionary<PlayerController, HUDInteractableUI> _rings = new Dictionary<PlayerController, HUDInteractableUI>();

        private static UIService UI
        {
            get
            {
                try { return ServiceLocator.Get<UIService>(); }
                catch { return null; }
            }
        }

        // ------------------------------------------------------------------
        // Messages
        // ------------------------------------------------------------------

        /// <summary>Shows a message as the game's floating text over <paramref name="at"/>. False if it couldn't.</summary>
        internal static bool ShowMessage(string text, PlayerController at)
        {
            var pool = UI?.FloatingTextPool;
            if (pool == null || at == null) return false;
            try
            {
                pool.ShowText(text, Overhead(at) + Vector3.up * 0.4f, MessageColor, -1, 2.5f, 0f);
                return true;
            }
            catch { return false; }
        }

        // ------------------------------------------------------------------
        // Per-frame prompts (called by CoopManager.LateUpdate)
        // ------------------------------------------------------------------

        internal static void Tick(bool coop, PlayerController p2)
        {
            bool hide = !coop || InGameSequence.IGS_PLAYING || UI == null;
            UpdateP2Hint(hide ? null : p2);
            UpdateDowned(hide);
        }

        private static void UpdateP2Hint(PlayerController p2)
        {
            BaseInteractable target = null;
            if (p2 != null && p2.Interaction != null && !Downed.IsDowned(p2))
                target = p2.Interaction.selectedInteractable as BaseInteractable;

            // P1 already shows the game's hint on this object: don't stack a second one.
            if (target != null && (OwnHint(target) != null || Tracker(target) == null)) target = null;

            if (target != _p2HintTarget) ReleaseP2Hint();
            if (target == null) return;

            if (_p2Hint == null)
            {
                _p2Hint = UI.InteractablePool.Get();
                _p2Hint.WorldPositionTracker.Target = Tracker(target);
                _p2HintTarget = target;
            }
            _p2Hint.action.sprite = target.InteractionIcon != null ? target.InteractionIcon : target.HighlightIcon;
            _p2Hint.ShowActionDisplay(true);
            _p2Hint.ShowProgressDisplay(false);
        }

        private static void ReleaseP2Hint()
        {
            if (_p2Hint != null) UI?.InteractablePool?.Release(_p2Hint);
            _p2Hint = null;
            _p2HintTarget = null;
        }

        private static void UpdateDowned(bool hide)
        {
            var downed = hide ? new HashSet<PlayerController>() : new HashSet<PlayerController>(Downed.DownedPlayers);

            foreach (var pc in _labels.Keys.Where(k => k == null || !downed.Contains(k)).ToList())
            {
                if (_labels[pc] != null) Object.Destroy(_labels[pc].gameObject);
                _labels.Remove(pc);
            }
            foreach (var pc in _rings.Keys.Where(k => k == null || !downed.Contains(k) || Downed.ReviveProgress(k) <= 0f).ToList())
            {
                if (_rings[pc] != null) UI?.InteractablePool?.Release(_rings[pc]);
                _rings.Remove(pc);
            }

            foreach (var pc in downed)
            {
                // Label
                if (!_labels.TryGetValue(pc, out var label) || label == null)
                {
                    label = CreateLabel(pc);
                    if (label == null) continue;
                    _labels[pc] = label;
                }
                SetLabel(label, DownedText(pc));

                // Revive ring (only while the partner is reviving)
                float progress = Downed.ReviveProgress(pc);
                if (progress <= 0f) continue;
                if (!_rings.TryGetValue(pc, out var ring) || ring == null)
                {
                    ring = UI.InteractablePool.Get();
                    ring.WorldPositionTracker.Target = OverheadTransform(pc);
                    ring.ShowActionDisplay(false);
                    ring.ShowProgressDisplay(true);
                    _rings[pc] = ring;
                }
                ring.Progress = progress;
            }
        }

        private static string DownedText(PlayerController pc)
        {
            string who = CoopState.IsP2(pc) ? "P2" : "P1";
            string partner = CoopState.IsP2(pc) ? "P1" : "P2";
            switch (Plugin.DownedModeSetting.Value)
            {
                case DownedMode.Revive: 
                    return P2Brain.Enabled && !CoopState.IsP2(pc) ? $"{who} DOWN" : $"{who} DOWN\n{partner}: hold Interact";
                case DownedMode.Checkpoint: return $"{who} DOWN\nuntil checkpoint";
                default:
                    float left = Mathf.Max(0f, Plugin.RespawnDelay.Value - Downed.TimeDown(pc));
                    return $"{who} DOWN\nback in {Mathf.CeilToInt(left)}s";
            }
        }

        /// <summary>A persistent copy of the game's floating text, pinned over a player's head.</summary>
        private static HUDFloatingText CreateLabel(PlayerController pc)
        {
            var pool = UI?.FloatingTextPool;
            var prefab = pool != null ? FloatingTextPrefab(pool) : null;
            if (prefab == null) return null;
            var label = Object.Instantiate(prefab, pool.transform);
            label.name = "WalkWithMe_DownedLabel";
            label.gameObject.SetActive(true);
            label.WorldPositionTracker.pointTarget = null;
            label.WorldPositionTracker.Target = OverheadTransform(pc);
            if (label.canvasGroup != null) label.canvasGroup.alpha = 1f;
            foreach (var t in label.texts)
            {
                // The game keeps the shadow and the text as nested labels: move only the outer one,
                // and tint only the front one.
                bool nested = label.texts.Any(o => o != t && t.transform.IsChildOf(o.transform));
                if (!nested) t.transform.localPosition = new Vector3(0f, 25f, 0f);
                t.color = DownColor;
            }
            return label;
        }

        private static void SetLabel(HUDFloatingText label, string text)
        {
            foreach (var t in label.texts)
                if (t.text != text) t.SetText(text);
        }

        private static Transform OverheadTransform(PlayerController pc) =>
            pc.Graphics != null && pc.Graphics.UIOverheadTracker != null ? pc.Graphics.UIOverheadTracker : pc.transform;

        private static Vector3 Overhead(PlayerController pc) => OverheadTransform(pc).position;

        internal static void Clear()
        {
            ReleaseP2Hint();
            UpdateDowned(hide: true);
        }
    }
}
