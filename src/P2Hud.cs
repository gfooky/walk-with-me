using System.Reflection;
using HarmonyLib;
using Odaclick.TWD.Agents.Players;
using Odaclick.TWD.Services;
using Odaclick.TWD.Services.UI;
using Odaclick.TWD.UI.HUD.Health;
using Odaclick.TWD.UI.HUD.Weapons;
using UnityEngine;
using Object = UnityEngine.Object;

namespace TWDLocalCoop
{
    /// <summary>
    /// Player 2's HUD: second copies of the game's own health and weapons HUDs (name, health bar,
    /// medkits, cooldowns, weapons, ammo) bound to P2 through their SetPlayer API, stacked next to
    /// P1's matching blocks. They show and hide together with P1's HUD (cutscenes, menus).
    /// </summary>
    internal static class P2Hud
    {
        private static readonly MethodInfo UIContentGetter = AccessTools.PropertyGetter(typeof(UIService), "_UIContent");

        private static HUDHealthController _health;
        private static HUDWeaponsController _weapons;
        private static PlayerController _boundTo;

        /// <summary>Called every frame by CoopManager.</summary>
        internal static void Tick(PlayerController p2)
        {
            bool want = p2 != null && Plugin.ShowHud.Value;
            if (!want)
            {
                Destroy();
                return;
            }

            UIService ui;
            try { ui = ServiceLocator.Get<UIService>(); }
            catch { return; }
            if (ui == null) return;

            // The UI is rebuilt on scene changes: our copies die with it, so recreate them.
            if (_health == null || _weapons == null) Create(ui);
            if (_health == null || _weapons == null) return;

            if (_boundTo != p2)
            {
                _health.SetPlayer(p2);
                _weapons.SetPlayer(p2);
                _boundTo = p2;
            }

            SyncVisibility(ui.Health, _health);
            SyncVisibility(ui.Weapons, _weapons);

            // Place P2's blocks once P1's are laid out (their size is only known then).
            if (!_stacked && IsShown(ui.Health) && IsShown(ui.Weapons))
            {
                Canvas.ForceUpdateCanvases();
                _stacked = Stack(_health.transform, ui.Health.transform) & Stack(_weapons.transform, ui.Weapons.transform);
            }
        }

        private static bool _stacked;

        private const float StackMargin = 12f;

        private static bool IsShown(Component c) => c != null && c.gameObject.activeInHierarchy;

        /// <summary>
        /// Puts each of P2's HUD blocks right next to P1's matching block, on the inner side
        /// (above a block anchored to the bottom, below one anchored to the top), so both
        /// players' health sit together in one corner and both weapon panels in the other.
        /// Full-screen elements (like the low-health vignette) stay where they are.
        /// </summary>
        private static bool Stack(Transform p2Root, Transform p1Root)
        {
            var canvasHeight = (p1Root as RectTransform)?.rect.height ?? Screen.height;
            int count = Mathf.Min(p2Root.childCount, p1Root.childCount);
            bool any = false;
            for (int i = 0; i < count; i++)
            {
                if (!(p1Root.GetChild(i) is RectTransform a) || !(p2Root.GetChild(i) is RectTransform b)) continue;
                var bounds = RectTransformUtility.CalculateRelativeRectTransformBounds(a);
                float height = bounds.size.y * a.localScale.y;
                if (height < 1f) continue;                   // not laid out yet
                if (height > canvasHeight * 0.4f) continue;  // full-screen overlay
                float dir = (a.anchorMin.y + a.anchorMax.y) * 0.5f < 0.5f ? 1f : -1f;
                b.anchorMin = a.anchorMin;
                b.anchorMax = a.anchorMax;
                b.pivot = a.pivot;
                b.anchoredPosition = a.anchoredPosition + new Vector2(0f, dir * (height + StackMargin));
                any = true;
            }
            return any;
        }

        private static void Create(UIService ui)
        {
            Destroy();
            var parent = UIContentGetter.Invoke(ui, null) as RectTransform;
            var healthPrefab = Resources.Load<HUDHealthController>("HUDHealth");
            var weaponsPrefab = Resources.Load<HUDWeaponsController>("HUDWeapons");
            if (parent == null || healthPrefab == null || weaponsPrefab == null)
            {
                Plugin.Log.LogWarning("P2 HUD: the game's HUD prefabs were not found.");
                return;
            }

            _health = Object.Instantiate(healthPrefab, parent);
            _health.name = "TWDLocalCoop_P2HUDHealth";
            _weapons = Object.Instantiate(weaponsPrefab, parent);
            _weapons.name = "TWDLocalCoop_P2HUDWeapons";
            _stacked = false;

            // Same draw order as P1's copies.
            if (ui.Health != null) _health.transform.SetSiblingIndex(ui.Health.transform.GetSiblingIndex() + 1);
            if (ui.Weapons != null) _weapons.transform.SetSiblingIndex(ui.Weapons.transform.GetSiblingIndex() + 1);
            _boundTo = null;
            Plugin.Log.LogInfo("P2 HUD created.");
        }

        /// <summary>Show P2's HUD exactly when P1's is shown.</summary>
        private static void SyncVisibility(Component p1Hud, Component p2Hud)
        {
            if (p1Hud == null)
            {
                p2Hud.gameObject.SetActive(false);
                return;
            }
            if (p2Hud.gameObject.activeSelf != p1Hud.gameObject.activeSelf)
                p2Hud.gameObject.SetActive(p1Hud.gameObject.activeSelf);

            var c1 = p1Hud.GetComponent<Canvas>();
            var c2 = p2Hud.GetComponent<Canvas>();
            if (c1 != null && c2 != null)
            {
                c2.enabled = c1.enabled;
                c2.sortingOrder = c1.sortingOrder;
            }

            var g1 = p1Hud.GetComponent<CanvasGroup>();
            var g2 = p2Hud.GetComponent<CanvasGroup>();
            if (g1 != null && g2 != null) g2.alpha = g1.alpha;
        }

        internal static void Destroy()
        {
            if (_health != null) Object.Destroy(_health.gameObject);
            if (_weapons != null) Object.Destroy(_weapons.gameObject);
            _health = null;
            _weapons = null;
            _boundTo = null;
        }
    }
}

namespace TWDLocalCoop
{
    /// <summary>
    /// The low-health warning is a full-screen red vignette (plus rumble on P1's controller).
    /// On P2's HUD copy it would cover the whole shared screen, and it got stuck on because P2's
    /// health is still empty when the HUD binds to it. P2's health bar already shows low health.
    /// </summary>
    [HarmonyLib.HarmonyPatch(typeof(Odaclick.TWD.UI.HUD.Health.HUDHealthCritical), nameof(Odaclick.TWD.UI.HUD.Health.HUDHealthCritical.SetController))]
    internal static class HUDHealthCritical_NotForP2
    {
        private static bool Prefix(Odaclick.TWD.UI.HUD.Health.HUDHealthCritical __instance, Odaclick.TWD.Agents.Players.PlayerController playerController)
        {
            if (!CoopState.IsP2(playerController)) return true;
            __instance.gameObject.SetActive(false);
            return false;
        }
    }
}
