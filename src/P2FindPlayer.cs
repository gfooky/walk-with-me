using HarmonyLib;
using Odaclick.TWD.Agents.Players;
using Odaclick.TWD.Services;
using Odaclick.TWD.Services.UI;
using Odaclick.TWD.UI.HUD.FindPlayer;
using UnityEngine;

namespace TWDLocalCoop
{
    /// <summary>
    /// The game's "find player" arrow (R3) for P2. The game only has one, tied to P1, and ignores
    /// the button on P2's controller: this is a second copy pointing at P2, with the letter and
    /// color of P2's character.
    /// </summary>
    internal static class P2FindPlayer
    {
        private static readonly AccessTools.FieldRef<HUDFindPlayer, PlayerController> Player =
            AccessTools.FieldRefAccess<HUDFindPlayer, PlayerController>("_player");

        private static HUDFindPlayer _arrow;
        private static PlayerController _boundTo;
        private static bool _wasGrabbed;

        /// <summary>Called every frame by CoopManager, after P2's input was read.</summary>
        internal static void Tick(PlayerController p2)
        {
            if (_boundTo != p2) Destroy();
            if (p2 == null || p2.Input == null) return;

            // Same as P1's arrow: a grab hides it, the struggle prompt takes its place.
            bool grabbed = p2.Grabbed != null && p2.Grabbed.IsGrabbed;
            if (grabbed && !_wasGrabbed && _arrow != null) _arrow.Hide();
            _wasGrabbed = grabbed;

            if (!p2.Input.isFindPlayerActionCalled) return;
            // Consumed here: the flag isn't refreshed while P2's input is off.
            p2.Input.isFindPlayerActionCalled = false;
            if (!p2.Input.active) return;

            if (_arrow == null) Create(p2);
            if (_arrow != null) _arrow.Show();
        }

        private static void Create(PlayerController p2)
        {
            UIService ui;
            try { ui = ServiceLocator.Get<UIService>(); }
            catch { return; }
            // Asking for P1's arrow first makes the game create it; otherwise it could later
            // search the scene and take P2's copy for its own.
            var original = ui != null ? ui.FindPlayer : null;
            var prefab = Resources.Load<HUDFindPlayer>("HUDFindPlayer");
            if (original == null || prefab == null)
            {
                Plugin.Log.LogWarning("P2 find-player arrow: the game's prefab was not found.");
                return;
            }

            _arrow = Object.Instantiate(prefab, original.transform.parent);
            _arrow.name = "TWDLocalCoop_P2FindPlayer";
            _arrow.transform.SetSiblingIndex(original.transform.GetSiblingIndex() + 1);
            // Awake picked P1; Start (still to run) sets the target, letter and color from this.
            Player(_arrow) = p2;
            _boundTo = p2;
        }

        private static void Destroy()
        {
            if (_arrow != null) Object.Destroy(_arrow.gameObject);
            _arrow = null;
            _boundTo = null;
            _wasGrabbed = false;
        }
    }
}
