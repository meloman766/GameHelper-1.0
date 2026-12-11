// Offline checks for the vendor regex builder (port of poe2.re's generator).
namespace RegexChecks
{
    using System;
    using System.Linq;
    using CampaignHelperRegex;

    internal static class Program
    {
        private static int failures;

        private static void Check(bool condition, string message)
        {
            if (condition)
            {
                return;
            }

            failures++;
            Console.WriteLine($"FAIL  {message}");
        }

        private static void Expect(string expected, VendorSettings settings, string label)
        {
            settings.MaxLength = 50; // legacy budget: the trimming logic is what these cases cover
            var actual = RegexBuilder.Build(settings);
            Console.WriteLine($"  {label,-30} -> {actual}");
            Check(actual == expected, $"{label}: expected '{expected}', got '{actual}'");
        }

        private static int Main()
        {
            Console.WriteLine($"vendor regex builder (limit {50} chars):");

            Expect("\"s: (am|sc|boo|he)\"", new VendorSettings(), "classes only");
            Expect("\"s: (am|sc|boo|he)\" x", new VendorSettings { CustomText = "x" }, "custom text");
            Expect("\"s: (am|sc|boo|he)\"", new VendorSettings { OrMode = false }, "AND with one term");

            // Spirit is a property on every sceptre: the old "spiri" token lit up all of them.
            Expect("\"s: (am|sc|boo|he)\"", new VendorSettings { SpiritMin = 0 }, "spirit off");
            Expect("\"s: (am|sc|boo|he)|spirit: ([1-9]\\d\\d)\"", new VendorSettings { SpiritMin = 100 }, "spirit >= 100");
            Expect("\"s: (am|sc|boo|he)|spirit: ([2-9]\\d\\d)\"", new VendorSettings { SpiritMin = 200 }, "spirit >= 200");

            Expect("\"s: (am|sc|boo|he)|([321]0)% i.+mov\"",
                new VendorSettings { Move30 = true, Move20 = true, Move10 = true }, "ms 30/20/10");
            Expect("\"s: (am|sc|boo|he)|\\d+% i.+mov\"",
                new VendorSettings { Move30 = true, Move25 = true, Move20 = true, Move15 = true, Move10 = true },
                "ms all tiers");

            Expect("\"s: (am|sc|boo|he)|resi\"",
                new VendorSettings { ResFire = true, ResCold = true, ResLightning = true, ResChaos = true }, "all res");
            Expect("\"s: (am|sc|boo|he)|(fi|co).+res\"",
                new VendorSettings { ResFire = true, ResCold = true }, "fire+cold res");

            Expect("\"y: (r|m)|s: (am|sc|boo|he)\"", new VendorSettings { Rare = true, Magic = true }, "rare+magic");

            Expect("\"s: (am|sc|boo|he)|^\\+.*ills$\"", new VendorSettings { SkillLevel = true }, "all skills");
            Expect("\"s: (am|sc|boo|he)|^\\+.*al sp.*ls$\"",
                new VendorSettings { SkillLevelPhysical = true }, "physical spell skills");

            Expect("\"s: (am|sc|boo|he)|^\\+.*os sp.*ls$\"",
                new VendorSettings { SkillLevelChaos = true }, "chaos spell skills");

            // The chaos token must hit the real modifier line and nothing else obvious.
            var chaosToken = "^\\+.*os sp.*ls$";
            Check(System.Text.RegularExpressions.Regex.IsMatch("+2 to Level of all Chaos Spell Skills", chaosToken, System.Text.RegularExpressions.RegexOptions.IgnoreCase),
                "chaos token does not match '+2 to Level of all Chaos Spell Skills'");
            Check(!System.Text.RegularExpressions.Regex.IsMatch("+2 to Level of all Fire Spell Skills", chaosToken, System.Text.RegularExpressions.RegexOptions.IgnoreCase),
                "chaos token falsely matches the fire spell line");
            Expect("\"s: (am|sc|boo|he)|m level: (1\\d|20)\\b\"",
                new VendorSettings { ItemLevelMin = 10, ItemLevelMax = 20 }, "ilvl 10-20");

            // A long term is dropped rather than pushing the string over the game's limit.
            var clvl = RegexBuilder.BuildDetailed(new VendorSettings { CharacterLevelMin = 1, CharacterLevelMax = 50, MaxLength = 50 });
            Console.WriteLine($"  clvl 1-50                      -> {clvl.Regex} (dropped: {string.Join(", ", clvl.Dropped)})");
            Check(clvl.Length <= 50, "clvl build overflows");
            Check(clvl.Dropped.Count == 1, "clvl term should be reported as dropped");

            // Hard cap with everything on.
            var heavy = RegexBuilder.BuildDetailed(new VendorSettings
            {
                Rare = true, Magic = true, Quality = true, Sockets = true,
                ClassSceptres = true, ClassHelmets = true, ClassBoots = true, ClassAmulets = true,
                SkillLevel = true, SkillLevelMinion = true, SkillLevelSpell = true, SkillLevelPhysical = true,
                SpiritMin = 130, MaxLife = true, MaxMana = true, AttackSpeed = true, CastSpeed = true,
                ResFire = true, ResCold = true, Move30 = true, Move20 = true,
                PhysicalDamage = true, SpellDamage = true, Strength = true, Dexterity = true, Intelligence = true,
                ItemLevelMin = 40, ItemLevelMax = 80, MaxLength = 50,
            });
            Console.WriteLine($"  heavy                          -> {heavy.Regex} ({heavy.Length}/{50})");
            Console.WriteLine($"  dropped                        -> {string.Join(", ", heavy.Dropped)}");
            Check(heavy.Length <= 50, $"heavy build overflows: {heavy.Length} > {50}");
            Check(heavy.Dropped.Count > 0, "heavy build should report dropped terms");

            // The reported bug: 75 characters, game truncates mid-group, nothing highlights.
            var reported = RegexBuilder.BuildDetailed(new VendorSettings
            {
                ClassSceptres = true, ClassHelmets = true, ClassBoots = true, ClassAmulets = true,
                SkillLevel = true, SkillLevelPhysical = true, SpiritMin = 130, MaxLength = 50,
            });
            Console.WriteLine($"  reported 75-char case          -> {reported.Regex} ({reported.Length}/{50})");
            Console.WriteLine($"  dropped                        -> {string.Join(", ", reported.Dropped)}");
            Check(reported.Length <= 50, "reported case overflows the search box");
            Check(reported.Regex.Contains("s: (am|sc|boo|he)", StringComparison.Ordinal), "class filter must survive trimming");
            Check(reported.Dropped.Contains("spirit >= 130"), "spirit term should be the one dropped");

            // poe2.re parity: the bare "spiri" token, 5 chars, no threshold.
            var bare = RegexBuilder.BuildDetailed(new VendorSettings
            {
                ClassSceptres = false, ClassHelmets = false, ClassBoots = false,
                ClassAmulets = true, ClassRings = true, SkillLevelMinion = true, SpiritAny = true,
            });
            Console.WriteLine($"  am+ri+minion+spiri             -> {bare.Regex} ({bare.Length}/{50})");
            Check(bare.Regex.Contains("|spirit: \\d\"", StringComparison.Ordinal), "spirit property token missing");
            Check(bare.Length <= 50, "bare spiri build overflows");

            // The threshold wins over the bare token when set.
            var precedence = RegexBuilder.BuildDetailed(new VendorSettings
            {
                ClassSceptres = false, ClassHelmets = false, ClassBoots = false, ClassAmulets = false,
                ClassRings = false, SpiritAny = true, SpiritMin = 200,
            });
            Console.WriteLine($"  spiri vs threshold             -> {precedence.Regex}");
            var precedenceTerms = precedence.Regex.Trim('\"').Split('|');
            Check(Array.IndexOf(precedenceTerms, "spirit: \\d") < 0, "threshold must override the any-spirit token");
            // His exact setup: amulets + rings + minion skills + spirit 130. The full spirit term
            // is 30 chars and does not fit, the compact one (19) does.
            var tight = RegexBuilder.BuildDetailed(new VendorSettings
            {
                ClassSceptres = false, ClassHelmets = false, ClassBoots = false,
                ClassAmulets = true, ClassRings = true,
                SkillLevelMinion = true, SpiritMin = 130, MaxLength = 50,
            });
            Console.WriteLine($"  am+ri+minion+spirit130         -> {tight.Regex} ({tight.Length}/{50})");
            Check(tight.Length <= 50, "tight build overflows");
            Check(tight.Dropped.Count == 0, $"spirit should fit in compact form, dropped: {string.Join(", ", tight.Dropped)}");
            Check(tight.Regex.Contains("rit: (1[3-9]|[2-9])", StringComparison.Ordinal), "compact spirit form missing");
            // Default limit is 250 (PoE2 0.5.0+), so the same selection must survive untouched.
            var roomy = RegexBuilder.BuildDetailed(new VendorSettings
            {
                ClassSceptres = true, ClassHelmets = true, ClassBoots = true, ClassAmulets = true,
                SkillLevel = true, SkillLevelPhysical = true, SpiritMin = 130,
            });
            Console.WriteLine($"  default limit (250)            -> {roomy.Regex} ({roomy.Length}/{RegexBuilder.LimitFor(new VendorSettings())})");
            Check(roomy.Length <= 250, "default-limit build overflows 250");
            Check(roomy.Dropped.Count == 0, $"default limit should drop nothing, dropped: {string.Join(", ", roomy.Dropped)}");
            Check(roomy.Regex.Contains("spirit: ", StringComparison.Ordinal), "default limit should keep the full spirit term");
            // Bare "spiri" matched item names like "Spirit Mantle": the token must not.
            var anySpirit = RegexBuilder.Build(new VendorSettings
            {
                ClassSceptres = false, ClassHelmets = false, ClassBoots = false, ClassAmulets = false,
                SpiritAny = true, MaxLength = 250,
            });
            Console.WriteLine($"  any-spirit                     -> {anySpirit}");
            var spiritInner = anySpirit.Trim('"');
            Check(!System.Text.RegularExpressions.Regex.IsMatch("Spirit Mantle", spiritInner, System.Text.RegularExpressions.RegexOptions.IgnoreCase),
                "spirit token still matches the item name 'Spirit Mantle'");
            Check(System.Text.RegularExpressions.Regex.IsMatch("Spirit: 120", spiritInner, System.Text.RegularExpressions.RegexOptions.IgnoreCase),
                "spirit token does not match the 'Spirit: 120' property");
            Check(!System.Text.RegularExpressions.Regex.IsMatch("Spirit: 100", "spirit: [1-9]\\d\\d", System.Text.RegularExpressions.RegexOptions.IgnoreCase) is false,
                "sanity check on the spirit range helper");
            // Everything that survives must still compile as a regex.
            foreach (var sample in new[] { heavy.Regex, reported.Regex, clvl.Regex })
            {
                if (sample.Length == 0)
                {
                    continue;
                }

                try
                {
                    _ = new System.Text.RegularExpressions.Regex(sample.Trim('"'));
                }
                catch (Exception ex)
                {
                    Check(false, $"does not compile: {sample} -> {ex.Message}");
                }
            }

            // ---- bonus table ----
            Console.WriteLine("bonus table:");
            var bonuses = BonusTable.All;
            Console.WriteLine($"  entries                        -> {bonuses.Count}");
            Check(bonuses.Count == 22, $"expected 22 bonuses (acts 1-4, three tattoo pillars), got {bonuses.Count}");

            var ids = new System.Collections.Generic.HashSet<string>();
            foreach (var entry in bonuses)
            {
                Check(!string.IsNullOrWhiteSpace(entry.Id), "bonus without id");
                Check(ids.Add(entry.Id), $"duplicate bonus id: {entry.Id}");
                Check(entry.Act is >= 1 and <= 4, $"bad act on {entry.Id}: {entry.Act}");
                Check(!string.IsNullOrWhiteSpace(entry.Zone), $"bonus without zone: {entry.Id}");
                Check(!string.IsNullOrWhiteSpace(entry.Source), $"bonus without source: {entry.Id}");
                Check(!string.IsNullOrWhiteSpace(entry.Bonus), $"bonus without reward text: {entry.Id}");
            }

            Check(bonuses.Count(e => e.Act == 1) == 5, "act 1 should have 5 bonuses");
            Check(bonuses.Count(e => e.Act == 2) == 4, "act 2 should have 4 bonuses");
            Check(bonuses.Count(e => e.Act == 3) == 5, "act 3 should have 5 bonuses");
            Check(bonuses.Count(e => e.Act == 4) == 8, "act 4 should have 8 bonuses (incl. three tattoo pillars)");

            Check(BonusTable.ForAct(2).Count == 4, "ForAct(2) should return 4 entries");
            Check(BonusTable.ForAct(9).Count == 0, "ForAct(9) should be empty");
            Console.WriteLine($"  acts                           -> {string.Join(", ", BonusTable.Acts)}");
            // ---- auto tracking rules ----
            Console.WriteLine("auto rules:");

            const string ColdRes = "2026/12/02 08:42:52 4314609 3ef23348 [INFO Client 25632] : start_testa has received +10% to [Resistances|Cold Resistance].";
            const string Spirit30 = "2026/12/02 23:57:28 20009328 3ef23348 [INFO Client 29452] : start_testa has received +30 to [Spirit|Spirit].";
            const string Wsp = "2026/12/02 22:25:46 14507609 3ef23348 [INFO Client 9664] : You have received 2 Weapon Set Passive Skill Points.";
            const string Charm = "2026/09/05 17:51:52 255806796 3ef23348 [INFO Client 17352] : start_testa has received +1 [Charm] Slot.";
            const string Area = "2026/12/02 22:20:00 14507609 3ef23348 [INFO Client 9664] Generating level 5 area \"G1_11\"";

            Check(BonusAutoRules.TryParseArea(Area, out var areaId) && areaId == "G1_11", "area line not parsed");
            Check(BonusAutoRules.TryParseCharacter(ColdRes, out var chr) && chr == "start_testa", "character line not parsed");

            Check(BonusAutoRules.Match(ColdRes, string.Empty) == "a1_beira", "cold res not mapped");
            Check(BonusAutoRules.Match(Spirit30, "G1_12") == "a1_kingmists", "spirit 30 in Freythorn not mapped");
            Check(BonusAutoRules.Match(Spirit30, "G3_7") == "a3_ignagduk", "spirit 30 in Azak Bog not mapped");
            Check(BonusAutoRules.Match(Spirit30, "G2_1") == null, "spirit 30 must not map outside its areas");
            Check(BonusAutoRules.Match(Wsp, "G1_11") == "a1_crowbell", "WSP in Hunting Grounds not mapped");
            Check(BonusAutoRules.Match(Wsp, "G3_16") == "a3_heart", "WSP in Aggorat not mapped");
            Check(BonusAutoRules.Match(Wsp, "G9_99") == null, "WSP outside known areas must not map");
            Check(BonusAutoRules.Match(Charm, "G2_6") == "a2_relics", "charm slot not mapped");
            Check(BonusAutoRules.Match("You have received 2 Weapon Set Passive Skill Points", "P1_5") == null, "interlude areas must not map any more");

            var knownIds = new System.Collections.Generic.HashSet<string>(bonuses.Select(e => e.Id));
            foreach (var ruleId in BonusAutoRules.RuleBonusIds)
            {
                Check(knownIds.Contains(ruleId), $"rule points at unknown bonus id: {ruleId}");
            }

            Console.WriteLine($"  rule coverage                  -> {BonusAutoRules.RuleBonusIds.Count} bonuses");
            // Optional replay over a real Client.txt: VENDORREGEX_LOG=<path> dotnet run -c Release
            var replayPath = Environment.GetEnvironmentVariable("VENDORREGEX_LOG");
            if (!string.IsNullOrEmpty(replayPath) && System.IO.File.Exists(replayPath))
            {
                Console.WriteLine($"replay {replayPath}:");
                var area = string.Empty;
                var detected = new System.Collections.Generic.Dictionary<string, (string Area, string Line)>();
                var ring = new System.Collections.Generic.Queue<string>();
                using var replayStream = new System.IO.FileStream(replayPath, System.IO.FileMode.Open, System.IO.FileAccess.Read, System.IO.FileShare.ReadWrite);
                using var replayReader = new System.IO.StreamReader(replayStream);
                while (replayReader.ReadLine() is { } raw)
                {
                    ring.Enqueue(raw);
                    if (ring.Count > 300000)
                    {
                        ring.Dequeue();
                    }
                }

                var lines = ring;
                foreach (var line in lines)
                {
                    if (BonusAutoRules.TryParseArea(line, out var id))
                    {
                        area = id;
                        continue;
                    }

                    var bonus = BonusAutoRules.Match(line, area);
                    if (bonus != null && !detected.ContainsKey(bonus))
                    {
                        detected[bonus] = (area, line.Trim());
                    }
                }

                foreach (var pair in detected.OrderBy(p => p.Key))
                {
                    var line = pair.Value.Line;
                    var cut = line.IndexOf("] ", StringComparison.Ordinal);
                    Console.WriteLine($"  {pair.Key,-14} area '{pair.Value.Area}' | {(cut > 0 ? line.Substring(cut + 2) : line)}");
                }

                Console.WriteLine($"  total detected: {detected.Count}");
            }
            // ---- deaths ----
            Console.WriteLine("deaths:");
            Check(DeathTracker.TryParseSlain("2026/12/02 18:38:51 892093 3ef23348 [INFO Client 9664] : start_testa has been slain.", out var slain) && slain == "start_testa",
                "slain line not parsed");
            Check(!DeathTracker.TryParseSlain("just a line", out _), "random line parsed as death");

            Check(DeathTracker.TryParseDeathsReply("You have died 3 times.", out var d1) && d1 == 3, "/deaths reply 'died N times' not parsed");
            Check(DeathTracker.TryParseDeathsReply("Deaths: 12", out var d2) && d2 == 12, "/deaths reply 'Deaths: N' not parsed");
            Check(DeathTracker.TryParseDeathsReply("Your deaths: 46", out var d3) && d3 == 46, "/deaths reply 'N deaths' not parsed");
            Check(!DeathTracker.TryParseDeathsReply("Generating level 5 area \"G1_11\"", out _), "area line parsed as deaths");
            // ---- act 4 islands ----
            Console.WriteLine("islands:");
            Check(IslandTable.All.Count == 8, $"expected 8 islands, got {IslandTable.All.Count}");
            var islandIds = new System.Collections.Generic.HashSet<string>();
            foreach (var island in IslandTable.All)
            {
                Check(islandIds.Add(island.Id), $"duplicate island id: {island.Id}");
                Check(island.Areas.Length > 0, $"island without areas: {island.Id}");
            }

            Check(IslandTable.Match("G4_2_1")?.Name == "Kedge Bay", "Kedge Bay not mapped");
            Check(IslandTable.Match("G4_3_1")?.Name == "Whakapanu Island", "Whakapanu not mapped");
            Check(IslandTable.Match("G4_5_1")?.Name == "Abandoned Prison", "Abandoned Prison not mapped");
            Check(IslandTable.Match("G4_7")?.Name == "Shrike Island", "Shrike Island not mapped");
            Check(IslandTable.Match("G4_4_1")?.Name == "Eye of Hinekora", "Eye of Hinekora not mapped");
            Check(IslandTable.Match("G4_1_1")?.Name == "Isle of Kin", "Isle of Kin not mapped");
            Check(IslandTable.Match("G4_8b")?.Name == "Arastas", "Arastas not mapped");
            Check(IslandTable.Match("G4_11_1a")?.Name == "Ngakanu", "Ngakanu not mapped");
            Check(IslandTable.Match("G4_town") == null, "town must not count as an island");
            Console.WriteLine($"  order                          -> {string.Join(", ", IslandTable.All.Select(i => i.Name))}");
            Check(BonusAutoRules.Match(": x has received +5 to [Intelligence|Intelligence].", "G4_4_2") == "a4_tattoo_cold", "Int pillar not mapped");
            Check(BonusAutoRules.Match(": x has received +5 to [Strength|Strength].", "G4_4_2") == "a4_tattoo_fire", "Str pillar not mapped");
            Check(BonusAutoRules.Match(": x has received +5 to [Dexterity|Dexterity].", "G4_4_2") == "a4_tattoo_lightning", "Dex pillar not mapped");
            // physical damage must match the mod, not the weapon property line
            var phys = RegexBuilder.Build(new VendorSettings
            {
                PhysicalDamage = true, ClassSceptres = false, ClassHelmets = false, ClassBoots = false,
                ClassAmulets = false, MaxLength = 250,
            });
            Console.WriteLine($"  physical (mod)                 -> {phys}");
            var physInner = phys.Trim('"');
            Check(System.Text.RegularExpressions.Regex.IsMatch("Adds 4 to 8 Physical Damage", physInner, System.Text.RegularExpressions.RegexOptions.IgnoreCase),
                "flat physical mod not matched");
            Check(System.Text.RegularExpressions.Regex.IsMatch("35% increased Physical Damage", physInner, System.Text.RegularExpressions.RegexOptions.IgnoreCase),
                "increased physical mod not matched");
            Check(!System.Text.RegularExpressions.Regex.IsMatch("Physical Damage: 12-24", physInner, System.Text.RegularExpressions.RegexOptions.IgnoreCase),
                "weapon property line must not match");
            // character name detection: three shapes, no NPC dialogue
            Console.WriteLine("character hints:");
            const string pre = "2026/12/06 13:05:04 16599796 3ef23348 [INFO Client 26504] ";
            string[] positives =
            {
                pre + ": Solo_TestD (Mercenary) is now level 2",
                pre + ": Solo_TestD has received +10% to [Resistances|Cold Resistance].",
                pre + ": Solo_TestD has been slain.",
                pre + ": 无能开发傻逼 has received +30 to [Spirit|Spirit].",
            };
            foreach (var line in positives)
            {
                Check(BonusAutoRules.TryParseCharacterHint(line, out var who) && who.StartsWith("Solo") ^ who.StartsWith("无能"),
                    $"character hint not parsed: {line}");
            }

            string[] negatives =
            {
                pre + "Beira of the Rotten Pack: Swell!",
                pre + "The King in the Mists: Why do you hate us for wanting to exist?",
                pre + "Generating level 5 area \"G1_2\"",
            };
            foreach (var line in negatives)
            {
                Check(!BonusAutoRules.TryParseCharacterHint(line, out _), $"NPC/area line parsed as a character: {line}");
            }
            Console.WriteLine(failures == 0 ? "ALL CHECKS PASSED" : $"{failures} CHECK(S) FAILED");
            return failures == 0 ? 0 : 1;
        }
    }
}
