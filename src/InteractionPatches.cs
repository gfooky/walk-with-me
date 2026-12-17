using HarmonyLib;
using Odaclick.TWD.Agents.Players;
using Odaclick.TWD.Agents.Players.Components;
using Odaclick.TWD.Items;
using Odaclick.TWD.Items.Weapons;
using Odaclick.TWD.Items.Weapons.Melee;
using Odaclick.TWD.Items.Weapons.Ranged;
using Odaclick.TWD.LevelComponents.Interactables;
using System.Collections.Generic;
using System.Reflection;
using Odaclick.TWD.LevelComponents.Interactables.Lootables;
using Odaclick.TWD.Services;
using Odaclick.TWD.Services.ItemOverrideService;
using UnityEngine;

namespace TWDLocalCoop
{
    // ---------------------------------------------------------------------
    // P2 interaction: pick a target without touching P1's action hints.
    // The stock code toggles the hints of every nearby interactable every 0.2s;
    // if P2 did that too, P1's hints would flicker.
    // ---------------------------------------------------------------------

    [HarmonyPatch(typeof(PlayerInteraction), "SearchAndUpdate")]
    internal static class PlayerInteraction_SearchForP2
    {
        private static readonly AccessTools.FieldRef<PlayerInteraction, Transform> Origin =
            AccessTools.FieldRefAccess<PlayerInteraction, Transform>("_interactionOrigin");
        private static readonly AccessTools.FieldRef<PlayerInteraction, float> HighlightRange =
            AccessTools.FieldRefAccess<PlayerInteraction, float>("_highlightRange");
        private static readonly AccessTools.FieldRef<PlayerInteraction, float> ActionRange =
            AccessTools.FieldRefAccess<PlayerInteraction, float>("_interactActionRange");
        private static readonly AccessTools.FieldRef<PlayerInteraction, LayerMask> LayerMaskRef =
            AccessTools.FieldRefAccess<PlayerInteraction, LayerMask>("_layerMask");
        private static readonly AccessTools.FieldRef<PlayerInteraction, LayerMask> BlockingMask =
            AccessTools.FieldRefAccess<PlayerInteraction, LayerMask>("_blockingLayerMask");
        private static readonly AccessTools.FieldRef<PlayerInteraction, bool> Committed =
            AccessTools.FieldRefAccess<PlayerInteraction, bool>("_interactionCommitted");
        private static readonly AccessTools.FieldRef<PlayerInteraction, IInteractable> CommittedInteractable =
            AccessTools.FieldRefAccess<PlayerInteraction, IInteractable>("_committedInteractable");

        private static bool Prefix(PlayerInteraction __instance)
        {
            if (!CoopState.IsP2(__instance)) return true;

            if (Committed(__instance))
            {
                __instance.selectedInteractable = CommittedInteractable(__instance);
                return false;
            }

            var origin = Origin(__instance).position;
            float actionRange = ActionRange(__instance);

            IInteractable closest = null, closestContainer = null;
            float closestDist = float.MaxValue, closestContainerDist = float.MaxValue;

            foreach (var col in Physics.OverlapSphere(origin, HighlightRange(__instance), LayerMaskRef(__instance)))
            {
                if (!col.gameObject.activeInHierarchy) continue;
                if (!col.TryGetComponent<IInteractable>(out var it) || !it.GetInteractionEnabled()) continue;

                LayerMask blocking = BlockingMask(__instance) | it.BlockingLayers;
                if (Physics.Linecast(origin, col.transform.position, blocking)) continue;

                float d = Vector3.Distance(origin, it.Position);
                if (d > actionRange) continue;

                if (d < closestDist) { closest = it; closestDist = d; }
                if (it is LootableGenericContainer && d < closestContainerDist) { closestContainer = it; closestContainerDist = d; }
            }

            // Same rule as the game: if the closest one isn't loot, prefer a container in range.
            __instance.selectedInteractable = (closest is ILootable || closestContainer == null) ? closest : closestContainer;
            return false;
        }
    }

    // ---------------------------------------------------------------------
    // P2 loot: weapons go to P2's inventory.
    // In the game, picking up a weapon fires a global event that only P1's inventory listens to.
    // Keys, lore, knowledge, progression items and medkits still go through the event
    // (they live in the save and are shared by both players).
    // ---------------------------------------------------------------------

    // ---------------------------------------------------------------------
    // Character-specific items. Items on the ground are swapped for the version
    // of P1's character (ItemOverrideService), e.g. a base revolver becomes
    // "Rick's Magnum" when P1 is Rick. When P2 loots one, P2 gets the version
    // for P2's own character instead, and the original stays on the ground for
    // P1 (scripted pickups like the tutorial weapon keep working).
    // ---------------------------------------------------------------------

    [HarmonyPatch(typeof(PlayerInteraction), "Loot")]
    internal static class PlayerInteraction_CharacterItemsForP2
    {
        private static readonly MethodInfo LootItem = AccessTools.Method(typeof(PlayerInteraction), "LootItem");
        private static readonly PlayableCharacter[] Characters =
            { PlayableCharacter.RICK, PlayableCharacter.MICHONNE, PlayableCharacter.DARYL, PlayableCharacter.NEGAN };

        /// <summary>Ground items P2 already took its own copy of (instance ids).</summary>
        private static readonly HashSet<int> _takenByP2 = new HashSet<int>();

        private static bool Prefix(PlayerInteraction __instance, ILootable lootable)
        {
            if (!CoopState.IsP2(__instance)) return true;
            if (!(lootable is LootableGenericItem ground)) return true;
            var item = ground.lootItem;
            if (!(item is RangedWeapon) && !(item is MeleeWeapon)) return true;

            ItemOverrideService overrides;
            try { overrides = ServiceLocator.Get<ItemOverrideService>(); }
            catch { return true; }
            if (overrides?.itemOverrides == null) return true;

            // Is this the character-specific version of some base item?
            BaseItemSO baseSO = null;
            foreach (var entry in overrides.itemOverrides)
            {
                if (entry?.baseItem == null) continue;
                foreach (var c in Characters)
                {
                    if (entry.GetOverride(c)?.itemSO == item.itemSO) { baseSO = entry.baseItem; break; }
                }
                if (baseSO != null) break;
            }
            if (baseSO == null) return true; // generic item: normal loot

            var p2 = CoopState.P2;
            int id = ground.GetInstanceID();
            if (_takenByP2.Contains(id))
            {
                CoopManager.Notify("P2 already took their share of this. It's for P1.");
                return false;
            }

            var own = overrides.GetOverrideItem(baseSO, p2.character);
            if (own == null || own.itemSO == null)
            {
                CoopManager.Notify("P2 can't use this weapon. Leave it for P1.");
                return false;
            }

            var copy = (BaseItem)own.Clone();
            copy.Initialize();
            if ((bool)LootItem.Invoke(__instance, new object[] { copy }))
            {
                _takenByP2.Add(id);
                Plugin.Log.LogInfo($"P2 looted its own version of {baseSO.name}: {own.itemSO.name} (ground item {item.itemSO.name} left for P1).");
                CoopManager.Notify("P2 got their own version of this weapon.");
            }
            return false;
        }
    }

    [HarmonyPatch(typeof(PlayerInteraction), "LootItem")]
    internal static class PlayerInteraction_LootWeaponsForP2
    {
        private static bool Prefix(PlayerInteraction __instance, BaseItem item, ref bool __result)
        {
            if (!CoopState.IsP2(__instance)) return true;
            var p2 = CoopState.P2;
            var inv = p2.PlayerInventory;

            if (item is RangedWeapon ranged)
            {
                var slot = ranged.RangedSO.slotType;
                var current = inv.InventoryWeapon(slot);
                if (current == null)
                {
                    inv.ReplaceRangedWeapon(slot, ranged);
                }
                else if (current.itemSO == ranged.itemSO)
                {
                    float mult = p2.PlayerStats.GetStatMod(PlayerStats.PlayerStatMods.RANGED_WEAP_AMMO_MULT);
                    current.BulletAmount += Mathf.FloorToInt(ranged.BulletAmount * mult);
                    inv.OnRangedWeaponChanged?.Invoke(slot);
                }
                else
                {
                    inv.DropItem(current);
                    inv.ReplaceRangedWeapon(slot, ranged);
                }
                __instance.ItemName = "";
                __instance.LastLootedType = ItemType.RANGEDWEAPON;
                __result = true;
                return false;
            }

            if (item is MeleeWeapon melee)
            {
                inv.ReplaceMeleeWeapon(melee);
                __instance.ItemName = "";
                __instance.LastLootedType = ItemType.MELEEWEAPON;
                __result = true;
                return false;
            }

            return true;
        }
    }

    // ---------------------------------------------------------------------
    // P2 inventory: the "weapons already initialized" flags live in P1's save.
    // For P2 they are always false, so P2 spawns with its own character's
    // default loadout, and P2 never writes to them.
    // ---------------------------------------------------------------------

    [HarmonyPatch(typeof(PlayerInventory), "_IsMeleeWeaponInitialized", MethodType.Getter)]
    internal static class PlayerInventory_MeleeInitGet
    {
        private static bool Prefix(PlayerInventory __instance, ref bool __result)
        {
            if (!CoopState.IsP2(__instance)) return true;
            __result = false;
            return false;
        }
    }

    [HarmonyPatch(typeof(PlayerInventory), "_IsMeleeWeaponInitialized", MethodType.Setter)]
    internal static class PlayerInventory_MeleeInitSet
    {
        private static bool Prefix(PlayerInventory __instance) => !CoopState.IsP2(__instance);
    }

    [HarmonyPatch(typeof(PlayerInventory), "_AreRangedWeaponsInitialized", MethodType.Getter)]
    internal static class PlayerInventory_RangedInitGet
    {
        private static bool Prefix(PlayerInventory __instance, ref bool __result)
        {
            if (!CoopState.IsP2(__instance)) return true;
            __result = false;
            return false;
        }
    }

    [HarmonyPatch(typeof(PlayerInventory), "_AreRangedWeaponsInitialized", MethodType.Setter)]
    internal static class PlayerInventory_RangedInitSet
    {
        private static bool Prefix(PlayerInventory __instance) => !CoopState.IsP2(__instance);
    }

    // ---------------------------------------------------------------------
    // Shared medkits: the game keeps a single medkit counter in the save. When P2
    // uses a medkit, notify P1's inventory so P1's HUD refreshes.
    // ---------------------------------------------------------------------

    [HarmonyPatch(typeof(PlayerInventory), nameof(PlayerInventory.RemoveMedkit))]
    internal static class PlayerInventory_RemoveMedkitRefreshP1
    {
        private static void Postfix(PlayerInventory __instance)
        {
            if (!CoopState.IsP2(__instance)) return;
            var p1 = CoopState.GetP1();
            if (p1 != null) p1.PlayerInventory.OnMedkitsChanged?.Invoke();
        }
    }
}
