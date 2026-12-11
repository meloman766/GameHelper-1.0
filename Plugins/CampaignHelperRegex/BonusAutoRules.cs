// <copyright file="BonusAutoRules.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace CampaignHelperRegex
{
    using System;
    using System.Collections.Generic;
    using System.Text.RegularExpressions;

    /// <summary>
    ///     Maps client-log lines to permanent bonus ids, Acts 1-4.
    ///     <para>
    ///     Triggers follow Poe2AutoSplit: area lines ("Generating level N area ...") to know where the
    ///     player is, reward lines ("&lt;character&gt; has received ..." / "You have received 2 Weapon
    ///     Set Passive Skill Points.") for the actual hand-in, and boss/other-NPC voice lines for the
    ///     kills that produce no reward line of their own.
    ///     </para>
    ///     <para>
    ///     Reward lines shared by several bonuses are disambiguated by the current area id.
    ///     </para>
    /// </summary>
    public static class BonusAutoRules
    {
        private static readonly Regex AreaRegex =
            new("Generating level \\d+ area \"(?<id>[^\"]+)\"", RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex CharacterRegex =
            new("\\] : (?<name>.+?) has received ", RegexOptions.Compiled | RegexOptions.CultureInvariant);

        /// <summary>Every log line that names the player: level up, reward or death.</summary>
        private static readonly Regex CharacterHintRegex = new(
            "\\] : (?<name>.+?) (?:\\(.+?\\) is now level \\d+|has received|has been slain)",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly string[] NoAreas = Array.Empty<string>();

        private sealed record Rule(string Needle, string[] Areas, string BonusId);

        private static readonly List<Rule> Rules = new()
        {
            // ---- reward lines unique to one bonus ----
            new("has received +10% to [Resistances|Cold Resistance]", NoAreas, "a1_beira"),
            new("has received +10% to [Resistances|Fire Resistance]", NoAreas, "a3_blackjaw"),
            new("has received +10% to [Resistances|Lightning Resistance]", NoAreas, "a2_garukhan"),
            new("has received +20 to maximum Life", NoAreas, "a1_candlemass"),
            new("has received 5% increased maximum Mana", NoAreas, "a4_navali"),

            // Spirit +30 is granted by two bosses, so the area decides.
            new("has received +30 to [Spirit|Spirit]", new[] { "G1_12" }, "a1_kingmists"),
            new("has received +30 to [Spirit|Spirit]", new[] { "G3_7" }, "a3_ignagduk"),

            // Valley of the Titans: +1 charm slot and one of the two charm bonuses.
            new("has received +1 [Charm] Slot", NoAreas, "a2_relics"),
            new("has received 30% increased [Charm] Charges gained", NoAreas, "a2_relics"),
            new("has received 30% increased [Charm] Effect Duration", NoAreas, "a2_relics"),

            // Venom Crypts vial: choose one of three.
            new("has received 25% increased Mana Regeneration Rate", NoAreas, "a3_servi"),
            new("has received 25% increased Stun Threshold", NoAreas, "a3_servi"),
            new("has received 30% increased Elemental Ailment Threshold", NoAreas, "a3_servi"),

            // Whakapanu Island shark fin.
            new("has received 30% increased Global [Armour]", NoAreas, "a4_shark"),
            new("has received 15% of [Armour] also applies", NoAreas, "a4_shark"),

            // Abandoned Prison, Goddess of Justice.
            new("has received 30% increased Life Recovery from [Flask", NoAreas, "a4_goddess"),
            new("has received 30% increased Mana Recovery from [Flask", NoAreas, "a4_goddess"),

            // Halls of the Dead: three separate pillars, each one res or its attribute.
            new("has received +5 to [Intelligence|Intelligence]", new[] { "G4_4_2" }, "a4_tattoo_cold"),
            new("has received +5% to [Resistances|Cold Resistance]", new[] { "G4_4_2" }, "a4_tattoo_cold"),
            new("has received +5 to [Strength|Strength]", new[] { "G4_4_2" }, "a4_tattoo_fire"),
            new("has received +5% to [Resistances|Fire Resistance]", new[] { "G4_4_2" }, "a4_tattoo_fire"),
            new("has received +5 to [Dexterity|Dexterity]", new[] { "G4_4_2" }, "a4_tattoo_lightning"),
            new("has received +5% to [Resistances|Lightning Resistance]", new[] { "G4_4_2" }, "a4_tattoo_lightning"),

            // ---- "2 Weapon Set Passive Skill Points" is shared: every rule needs its area ----
            new("You have received 2 Weapon Set Passive Skill Points", new[] { "G1_11" }, "a1_crowbell"),
            new("You have received 2 Weapon Set Passive Skill Points", new[] { "G1_13_1", "G1_town" }, "a1_una"),
            new("You have received 2 Weapon Set Passive Skill Points", new[] { "G2_4_1" }, "a2_kabala"),
            new("You have received 2 Weapon Set Passive Skill Points", new[] { "G2_8", "G2_town" }, "a2_letter"),
            new("You have received 2 Weapon Set Passive Skill Points", new[] { "G3_3" }, "a3_silverfist"),
            new("You have received 2 Weapon Set Passive Skill Points", new[] { "G3_16" }, "a3_heart"),
            new("You have received 2 Weapon Set Passive Skill Points", new[] { "G4_2_2" }, "a4_hartlin"),
            new("You have received 2 Weapon Set Passive Skill Points", new[] { "G4_4_2" }, "a4_yama"),

            // ---- bosses with no reward line: their death voice (Poe2AutoSplit table) ----
            new("The King in the Mists:", NoAreas, "a1_kingmists"),
            new("Captain Hartlin: Do not", NoAreas, "a4_hartlin"),
            new("Yama The White:", NoAreas, "a4_yama"),
        };

        /// <summary>Parses an area id from a "Generating level ..." line.</summary>
        public static bool TryParseArea(string line, out string areaId)
        {
            areaId = string.Empty;
            if (string.IsNullOrEmpty(line) || !line.Contains("Generating level", StringComparison.Ordinal))
            {
                return false;
            }

            var match = AreaRegex.Match(line);
            if (!match.Success)
            {
                return false;
            }

            areaId = match.Groups["id"].Value;
            return areaId.Length > 0;
        }

        /// <summary>Parses the character name from any line that carries it.</summary>
        public static bool TryParseCharacterHint(string line, out string character)
        {
            character = string.Empty;
            if (string.IsNullOrEmpty(line) || !line.Contains("] : ", StringComparison.Ordinal))
            {
                return false;
            }

            var match = CharacterHintRegex.Match(line);
            if (!match.Success)
            {
                return false;
            }

            character = match.Groups["name"].Value.Trim();
            return character.Length > 0;
        }
        /// <summary>Parses the character name from a reward line.</summary>
        public static bool TryParseCharacter(string line, out string character)
        {
            character = string.Empty;
            if (string.IsNullOrEmpty(line) || !line.Contains(" has received ", StringComparison.Ordinal))
            {
                return false;
            }

            var match = CharacterRegex.Match(line);
            if (!match.Success)
            {
                return false;
            }

            character = match.Groups["name"].Value.Trim();
            return character.Length > 0;
        }

        /// <summary>Returns the bonus id for a log line, or null when nothing matches.</summary>
        public static string? Match(string line, string currentAreaId)
        {
            if (string.IsNullOrEmpty(line))
            {
                return null;
            }

            foreach (var rule in Rules)
            {
                if (!line.Contains(rule.Needle, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (rule.Areas.Length == 0 || MatchesArea(rule.Areas, currentAreaId))
                {
                    return rule.BonusId;
                }
            }

            return null;
        }

        /// <summary>Gets every bonus id the rules can produce, for tests and diagnostics.</summary>
        public static IReadOnlyList<string> RuleBonusIds
        {
            get
            {
                var ids = new List<string>();
                foreach (var rule in Rules)
                {
                    if (!ids.Contains(rule.BonusId))
                    {
                        ids.Add(rule.BonusId);
                    }
                }

                return ids;
            }
        }

        private static bool MatchesArea(string[] areas, string currentAreaId)
        {
            if (string.IsNullOrEmpty(currentAreaId))
            {
                return false;
            }

            foreach (var area in areas)
            {
                if (string.Equals(area, currentAreaId, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }
    }
}
