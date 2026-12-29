using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using Burst2Flame;
using HarmonyLib;
using UnityEngine;

namespace SignatureFortunes
{
    /// <summary>
    /// Gives each custom roguelike class a permanent, built-in fortune that uses no fortune slot.
    /// The fortune is the game's own status, so it levels, grants skills and syncs as normal.
    /// </summary>
    [BepInPlugin(Id, "Signature Fortunes", "1.1.0")]
    [BepInDependency("bfivealive.stolenrealm.roguelikeclassesmod", BepInDependency.DependencyFlags.SoftDependency)]
    public class Plugin : BaseUnityPlugin
    {
        public const string Id = "gianni.stolenrealm.signaturefortunes";

        internal static ManualLogSource Log;

        private void Awake()
        {
            Log = Logger;
            Signatures.Bind(Config);

            // Applied one at a time, so a game update that breaks one leaves the rest working.
            var harmony = new Harmony(Id);
            foreach (Type patch in new[] { typeof(SyncPatch), typeof(LoadPatch), typeof(TilePatch), typeof(TooltipPatch), typeof(EquipPatch) })
            {
                try { harmony.PatchAll(patch); }
                catch (Exception e) { Log.LogError(patch.Name + " could not be applied: " + e); }
            }

            Log.LogInfo("Signature Fortunes loaded.");
        }
    }

    internal static class Signatures
    {
        // Roguelike Classes Mod names each preset object with this prefix plus the class id.
        private const string PresetPrefix = "RoguelikeClassesMod_";
        private const float MaxFortuneLevel = 30f;

        private static readonly string[][] Defaults =
        {
            new[] { "avatar-of-frost",   "The Last Winter",      "Frozen Lich Heart" },
            new[] { "glacial-bulwark",   "Permafrost Colossus",  "Emblem of the Iron Fortress" },
            new[] { "avatar-of-storm",   "Skybreaker",           "Ball Lightning" },
            new[] { "stormcrit",         "Stormjudge",           "Overflowing Energy" },
            new[] { "stormfrost",        "Whiteout",             "Elemental Equilibrium" },
            new[] { "deadeye",           "Horizon's End",        "Crystal Ball" },
            new[] { "gunslinger",        "Sixgun Revenant",      "Point Blank" },
            new[] { "avatar-of-night",   "The Hollow Moon",      "Drop of Shadow" },
            new[] { "dragonblood-lycan", "Fangwyrm",             "Bloodied Bargain" },
            new[] { "bone-martyr",       "The Bone Martyr",      "Unholy Sacrifice" },
            new[] { "wild-hunt",         "The Wild Hunt",        "Mark of the Alpha" },
        };

        private static readonly Dictionary<string, ConfigEntry<string>> Entries =
            new Dictionary<string, ConfigEntry<string>>(StringComparer.Ordinal);

        private static readonly Dictionary<string, ActionStatusInfo> Resolved =
            new Dictionary<string, ActionStatusInfo>(StringComparer.Ordinal);

        private static readonly Dictionary<SpecialPresetInfo, ActionStatusInfo> Tiles =
            new Dictionary<SpecialPresetInfo, ActionStatusInfo>();

        private static bool listed;

        internal static void Bind(ConfigFile config)
        {
            foreach (string[] d in Defaults)
            {
                Entries[d[0]] = config.Bind("Fortunes", d[0], d[2],
                    "Built-in fortune for " + d[1] + ". Any name from SignatureFortunes-list.txt; leave empty for none. Restart the game after changing it.");
            }
        }

        internal static ActionStatusInfo For(CharacterPresetFile preset)
        {
            if (preset == null || preset.name == null || !preset.name.StartsWith(PresetPrefix, StringComparison.Ordinal))
                return null;

            string id = preset.name.Substring(PresetPrefix.Length);
            if (!Entries.TryGetValue(id, out ConfigEntry<string> entry) || string.IsNullOrWhiteSpace(entry.Value))
                return null;

            if (Resolved.TryGetValue(id, out ActionStatusInfo known))
                return known;

            if (Game.Instance == null || Game.Instance.ActionStatuses == null || Game.Instance.ActionStatuses.Count == 0)
                return null; // game data not loaded yet; ask again later

            // Read the full list rather than Game.Fortunes: that property caches its first answer,
            // and asking too early would leave the game itself with an empty fortune list.
            ActionStatusInfo[] fortunes = Game.Instance.ActionStatuses
                .Where(s => s != null && s.StatusType == StatusType.Fortune).ToArray();
            if (fortunes.Length == 0)
                return null;

            WriteList(fortunes);

            string wanted = entry.Value.Trim();
            ActionStatusInfo found = fortunes.FirstOrDefault(f => f != null && Matches(f, wanted));
            if (found == null)
                Plugin.Log.LogWarning("No fortune called '" + wanted + "' for class " + id + "; it gets none. See SignatureFortunes-list.txt.");
            else
                Plugin.Log.LogInfo(id + " has the built-in fortune " + found.Name + ".");

            Resolved[id] = found;
            return found;
        }

        private static bool Matches(ActionStatusInfo f, string wanted)
        {
            if (string.Equals(f.Name?.Trim(), wanted, StringComparison.OrdinalIgnoreCase))
                return true;
            // The displayed name can differ from the name of the asset it was built from.
            return f.LinkedEventStatus != null
                && string.Equals(f.LinkedEventStatus.name?.Trim(), wanted, StringComparison.OrdinalIgnoreCase);
        }

        private static void WriteList(ActionStatusInfo[] fortunes)
        {
            if (listed)
                return;
            listed = true;
            try
            {
                File.WriteAllLines(Path.Combine(Paths.ConfigPath, "SignatureFortunes-list.txt"),
                    fortunes.Where(f => f != null).OrderBy(f => f.Name)
                            .Select(f => f.Name + "  [" + f.Rarity + "]  " + (f.Description ?? "").Replace("\r", "").Replace("\n", " ")));
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("Could not write the fortune list: " + e.Message);
            }
        }

        /// <summary>Puts the built-in fortune on the character, once, at the character's level.</summary>
        internal static void Apply(Character character)
        {
            if (character == null)
                return;

            ActionStatusInfo info = For(character.CharacterPresetFile);
            if (info == null || character.ActionStatuses.Any(s => s != null && s.ActionStatusInfo == info))
                return;

            GameLogic.instance.CreateActionStatus(character, character, info, PersistentDurationType.Permanent,
                hidePopupText: true, level: Mathf.Clamp(character.Level, 1f, MaxFortuneLevel));
        }

        /// <summary>Lists the fortune among the passives on the class tile. Display only.</summary>
        internal static void AddToTile(CharacterPresetFile preset)
        {
            ActionStatusInfo info = For(preset);
            if (info == null)
                return;

            SpecialPresetInfo[] current = preset.SpecialPresetInfo ?? new SpecialPresetInfo[0];
            if (current.Any(p => p != null && Tiles.ContainsKey(p)))
                return;

            var tile = new SpecialPresetInfo
            {
                Icon = info.StatusIcon,
                Title = info.Name,
                Description = info.Description,
                SkillTriggers = new SkillTrigger[0],
                CharacterEffects = new CharacterEffectInfo[0]
            };
            Tiles[tile] = info;
            preset.SpecialPresetInfo = current.Concat(new[] { tile }).ToArray();
        }

        internal static ActionStatusInfo FromTile(SpecialPresetInfo tile)
        {
            return tile != null && Tiles.TryGetValue(tile, out ActionStatusInfo info) ? info : null;
        }
    }

    internal static class Guard
    {
        internal static void Safely(string what, Action action)
        {
            try { action(); }
            catch (Exception e) { Plugin.Log.LogError(what + " failed: " + e); }
        }
    }

    [HarmonyPatch]
    internal static class SyncPatch
    {
        // Creation, and "retry with the same setup".
        [HarmonyPatch(typeof(Character), nameof(Character.SyncCharacterToPreset))]
        [HarmonyPostfix]
        private static void AfterSync(Character __instance) => Guard.Safely("Adding the built-in fortune", () => Signatures.Apply(__instance));
    }

    [HarmonyPatch]
    internal static class LoadPatch
    {
        // Loading a save, and levelling up. The game removes every fortune status here, then
        // restores only the slotted ones, so the built-in one goes back on at the new level.
        [HarmonyPatch(typeof(Character), nameof(Character.LoadFortunes))]
        [HarmonyPostfix]
        private static void AfterLoadFortunes(Character __instance) => Guard.Safely("Restoring the built-in fortune", () => Signatures.Apply(__instance));
    }

    [HarmonyPatch]
    internal static class TilePatch
    {
        [HarmonyPatch(typeof(CharacterPresetTile), nameof(CharacterPresetTile.CharacterPresetFile), MethodType.Setter)]
        [HarmonyPrefix]
        private static void BeforeTile(CharacterPresetFile value) => Guard.Safely("Showing the built-in fortune", () => Signatures.AddToTile(value));
    }

    [HarmonyPatch]
    internal static class TooltipPatch
    {
        // The game's fortune tooltip fills in the numbers; the plain passive one would not.
        [HarmonyPatch(typeof(GenericSlot), nameof(GenericSlot.MouseOver))]
        [HarmonyPrefix]
        private static bool TileTooltip(SpecialPresetInfo ___specialPresetInfo)
        {
            ActionStatusInfo info = Signatures.FromTile(___specialPresetInfo);
            if (info == null)
                return true;
            try
            {
                Character viewer = GUIManager.instance.tooltip.TooltipCharacter;
                GUIManager.instance.tooltip.ShowActionStatusTooltip(info, viewer, viewer, null,
                    PersistentDurationType.Permanent, "Built in. Uses no fortune slot.");
                return false;
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("Fortune tooltip failed, using the plain one: " + e.Message);
                return true;
            }
        }
    }

    [HarmonyPatch]
    internal static class EquipPatch
    {
        // Finding the same fortune in a run must not stack it with the built-in one.
        [HarmonyPatch(typeof(FortuneWindow), nameof(FortuneWindow.SelectedAvailableSlot))]
        [HarmonyPrefix]
        private static bool BeforeEquip(FortuneSlot fortuneSlot)
        {
            try
            {
                ActionStatusInfo info = Signatures.For(GameLogic.instance.CurrentlySelectedCharacter?.CharacterPresetFile);
                if (info == null || fortuneSlot?.FortuneSaveData == null || fortuneSlot.FortuneSaveData.Guid != info.Guid.ToString())
                    return true;
                ConfirmWindow.Instance.ShowPopupMessage("Cannot Equip Fortune", "This class already has " + info.Name + " built in.");
                return false;
            }
            catch (Exception e)
            {
                Plugin.Log.LogError("Fortune equip check failed: " + e);
                return true;
            }
        }
    }
}
