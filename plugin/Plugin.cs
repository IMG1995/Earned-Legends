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
    /// Gives each custom roguelike class one or more permanent, built-in fortunes that use no fortune slot.
    /// The fortune is the game's own status, so it levels, grants skills and syncs as normal.
    /// </summary>
    [BepInPlugin(Id, "Signature Fortunes", "1.6.0")]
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
            foreach (Type patch in new[] { typeof(SyncPatch), typeof(LoadPatch), typeof(TilePatch), typeof(TierLabelPatch), typeof(TooltipPatch), typeof(EquipPatch), typeof(PresetPatch) })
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
            new[] { "avatar-of-storm",   "Skybreaker",           "Ball Lightning; Overflowing Energy" },
            new[] { "stormcrit",         "Stormjudge",           "Overflowing Energy" },
            new[] { "stormfrost",        "Whiteout",             "Elemental Equilibrium" },
            new[] { "deadeye",           "Horizon's End",        "Crystal Ball" },
            new[] { "gunslinger",        "Sixgun Revenant",      "Point Blank" },
            new[] { "avatar-of-night",   "The Hollow Moon",      "Drop of Shadow" },
            new[] { "dragonblood-lycan", "Fangwyrm",             "Ebony Dragon Scale; Ivory Dragon Scale" },
            new[] { "bone-martyr",       "The Bone Martyr",      "Unholy Sacrifice; Drop of Shadow" },
            new[] { "wild-hunt",         "The Wild Hunt",        "Mark of the Alpha" },
            new[] { SuperMadMage,        "The Archmage",         "Elemental Equilibrium; Soul of Fire; Frozen Lich Heart" },
            new[] { Bergelmir,           "Bergelmir",            "Strength of the Ymir; Blessing of the Mountain; Emblem of the Iron Fortress" },
        };

        // Now called The Archmage. The id stays, so characters made before the rename still load.
        private const string SuperMadMage = "super-mad-mage";

        private const string Bergelmir = "bergelmir";

        // Some of their skills, found by asset name because some displayed names are uncertain. The class file
        // cannot do that, and one name it does not know would drop the whole class.
        private static readonly Dictionary<string, string[]> ExtraSkills = new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            { SuperMadMage, new[] { "LTN_3_P2_Energy Shield", "FIRE_5_P1_Flame Lash", "LTN_5_P2_Thunder Struck" } },
            { Bergelmir, new[] { "WAR_5_P1_Colossus", "WAR_5_P2_Indestructible", "Evolution", "WAR_5_A2_Unyielding Contender",
                                 "WAR_4_P3_Executioner", "WAR_3_P3_Two-Handed Mastery", "WAR_2_A7_Charge", "WAR_1_A3_Fracture" } },
        };

        private static readonly ActionStatusInfo[] None = new ActionStatusInfo[0];

        private static readonly Dictionary<string, ConfigEntry<string>> Entries =
            new Dictionary<string, ConfigEntry<string>>(StringComparer.Ordinal);

        private static readonly Dictionary<string, ActionStatusInfo[]> Resolved =
            new Dictionary<string, ActionStatusInfo[]>(StringComparer.Ordinal);

        private static readonly Dictionary<SpecialPresetInfo, ActionStatusInfo> Tiles =
            new Dictionary<SpecialPresetInfo, ActionStatusInfo>();

        private static bool listed;

        internal static void Bind(ConfigFile config)
        {
            foreach (string[] d in Defaults)
            {
                Entries[d[0]] = config.Bind("Fortunes", d[0], d[2],
                    "Built-in fortune for " + d[1] + ". Any name from SignatureFortunes-list.txt, several separated by semicolons; leave empty for none. Restart the game after changing it.");
            }

            // A config made by an older version still holds the old defaults, which would hide the new ones.
            // Done once each, so anyone who picks the old fortune again afterwards keeps it.
            ConfigEntry<int> version = config.Bind("Internal", "ConfigVersion", 0, "Used by the mod to update old settings once. Leave it alone.");
            if (version.Value < 1)
                Upgrade("dragonblood-lycan", "Bloodied Bargain");
            if (version.Value < 2)
                Upgrade("avatar-of-storm", "Ball Lightning");
            if (version.Value < 2)
                version.Value = 2;
        }

        private static void Upgrade(string id, string oldDefault)
        {
            ConfigEntry<string> entry = Entries[id];
            if (string.Equals(entry.Value?.Trim(), oldDefault, StringComparison.OrdinalIgnoreCase))
                entry.Value = (string)entry.DefaultValue;
        }

        // Stormjudge was merged into Skybreaker. A saved character looks its class up when it levels or retries and
        // breaks without it, so the class stays loaded and only leaves the list of classes to pick.
        private static readonly HashSet<string> Retired = new HashSet<string>(StringComparer.Ordinal) { "stormcrit" };

        // Classes that also get the innate passive of one of the game's own classes, by that class's asset name.
        // The game reads it from the class itself every time it works out a stat, so loading, levelling and retrying need nothing more.
        private static readonly Dictionary<string, string> Innate = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            { "glacial-bulwark", "T2_Bulwark" }, // Return Damage Physical each level
        };

        private static CharacterPresetFile[] prepared;

        internal static void Prepare(CharacterPresetFile[] presets)
        {
            if (presets == null || ReferenceEquals(presets, prepared))
                return;
            prepared = presets;

            foreach (CharacterPresetFile preset in presets)
            {
                string id = IdOf(preset);
                if (id == null)
                    continue;
                if (Retired.Contains(id))
                    preset.PresetType = NoMode;
                if (Innate.TryGetValue(id, out string from))
                    CopyInnate(preset, presets.FirstOrDefault(p => p != null && p.name == from), from);
            }
        }

        private static void CopyInnate(CharacterPresetFile preset, CharacterPresetFile source, string from)
        {
            SpecialPresetInfo[] passives = source?.SpecialPresetInfo ?? new SpecialPresetInfo[0];
            if (passives.Length == 0)
            {
                Plugin.Log.LogWarning(IdOf(preset) + " did not get the passive of " + from + ": not found.");
                return;
            }
            SpecialPresetInfo[] current = preset.SpecialPresetInfo ?? new SpecialPresetInfo[0];
            preset.SpecialPresetInfo = passives.Concat(current.Except(passives)).ToArray();
            Plugin.Log.LogInfo(IdOf(preset) + " also has the passive of " + from + ": " + string.Join(", ", passives.Select(p => p.Title).ToArray()));
        }

        // Neither campaign nor roguelike, so neither class list shows it. The lookup by id ignores the mode.
        internal const GameMode NoMode = (GameMode)(-1);

        private static string IdOf(CharacterPresetFile preset)
        {
            return preset == null || preset.name == null || !preset.name.StartsWith(PresetPrefix, StringComparison.Ordinal)
                ? null : preset.name.Substring(PresetPrefix.Length);
        }

        internal static ActionStatusInfo[] For(CharacterPresetFile preset)
        {
            string id = IdOf(preset);
            if (id == null || !Entries.TryGetValue(id, out ConfigEntry<string> entry) || string.IsNullOrWhiteSpace(entry.Value))
                return None;

            if (Resolved.TryGetValue(id, out ActionStatusInfo[] known))
                return known;

            if (Game.Instance == null || Game.Instance.ActionStatuses == null || Game.Instance.ActionStatuses.Count == 0)
                return None; // game data not loaded yet; ask again later

            // Read the full list rather than Game.Fortunes: that property caches its first answer,
            // and asking too early would leave the game itself with an empty fortune list.
            ActionStatusInfo[] fortunes = Game.Instance.ActionStatuses
                .Where(s => s != null && s.StatusType == StatusType.Fortune).ToArray();
            if (fortunes.Length == 0)
                return None;

            WriteList(fortunes);

            var found = new List<ActionStatusInfo>();
            foreach (string wanted in entry.Value.Split(';').Select(n => n.Trim()).Where(n => n.Length > 0))
            {
                ActionStatusInfo match = fortunes.FirstOrDefault(f => Matches(f, wanted));
                if (match == null)
                    Plugin.Log.LogWarning("No fortune called '" + wanted + "' for class " + id + "; skipped. See SignatureFortunes-list.txt.");
                else if (!found.Contains(match))
                {
                    found.Add(match);
                    Plugin.Log.LogInfo(id + " has the built-in fortune " + match.Name + ".");
                }
            }

            return Resolved[id] = found.ToArray();
        }

        /// <summary>Adds the skills that are looked up by asset name to the class, once.</summary>
        internal static void AddSkills(CharacterPresetFile preset)
        {
            string id = IdOf(preset);
            if (id == null || !ExtraSkills.TryGetValue(id, out string[] wanted) || Game.Instance == null || Game.Instance.Skills == null || Game.Instance.Skills.Count == 0)
                return;

            SkillInfo[] current = preset.StartingSkills ?? new SkillInfo[0];
            var added = new List<SkillInfo>();
            foreach (string asset in wanted)
            {
                SkillInfo skill = Game.Instance.Skills.FirstOrDefault(s => s != null && string.Equals(s.name, asset, StringComparison.OrdinalIgnoreCase))
                    ?? Game.Instance.Skills.FirstOrDefault(s => s != null && string.Equals(s.SkillName, asset.Substring(asset.LastIndexOf('_') + 1), StringComparison.OrdinalIgnoreCase));
                if (skill == null)
                    Plugin.Log.LogWarning("No skill asset called '" + asset + "'; " + id + " starts without it.");
                else if (!current.Contains(skill))
                {
                    added.Add(skill);
                    Plugin.Log.LogInfo(id + " starts with " + skill.SkillName + ".");
                }
            }
            if (added.Count > 0)
                preset.StartingSkills = current.Concat(added).ToArray();
        }

        internal static string TierLabel(CharacterPresetFile preset)
        {
            string id = IdOf(preset);
            return id == SuperMadMage || id == Bergelmir ? "Tier 7" : null;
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

        /// <summary>Puts the built-in fortunes on the character, once each, at the character's level.</summary>
        internal static void Apply(Character character)
        {
            if (character == null)
                return;

            foreach (ActionStatusInfo info in For(character.CharacterPresetFile))
            {
                if (character.ActionStatuses.Any(s => s != null && s.ActionStatusInfo == info))
                    continue;

                GameLogic.instance.CreateActionStatus(character, character, info, PersistentDurationType.Permanent,
                    hidePopupText: true, level: Mathf.Clamp(character.Level, 1f, MaxFortuneLevel));
            }
        }

        /// <summary>
        /// The game equips the starting gear before the fortunes are on. Without Strength of the Ymir the second
        /// two-handed weapon pushes the first into the bag, so both are put on again once the fortune is there.
        /// Only for a new character: on a loaded one the player's own choice of weapons stands.
        /// </summary>
        internal static void EquipBothTwoHanders(Character character)
        {
            CharacterPresetFile preset = character?.CharacterPresetFile;
            if (IdOf(preset) == null || !(preset.MainHand is WeaponInfo main) || !(preset.OffHand is WeaponInfo off)
                || !main.IsTwoHanded || !off.IsTwoHanded || character.IsDualWielding2H)
                return;

            if (!character.CanDualWield2H)
            {
                Plugin.Log.LogWarning(preset.PresetName + " cannot dual wield two-handed weapons; the second one stays in the bag.");
                return;
            }

            Item first = character.Items.FirstOrDefault(i => i != null && i.ItemInfo == main);
            Item second = character.Items.FirstOrDefault(i => i != null && i != first && i.ItemInfo == off);
            if (first == null || second == null)
            {
                Plugin.Log.LogWarning(preset.PresetName + ": a starting weapon is missing from the bag.");
                return;
            }

            if (first.equipped)
                character.UnequipItem(first, false);
            if (second.equipped)
                character.UnequipItem(second, false);
            character.EquipItem(first, false);
            character.EquipItem(second, false);

            // Taking a weapon off clears its attack from the skill bar, so the main one goes back where the game puts it.
            if (main.BasicSkill != null && main.BasicSkill.ActionsGranted.Length > 0)
                character.EquippedActionSlotsDict[main.BasicSkill.ActionsGranted[0]] = new List<(int, int)> { (1, 0) };
            character.QueueCharacterSave();

            Plugin.Log.LogInfo(preset.PresetName + (character.IsDualWielding2H ? " starts with both weapons in hand." : " could not take both weapons in hand."));
        }

        /// <summary>Lists the fortunes among the passives on the class tile. Display only.</summary>
        internal static void AddToTile(CharacterPresetFile preset)
        {
            ActionStatusInfo[] infos = For(preset);
            if (infos.Length == 0)
                return;

            SpecialPresetInfo[] current = preset.SpecialPresetInfo ?? new SpecialPresetInfo[0];
            if (current.Any(p => p != null && Tiles.ContainsKey(p)))
                return;

            var tiles = new List<SpecialPresetInfo>();
            foreach (ActionStatusInfo info in infos)
            {
                var tile = new SpecialPresetInfo
                {
                    Icon = info.StatusIcon,
                    Title = info.Name,
                    Description = info.Description,
                    SkillTriggers = new SkillTrigger[0],
                    CharacterEffects = new CharacterEffectInfo[0]
                };
                Tiles[tile] = info;
                tiles.Add(tile);
            }
            preset.SpecialPresetInfo = current.Concat(tiles).ToArray();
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
        [HarmonyPatch(typeof(Character), nameof(Character.SyncCharacterToPreset))]
        [HarmonyPrefix]
        private static void BeforeSync(CharacterPresetFile __0) => Guard.Safely("Adding the extra skills", () => Signatures.AddSkills(__0));

        // Creation, and "retry with the same setup".
        [HarmonyPatch(typeof(Character), nameof(Character.SyncCharacterToPreset))]
        [HarmonyPostfix]
        private static void AfterSync(Character __instance)
        {
            Guard.Safely("Adding the built-in fortune", () => Signatures.Apply(__instance));
            Guard.Safely("Equipping both two-handed weapons", () => Signatures.EquipBothTwoHanders(__instance));
        }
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
        private static void BeforeTile(CharacterPresetFile value)
        {
            Guard.Safely("Adding the extra skills", () => Signatures.AddSkills(value));
            Guard.Safely("Showing the built-in fortune", () => Signatures.AddToTile(value));
        }
    }

    [HarmonyPatch]
    internal static class TierLabelPatch
    {
        private static readonly Dictionary<CharacterPresetTile, string> Originals = new Dictionary<CharacterPresetTile, string>();

        // The game has three tiers, so a higher one can only be a label. Tiles can be reused,
        // so one that was relabelled gets its own text back when it shows another class.
        [HarmonyPatch(typeof(CharacterPresetTile), nameof(CharacterPresetTile.CharacterPresetFile), MethodType.Setter)]
        [HarmonyPostfix]
        private static void AfterTile(CharacterPresetTile __instance, CharacterPresetFile value) => Guard.Safely("Setting the tier label", () =>
        {
            if (__instance.TierText == null)
                return;
            string label = Signatures.TierLabel(value);
            if (label != null)
            {
                if (!Originals.ContainsKey(__instance))
                    Originals[__instance] = __instance.TierText.text;
                __instance.TierText.text = label;
            }
            else if (Originals.TryGetValue(__instance, out string original))
            {
                __instance.TierText.text = original;
                Originals.Remove(__instance);
            }
        });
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
                if (fortuneSlot?.FortuneSaveData == null)
                    return true;
                ActionStatusInfo info = Signatures.For(GameLogic.instance.CurrentlySelectedCharacter?.CharacterPresetFile)
                    .FirstOrDefault(f => f.Guid.ToString() == fortuneSlot.FortuneSaveData.Guid);
                if (info == null)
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

    [HarmonyPatch]
    internal static class PresetPatch
    {
        // Last, so it runs after Roguelike Classes Mod has added its classes to the same list.
        [HarmonyPatch(typeof(Game), nameof(Game.CharacterPresetFiles), MethodType.Getter)]
        [HarmonyPostfix]
        [HarmonyPriority(Priority.Last)]
        private static void AfterPresets(CharacterPresetFile[] __result) => Guard.Safely("Preparing the classes", () => Signatures.Prepare(__result));
    }
}
