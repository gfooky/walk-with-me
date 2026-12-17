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
    /// medkits, cooldowns, weapons, ammo) bound to P2 through their SetPlayer API, mirrored to the
    /// right side of the screen. They show and hide together with P1's HUD (cutscenes, menus).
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
            Mirror(_health.transform);
            Mirror(_weapons.transform);

            // Same draw order as P1's copies.
            if (ui.Health != null) _health.transform.SetSiblingIndex(ui.Health.transform.GetSiblingIndex() + 1);
            if (ui.Weapons != null) _weapons.transform.SetSiblingIndex(ui.Weapons.transform.GetSiblingIndex() + 1);
            _boundTo = null;
            Plugin.Log.LogInfo("P2 HUD created.");
        }

        /// <summary>Moves every top-level HUD element to the opposite side of the screen.</summary>
        private static void Mirror(Transform root)
        {
            foreach (Transform child in root)
            {
                if (!(child is RectTransform rt)) continue;
                var min = rt.anchorMin;
                var max = rt.anchorMax;
                rt.anchorMin = new Vector2(1f - max.x, min.y);
                rt.anchorMax = new Vector2(1f - min.x, max.y);
                rt.pivot = new Vector2(1f - rt.pivot.x, rt.pivot.y);
                rt.anchoredPosition = new Vector2(-rt.anchoredPosition.x, rt.anchoredPosition.y);
            }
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
