// <copyright file="RegexBuilder.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace CampaignHelperRegex
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Linq;
    using System.Text;

    /// <summary>Result of building the search string: the string itself plus what did not fit.</summary>
    public sealed class RegexBuildResult
    {
        /// <summary>Gets or sets the search string, quotes included.</summary>
        public string Regex { get; set; } = string.Empty;

        /// <summary>Gets or sets the number of characters used.</summary>
        public int Length => this.Regex.Length;

        /// <summary>Gets the labels of the terms that did not fit into the search box.</summary>
        public List<string> Dropped { get; } = new();
    }

    /// <summary>
    ///     Builds the vendor / stash search string from <see cref="VendorSettings"/>.
    ///     <para>
    ///     Port of the vendor generator from https://poe2.re (veiset/poe2.re,
    ///     src/pages/vendor/VendorResult.ts). The tokens rely on the game printing property labels as
    ///     text: "Rarity: Rare" contains "y: r", "Class: Sceptre" contains "s: sc",
    ///     "Quality: +20%" contains "y: +", "Required Level: 12" contains "s: level".
    ///     </para>
    ///     <para>
    ///     The game caps the search box at 50 characters, so terms carry a priority and the builder
    ///     drops the least important ones instead of letting the game truncate the string mid-group.
    ///     </para>
    /// </summary>
    public static class RegexBuilder
    {
        /// <summary>Default maximum length. PoE2 0.5.0 raised the box from 50 to 250.</summary>
        public const int DefaultMaxLength = 250;

        /// <summary>Lowest limit worth generating for (pre-0.5.0 clients).</summary>
        public const int LegacyMaxLength = 50;

        private readonly record struct Term(string Text, int Priority, string Label, string? Compact = null);

        /// <summary>Effective character limit for these settings.</summary>
        public static int LimitFor(VendorSettings settings) => Math.Clamp(
            settings.MaxLength <= 0 ? DefaultMaxLength : settings.MaxLength,
            LegacyMaxLength,
            DefaultMaxLength);

        /// <summary>Builds the search string, trimmed to the game's limit.</summary>
        public static string Build(VendorSettings settings) => BuildDetailed(settings).Regex;

        /// <summary>Builds the search string and reports which terms were dropped for length.</summary>
        public static RegexBuildResult BuildDetailed(VendorSettings settings)
        {
            var maxLength = LimitFor(settings);

            var terms = CollectTerms(settings);
            var result = new RegexBuildResult();

            if (terms.Count == 0)
            {
                return result;
            }

            var ordered = terms.OrderByDescending(t => t.Priority).ToList();

            if (settings.OrMode)
            {
                // One quoted group: "a|b|c" -> 2 quotes + separators.
                var budget = maxLength - 2;
                var chosen = new List<string>();
                var used = 0;

                foreach (var term in ordered)
                {
                    if (TryFit(term, chosen, used, budget, out var text, out var added))
                    {
                        chosen.Add(text);
                        used += added;
                    }
                    else
                    {
                        result.Dropped.Add(term.Label);
                    }
                }

                result.Regex = chosen.Count == 0 ? string.Empty : "\"" + string.Join("|", chosen) + "\"";
            }
            else
            {
                // AND mode: each term is its own quoted group separated by spaces.
                var chosen = new List<string>();
                var used = 0;

                foreach (var term in ordered)
                {
                    var cost = term.Text.Length + 3; // two quotes + separator
                    if (used + cost <= maxLength)
                    {
                        chosen.Add(term.Text);
                        used += cost;
                    }
                    else
                    {
                        var compact = term.Text.Trim('^', '$');
                        var compactCost = compact.Length + 3;
                        if (used + compactCost <= maxLength)
                        {
                            chosen.Add(compact);
                            used += compactCost;
                        }
                        else
                        {
                            result.Dropped.Add(term.Label);
                        }
                    }
                }

                result.Regex = string.Join(" ", chosen.Select(t => "\"" + t + "\""));
            }

            var custom = settings.CustomText?.Trim() ?? string.Empty;
            if (custom.Length > 0)
            {
                if (result.Regex.Length + 1 + custom.Length <= maxLength)
                {
                    result.Regex = (result.Regex + " " + custom).Trim();
                }
                else
                {
                    result.Dropped.Add("свой текст");
                }
            }

            return result;
        }

        private static bool TryFit(Term term, List<string> chosen, int used, int budget, out string text, out int added)
        {
            var separator = chosen.Count > 0 ? 1 : 0;
            added = term.Text.Length + separator;
            text = term.Text;

            if (used + added <= budget)
            {
                return true;
            }

            // A pre-compacted form (shorter label, coarser value classes) is the next candidate.
            if (term.Compact is { Length: > 0 } shortForm)
            {
                var shortAdded = shortForm.Length + separator;
                if (used + shortAdded <= budget)
                {
                    text = shortForm;
                    added = shortAdded;
                    return true;
                }
            }

            // Anchors cost two characters and are rarely worth them when space is tight.
            var compact = term.Text.Trim('^', '$');
            var compactAdded = compact.Length + separator;
            if (used + compactAdded <= budget)
            {
                text = compact;
                added = compactAdded;
                return true;
            }

            return false;
        }

        private static List<Term> CollectTerms(VendorSettings s)
        {
            var terms = new List<Term>(64);

            void Add(string text, int priority, string label) => terms.Add(new Term(text, priority, label));

            // Rarity narrows hardest, class narrows the second hardest.
            var rarities = new List<string>();
            if (s.Rare)
            {
                rarities.Add("r");
            }

            if (s.Magic)
            {
                rarities.Add("m");
            }

            if (s.Normal)
            {
                rarities.Add("n");
            }

            if (rarities.Count is > 0 and < 3)
            {
                Add(rarities.Count > 1 ? $"y: ({string.Join("|", rarities)})" : $"y: {rarities[0]}", 110, "редкость");
            }

            if (s.Quality)
            {
                Add("y: \\+", 105, "quality");
            }

            if (s.Sockets)
            {
                Add("ts: S", 104, "sockets");
            }

            // Same order and tokens as poe2.re's itemClass().
            var classes = new List<string>();
            void Class(bool on, string token) { if (on) classes.Add(token); }
            Class(s.ClassAmulets, "am");
            Class(s.ClassRings, "ri");
            Class(s.ClassBelts, "be");
            Class(s.ClassDaggers, "da");
            Class(s.ClassWands, "wa");
            Class(s.ClassOneHandMaces, "on");
            Class(s.ClassSceptres, "sc");
            Class(s.ClassBows, "bow");
            Class(s.ClassStaves, "st");
            Class(s.ClassTwoHandMaces, "tw");
            Class(s.ClassQuarterstaves, "qua");
            Class(s.ClassSpears, "spe");
            Class(s.ClassCrossbows, "cr");
            Class(s.ClassTalismans, "tali");
            Class(s.ClassGloves, "gl");
            Class(s.ClassBoots, "boo");
            Class(s.ClassBodyArmours, "bod");
            Class(s.ClassHelmets, "he");
            Class(s.ClassQuivers, "qui");
            Class(s.ClassFoci, "fo");
            Class(s.ClassShields, "sh");
            Class(s.ClassBucklers, "bu");
            if (classes.Count > 0)
            {
                Add(classes.Count == 1 ? $"s: {classes[0]}" : $"s: ({string.Join("|", classes)})", 100, "классы");
            }

            // Explicit mods: skill levels are the reason this tool exists.
            void Mod(bool on, string text, int priority, string label) { if (on) Add(text, priority, label); }
            Mod(s.SkillLevelMinion, "^\\+.*ion skills$", 95, "+ minion skills");
            Mod(s.SkillLevelSpell, "^\\+.*all sp.*ls$", 94, "+ spell skills");
            Mod(s.SkillLevel, "^\\+.*ills$", 93, "+ skills");
            Mod(s.SkillLevelMelee, "^\\+.*ee skills$", 92, "+ melee skills");
            Mod(s.SkillLevelProjectile, "^\\+.*ile skills$", 91, "+ projectile skills");
            Mod(s.SkillLevelFire, "^\\+.*re sp.*ls$", 90, "+ fire spell");
            Mod(s.SkillLevelCold, "^\\+.*ld sp.*ls$", 89, "+ cold spell");
            Mod(s.SkillLevelLightning, "^\\+.*ng sp.*ls$", 88, "+ lightning spell");
            Mod(s.SkillLevelPhysical, "^\\+.*al sp.*ls$", 87, "+ physical spell");
            Mod(s.SkillLevelChaos, "^\\+.*os sp.*ls$", 86, "+ chaos spell");

            if (BuildSpiritMin(s.SpiritMin) is { } spirit)
            {
                terms.Add(new Term(spirit, 85, $"spirit >= {s.SpiritMin}", BuildSpiritMinCompact(s.SpiritMin)));
            }
            else if (s.SpiritAny)
            {
                // poe2.re uses the bare "spiri", but that also matches item names such as
                // "Spirit Mantle". Anchoring on the property label ("Spirit: 120") keeps the
                // token short while staying name-proof.
                Add("spirit: \\d", 85, "spirit (любой)");
            }

            Mod(s.Rarity, "d rari", 84, "item rarity");
            Mod(s.MaxLife, "\\d.+m life", 80, "max life");
            Mod(s.MaxMana, "\\d.+mana", 79, "max mana");
            Mod(s.AttackSpeed, "ck spe", 70, "attack speed");
            Mod(s.CastSpeed, "st spe", 69, "cast speed");

            var movement = MovementTerm(s);
            if (movement != null)
            {
                Add(movement, 75, "скорость бега");
            }

            var res = ResistanceTerm(s);
            if (res != null)
            {
                Add(res, 60, "резисты");
            }

            var elemental = new List<string>();
            if (s.ColdDamage)
            {
                elemental.Add("co");
            }

            if (s.ChaosDamage)
            {
                elemental.Add("ch");
            }

            if (s.FireDamage)
            {
                elemental.Add("f");
            }

            if (s.LightningDamage)
            {
                elemental.Add("l");
            }

            var elementalPart = s.ElementalDamage ? "[cfl]" : string.Join("|", elemental);
            if (elementalPart.Length > 0)
            {
                var elementalString = elementalPart.Contains('|') ? $"({elementalPart})" : elementalPart;
                Add($"\\d {elementalString}.+da", 55, "elemental damage");
            }

            // "ph.*da" matched the weapon property line "Physical Damage: 12-24", i.e. every bow.
            // The mods read "Adds 4 to 8 Physical Damage" and "35% increased Physical Damage".
            Mod(s.PhysicalDamage, "(to \\d+ ph|d ph).*dam", 54, "physical damage (мод)");
            Mod(s.SpellDamage, "ell.*ge$", 53, "spell damage");

            var attributes = new List<string>();
            if (s.Strength)
            {
                attributes.Add("str");
            }

            if (s.Dexterity)
            {
                attributes.Add("d");
            }

            if (s.Intelligence)
            {
                attributes.Add("int");
            }

            if (attributes.Count > 0)
            {
                Add($"o (all a|{string.Join("|", attributes)})", 50, "атрибуты");
            }

            var itemLevel = BuildLevelRange(s.ItemLevelMin, s.ItemLevelMax, "m level: ");
            if (itemLevel != null)
            {
                Add(itemLevel, 40, "уровень предмета");
            }

            var charLevel = BuildLevelRange(s.CharacterLevelMin, s.CharacterLevelMax, "s: level ");
            if (charLevel != null)
            {
                Add(charLevel, 39, "уровень персонажа");
            }

            return terms;
        }

        private static string? MovementTerm(VendorSettings s)
        {
            var zeros = new List<string>();
            var fives = new List<string>();

            if (s.Move30)
            {
                zeros.Add("30");
            }

            if (s.Move20)
            {
                zeros.Add("20");
            }

            if (s.Move10)
            {
                zeros.Add("10");
            }

            if (s.Move25)
            {
                fives.Add("25");
            }

            if (s.Move15)
            {
                fives.Add("15");
            }

            var total = zeros.Count + fives.Count;
            if (total == 0)
            {
                return null;
            }

            if (total == 1)
            {
                return $"{(zeros.Count == 1 ? zeros[0] : fives[0])}% i.+mov";
            }

            if (total == 5)
            {
                return "\\d+% i.+mov";
            }

            var zeroPart = zeros.Count > 1
                ? "[" + string.Concat(zeros.ConvertAll(z => z[0].ToString())) + "]0"
                : string.Join("|", zeros);
            var fivePart = fives.Count > 1
                ? "[" + string.Concat(fives.ConvertAll(f => f[0].ToString())) + "]5"
                : string.Join("|", fives);

            var parts = new List<string>();
            if (zeroPart.Length > 0)
            {
                parts.Add(zeroPart);
            }

            if (fivePart.Length > 0)
            {
                parts.Add(fivePart);
            }

            return $"({string.Join("|", parts)})% i.+mov";
        }

        private static string? ResistanceTerm(VendorSettings s)
        {
            var res = new List<string>();
            if (s.ResFire)
            {
                res.Add("fi");
            }

            if (s.ResCold)
            {
                res.Add("co");
            }

            if (s.ResLightning)
            {
                res.Add("li");
            }

            if (s.ResChaos)
            {
                res.Add("ch");
            }

            if (res.Count == 0)
            {
                return null;
            }

            if (res.Count == 4)
            {
                return "resi";
            }

            return res.Count > 1 ? $"({string.Join("|", res)}).+res" : $"{res[0]}.+res";
        }

        /// <summary>
        ///     Builds a Spirit threshold. "Spirit: N" is a property present on every sceptre, so the
        ///     bare token "spiri" highlights all of them; a value range keeps only real spirit rolls.
        /// </summary>
        /// <summary>
        ///     Shorter form of the Spirit threshold for tight budgets: drops "spi" from the label and
        ///     matches only the leading digits, which is enough to tell 100-129 from 130+.
        /// </summary>
        private static string? BuildSpiritMinCompact(int min)
        {
            if (min <= 0)
            {
                return null;
            }

            if (min < 100)
            {
                return "rit: \\d{3}";
            }

            var hundreds = min / 100;
            var tens = (min % 100) / 10;

            if (hundreds >= 9)
            {
                return "rit: 9";
            }

            if (tens == 0)
            {
                return hundreds == 1 ? "rit: [1-9]" : $"rit: [{hundreds}-9]";
            }

            var fromNext = hundreds + 1;
            return fromNext <= 9
                ? $"rit: ({hundreds}[{tens}-9]|[{fromNext}-9])"
                : $"rit: ({hundreds}[{tens}-9])";
        }

        private static string? BuildSpiritMin(int min)
        {
            if (min <= 0)
            {
                return null;
            }

            if (min < 100)
            {
                return "spirit: \\d{3}";
            }

            var hundreds = min / 100;
            var tens = (min % 100) / 10;

            if (hundreds >= 9)
            {
                return "spirit: 9\\d\\d";
            }

            if (tens == 0)
            {
                return hundreds == 1
                    ? "spirit: ([1-9]\\d\\d)"
                    : $"spirit: ([{hundreds}-9]\\d\\d)";
            }

            var firstHundred = hundreds.ToString(CultureInfo.InvariantCulture);
            var firstPart = tens >= 9 ? $"{firstHundred}9\\d" : $"{firstHundred}[{tens}-9]\\d";
            var fromNext = hundreds + 1;
            return fromNext <= 9
                ? $"spirit: ({firstPart}|[{fromNext}-9]\\d\\d)"
                : $"spirit: ({firstPart})";
        }

        private static string? BuildLevelRange(int min, int max, string prefix)
        {
            if (min == 0 && max == 0)
            {
                return null;
            }

            if (max > 0 && min > max)
            {
                return null;
            }

            var effectiveMax = max == 0 ? 99 : max;

            if (min == 0 && effectiveMax == 99)
            {
                return prefix + "(\\d{1,2})\\b";
            }

            if (min > 0 && min == effectiveMax)
            {
                return prefix + "(" + min.ToString(CultureInfo.InvariantCulture) + ")\\b";
            }

            var patterns = new List<string>();

            if (min <= 9)
            {
                var single = RangePattern(min, Math.Min(9, effectiveMax));
                if (single.Length > 0)
                {
                    patterns.Add(single);
                }
            }

            var tens = Math.Floor(Math.Min(Math.Max(min, 10), effectiveMax) / 10d);
            var maxTens = Math.Floor(effectiveMax / 10d);

            if (tens <= maxTens)
            {
                if (Math.Abs(tens - maxTens) < 0.001d)
                {
                    var minOnes = min > 9 ? min % 10 : 0;
                    var maxOnes = effectiveMax % 10;
                    patterns.Add($"{(int)tens}[{minOnes}-{maxOnes}]");
                }
                else
                {
                    if (min <= (tens * 10) + 9 && min > tens * 10)
                    {
                        patterns.Add($"{(int)tens}[{min % 10}-9]");
                    }
                    else if (min <= tens * 10)
                    {
                        patterns.Add($"{(int)tens}\\d");
                    }

                    if (maxTens > tens + 1)
                    {
                        var midFrom = (int)tens + 1;
                        var midTo = (int)maxTens - 1;
                        patterns.Add(midFrom == midTo ? $"{midFrom}\\d" : $"[{midFrom}-{midTo}]\\d");
                    }

                    if (effectiveMax % 10 > 0)
                    {
                        patterns.Add($"{(int)maxTens}[0-{effectiveMax % 10}]");
                    }
                    else
                    {
                        patterns.Add($"{(int)maxTens}0");
                    }
                }
            }

            return prefix + "(" + string.Join("|", patterns) + ")\\b";
        }

        private static string RangePattern(int start, int end)
        {
            if (start > end)
            {
                return string.Empty;
            }

            if (start == end)
            {
                return start.ToString(CultureInfo.InvariantCulture);
            }

            if (start == 0 && end == 9)
            {
                return "\\d";
            }

            return $"[{start}-{end}]";
        }
    }
}
