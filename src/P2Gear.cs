using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using BepInEx;
using HarmonyLib;
using Odaclick.TWD.Agents.Players;
using Odaclick.TWD.Agents.Players.Components;
using Odaclick.TWD.Items;
using Odaclick.TWD.Items.Weapons;
using Odaclick.TWD.Items.Weapons.Melee;
using Odaclick.TWD.Items.Weapons.Ranged;
using Odaclick.TWD.Services;
using Odaclick.TWD.Services.CharacterSelection;
using Odaclick.TWD.Services.DataPersistence;
using Odaclick.TWD.Services.SceneNames;
using UnityEngine;

namespace WalkWithMe
{
    /// <summary>
    /// Keeps P2's weapons under the same rules as P1's: they are stored whenever the game saves a
    /// checkpoint (which includes moving to another area), come back when that checkpoint is loaded,
    /// and are forgotten when a mission starts or ends. P2's gear goes to the mod's own file, one per
    /// save slot; the game's save is never touched. Medkits are shared and stay in P1's save.
    /// </summary>
    internal static class P2Gear
    {
        private class WeaponRecord
        {
            public string Name;       // asset name: unlike the game's item ID, it doesn't depend on the language
            public BaseItemSO Asset;  // known when stored in this session
            public float Amount;      // bullets or durability
        }

        private class Gear
        {
            public PlayableCharacter Character;
            public SceneManagerService.LevelID Level;
            public WeaponRecord Melee, Primary, Secondary;
        }

        private static Gear _checkpoint;   // stored with the last checkpoint of _loadedSlot
        private static int _loadedSlot = -1;
        private static Gear _carried;      // held while P2 is away without a scene load (death, leaving co-op)
        private static PlayerController _ready; // P2, once its gear was given back

        // ------------------------------------------------------------------
        // P2's lifecycle (called by CoopManager)
        // ------------------------------------------------------------------

        /// <summary>P2 has just spawned with the default loadout: give back what it had.</summary>
        internal static void Restore(PlayerController p2)
        {
            try
            {
                var level = Scenes.CurrentLevelID;
                var gear = _carried ?? (IsArena(level) ? null : Checkpoint());
                _carried = null;
                if (gear == null || gear.Character != p2.character || gear.Level != level) return;

                // Resolve everything first: if an item is unknown, keep the default loadout.
                var melee = Build<MeleeWeapon>(gear.Melee);
                var primary = Build<RangedWeapon>(gear.Primary);
                var secondary = Build<RangedWeapon>(gear.Secondary);

                var inv = p2.PlayerInventory;
                inv.ReplaceMeleeWeapon(melee, drop: false);
                inv.ReplaceRangedWeapon(WeaponSO.SlotType.PRIMARY, primary);
                inv.ReplaceRangedWeapon(WeaponSO.SlotType.SECONDARY, secondary);
                inv.RangedWeaponActiveSlot = primary == null && secondary != null ? WeaponSO.SlotType.SECONDARY : WeaponSO.SlotType.PRIMARY;
                Plugin.Log.LogInfo($"P2 gear restored: {Describe(gear)}");
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"P2 gear not restored, using the default loadout: {e.Message}");
            }
            finally
            {
                _ready = p2;
            }
        }

        /// <summary>P2 is about to be removed mid-level: it gets the same gear if it comes back.</summary>
        internal static void Carry(PlayerController p2)
        {
            if (p2 == null || p2 != _ready) return;
            try { _carried = Capture(p2, Scenes.CurrentLevelID); }
            catch (Exception e) { Plugin.Log.LogWarning($"P2 gear not kept: {e.Message}"); }
        }

        // ------------------------------------------------------------------
        // The game's checkpoints (called by the patches below)
        // ------------------------------------------------------------------

        internal static void OnCheckpointSaved(SceneManagerService.SceneID scene)
        {
            var level = Scenes.GetLevelInfo(scene)?.levelID ?? Scenes.CurrentLevelID;
            if (IsArena(level)) return;

            // Without P2 around (solo, or still coming back), keep what was stored.
            var p2 = CoopState.P2;
            var gear = p2 != null && p2 == _ready ? Capture(p2, level) : _carried;
            if (gear == null) return;

            _checkpoint = gear;
            _loadedSlot = Slot;
            Write(gear);
            Plugin.Log.LogInfo($"P2 gear stored with the checkpoint: {Describe(gear)}");
        }

        /// <summary>The scene is about to load from the checkpoint: whatever came after it is gone.</summary>
        internal static void OnCheckpointLoaded()
        {
            _carried = null;
            _ready = null;
        }

        internal static void OnProgressReset(bool arena)
        {
            _carried = null;
            _ready = null;
            if (arena) return; // the arena doesn't affect the mission in progress
            _checkpoint = null;
            _loadedSlot = Slot;
            if (File.Exists(FilePath)) File.Delete(FilePath);
        }

        // ------------------------------------------------------------------
        // Weapons <-> records
        // ------------------------------------------------------------------

        private static readonly System.Reflection.MethodInfo MeleeSource =
            AccessTools.PropertyGetter(typeof(PlayerInventory), "_MeleeWeaponDataSource");

        private static Gear Capture(PlayerController p2, SceneManagerService.LevelID level)
        {
            var inv = p2.PlayerInventory;
            // Not CurrentMeleeWeapon: that one is null while the weapon is put away.
            var melee = MeleeSource.Invoke(inv, null) as MeleeWeapon;
            return new Gear
            {
                Character = p2.character,
                Level = level,
                Melee = Record(melee, melee?.CurrentDurability ?? 0f),
                Primary = Record(inv.InventoryWeapon(WeaponSO.SlotType.PRIMARY)),
                Secondary = Record(inv.InventoryWeapon(WeaponSO.SlotType.SECONDARY)),
            };
        }

        private static WeaponRecord Record(RangedWeapon weapon) => Record(weapon, weapon?.BulletAmount ?? 0);

        private static WeaponRecord Record(BaseItem item, float amount) =>
            item == null || item.itemSO == null ? null : new WeaponRecord { Name = item.itemSO.name, Asset = item.itemSO, Amount = amount };

        private static T Build<T>(WeaponRecord record) where T : Weapon, new()
        {
            if (record == null) return null;
            if (record.Asset == null) record.Asset = FindAsset(record.Name);
            if (record.Asset == null) throw new InvalidOperationException($"unknown item '{record.Name}'");
            var weapon = new T { itemSO = record.Asset };
            if (weapon is MeleeWeapon melee) melee.CurrentDurability = record.Amount;
            else if (weapon is RangedWeapon ranged) ranged.BulletAmount = Mathf.RoundToInt(record.Amount);
            weapon.Initialize();
            return weapon;
        }

        private static readonly AccessTools.FieldRef<ItemDatabaseService, List<BaseItemSO>> DatabaseItems =
            AccessTools.FieldRefAccess<ItemDatabaseService, List<BaseItemSO>>("_items");

        private static BaseItemSO FindAsset(string name)
        {
            var found = DatabaseItems(ServiceLocator.Get<ItemDatabaseService>())?.FirstOrDefault(i => i != null && i.name == name);
            // Character-specific weapons may be missing from the database but loaded by their users.
            return found != null ? found : Resources.FindObjectsOfTypeAll<WeaponSO>().FirstOrDefault(i => i.name == name);
        }

        // ------------------------------------------------------------------
        // File: plain "key=value" lines
        // ------------------------------------------------------------------

        private static int Slot => ServiceLocator.Get<DataPersistenceService>().CurrentSlotIndex;

        private static string FilePath => Path.Combine(Paths.ConfigPath, $"gfooky.walkwithme.p2gear.slot{Slot}.txt");

        private static Gear Checkpoint()
        {
            if (_loadedSlot != Slot)
            {
                _loadedSlot = Slot;
                _checkpoint = Read();
            }
            return _checkpoint;
        }

        private static void Write(Gear gear)
        {
            var lines = new List<string>
            {
                "# Player 2's weapons at the last checkpoint. Written by Walk With Me.",
                $"character={gear.Character}",
                $"level={gear.Level}",
            };
            void Add(string key, WeaponRecord r)
            {
                if (r != null) lines.Add($"{key}={r.Amount.ToString(CultureInfo.InvariantCulture)}|{r.Name}");
            }
            Add("melee", gear.Melee);
            Add("primary", gear.Primary);
            Add("secondary", gear.Secondary);
            File.WriteAllLines(FilePath, lines);
        }

        private static Gear Read()
        {
            if (!File.Exists(FilePath)) return null;
            var values = new Dictionary<string, string>();
            foreach (var line in File.ReadAllLines(FilePath))
            {
                int eq = line.IndexOf('=');
                if (eq > 0 && line[0] != '#') values[line.Substring(0, eq)] = line.Substring(eq + 1);
            }
            WeaponRecord Weapon(string key)
            {
                if (!values.TryGetValue(key, out var text)) return null;
                int bar = text.IndexOf('|');
                return new WeaponRecord { Amount = float.Parse(text.Substring(0, bar), CultureInfo.InvariantCulture), Name = text.Substring(bar + 1) };
            }
            return new Gear
            {
                Character = (PlayableCharacter)Enum.Parse(typeof(PlayableCharacter), values["character"]),
                Level = (SceneManagerService.LevelID)Enum.Parse(typeof(SceneManagerService.LevelID), values["level"]),
                Melee = Weapon("melee"),
                Primary = Weapon("primary"),
                Secondary = Weapon("secondary"),
            };
        }

        private static SceneManagerService Scenes => ServiceLocator.Get<SceneManagerService>();

        private static bool IsArena(SceneManagerService.LevelID level) => level == SceneManagerService.LevelID.LEVEL_ARENA;

        private static string Describe(Gear g)
        {
            string One(WeaponRecord r) => r == null ? "none" : $"{r.Name} ({r.Amount:0.#})";
            return $"{g.Character}, melee {One(g.Melee)}, primary {One(g.Primary)}, secondary {One(g.Secondary)}";
        }
    }

    // ---------------------------------------------------------------------
    // Follow the game's checkpoints. A failure here must never break the game's own save.
    // ---------------------------------------------------------------------

    [HarmonyPatch(typeof(SlotSaveData), nameof(SlotSaveData.SaveCheckpointProgress))]
    internal static class SlotSaveData_StoreP2Gear
    {
        private static void Postfix(SceneManagerService.SceneID sceneName)
        {
            P2GearPatches.Safely(() =>
            {
                // Same condition the game uses to save.
                var p1 = CoopState.GetP1();
                if (p1 != null && !p1.Stats.IsDead) P2Gear.OnCheckpointSaved(sceneName);
            });
        }
    }

    [HarmonyPatch(typeof(SlotSaveData), nameof(SlotSaveData.LoadCheckpointProgress))]
    internal static class SlotSaveData_LoadP2Gear
    {
        private static void Postfix() => P2GearPatches.Safely(P2Gear.OnCheckpointLoaded);
    }

    [HarmonyPatch(typeof(SlotSaveData), nameof(SlotSaveData.ResetCheckpointProgress))]
    internal static class SlotSaveData_ResetP2Gear
    {
        private static void Postfix(SceneManagerService.SceneID sceneID) =>
            P2GearPatches.Safely(() => P2Gear.OnProgressReset(arena: sceneID == SceneManagerService.SceneID.LEVEL_ARENA));
    }

    [HarmonyPatch(typeof(SlotSaveData), nameof(SlotSaveData.ClearCheckpoints))]
    internal static class SlotSaveData_ClearP2Gear
    {
        private static void Postfix() => P2GearPatches.Safely(() => P2Gear.OnProgressReset(arena: false));
    }

    internal static class P2GearPatches
    {
        internal static void Safely(Action action)
        {
            try { action(); }
            catch (Exception e) { Plugin.Log.LogWarning($"P2 gear: {e}"); }
        }
    }
}
