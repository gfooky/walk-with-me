using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Odaclick.TWD.UI;
using Odaclick.TWD.UI.Menu.Settings;
using TMPro;
using UnityEngine;
using UnityEngine.Localization;
using UnityEngine.Localization.Components;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace TWDLocalCoop
{
    /// <summary>
    /// Adds a "CO-OP" section at the bottom of the game's settings menu. The rows are clones
    /// of the game's own option rows (same look, sounds and gamepad navigation); their texts
    /// are set directly instead of through the game's localization tables. Changes are written
    /// to the mod's .cfg immediately.
    /// </summary>
    [HarmonyPatch(typeof(UIMenuSettings), "OnEnable")]
    internal static class SettingsMenu_CoopSection
    {
        private const string Marker = "TWDLocalCoop_Title";

        private static readonly AccessTools.FieldRef<UIMenuSettings, Transform> ContentContainer =
            AccessTools.FieldRefAccess<UIMenuSettings, Transform>("_contentContainer");
        private static readonly AccessTools.FieldRef<UIMenuSettings, RectTransform> UiTitle =
            AccessTools.FieldRefAccess<UIMenuSettings, RectTransform>("_uiTitle");
        private static readonly AccessTools.FieldRef<UIMenuSettings, UIGenericOptionList> ShowHealthBars =
            AccessTools.FieldRefAccess<UIMenuSettings, UIGenericOptionList>("_showHealthBars");
        private static readonly AccessTools.FieldRef<UIMenuSettings, LocalizeStringEvent> Description =
            AccessTools.FieldRefAccess<UIMenuSettings, LocalizeStringEvent>("_description");
        private static readonly AccessTools.FieldRef<UIMenuSettings, ScrollRect> Scroll =
            AccessTools.FieldRefAccess<UIMenuSettings, ScrollRect>("_scrollRect");
        private static readonly MethodInfo SelectableListGetter = AccessTools.PropertyGetter(typeof(UIMenuSettings), "_SelectableList");
        private static readonly MethodInfo HandleSelectableSelected = AccessTools.Method(typeof(UIMenuSettings), "HandleSelectableSelected");

        private static readonly AccessTools.FieldRef<UIGenericOptionList, List<LocalizedString>> OptionTexts =
            AccessTools.FieldRefAccess<UIGenericOptionList, List<LocalizedString>>("_optionTexts");
        private static readonly AccessTools.FieldRef<UIGenericOptionList, LocalizeStringEvent> OptionDisplay =
            AccessTools.FieldRefAccess<UIGenericOptionList, LocalizeStringEvent>("_optionDisplay");

        private static readonly float[] FriendlyFireSteps = { 0.25f, 0.5f, 0.75f, 1f };

        /// <summary>Re-reads the config into the rows every time the menu opens.</summary>
        private static readonly List<Action> _refreshers = new List<Action>();

        private static void Prefix(UIMenuSettings __instance)
        {
            try
            {
                var content = ContentContainer(__instance);
                if (content == null) return;
                if (content.Find(Marker) == null) Build(__instance, content);
                foreach (var refresh in _refreshers) refresh();
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"Could not add the co-op section to the settings menu: {e}");
            }
        }

        private static void Build(UIMenuSettings menu, Transform content)
        {
            _refreshers.Clear();
            var template = ShowHealthBars(menu);
            var titleTemplate = UiTitle(menu);
            var description = Description(menu);
            var descriptionText = description != null ? description.GetComponent<TMP_Text>() : null;
            var list = (List<UIGenericSelectable>)SelectableListGetter.Invoke(menu, null);

            // The shared description box is driven by localization. Our rows switch it to plain
            // text; selecting any of the game's own rows switches it back (rows added by mods, named
            // "TWD...", are skipped so one mod does not undo another's text).
            foreach (var original in list.Where(s => s != null && !s.name.StartsWith("TWD")).ToList())
                original.OnSelected.AddListener(_ => { if (description != null) description.enabled = true; });

            var title = Object.Instantiate(titleTemplate.gameObject, content);
            title.name = Marker;
            SetPlainText(title, "CO-OP");

            var rows = new List<UIGenericOptionList>
            {
                CreateRow(menu, template, content, "Player 2 can join",
                    "Shows \"Join as Player 2\" in the pause menu. Pause with the second controller and confirm it there to join. Turn off if you always play solo.",
                    new[] { "Off", "On" },
                    () => Plugin.PauseMenuJoin.Value ? 1 : 0,
                    i => Plugin.PauseMenuJoin.Value = i == 1,
                    description, descriptionText),

                CreateRow(menu, template, content, "Downed players",
                    "When a player runs out of health while the partner is standing. Revive: the partner holds Interact next to them. " +
                    "Until checkpoint: they stay down until the next checkpoint or the end of the level. Auto respawn: they get up by themselves after a few seconds.",
                    new[] { "Revive", "Until checkpoint", "Auto respawn" },
                    () => (int)Plugin.DownedModeSetting.Value,
                    i => Plugin.DownedModeSetting.Value = (DownedMode)i,
                    description, descriptionText),

                CreateRow(menu, template, content, "Friendly fire",
                    "Players can hurt each other with melee attacks, explosions and stray bullets. Aim assist never locks on to your partner.",
                    new[] { "Off", "On" },
                    () => Plugin.FriendlyFire.Value ? 1 : 0,
                    i => Plugin.FriendlyFire.Value = i == 1,
                    description, descriptionText),

                CreateRow(menu, template, content, "Friendly fire damage",
                    "How much damage players deal to each other when friendly fire is on.",
                    FriendlyFireSteps.Select(v => $"{v * 100:0}%").ToArray(),
                    () => NearestStep(Plugin.FriendlyFireDamage.Value),
                    i => Plugin.FriendlyFireDamage.Value = FriendlyFireSteps[i],
                    description, descriptionText),

                CreateRow(menu, template, content, "P2 HUD",
                    "Shows Player 2's health, weapons and ammo next to P1's, in the game's own HUD style.",
                    new[] { "Off", "On" },
                    () => Plugin.ShowHud.Value ? 1 : 0,
                    i => Plugin.ShowHud.Value = i == 1,
                    description, descriptionText),
            };

            // First co-op row: keep the section title in view (other mods may add sections below).
            var scroll = Scroll(menu);
            var titleRect = title.GetComponent<RectTransform>();
            rows[0].OnSelected.AddListener(_ => ScrollIntoView(scroll, titleRect));

            // Joining the game's list gives our rows its navigation, cancel and sound handling.
            list.AddRange(rows);
            Plugin.Log.LogInfo("Co-op section added to the settings menu.");
        }

        private static UIGenericOptionList CreateRow(UIMenuSettings menu, UIGenericOptionList template, Transform parent,
            string label, string descriptionText, string[] options, Func<int> get, Action<int> set,
            LocalizeStringEvent description, TMP_Text descriptionTmp)
        {
            var go = Object.Instantiate(template.gameObject, parent);
            go.name = "TWDLocalCoop_" + label.Replace(" ", "");
            var row = go.GetComponent<UIGenericOptionList>();

            var display = OptionDisplay(row);
            var displayTmp = display != null ? display.GetComponent<TMP_Text>() : null;
            foreach (var lse in go.GetComponentsInChildren<LocalizeStringEvent>(true)) lse.enabled = false;
            var labelTmp = go.GetComponentsInChildren<TMP_Text>(true).FirstOrDefault(t => t != displayTmp);
            if (labelTmp != null) labelTmp.text = label;

            OptionTexts(row) = options.Select(_ => new LocalizedString()).ToList();

            bool refreshing = false;
            row.OnValueChanged.AddListener(i =>
            {
                if (displayTmp != null) displayTmp.text = options[i];
                if (!refreshing) set(i);
            });
            row.OnSelected.AddListener(_ =>
            {
                if (description != null) description.enabled = false;
                if (descriptionTmp != null) descriptionTmp.text = descriptionText;
                HandleSelectableSelected.Invoke(menu, new object[] { row });
            });

            _refreshers.Add(() =>
            {
                refreshing = true;
                row.CurrentValue = Mathf.Clamp(get(), 0, options.Length - 1);
                refreshing = false;
            });
            return row;
        }

        private static void ScrollIntoView(ScrollRect scroll, RectTransform target)
        {
            if (scroll == null || target == null || scroll.content == null) return;
            var content = scroll.content;
            var viewport = scroll.viewport != null ? scroll.viewport : (RectTransform)scroll.transform;
            var scrollable = content.rect.height - viewport.rect.height;
            if (scrollable <= 0f) return;
            var corners = new Vector3[4];
            target.GetWorldCorners(corners);
            var fromTop = content.rect.yMax - content.InverseTransformPoint(corners[1]).y;
            scroll.verticalNormalizedPosition = 1f - Mathf.Clamp01(fromTop / scrollable);
        }

        private static void SetPlainText(GameObject go, string text)
        {
            foreach (var lse in go.GetComponentsInChildren<LocalizeStringEvent>(true)) lse.enabled = false;
            foreach (var tmp in go.GetComponentsInChildren<TMP_Text>(true)) tmp.text = text;
        }

        private static int NearestStep(float value)
        {
            int best = 0;
            for (int i = 1; i < FriendlyFireSteps.Length; i++)
                if (Mathf.Abs(FriendlyFireSteps[i] - value) < Mathf.Abs(FriendlyFireSteps[best] - value)) best = i;
            return best;
        }
    }
}
