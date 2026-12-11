// <copyright file="CampaignHelperRegexCore.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace CampaignHelperRegex
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.IO;
    using System.Linq;
    using System.Numerics;
    using GameHelper;
    using GameHelper.Plugin;
    using GameHelper.RemoteEnums;
    using GameHelper.RemoteObjects.Components;
    using ImGuiNET;
    using Newtonsoft.Json;

    /// <summary>
    ///     One window: the act bonus checklist with the regex button in its top-right corner.
    ///     Rows show only the bonus; the zone and the boss/task appear in a tooltip on hover.
    /// </summary>
    public sealed class CampaignHelperRegexCore : PCore<CampaignHelperRegexSettings>
    {
        private static readonly Vector4 Gold = new(0.95f, 0.92f, 0.75f, 1f);
        private static readonly Vector4 Grey = new(0.55f, 0.55f, 0.60f, 1f);
        private static readonly Vector4 White = new(0.92f, 0.92f, 0.92f, 1f);
        private static readonly Vector4 Red = new(1f, 0.42f, 0.38f, 1f);
        private static readonly Vector4 Green = new(0.55f, 0.95f, 0.55f, 1f);
        private static readonly Vector4 Orange = new(1f, 0.65f, 0.20f, 1f);

        private const string PluginVersion = "3.13.1";

        private DiagnosticLog? log;

        private double pasteAt;
        private int pasteStage;
        private string pasteText = string.Empty;
        private string lastRegex = string.Empty;
        private List<string> dropped = new();

        private int frameCounter;
        private ClientLogTail? logTail;
        private string currentAreaId = string.Empty;
        private string characterName = string.Empty;
        private string suggestedCharacter = string.Empty;
        private bool characterVerified;
        private string progressOwner = string.Empty;
        private List<string> doneBonuses = new();
        private List<string> doneIslands = new();
        private double chatAt;
        private string chatCommand = string.Empty;
        private double deathsReplyUntil;
        private Vector2 mainWindowSize = new(300f, 200f);
        private string lastIslandAreaId = string.Empty;
        private bool inInterlude;
        private int lastAct = 1;
        private double bonusSaveAt;

        private string SettingsPath => Path.Join(this.DllDirectory, "config", "settings.json");

        /// <inheritdoc/>
        public override string GetDescription() => "Вендорский regex + бонусы актов 1-4 (только 4 акта) в одном окне.";

        /// <inheritdoc/>
        public override void OnEnable(bool isGameOpened)
        {
            try
            {
                if (File.Exists(this.SettingsPath))
                {
                    var loaded = JsonConvert.DeserializeObject<CampaignHelperRegexSettings>(File.ReadAllText(this.SettingsPath));
                    if (loaded != null)
                    {
                        this.Settings = loaded;
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[CampaignHelperRegex] settings load failed: {ex.Message}");
                this.Settings = new CampaignHelperRegexSettings();
            }

            this.Settings.Vendor ??= new VendorSettings();

            if (!string.IsNullOrWhiteSpace(this.Settings.CharacterOverride))
            {
                this.characterName = this.Settings.CharacterOverride.Trim();
                this.suggestedCharacter = this.characterName;
                this.characterVerified = true;
            }
            this.EnsureProgressForCharacter();
            this.log = new DiagnosticLog(this.DllDirectory) { Enabled = true };

            this.StartLogTail();

            var built = RegexBuilder.BuildDetailed(this.Settings.Vendor);
            this.lastRegex = built.Regex;
            this.dropped = built.Dropped;
            this.log.Info($"enable v{PluginVersion}: regex='{this.lastRegex}' " +
                          $"({this.lastRegex.Length}/{RegexBuilder.LimitFor(this.Settings.Vendor)} chars, " +
                          $"dropped={this.dropped.Count}, done bonuses={this.doneBonuses.Count})");
        }

        /// <inheritdoc/>
        public override void OnDisable()
        {
            this.logTail?.Dispose();
            this.logTail = null;
            this.SaveSettings();
        }

        /// <inheritdoc/>
        public override void SaveSettings()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(this.SettingsPath) ?? string.Empty);
                File.WriteAllText(this.SettingsPath, JsonConvert.SerializeObject(this.Settings, Formatting.Indented));
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[CampaignHelperRegex] settings save failed: {ex.Message}");
            }
        }

        /// <inheritdoc/>
        public override void DrawUI()
        {
            if (Core.States.GameCurrentState is not (GameStateTypes.InGameState or GameStateTypes.EscapeState))
            {
                return;
            }

            this.PumpLog();
            this.TickChatCommand();
            this.TickPendingPaste();
            this.DrawWindow();
        }

        /// <inheritdoc/>
        public override void DrawSettings()
        {
            var v = this.Settings.Vendor ??= new VendorSettings();

            ImGui.TextDisabled("Строка поиска собирается из галочек ниже.");
            ImGui.Text($"Результат ({this.lastRegex.Length}/{RegexBuilder.LimitFor(v)} симв., {(v.OrMode ? "ИЛИ" : "И")}): ");
            ImGui.SameLine();
            ImGui.PushStyleColor(ImGuiCol.Text, this.lastRegex.Length == 0 ? Red : Green);
            ImGui.TextWrapped(this.lastRegex.Length == 0 ? "(пусто)" : this.lastRegex);
            ImGui.PopStyleColor();
            ImGui.SameLine();
            if (ImGui.SmallButton("Обновить##refresh"))
            {
                var refreshed = RegexBuilder.BuildDetailed(v);
                this.lastRegex = refreshed.Regex;
                this.dropped = refreshed.Dropped;
            }

            if (this.dropped.Count > 0)
            {
                ImGui.PushStyleColor(ImGuiCol.Text, Red);
                ImGui.TextWrapped($"не влезло в {RegexBuilder.LimitFor(v)}: {string.Join(", ", this.dropped)}");
                ImGui.PopStyleColor();
            }

            if (ImGui.Button("Обновить смерти (/deaths)"))
            {
                this.chatCommand = "/deaths";
                this.chatAt = Now() + 1.0d;
                this.log?.Info("deaths: manual /deaths requested");
            }

            ImGui.SameLine();
            ImGui.TextDisabled($"чар: {(string.IsNullOrEmpty(this.characterName) ? "?" : this.characterName)}");

            ImGui.Checkbox("Авто-отметка бонусов из лога", ref this.Settings.AutoTrack);
            ImGui.SameLine();
            ImGui.TextDisabled(this.logTail is { Running: true } tail ? $"лог: {tail.Path}" : "лог не подключён");
            ImGui.InputText("Client.txt (пусто = рядом с игрой)", ref this.Settings.LogPathOverride, 260);
            ImGui.InputText("Имя персонажа (пусто = из лога)", ref this.Settings.CharacterOverride, 64);

            ImGui.Checkbox("Кнопка regex в окне", ref this.Settings.ShowButton);
            ImGui.SameLine();
            ImGui.Checkbox("Показывать бонусы", ref this.Settings.ShowBonuses);
            ImGui.SameLine();
            ImGui.Checkbox("Вставлять автоматически (Ctrl+F)", ref this.Settings.AutoPaste);

            ImGui.Checkbox("в строке: бонус", ref this.Settings.ShowBonusText);
            ImGui.SameLine();
            ImGui.Checkbox("локация", ref this.Settings.ShowZone);
            ImGui.SameLine();
            ImGui.Checkbox("босс", ref this.Settings.ShowBoss);

            ImGui.SetNextItemWidth(200f);
            ImGui.SliderFloat("Шрифт окна", ref this.Settings.BonusFontScale, 0.6f, 1.2f, "%.2f");
            ImGui.SameLine();
            ImGui.SetNextItemWidth(140f);
            ImGui.DragInt("Лимит символов", ref v.MaxLength, 5f, RegexBuilder.LegacyMaxLength, RegexBuilder.DefaultMaxLength);
            ImGui.SameLine();
            ImGui.Checkbox("ИЛИ вместо И", ref v.OrMode);
            ImGui.SameLine();
            ImGui.TextDisabled(v.OrMode ? "(любой из терминов)" : "(все термины сразу)");

            ImGui.Separator();
            if (ImGui.CollapsingHeader("Качество редкость сокеты"))
            {
                ImGui.Checkbox("Rare", ref v.Rare);
                ImGui.SameLine();
                ImGui.Checkbox("Magic", ref v.Magic);
                ImGui.SameLine();
                ImGui.Checkbox("Normal", ref v.Normal);
                ImGui.Checkbox("Quality (y: +)", ref v.Quality);
                ImGui.SameLine();
                ImGui.Checkbox("Sockets (ts: S)", ref v.Sockets);
            }

            if (ImGui.CollapsingHeader("Классы предметов"))
            {
                ImGui.Checkbox("Sceptres", ref v.ClassSceptres);
                ImGui.SameLine();
                ImGui.Checkbox("Foci", ref v.ClassFoci);
                ImGui.SameLine();
                ImGui.Checkbox("Helmets", ref v.ClassHelmets);
                ImGui.SameLine();
                ImGui.Checkbox("Body", ref v.ClassBodyArmours);
                ImGui.Checkbox("Gloves", ref v.ClassGloves);
                ImGui.SameLine();
                ImGui.Checkbox("Boots", ref v.ClassBoots);
                ImGui.SameLine();
                ImGui.Checkbox("Shields", ref v.ClassShields);
                ImGui.SameLine();
                ImGui.Checkbox("Bucklers", ref v.ClassBucklers);
                ImGui.Checkbox("Amulets", ref v.ClassAmulets);
                ImGui.SameLine();
                ImGui.Checkbox("Rings", ref v.ClassRings);
                ImGui.SameLine();
                ImGui.Checkbox("Belts", ref v.ClassBelts);
                ImGui.SameLine();
                ImGui.Checkbox("Quivers", ref v.ClassQuivers);
                ImGui.Checkbox("Wands", ref v.ClassWands);
                ImGui.SameLine();
                ImGui.Checkbox("Daggers", ref v.ClassDaggers);
                ImGui.SameLine();
                ImGui.Checkbox("1H Maces", ref v.ClassOneHandMaces);
                ImGui.SameLine();
                ImGui.Checkbox("2H Maces", ref v.ClassTwoHandMaces);
                ImGui.Checkbox("Bows", ref v.ClassBows);
                ImGui.SameLine();
                ImGui.Checkbox("Staves", ref v.ClassStaves);
                ImGui.SameLine();
                ImGui.Checkbox("Quarterstaves", ref v.ClassQuarterstaves);
                ImGui.SameLine();
                ImGui.Checkbox("Spears", ref v.ClassSpears);
                ImGui.Checkbox("Crossbows", ref v.ClassCrossbows);
                ImGui.SameLine();
                ImGui.Checkbox("Talismans", ref v.ClassTalismans);
            }

            if (ImGui.CollapsingHeader("Моды"))
            {
                ImGui.Checkbox("+ ко всем скиллам", ref v.SkillLevel);
                ImGui.Checkbox("+ minion skills", ref v.SkillLevelMinion);
                ImGui.SameLine();
                ImGui.Checkbox("+ spell skills", ref v.SkillLevelSpell);
                ImGui.Checkbox("+ melee skills", ref v.SkillLevelMelee);
                ImGui.SameLine();
                ImGui.Checkbox("+ projectile skills", ref v.SkillLevelProjectile);
                ImGui.Checkbox("+ fire spell", ref v.SkillLevelFire);
                ImGui.SameLine();
                ImGui.Checkbox("+ cold spell", ref v.SkillLevelCold);
                ImGui.SameLine();
                ImGui.Checkbox("+ lightning spell", ref v.SkillLevelLightning);
                ImGui.SameLine();
                ImGui.Checkbox("+ physical spell", ref v.SkillLevelPhysical);
                ImGui.SameLine();
                ImGui.Checkbox("+ chaos spell", ref v.SkillLevelChaos);

                ImGui.Separator();
                ImGui.Checkbox("Spirit (любой, spirit: \\d)", ref v.SpiritAny);
                ImGui.SameLine();
                ImGui.DragInt("Spirit min (0 = выкл)", ref v.SpiritMin, 10f, 0, 500);
                ImGui.Checkbox("Item rarity", ref v.Rarity);
                ImGui.SameLine();
                ImGui.Checkbox("Max life", ref v.MaxLife);
                ImGui.SameLine();
                ImGui.Checkbox("Max mana", ref v.MaxMana);
                ImGui.Checkbox("Attack speed", ref v.AttackSpeed);
                ImGui.SameLine();
                ImGui.Checkbox("Cast speed", ref v.CastSpeed);

                ImGui.Separator();
                ImGui.Checkbox("Physical damage", ref v.PhysicalDamage);
                ImGui.SameLine();
                ImGui.Checkbox("Spell damage", ref v.SpellDamage);
                ImGui.Checkbox("Elemental damage (any)", ref v.ElementalDamage);
                ImGui.SameLine();
                ImGui.Checkbox("Fire dmg", ref v.FireDamage);
                ImGui.SameLine();
                ImGui.Checkbox("Cold dmg", ref v.ColdDamage);
                ImGui.SameLine();
                ImGui.Checkbox("Lightning dmg", ref v.LightningDamage);
                ImGui.SameLine();
                ImGui.Checkbox("Chaos dmg", ref v.ChaosDamage);

                ImGui.Separator();
                ImGui.Checkbox("Сила", ref v.Strength);
                ImGui.SameLine();
                ImGui.Checkbox("Ловкость", ref v.Dexterity);
                ImGui.SameLine();
                ImGui.Checkbox("Интеллект", ref v.Intelligence);
            }

            if (ImGui.CollapsingHeader("Резисты и скорость бега"))
            {
                ImGui.Checkbox("Fire res", ref v.ResFire);
                ImGui.SameLine();
                ImGui.Checkbox("Cold res", ref v.ResCold);
                ImGui.SameLine();
                ImGui.Checkbox("Lightning res", ref v.ResLightning);
                ImGui.SameLine();
                ImGui.Checkbox("Chaos res", ref v.ResChaos);

                ImGui.Separator();
                ImGui.Checkbox("MS 30", ref v.Move30);
                ImGui.SameLine();
                ImGui.Checkbox("MS 25", ref v.Move25);
                ImGui.SameLine();
                ImGui.Checkbox("MS 20", ref v.Move20);
                ImGui.SameLine();
                ImGui.Checkbox("MS 15", ref v.Move15);
                ImGui.SameLine();
                ImGui.Checkbox("MS 10", ref v.Move10);
            }

            if (ImGui.CollapsingHeader("Уровни"))
            {
                ImGui.DragInt("Item level min", ref v.ItemLevelMin, 1f, 0, 99);
                ImGui.SameLine();
                ImGui.DragInt("max", ref v.ItemLevelMax, 1f, 0, 99);
                ImGui.DragInt("Required level min", ref v.CharacterLevelMin, 1f, 0, 99);
                ImGui.SameLine();
                ImGui.DragInt("max##clvl", ref v.CharacterLevelMax, 1f, 0, 99);
            }

            if (ImGui.CollapsingHeader("Прочее"))
            {
                ImGui.InputText("Свой текст", ref v.CustomText, 120);
                if (ImGui.Button("Открыть лог"))
                {
                    try
                    {
                        var file = this.log?.CurrentFile;
                        if (!string.IsNullOrEmpty(file) && File.Exists(file))
                        {
                            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{file}\"") { UseShellExecute = true });
                        }
                    }
                    catch
                    {
                        // ignore
                    }
                }
            }

            if (ImGui.Button("Собрать regex"))
            {
                var rebuilt = RegexBuilder.BuildDetailed(v);
                this.lastRegex = rebuilt.Regex;
                this.dropped = rebuilt.Dropped;
                this.SaveSettings();
            }
        }

        private void DrawWindow()
        {
            var act = this.DetectAct();
            var entries = BonusTable.ForAct(act);
            this.EnsureProgressForCharacter();
            var done = this.doneBonuses;
            var scale = Math.Clamp(this.Settings.BonusFontScale, 0.6f, 1.2f);

            ImGui.SetNextWindowPos(this.Settings.BonusPosition, ImGuiCond.FirstUseEver);
            // Fixed width: right-aligned header items are computed from the window width, and with
            // AlwaysAutoResize the width grew by a pixel every frame.
            ImGui.SetNextWindowSizeConstraints(new Vector2(320f, 0f), new Vector2(320f, 1500f));
            ImGui.SetNextWindowBgAlpha(0.92f);
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(8f, 6f));
            ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(6f, 3f));

            var flags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.AlwaysAutoResize;
            if (this.Settings.Pinned)
            {
                flags |= ImGuiWindowFlags.NoMove;
            }

            var title = this.inInterlude ? "Бонусы - Интерлюдия" : $"Бонусы - {BonusTable.ActName(act)}";
            if (!ImGui.Begin($"{title}###campaignhelperregex_window", flags))
            {
                ImGui.End();
                ImGui.PopStyleVar(2);
                return;
            }

            this.DrawOwnHeader(act);
            ImGui.SetWindowFontScale(scale);

            if (this.Settings.MainCollapsed)
            {
                this.FinishWindow();

                if (this.lastAct == 4 && !this.inInterlude)
                {
                    this.DrawIslands();
                }

                this.SaveIfPending();
                return;
            }

            var (charLevel, areaLevel) = this.ReadLevels();
            var deathsSaved = this.Settings.Deaths ??= new Dictionary<string, int>();
            var deathsOwner = this.characterVerified ? this.characterName : this.suggestedCharacter;
            deathsSaved.TryGetValue(deathsOwner ?? string.Empty, out var deathCount);

            if (!this.Settings.BonusPlaced)
            {
                this.Settings.BonusPlaced = true;
            }

            var doneInAct = entries.Count(e => done.Contains(e.Id));
            var totalDone = BonusTable.All.Count(e => done.Contains(e.Id));

            ImGui.TextColored(Gold, $"{doneInAct}/{entries.Count}");
            ImGui.SameLine();
            var shownCharacter = this.characterVerified
                ? this.characterName
                : (string.IsNullOrEmpty(this.suggestedCharacter) ? "?" : this.suggestedCharacter + "?");
            ImGui.TextDisabled($"чар: {shownCharacter}");
            ImGui.SameLine();
            ImGui.TextDisabled($"всего {totalDone}/{BonusTable.All.Count}");

            this.DrawLevelAndPin(charLevel, areaLevel);
            this.DrawHeaderRight(deathCount);

            this.frameCounter++;
            if (this.frameCounter % 300 == 1)
            {
                var pos = ImGui.GetWindowPos();
                var size = ImGui.GetWindowSize();
                this.log?.Info($"window draw: pos=({pos.X:F0},{pos.Y:F0}) size=({size.X:F0}x{size.Y:F0}) act={act} entries={entries.Count}");
            }

            ImGui.Separator();

            if (this.Settings.Pinned)
            {
                ImGui.BeginDisabled();
            }

            if (this.inInterlude)
            {
                ImGui.TextDisabled("(В 1.0 интерлюдии не будет)");
            }
            else
            {
            foreach (var entry in entries)
            {
                var isDone = done.Contains(entry.Id);

                // Auto tracking only ever adds; the checkbox stays clickable for manual edits.
                if (ImGui.Checkbox($"##{entry.Id}", ref isDone))
                {
                    if (isDone)
                    {
                        if (!done.Contains(entry.Id))
                        {
                            done.Add(entry.Id);
                        }
                    }
                    else
                    {
                        done.Remove(entry.Id);
                    }



                    this.bonusSaveAt = Now() + 0.5d;
                    this.log?.Info($"bonus {entry.Id} -> {(isDone ? "done" : "open")} (manual)");
                }

                if (ImGui.IsItemHovered())
                {
                    ImGui.SetTooltip($"{entry.Zone} / {entry.Source}");
                }

                if (this.Settings.ShowBonusText)
                {
                    ImGui.SameLine();
                    ImGui.PushStyleColor(ImGuiCol.Text, isDone ? Grey : White);
                    ImGui.TextUnformatted(entry.Bonus);
                    ImGui.PopStyleColor();

                    if (ImGui.IsItemHovered())
                    {
                        ImGui.SetTooltip($"{entry.Zone} / {entry.Source}");
                    }
                }

                if (this.Settings.ShowZone)
                {
                    ImGui.SameLine();
                    ImGui.PushStyleColor(ImGuiCol.Text, isDone ? Grey : new Vector4(0.62f, 0.66f, 0.74f, 1f));
                    ImGui.TextUnformatted(entry.Zone);
                    ImGui.PopStyleColor();
                }

                if (this.Settings.ShowBoss)
                {
                    ImGui.SameLine();
                    ImGui.PushStyleColor(ImGuiCol.Text, isDone ? Grey : new Vector4(0.58f, 0.58f, 0.62f, 1f));
                    ImGui.TextUnformatted(entry.Source);
                    ImGui.PopStyleColor();
                }
            }

            if (ImGui.SmallButton("сброс акта"))
            {
                done.RemoveAll(id => entries.Any(e => e.Id == id));

                this.bonusSaveAt = Now() + 0.5d;
            }
            }

            if (this.Settings.Pinned)
            {
                ImGui.EndDisabled();
            }

            this.Settings.BonusPosition = ImGui.GetWindowPos();
            this.mainWindowSize = ImGui.GetWindowSize();
            ImGui.SetWindowFontScale(1f);
            ImGui.End();
            ImGui.PopStyleVar(2);

            if (this.lastAct == 4 && !this.inInterlude)
            {
                this.DrawIslands();
            }

            this.SaveIfPending();
        }


        /// <summary>
        ///     Switches the working lists to the current character. Old installs kept one global list,
        ///     so it is migrated into the bucket of the character that is active right now.
        /// </summary>
        private void EnsureProgressForCharacter()
        {
            var owner = this.characterVerified && !string.IsNullOrEmpty(this.characterName)
                ? this.characterName
                : "unknown";
            if (owner == this.progressOwner && this.doneBonuses != null && this.doneIslands != null)
            {
                return;
            }

            var bonuses = this.Settings.BonusByCharacter ??= new Dictionary<string, List<string>>();
            var islands = this.Settings.IslandsByCharacter ??= new Dictionary<string, List<string>>();

            if (!bonuses.TryGetValue(owner, out var bonusList))
            {
                bonusList = new List<string>();
                bonuses[owner] = bonusList;
            }

            if (!islands.TryGetValue(owner, out var islandList))
            {
                islandList = new List<string>();
                islands[owner] = islandList;
            }

            // Old global lists are parked under "legacy" so they never leak into a new character.
            var legacyBonuses = this.Settings.DoneBonuses;
            if (legacyBonuses is { Count: > 0 })
            {
                if (!bonuses.TryGetValue("legacy", out var legacyBucket))
                {
                    legacyBucket = new List<string>();
                    bonuses["legacy"] = legacyBucket;
                }

                foreach (var id in legacyBonuses)
                {
                    if (!legacyBucket.Contains(id))
                    {
                        legacyBucket.Add(id);
                    }
                }

                this.Settings.DoneBonuses = new List<string>();
            }

            var legacyIslands = this.Settings.DoneIslands;
            if (legacyIslands is { Count: > 0 })
            {
                if (!islands.TryGetValue("legacy", out var legacyIslandBucket))
                {
                    legacyIslandBucket = new List<string>();
                    islands["legacy"] = legacyIslandBucket;
                }

                foreach (var id in legacyIslands)
                {
                    if (!legacyIslandBucket.Contains(id))
                    {
                        legacyIslandBucket.Add(id);
                    }
                }

                this.Settings.DoneIslands = new List<string>();
            }

            // Ticks collected before the name was known follow the character once it appears.
            if (this.progressOwner == "unknown" && owner != "unknown")
            {
                this.MergeInto("unknown", owner);
                bonuses.TryGetValue(owner, out bonusList);
                islands.TryGetValue(owner, out islandList);
            }

            this.doneBonuses = bonusList ?? new List<string>();
            this.doneIslands = islandList ?? new List<string>();
            this.progressOwner = owner;
            this.log?.Info($"progress owner -> '{owner}' (bonuses={this.doneBonuses.Count}, islands={this.doneIslands.Count})");
        }
        /// <summary>Moves the ticks of one bucket into another (used for the "unknown" bucket).</summary>
        private void MergeInto(string from, string to)
        {
            if (from == to)
            {
                return;
            }

            var bonuses = this.Settings.BonusByCharacter ??= new Dictionary<string, List<string>>();
            var islands = this.Settings.IslandsByCharacter ??= new Dictionary<string, List<string>>();

            if (bonuses.Remove(from, out var oldBonuses) && bonuses.TryGetValue(to, out var newBonuses))
            {
                foreach (var id in oldBonuses)
                {
                    if (!newBonuses.Contains(id))
                    {
                        newBonuses.Add(id);
                    }
                }

                this.log?.Info($"progress '{from}' merged into '{to}': {oldBonuses.Count} bonuses");
            }

            if (islands.Remove(from, out var oldIslands) && islands.TryGetValue(to, out var newIslands))
            {
                foreach (var id in oldIslands)
                {
                    if (!newIslands.Contains(id))
                    {
                        newIslands.Add(id);
                    }
                }
            }
        }
        /// <summary>Reads the character level and the current area level.</summary>
        private (int Character, int Area) ReadLevels()
        {
            try
            {
                var area = Core.States.InGameStateObject.CurrentAreaInstance;
                var areaLevel = area.CurrentAreaLevel;
                var player = area.Player;
                if (player != null && player.TryGetComponent<Player>(out var component) && component != null)
                {
                    // The game keeps the character name in the player component: no log line needed.
                    var gameName = component.Name;
                    if (!string.IsNullOrWhiteSpace(gameName) &&
                        (!this.characterVerified || !string.Equals(this.characterName, gameName, StringComparison.Ordinal)))
                    {
                        this.characterName = gameName.Trim();
                        this.suggestedCharacter = this.characterName;
                        this.characterVerified = true;
                        this.EnsureProgressForCharacter();
                    }

                    return (component.Level, areaLevel);
                }

                return (0, areaLevel);
            }
            catch
            {
                return (0, 0);
            }
        }

        /// <summary>
        ///     Level row: the character level with the area difference in brackets. The bracket value is
        ///     green down to -3, orange at -4 and red from -5.
        /// </summary>
        private void DrawLevelAndPin(int characterLevel, int areaLevel)
        {
            var rightEdge = ImGui.GetWindowWidth() - ImGui.GetStyle().WindowPadding.X;
            var hasLevels = characterLevel > 0 && areaLevel > 0;

            // Positive when the character is above the zone, negative when below it: 32 vs 28 -> (-4).
            var delta = characterLevel - areaLevel;
            var prefix = hasLevels ? $"Уровень: {characterLevel} " : "Уровень: ? ";
            var bracket = hasLevels ? $"({delta:+0;-0;0})" : string.Empty;
            var bracketColor = delta >= -3 ? Green : delta == -4 ? Orange : Red;
            var textWidth = ImGui.CalcTextSize(prefix).X + (bracket.Length > 0 ? ImGui.CalcTextSize(bracket).X : 0f);

            ImGui.SetCursorPosX(Math.Max(rightEdge - textWidth, ImGui.GetStyle().WindowPadding.X));

            ImGui.TextUnformatted(prefix);
            if (bracket.Length > 0)
            {
                ImGui.SameLine(0f, 0f);
                ImGui.PushStyleColor(ImGuiCol.Text, bracketColor);
                ImGui.TextUnformatted(bracket);
                ImGui.PopStyleColor();
            }
        }
        /// <summary>Writes the settings when a debounce timer has elapsed.</summary>
        private void SaveIfPending()
        {
            if (this.bonusSaveAt > 0d && Now() >= this.bonusSaveAt)
            {
                this.bonusSaveAt = 0d;
                this.SaveSettings();
            }
        }

        /// <summary>Stores the window geometry and closes the window.</summary>
        private void FinishWindow()
        {
            this.Settings.BonusPosition = ImGui.GetWindowPos();
            this.mainWindowSize = ImGui.GetWindowSize();
            ImGui.SetWindowFontScale(1f);
            ImGui.End();
            ImGui.PopStyleVar(2);
        }
        /// <summary>
        ///     Own header row: the window title on the left, the pin button at the very right edge.
        ///     The row is also the drag handle, except when the window is pinned.
        /// </summary>
        private void DrawOwnHeader(int act)
        {
            var style = ImGui.GetStyle();
            const float pinSize = 16f;
            var pinButton = new Vector2(pinSize + 6f, pinSize + 2f);
            var headerTop = ImGui.GetCursorScreenPos();
            var headerHeight = Math.Max(pinButton.Y, ImGui.GetFontSize() + 4f);

            ImGui.TextUnformatted($"Бонусы - {BonusTable.ActName(act)}");

            var rightEdge = ImGui.GetWindowWidth() - style.WindowPadding.X;
            var collapseButton = new Vector2(16f, pinButton.Y);
            var targetX = rightEdge - pinButton.X - collapseButton.X - 4f;

            ImGui.SameLine(Math.Max(targetX, ImGui.GetCursorPosX() + 8f));

            var collapsed = this.Settings.MainCollapsed;
            ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.14f, 0.16f, 0.22f, 1f));
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Vector4(0.26f, 0.32f, 0.46f, 1f));
            if (ImGui.Button(collapsed ? "+##expand" : "_##collapse", collapseButton))
            {
                this.Settings.MainCollapsed = !collapsed;
                this.SaveSettings();
            }

            ImGui.PopStyleColor(2);

            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(collapsed ? "развернуть" : "свернуть в заголовок");
            }

            ImGui.SameLine();

            var pinned = this.Settings.Pinned;
            ImGui.PushStyleColor(ImGuiCol.Button, pinned ? new Vector4(0.30f, 0.38f, 0.55f, 1f) : new Vector4(0.14f, 0.16f, 0.22f, 1f));
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Vector4(0.26f, 0.32f, 0.46f, 1f));
            ImGui.PushStyleColor(ImGuiCol.ButtonActive, new Vector4(0.30f, 0.38f, 0.55f, 1f));
            var clicked = ImGui.Button("##pin", pinButton);
            ImGui.PopStyleColor(3);

            var min = ImGui.GetItemRectMin();
            var max = ImGui.GetItemRectMax();
            var center = new Vector2((min.X + max.X) * 0.5f, min.Y + ((max.Y - min.Y) * 0.42f));
            var drawList = ImGui.GetWindowDrawList();
            var pinColor = ImGui.GetColorU32(pinned ? new Vector4(1f, 0.86f, 0.45f, 1f) : Gold);
            drawList.AddCircleFilled(center, 3.2f, pinColor);
            drawList.AddLine(center + new Vector2(0f, 3.2f), center + new Vector2(0f, 8.5f), pinColor, 1.6f);
            drawList.AddLine(center + new Vector2(-2.4f, 5.8f), center + new Vector2(2.4f, 5.8f), pinColor, 1.4f);

            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(pinned ? "открепить окно" : "закрепить: активны только прищепка и regex");
            }

            if (clicked)
            {
                this.Settings.Pinned = !this.Settings.Pinned;
                this.SaveSettings();
                this.log?.Info($"pinned={this.Settings.Pinned}");
            }

            // Drag by the header, unless pinned.
            if (!pinned)
            {
                var hovered = ImGui.IsMouseHoveringRect(
                    headerTop,
                    new Vector2(headerTop.X + ImGui.GetWindowWidth(), headerTop.Y + headerHeight)) &&
                    !ImGui.IsItemHovered();

                if (hovered && ImGui.IsMouseDragging(ImGuiMouseButton.Left))
                {
                    // Move in the same frame, otherwise the window lags one frame behind the cursor.
                    ImGui.SetWindowPos(ImGui.GetWindowPos() + ImGui.GetIO().MouseDelta);
                }
            }

            ImGui.Separator();
        }
        /// <summary>Right side of the header: the death counter and the regex button.</summary>
        private void DrawHeaderRight(int deathCount)
        {
            var style = ImGui.GetStyle();
            var deathsLabel = $"смерти: {deathCount}";
            var deathsWidth = ImGui.CalcTextSize(deathsLabel).X;
            var buttonWidth = ImGui.CalcTextSize("regex").X + (style.FramePadding.X * 2f);
            var gap = 12f;
            var rightEdge = ImGui.GetWindowWidth() - style.WindowPadding.X;
            var startX = rightEdge - buttonWidth - gap - deathsWidth;

            ImGui.SetCursorPosX(Math.Max(startX, style.WindowPadding.X));

            ImGui.PushStyleColor(ImGuiCol.Text, Gold);
            ImGui.TextUnformatted(deathsLabel);
            ImGui.PopStyleColor();

            if (!this.Settings.ShowButton)
            {
                return;
            }

            ImGui.SameLine();

            ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.16f, 0.20f, 0.30f, 1f));
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Vector4(0.24f, 0.30f, 0.44f, 1f));
            ImGui.PushStyleColor(ImGuiCol.ButtonActive, new Vector4(0.30f, 0.38f, 0.55f, 1f));
            ImGui.PushStyleColor(ImGuiCol.Text, Gold);

            var clicked = ImGui.Button("regex");
            ImGui.PopStyleColor(4);

            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(this.lastRegex.Length > 0 ? this.lastRegex : "пусто: проверь настройки");
            }

            if (clicked)
            {
                this.TriggerRegex();
            }
        }
        private void TriggerRegex()
        {
            var built = RegexBuilder.BuildDetailed(this.Settings.Vendor ?? new VendorSettings());
            var regex = built.Regex;
            this.lastRegex = regex;
            this.dropped = built.Dropped;
            ImGui.SetClipboardText(regex);
            this.pasteText = regex;
            this.pasteStage = 1;
            this.pasteAt = Now() + 0.10d;
            this.log?.Info($"button: regex='{regex}' ({regex.Length} chars)");
        }

        private void TickPendingPaste()
        {
            if (this.pasteAt <= 0d || string.IsNullOrEmpty(this.pasteText))
            {
                return;
            }

            var now = Now();
            if (now < this.pasteAt)
            {
                return;
            }

            if (!this.Settings.AutoPaste)
            {
                this.pasteAt = 0d;
                this.pasteText = string.Empty;
                this.log?.Info("auto paste disabled, regex stays in clipboard");
                return;
            }

            if (this.pasteStage == 1)
            {
                var focused = KeyboardInput.FocusWindow(KeyboardInput.MainWindowOf(Core.Process.Pid));
                var searched = KeyboardInput.SendCtrlF();
                this.log?.Info($"ctrl+f: focused={focused} sent={searched} foreground={KeyboardInput.DescribeForeground()}");
                this.pasteStage = 2;
                this.pasteAt = now + 0.30d;
                return;
            }

            var text = this.pasteText;
            var typed = KeyboardInput.TypeText(text);
            this.log?.Info($"paste: typed={typed} chars={text.Length} foreground={KeyboardInput.DescribeForeground()}");
            this.pasteAt = 0d;
            this.pasteText = string.Empty;
            this.pasteStage = 0;
        }

        /// <summary>Marks the Act 4 island that the given area id belongs to.</summary>
        private void MarkIslandVisit(string areaId)
        {
            // Only on entering the area: while standing on the island the tick must stay as the
            // player left it, otherwise a manual untick would be restored every frame.
            if (string.Equals(areaId, this.lastIslandAreaId, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            this.lastIslandAreaId = areaId;

            var island = IslandTable.Match(areaId);
            if (island == null)
            {
                return;
            }

            this.EnsureProgressForCharacter();
            var visited = this.doneIslands;
            if (visited.Contains(island.Id))
            {
                return;
            }

            visited.Add(island.Id);

            this.bonusSaveAt = Now() + 0.5d;
            this.log?.Info($"island {island.Id} ({island.Name}) visited, area '{areaId}'");
        }

        /// <summary>
        ///     Act 4 sailing list, attached to the right edge of the main window so both move together.
        /// </summary>
        private void DrawIslands()
        {
            this.EnsureProgressForCharacter();
            var visited = this.doneIslands;
            var gap = 6f;
            var position = new Vector2(
                this.Settings.BonusPosition.X + this.mainWindowSize.X + gap,
                this.Settings.BonusPosition.Y);

            ImGui.SetNextWindowPos(position, ImGuiCond.Always);
            ImGui.SetNextWindowSizeConstraints(new Vector2(190f, 0f), new Vector2(190f, 1500f));
            ImGui.SetNextWindowBgAlpha(0.92f);
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(8f, 6f));
            ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(6f, 3f));

            var flags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoResize |
                        ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.AlwaysAutoResize |
                        ImGuiWindowFlags.NoSavedSettings;

            if (!ImGui.Begin("###campaignhelperregex_islands", flags))
            {
                ImGui.End();
                ImGui.PopStyleVar(2);
                return;
            }

            ImGui.SetWindowFontScale(Math.Clamp(this.Settings.BonusFontScale, 0.6f, 1.2f));

            var done = IslandTable.All.Count(i => visited.Contains(i.Id));
            ImGui.TextColored(Gold, $"Острова {done}/{IslandTable.All.Count}");

            var textWidth = ImGui.CalcTextSize($"Острова {done}/{IslandTable.All.Count}").X;
            var collapseWidth = 16f;
            var collapseX = ImGui.GetWindowWidth() - ImGui.GetStyle().WindowPadding.X - collapseWidth;
            ImGui.SameLine(Math.Max(collapseX, textWidth + 20f));

            ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.14f, 0.16f, 0.22f, 1f));
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Vector4(0.26f, 0.32f, 0.46f, 1f));
            if (ImGui.Button(this.Settings.IslandsCollapsed ? "+##islands_expand" : "_##islands_collapse", new Vector2(collapseWidth, 0f)))
            {
                this.Settings.IslandsCollapsed = !this.Settings.IslandsCollapsed;
                this.SaveSettings();
            }

            ImGui.PopStyleColor(2);

            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(this.Settings.IslandsCollapsed ? "развернуть" : "свернуть");
            }

            if (this.Settings.IslandsCollapsed)
            {
                ImGui.SetWindowFontScale(1f);
                ImGui.End();
                ImGui.PopStyleVar(2);
                return;
            }

            ImGui.Separator();

            if (this.Settings.Pinned)
            {
                ImGui.BeginDisabled();
            }

            for (var index = 0; index < IslandTable.All.Count; index++)
            {
                var island = IslandTable.All[index];
                ImGui.PushStyleColor(ImGuiCol.Text, Grey);
                ImGui.TextUnformatted($"{index + 1}.");
                ImGui.PopStyleColor();
                ImGui.SameLine();

                var isDone = visited.Contains(island.Id);
                if (ImGui.Checkbox($"##{island.Id}", ref isDone))
                {
                    if (isDone)
                    {
                        if (!visited.Contains(island.Id))
                        {
                            visited.Add(island.Id);
                        }
                    }
                    else
                    {
                        visited.Remove(island.Id);
                    }

        
                    this.bonusSaveAt = Now() + 0.5d;
                    this.log?.Info($"island {island.Id} -> {(isDone ? "visited" : "open")} (manual)");
                }

                ImGui.SameLine();
                ImGui.PushStyleColor(ImGuiCol.Text, isDone ? Grey : White);
                ImGui.TextUnformatted(island.Name);
                ImGui.PopStyleColor();
            }

            if (this.Settings.Pinned)
            {
                ImGui.EndDisabled();
            }

            ImGui.SetWindowFontScale(1f);
            ImGui.End();
            ImGui.PopStyleVar(2);
        }

        /// <summary>Detects the act from the current area, keeping the last known value on failure.</summary>
        private int DetectAct()
        {
            try
            {
                var details = Core.States.InGameStateObject.CurrentWorldInstance.AreaDetails;
                if (details == null)
                {
                    return this.lastAct;
                }

                var id = details.Id ?? string.Empty;
                var act = details.Act;
                var detected = 0;

                if (act is >= 1 and <= 4)
                {
                    detected = act;
                }
                else if (id.StartsWith("G1", StringComparison.Ordinal))
                {
                    detected = 1;
                }
                else if (id.StartsWith("G2", StringComparison.Ordinal))
                {
                    detected = 2;
                }
                else if (id.StartsWith("G3", StringComparison.Ordinal))
                {
                    detected = 3;
                }
                else if (id.StartsWith("G4", StringComparison.Ordinal))
                {
                    detected = 4;
                }

                if (id.StartsWith("P", StringComparison.Ordinal))
                {
                    this.inInterlude = true;
                }
                else if (id.StartsWith("G", StringComparison.Ordinal))
                {
                    this.inInterlude = false;
                }

                this.MarkIslandVisit(id);

                if (detected != 0 && detected != this.lastAct)
                {
                    this.lastAct = detected;
                    this.log?.Info($"act -> {BonusTable.ActName(detected)} (area '{id}' name='{details.Name}')");
                }
            }
            catch
            {
                // area info can be mid-transition; keep the previous act
            }

            return this.lastAct;
        }

        /// <summary>Resolves and starts the client-log reader.</summary>
        private void StartLogTail()
        {
            if (!this.Settings.AutoTrack || this.logTail != null)
            {
                return;
            }

            var path = this.ResolveLogPath();
            if (string.IsNullOrEmpty(path))
            {
                this.log?.Info("auto track: client log not found, will retry");
                return;
            }

            this.PrimeFromLogHistory(path);

            this.logTail = new ClientLogTail(path);
            this.logTail.Start();
            this.log?.Info($"auto track: reading '{path}' running={this.logTail.Running} character='{this.characterName}'");
        }

        /// <summary>
        ///     Reads the tail of an existing log once: remembers the current character and rebuilds the
        ///     death counters from "has been slain" lines, so a fresh install shows real numbers without
        ///     asking the game anything.
        /// </summary>
        private void PrimeFromLogHistory(string path)
        {
            try
            {
                var started = Stopwatch.GetTimestamp();
                var ring = new Queue<string>(200000);
                // Only the tail matters, and the log can be over a gigabyte.
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    var from = Math.Max(0L, stream.Length - (32L * 1024 * 1024));
                    stream.Seek(from, SeekOrigin.Begin);
                    using var reader = new StreamReader(stream);
                    if (from > 0)
                    {
                        reader.ReadLine(); // skip the partial first line
                    }

                    while (reader.ReadLine() is { } line)
                    {
                        ring.Enqueue(line);
                        if (ring.Count > 200000)
                        {
                            ring.Dequeue();
                        }
                    }
                }

                var deaths = this.Settings.Deaths ??= new Dictionary<string, int>();
                var seen = new Dictionary<string, int>();
                string? lastCharacter = null;
                var area = string.Empty;

                foreach (var line in ring)
                {
                    if (BonusAutoRules.TryParseArea(line, out var areaId))
                    {
                        area = areaId;
                        continue;
                    }

                    if (DeathTracker.TryParseSlain(line, out var slain))
                    {
                        seen.TryGetValue(slain, out var count);
                        seen[slain] = count + 1;
                        lastCharacter = slain;
                        continue;
                    }

                    if (BonusAutoRules.TryParseCharacter(line, out var rewardOwner))
                    {
                        lastCharacter = rewardOwner;
                    }
                }

                foreach (var pair in seen)
                {
                    if (!deaths.TryGetValue(pair.Key, out var saved) || pair.Value > saved)
                    {
                        deaths[pair.Key] = pair.Value;
                    }
                }

                if (!string.IsNullOrEmpty(lastCharacter))
                {
                    this.characterName = lastCharacter;
                }

                this.currentAreaId = area;
                this.SaveSettings();

                var took = (Stopwatch.GetTimestamp() - started) / (double)Stopwatch.Frequency;
                this.log?.Info($"history: {ring.Count} lines in {took:F1}s, character='{this.characterName}', " +
                               $"deaths={string.Join(", ", deaths.Select(kv => $"{kv.Key}={kv.Value}"))}");
            }
            catch (Exception ex)
            {
                this.log?.Info($"history read failed: {ex.Message}");
            }
        }
        /// <summary>Finds Client.txt next to the game executable, or the configured override.</summary>
        private string ResolveLogPath()
        {
            var custom = this.Settings.LogPathOverride;
            if (!string.IsNullOrWhiteSpace(custom) && File.Exists(custom))
            {
                return custom;
            }

            try
            {
                var pid = Core.Process.Pid;
                if (pid != 0)
                {
                    using var process = Process.GetProcessById((int)pid);
                    var exe = process.MainModule?.FileName;
                    if (!string.IsNullOrEmpty(exe))
                    {
                        var dir = Path.GetDirectoryName(exe);
                        if (!string.IsNullOrEmpty(dir))
                        {
                            var candidate = Path.Join(dir, "logs", "Client.txt");
                            if (File.Exists(candidate))
                            {
                                return candidate;
                            }
                        }
                    }
                }
            }
            catch
            {
                // access to the module list can fail; fall through to the disk scan
            }

            // Last resort: the usual Steam library locations.
            var roots = new[]
            {
                @"C:\Program Files (x86)\Steam\steamapps\common",
                @"C:\Program Files\Steam\steamapps\common",
                @"D:\SteamLibrary\steamapps\common",
                @"E:\SteamLibrary\steamapps\common",
                @"F:\SteamLibrary\steamapps\common",
            };

            foreach (var root in roots)
            {
                try
                {
                    var candidate = Path.Join(root, "Path of Exile 2", "logs", "Client.txt");
                    if (File.Exists(candidate))
                    {
                        return candidate;
                    }
                }
                catch
                {
                    // ignore bad roots
                }
            }

            return string.Empty;
        }

        /// <summary>Consumes new log lines and ticks bonuses that the game reported.</summary>
        private void PumpLog()
        {
            if (!this.Settings.AutoTrack)
            {
                return;
            }

            if (this.logTail == null)
            {
                this.StartLogTail();
                if (this.logTail == null)
                {
                    return;
                }
            }

            var changed = false;
            var guard = 0;

            while (this.logTail.TryDequeue(out var line) && guard++ < 500)
            {
                if (BonusAutoRules.TryParseArea(line, out var areaId))
                {
                    this.currentAreaId = areaId;
                    continue;
                }

                if (DeathTracker.TryParseSlain(line, out var slainName))
                {
                    this.characterName = slainName;
                    this.suggestedCharacter = slainName;
                    this.characterVerified = true;
                    this.EnsureProgressForCharacter();
                    var deaths = this.Settings.Deaths ??= new Dictionary<string, int>();
                    deaths.TryGetValue(slainName, out var current);
                    deaths[slainName] = current + 1;
                    changed = true;
                    this.log?.Info($"death {slainName} -> {deaths[slainName]}");
                    continue;
                }

                if (BonusAutoRules.TryParseCharacterHint(line, out var hintOwner))
                {
                    this.characterName = hintOwner;
                    this.suggestedCharacter = hintOwner;
                    this.characterVerified = true;
                    this.EnsureProgressForCharacter();
                }

                var done = this.doneBonuses;
                if (DeathTracker.TryParseDeathsReply(line, out var reported) && reported > 0)
                {
                    var deaths = this.Settings.Deaths ??= new Dictionary<string, int>();
                    if (!string.IsNullOrEmpty(this.characterName))
                    {
                        deaths[this.characterName] = reported;
                        changed = true;
                        this.log?.Info($"deaths baseline {this.characterName} -> {reported} (/deaths)");
                    }

                    this.deathsReplyUntil = 0d;
                }

                var bonusId = BonusAutoRules.Match(line, this.currentAreaId);
                if (bonusId == null || done.Contains(bonusId))
                {
                    continue;
                }

                done.Add(bonusId);
                changed = true;
                this.log?.Info($"auto bonus {bonusId} (area '{this.currentAreaId}'): {line.Trim()}");
            }

            if (changed)
            {

                this.bonusSaveAt = Now() + 0.5d;
            }
        }

        /// <summary>Sends the queued chat command and opens a short window for the reply.</summary>
        private void TickChatCommand()
        {
            if (this.chatAt <= 0d || string.IsNullOrEmpty(this.chatCommand) || Now() < this.chatAt)
            {
                return;
            }

            var command = this.chatCommand;
            this.chatAt = 0d;
            this.chatCommand = string.Empty;

            KeyboardInput.FocusWindow(KeyboardInput.MainWindowOf(Core.Process.Pid));
            KeyboardInput.SendEnter();      // open chat
            KeyboardInput.TypeText(command);
            KeyboardInput.SendEnter();      // submit
            this.deathsReplyUntil = Now() + 6.0d;
            this.log?.Info($"chat: sent '{command}'");
        }

        private static double Now() => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
    }
}
