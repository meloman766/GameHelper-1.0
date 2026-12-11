// <copyright file="RitualHelperCore.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace RitualHelper
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Numerics;
    using System.Reflection;
    using System.Text.RegularExpressions;
    using GameHelper;
    using GameHelper.Plugin;
    using GameHelper.RemoteEnums;
    using GameHelper.RemoteObjects.Components;
    using GameHelper.RemoteObjects.States.InGameStateObjects;
    using GameOffsets.Objects.States.InGameState;
    using GameOffsets.Objects.UiElement;
    using GameOffsets.Natives;
    using ImGuiNET;
    using Newtonsoft.Json;

    public sealed class RitualHelperCore : PCore<RitualHelperSettings>
    {
        private readonly Dictionary<string, List<string>> debugInventories = new();
        private readonly HashSet<string> alertedItemsThisSession = new(StringComparer.OrdinalIgnoreCase);
        private readonly CurrencyIconLoader currencyIcons = new();

        // Displayed-text std::wstring offset on a UiElement (used by the BFS fallback signature scan).
        // The UiElement class fields slide between game patches: Text moved 0x390 -> 0x360 with the
        // 2026-09-05 league patch. Probe both and latch whichever actually holds a string.
        private static readonly int[] TextOffsetCandidates = { 0x360, 0x390 };

        // Item-entity pointer on an item-slot UiElement (a ritual reward tile). Same drift story as the
        // text field: 0x4F8 is the pre-patch slot, 0x4E0 is what the current build exposes. Probing a
        // tile for BOTH and validating the result means the plugin keeps working across the shift
        // instead of silently reading an unrelated field.
        private static readonly int[] ItemPtrOffsetCandidates = { 0x4E0, 0x4F8 };

        private int textOffsetIndex;
        private int itemPtrOffsetIndex;
        private readonly HashSet<string> diagLoggedOnce = new(StringComparer.Ordinal);
        private DateTime lastDiagUtc = DateTime.MinValue;

        // Live-verified anchors on the current patch (2026-12-07): the Favours window is a top-level
        // visible window carrying the title text "Favours", and the reward grid is its child at index 13.
        // The index chain used to be root[76] and drifted to root[75] with the December league patch —
        // both are tried, and the target is validated by reading real reward items.
        private static readonly int[] RitualWindowRootIndices = { 75, 76 };
        private const int RitualGridChildIndex = 13;

        // Title strings that identify the tribute shop window. NOTE: the button label
        // "OFFER TRIBUTE TO THE KING" is NOT a UiElement string in this build (the old signature BFS
        // therefore could never match), only the "Favours" window title is.
        private static readonly string[] ShopTitleTexts = { "Favours" };

        private MethodInfo? readUiOffsetMethod;
        private MethodInfo? readStdVectorMethod;
        private MethodInfo? readIntPtrMethod;
        private MethodInfo? readStdWStringStructMethod;
        private MethodInfo? readStdWStringMethod;
        private object? handleObj;
        private bool wasRitualWindowOpen;
        private Dictionary<string, string>? customNamesCache;
        private int selectedLeagueIndex = -1;
        private bool iconsReloadPending;
        private int? pendingSoundPlayback;
        private readonly List<PriceLabelDraw> cachedPriceLabels = new();
        private readonly Dictionary<string, double> sessionStablePriceChaos = new(StringComparer.OrdinalIgnoreCase);
        private object? uiParentsObj;
        private DateTime nextPriceRecomputeUtc = DateTime.MinValue;

        // BFS fallback: only runs when the fast index chain is structurally broken (post-patch).
        private IntPtr scannedGridAddr = IntPtr.Zero;
        private DateTime nextScanUtc = DateTime.MinValue;
        private int failedScanStreak;

        private string SettingPathname => Path.Join(this.DllDirectory, "config", "settings.txt");

        public override void DrawSettings()
        {
            try
            {
            LeagueProvider.EnsureLoaded();

            if (ImGui.BeginTabBar("##RitualHelperTabs"))
            {
                if (ImGui.BeginTabItem(this.PluginText.Title("tab.general", "General", "RitualHelperGeneralTab")))
                {
                    ImGui.Checkbox(this.PluginText.Label("settings.show_prices", "Show Prices", "RitualHelperShowPrices"), ref this.Settings.ShowOverlay);

                    ImGui.Separator();
                    ImGui.Text(this.PluginText.T("section.display", "Display"));
                    if (ImGui.RadioButton(this.PluginText.Label("currency.chaos", "Chaos (c)", "RitualHelperCurrencyChaos"), this.Settings.DisplayCurrency == 2))
                        this.Settings.DisplayCurrency = 2;
                    ImGui.SameLine();
                    if (ImGui.RadioButton(this.PluginText.Label("currency.divine", "Divine (D)", "RitualHelperCurrencyDivine"), this.Settings.DisplayCurrency == 0))
                        this.Settings.DisplayCurrency = 0;
                    ImGui.SameLine();
                    if (ImGui.RadioButton(this.PluginText.Label("currency.exalted", "Exalted (Ex)", "RitualHelperCurrencyExalted"), this.Settings.DisplayCurrency == 1))
                        this.Settings.DisplayCurrency = 1;

                    ImGui.SliderFloat(this.PluginText.Label("settings.font_scale", "Font Scale", "RitualHelperFontScale"), ref this.Settings.PriceFontScale, 0.1f, 2.0f);
                    ImGui.SliderFloat(this.PluginText.Label("settings.offset_x", "Offset X", "RitualHelperOffsetX"), ref this.Settings.PriceOffsetX, -50f, 50f);
                    ImGui.SliderFloat(this.PluginText.Label("settings.offset_y", "Offset Y", "RitualHelperOffsetY"), ref this.Settings.PriceOffsetY, -50f, 50f);
                    ImGui.ColorEdit4(this.PluginText.Label("settings.text_color", "Text Color", "RitualHelperTextColor"), ref this.Settings.PriceTextColor);
                    ImGui.SliderFloat(this.PluginText.Label("settings.min_display_value", "Min display value (Ex)", "RitualHelperMinDisplayValue"), ref this.Settings.MinDisplayExalted, 0f, 500f, "%.0f Ex");
                    ImGui.TextWrapped(
                        this.PluginText.T("settings.display_help", "Prices are shown as value + currency orb icon (no background box)."));

                    ImGui.Separator();
                    ImGui.Text(this.PluginText.T("section.alert_sound", "Alert Sound"));
                    ImGui.Checkbox(this.PluginText.Label("settings.enable_alert", "Enable alert", "RitualHelperEnableAlert"), ref this.Settings.PlayValueAlert);
                    ImGui.SliderFloat(this.PluginText.Label("settings.alert_from_divine", "Alert from (Divine)", "RitualHelperAlertFromDivine"), ref this.Settings.AlertMinDivine, 0.1f, 50f, "%.3f");

                    ImGui.Text(this.PluginText.T("settings.sound", "Sound"));
                    if (ImGui.RadioButton(this.PluginText.Label("sound.asterisk", "Asterisk", "RitualHelperSoundAsterisk"), this.Settings.AlertSound == 0))
                        this.Settings.AlertSound = 0;
                    ImGui.SameLine();
                    if (ImGui.RadioButton(this.PluginText.Label("sound.exclamation", "Exclamation", "RitualHelperSoundExclamation"), this.Settings.AlertSound == 1))
                        this.Settings.AlertSound = 1;
                    ImGui.SameLine();
                    if (ImGui.RadioButton(this.PluginText.Label("sound.hand", "Hand", "RitualHelperSoundHand"), this.Settings.AlertSound == 2))
                        this.Settings.AlertSound = 2;
                    if (ImGui.RadioButton(this.PluginText.Label("sound.question", "Question", "RitualHelperSoundQuestion"), this.Settings.AlertSound == 3))
                        this.Settings.AlertSound = 3;
                    ImGui.SameLine();
                    if (ImGui.RadioButton(this.PluginText.Label("sound.beep", "Beep", "RitualHelperSoundBeep"), this.Settings.AlertSound == 4))
                        this.Settings.AlertSound = 4;

                    if (ImGui.Button(this.PluginText.Label("button.test_sound", "Test Sound", "RitualHelperTestSound")))
                        this.pendingSoundPlayback = this.Settings.AlertSound;

                    ImGui.Separator();
                    ImGui.TextWrapped(
                        this.PluginText.T("settings.naming_help", "All items (currency and uniques) are named automatically from game memory. " +
                        "Prices come from poe2scout + poe.ninja; items missing there show no label (trade tools may differ)."));
                    ImGui.EndTabItem();
                }

                if (ImGui.BeginTabItem(this.PluginText.Title("tab.data_source", "Data Source", "RitualHelperDataSourceTab")))
                {
                    this.DrawPriceSourceSelector();
                    this.DrawLeagueSelector();

                    ImGui.SliderInt(this.PluginText.Label("settings.refresh_interval", "Refresh interval (min)", "RitualHelperRefreshInterval"), ref this.Settings.RefreshIntervalMin, 1, 120);
                    if (ImGui.Button(this.PluginText.Label("button.refresh_prices", "Refresh Prices Now", "RitualHelperRefreshPrices")))
                    {
                        PoeNinjaPriceFetcher.Configure(this.Settings.PriceSource, this.Settings.League ?? string.Empty, this.Settings.RefreshIntervalMin);
                        PoeNinjaPriceFetcher.ForceRefresh(this.DllDirectory);
                    }

                    ImGui.SameLine();
                    if (PoeNinjaPriceFetcher.IsFetching || LeagueProvider.IsLoading)
                    {
                        ImGui.TextColored(new Vector4(0.7f, 0.7f, 0.2f, 1f), this.PluginText.T("status.loading", "Loading..."));
                    }
                    else if (PoeNinjaPriceFetcher.LastFetchUtc > DateTime.MinValue)
                    {
                        var mins = Math.Max(0, (int)(DateTime.UtcNow - PoeNinjaPriceFetcher.LastFetchUtc).TotalMinutes);
                        ImGui.TextColored(new Vector4(0.5f, 0.8f, 0.5f, 1f),
                            this.PluginText.F("status.fetch_summary", "{0} items | {1} min ago", PoeNinjaPriceFetcher.LoadedItemCount, mins));
                    }

                    ImGui.TextWrapped(
                        this.PluginText.T("settings.price_source_help", "Prices are estimates from poe2scout / poe.ninja (not live trade). Uniques use the higher of scout and ninja. Refresh after league economy shifts."));

                    ImGui.EndTabItem();
                }

                if (ImGui.BeginTabItem(this.PluginText.Title("tab.advanced", "Advanced", "RitualHelperAdvancedTab")))
                {
                    ImGui.Checkbox(this.PluginText.Label("settings.debug_mode", "Debug Mode (Show All Inventories)", "RitualHelperDebugMode"), ref this.Settings.DebugMode);
                    ImGui.Checkbox(this.PluginText.Label("settings.diagnose_pricing", "Diagnose Pricing (label every tile)", "RitualHelperDiagnosePricing"), ref this.Settings.DiagnosePricing);
                    ImGui.TextWrapped(
                        this.PluginText.T("settings.diagnose_help", "When on, every ritual tile is labelled with its rarity, the base name read from memory, " +
                        "the final lookup name, and the internal id. Tiles with no price show a red 'NO PRICE'."));

                    ImGui.Separator();
                    ImGui.Checkbox(this.PluginText.Label("settings.force_bfs", "Force BFS window search (testing)", "RitualHelperForceBfs"), ref this.Settings.ForceBfsFallback);
                    ImGui.TextWrapped(
                        this.PluginText.T("settings.force_bfs_help", "Bypass the fast index chain and always locate the ritual window via the signature BFS " +
                        "fallback. Normally the fallback only engages if the index chain breaks after a patch."));
                    ImGui.EndTabItem();
                }

                ImGui.EndTabBar();
            }

            ImGui.Separator();
            ImGui.TextWrapped(
                this.PluginText.T("settings.footer_help", "This plugin reads items from the Ritual shop (Favours window) and displays prices on each item."));
            }
            finally
            {
                this.FlushPendingSound();
            }
        }

        private void DrawLeagueSelector()
        {
            var leagues = LeagueProvider.Leagues;
            if (leagues.Count == 0)
            {
                ImGui.InputText(this.PluginText.Label("settings.league", "League", "RitualHelperLeagueInput"), ref this.Settings.League, 64);
                return;
            }

            if (this.selectedLeagueIndex < 0 || this.selectedLeagueIndex >= leagues.Count ||
                !string.Equals(leagues[this.selectedLeagueIndex], this.Settings.League, StringComparison.OrdinalIgnoreCase))
            {
                this.selectedLeagueIndex = 0;
                for (var i = 0; i < leagues.Count; i++)
                {
                    if (string.Equals(leagues[i], this.Settings.League, StringComparison.OrdinalIgnoreCase))
                    {
                        this.selectedLeagueIndex = i;
                        break;
                    }
                }
            }

            ImGui.SetNextItemWidth(260f);
            if (ImGui.BeginCombo(this.PluginText.Label("settings.league", "League", "RitualHelperLeagueCombo"), leagues[this.selectedLeagueIndex]))
            {
                for (var i = 0; i < leagues.Count; i++)
                {
                    if (ImGui.Selectable(leagues[i], i == this.selectedLeagueIndex))
                    {
                        this.selectedLeagueIndex = i;
                        this.Settings.League = leagues[i];
                    }
                }

                ImGui.EndCombo();
            }
        }

        private void DrawPriceSourceSelector()
        {
            ImGui.Text(this.PluginText.T("settings.price_source", "Price source:"));
            var previousSource = this.Settings.PriceSource;

            if (ImGui.RadioButton("poe.ninja", this.Settings.PriceSource == PoeNinjaPriceFetcher.SourcePoeNinja))
            {
                this.Settings.PriceSource = PoeNinjaPriceFetcher.SourcePoeNinja;
            }

            ImGui.SameLine();
            if (ImGui.RadioButton("poe2scout", this.Settings.PriceSource == PoeNinjaPriceFetcher.SourcePoe2Scout))
            {
                this.Settings.PriceSource = PoeNinjaPriceFetcher.SourcePoe2Scout;
            }

            if (this.Settings.PriceSource != previousSource)
            {
                PoeNinjaPriceFetcher.Configure(
                    this.Settings.PriceSource,
                    this.Settings.League ?? string.Empty,
                    this.Settings.RefreshIntervalMin);
                PoeNinjaPriceFetcher.ForceRefresh(this.DllDirectory, ignoreCooldown: true);
            }
        }

        private void NormalizePriceSourceSetting()
        {
            if (this.Settings.PriceSource == PoeNinjaPriceFetcher.SourcePoeNinja ||
                this.Settings.PriceSource == PoeNinjaPriceFetcher.SourcePoe2Scout)
            {
                return;
            }

            this.Settings.PriceSource = PoeNinjaPriceFetcher.SourcePoe2Scout;
        }

        public override void DrawUI()
        {
            try
            {
            if (!this.Settings.ShowOverlay && !this.Settings.DebugMode) return;
            if (Core.States.GameCurrentState != GameStateTypes.InGameState) return;

            PoeNinjaPriceFetcher.Configure(this.Settings.PriceSource, this.Settings.League ?? string.Empty, this.Settings.RefreshIntervalMin);
            PoeNinjaPriceFetcher.RefreshIfNeeded();

            if (this.iconsReloadPending || !this.currencyIcons.TryGet("divine.png", out _, out _, out _))
            {
                this.currencyIcons.Reload();
                this.iconsReloadPending = false;
            }

            try
            {
                if (this.handleObj == null)
                {
                    PoeNinjaPriceFetcher.Initialize(this.DllDirectory);
                    this.currencyIcons.Initialize(this.DllDirectory);
                    this.iconsReloadPending = true;

                    var handleProp = typeof(GameProcess).GetProperty("Handle", BindingFlags.Instance | BindingFlags.NonPublic);
                    this.handleObj = handleProp?.GetValue(Core.Process);
                    if (this.handleObj == null) return;

                    var methods = this.handleObj.GetType().GetMethods(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                    var readMemMethod = System.Linq.Enumerable.First(methods, m => m.Name == "ReadMemory" && m.IsGenericMethod && m.GetParameters().Length == 1);
                    var readVectorMethod = System.Linq.Enumerable.First(methods, m => m.Name == "ReadStdVector" && m.IsGenericMethod);
                    this.readUiOffsetMethod = readMemMethod.MakeGenericMethod(typeof(UiElementBaseOffset));
                    this.readStdVectorMethod = readVectorMethod.MakeGenericMethod(typeof(IntPtr));
                    this.readIntPtrMethod = readMemMethod.MakeGenericMethod(typeof(IntPtr));
                    this.readStdWStringStructMethod = readMemMethod.MakeGenericMethod(typeof(StdWString));
                    this.readStdWStringMethod = System.Linq.Enumerable.First(
                        methods, m => m.Name == "ReadStdWString" && m.GetParameters().Length == 1);
                }

                var gameUiAddr = Core.States.InGameStateObject.GameUi.Address;
                var rootOffsetObj = this.readUiOffsetMethod!.Invoke(this.handleObj, new object[] { gameUiAddr });
                if (rootOffsetObj is not UiElementBaseOffset rootOffset)
                {
                    return;
                }

                var mainChildrenObj = this.readStdVectorMethod!.Invoke(this.handleObj, new object[] { rootOffset.ChildrensPtr });
                if (mainChildrenObj is not IntPtr[] mainChildren)
                {
                    return;
                }

                // Diagnose mode: dump the live UI fingerprint (real text offset, real item-pointer
                // offset, what the index chain currently points at) so offsets can be re-anchored
                // from evidence instead of guesswork.
                this.ProbeUiThrottled(gameUiAddr, mainChildren.Length);

                // Locate the reward grid. Live-verified on the current patch (2026-12-07):
                //   root[75].children[13] = the Favours reward grid, its children are the reward tiles,
                //   each tile keeps its item entity at +0x4E0, and the shop title "Favours" is a real
                //   UiElement text at +0x360. (The old chain was root[76]; the button label
                //   "OFFER TRIBUTE TO THE KING" is NOT a UiElement string, so the old signature BFS
                //   could never find this window.)
                var haveWindow = this.TryResolveRitualGrid(gameUiAddr, out var gridAddr);
                var ritualWindowOpen = haveWindow;
                UiElementBaseOffset ritualWindowOffset = default;
                if (haveWindow)
                {
                    if (this.readUiOffsetMethod.Invoke(this.handleObj, new object[] { gridAddr }) is not UiElementBaseOffset gridOffset)
                    {
                        haveWindow = false;
                        ritualWindowOpen = false;
                    }
                    else
                    {
                        ritualWindowOffset = gridOffset;
                    }
                }

                if (!ritualWindowOpen && this.wasRitualWindowOpen)
                {
                    this.alertedItemsThisSession.Clear();
                    this.sessionStablePriceChaos.Clear();
                    this.cachedPriceLabels.Clear();
                    this.nextPriceRecomputeUtc = DateTime.MinValue;
                }

                this.wasRitualWindowOpen = ritualWindowOpen;

                if (haveWindow && ritualWindowOpen && this.Settings.ShowOverlay)
                    this.DrawRitualPrices(ritualWindowOffset);
            }
            catch (Exception ex)
            {
                // Never swallow silently: a failed read used to turn a patch into "the plugin just does
                // nothing" with no trace anywhere. Log the first occurrence (diagnose mode writes the file).
                this.DiagLogOnce("drawui", $"DrawUI failed: {ex.GetType().Name}: {ex.Message}");
            }

            if (this.Settings.DebugMode)
            {
                this.UpdateDebugInventories();
                this.DrawDebugOverlay();
            }
            }
            finally
            {
                this.FlushPendingSound();
            }
        }

        private void DrawRitualPrices(UiElementBaseOffset ritualWindowOffset)
        {
            var fgDraw = ImGui.GetForegroundDrawList();
            var font = ImGui.GetFont();
            const uint shadowColor = 0xCC000000;

            var now = DateTime.UtcNow;
            var recomputeIntervalMs = Core.IsSettingsMenuOpen ? 200 : 120;
            if (now < this.nextPriceRecomputeUtc && this.cachedPriceLabels.Count > 0)
            {
                this.DrawPriceLabels(fgDraw, font, shadowColor, this.cachedPriceLabels);
                return;
            }

            this.nextPriceRecomputeUtc = now.AddMilliseconds(recomputeIntervalMs);

            var itemUiElementsObj = this.readStdVectorMethod!.Invoke(this.handleObj, new object[] { ritualWindowOffset.ChildrensPtr });
            if (itemUiElementsObj is not IntPtr[] itemUiElements)
            {
                return;
            }

            var priceLabels = this.cachedPriceLabels;
            priceLabels.Clear();

            this.uiParentsObj ??= PluginUiElementReflection.CreateParents();
            var parentsObj = this.uiParentsObj;

            for (var i = 0; i < itemUiElements.Length; i++)
            {
                var itemUiOffsetObj = this.readUiOffsetMethod!.Invoke(this.handleObj, new object[] { itemUiElements[i] });
                if (itemUiOffsetObj is not UiElementBaseOffset itemUiOffset)
                {
                    continue;
                }

                if (!UiElementBaseFuncs.IsVisibleChecker(itemUiOffset.Flags)) continue;

                var tileAddr = itemUiElements[i];
                var itemName = $"Item {i}";
                var internalNameOnly = string.Empty;
                var fullItemPath = string.Empty;
                var scoutText = string.Empty;
                var baseItemName = string.Empty;
                var artBasename = string.Empty;
                var itemRarity = Rarity.Normal;
                List<string>? memoryMods = null;

                // The item pointer field slid between patches (0x4F8 -> 0x4E0). Probe both and require
                // the result to validate as a real item entity, so a shifted field can never be read as
                // a "successful" (garbage) item again.
                if (!this.TryReadTileItem(tileAddr, out var ptr))
                {
                    ptr = IntPtr.Zero;
                }

                if (ptr != IntPtr.Zero)
                {
                    var itemInstance = ItemModHelper.ReadFreshItem(ptr);
                    if (itemInstance != null && !string.IsNullOrEmpty(itemInstance.Path))
                    {
                        fullItemPath = itemInstance.Path;
                        var parts = itemInstance.Path.Split('/');
                        if (parts.Length > 0)
                        {
                            internalNameOnly = parts[^1];
                            itemName = this.GetPrettyName(internalNameOnly, out _);
                        }

                        if (itemInstance.TryGetComponent<Mods>(out var rarityMods))
                        {
                            itemRarity = rarityMods.Rarity;
                        }

                        // Prefer the item's rendered base-type name, read straight from the Base
                        // component (GameHelper Core). For non-uniques this IS the correct price key
                        // (e.g. "Greater Orb of Augmentation"). Uniques render only their base type,
                        // so they're resolved by icon art below instead.
                        if (itemInstance.TryGetComponent<Base>(out var baseComponent) &&
                            !string.IsNullOrWhiteSpace(baseComponent.BaseItemName))
                        {
                            baseItemName = baseComponent.BaseItemName.Trim();
                            if (itemRarity != Rarity.Unique)
                            {
                                itemName = baseItemName;
                            }
                        }

                        // Uniques: resolve the real unique name from the item's icon-art basename.
                        // Each unique has its own .dds, and the price index is keyed by that same
                        // basename (poe.ninja/poe2scout IconUrl), so this is unambiguous. (Base type /
                        // metadata id are shared across uniques, so they can't identify the unique.)
                        if (itemRarity == Rarity.Unique &&
                            itemInstance.TryGetComponent<RenderItem>(out var renderItem))
                        {
                            artBasename = ExtractArtBasename(renderItem.ResourcePath);

                            // GGG's .dds basename and the price DB disagree on a leading "The"
                            // (inconsistently, both directions), so try the key with and without it,
                            // and accept either an icon-map hit or a direct price-index hit.
                            foreach (var key in ArtKeyVariants(artBasename))
                            {
                                if (PoeNinjaPriceFetcher.TryResolveDisplayName(key, out var uniqueFromArt) &&
                                    !PoeNinjaPriceFetcher.IsGenericLookupName(uniqueFromArt))
                                {
                                    itemName = uniqueFromArt;
                                    break;
                                }

                                if (PoeNinjaPriceFetcher.HasPriceDataForName(key))
                                {
                                    itemName = key;
                                    break;
                                }
                            }
                        }

                        memoryMods = ItemModHelper.GetModLines(itemInstance);
                        if (memoryMods.Count > 0)
                        {
                            var baseTypeFromPath = this.InferBaseTypeFromMetadataPath(fullItemPath);
                            scoutText = this.BuildScoutText(itemName, baseTypeFromPath);
                        }
                    }
                }

                // Screen rect straight from the parent chain (same projection the core uses everywhere
                // else). UiElementBase.Position relies on the remote-object parent cache, which is only
                // partially populated for plugin-created elements, so it can hand back a local position.
                if (!PluginUiElementReflection.TryGetAbsoluteRect(tileAddr, out var screenPos, out var size))
                {
                    object? uiElementObj = parentsObj == null
                        ? null
                        : PluginUiElementReflection.CreateUiElement(tileAddr, parentsObj);
                    if (uiElementObj == null) continue;
                    screenPos = (Vector2)PluginUiElementReflection.UiElementPositionProperty!.GetValue(uiElementObj)!;
                    size = (Vector2)PluginUiElementReflection.UiElementSizeProperty!.GetValue(uiElementObj)!;
                }

                var mods = memoryMods;
                itemName = this.ResolveItemDisplayName(itemName, internalNameOnly);
                var priceInfo = PoeNinjaPriceFetcher.GetPrice(itemName, mods, internalNameOnly, fullItemPath, scoutText);

                var diagFontSize = ImGui.GetFontSize() * this.Settings.PriceFontScale * 0.8f;
                if (priceInfo == null)
                {
                    // Only diagnose slots that actually hold an item — empty/stale tiles (e.g. when the
                    // window is closed but its element still reads visible) have no internal name.
                    if (this.Settings.DiagnosePricing && !string.IsNullOrEmpty(internalNameOnly))
                    {
                        priceLabels.Add(new PriceLabelDraw
                        {
                            ValueText = string.Empty,
                            IconFile = string.Empty,
                            DebugText = $"{itemRarity} NO PRICE\nbase:{(string.IsNullOrEmpty(baseItemName) ? "<none>" : baseItemName)}\nart:{(string.IsNullOrEmpty(artBasename) ? "<none>" : artBasename)}\nname:{itemName}\nint:{internalNameOnly}",
                            DebugPos = new Vector2(screenPos.X + 2f, screenPos.Y + 2f),
                            DebugFontSize = diagFontSize,
                        });
                    }

                    continue;
                }

                var priceChaos = this.StabilizeSessionPrice(internalNameOnly, priceInfo.PriceChaos);
                var (exValue, _) = PoeNinjaPriceFetcher.GetDisplayPrice(
                    new PoeNinjaPrice { PriceChaos = priceChaos }, 1);

                // Diagnose mode labels every tile on purpose, so it deliberately ignores the value floor.
                if (!this.Settings.DiagnosePricing &&
                    this.Settings.MinDisplayExalted > 0f &&
                    exValue < this.Settings.MinDisplayExalted)
                {
                    continue;
                }

                var (displayValue, displayCurrency) = PoeNinjaPriceFetcher.GetDisplayPrice(
                    new PoeNinjaPrice { PriceChaos = priceChaos },
                    this.Settings.DisplayCurrency);
                var divineValue = priceChaos / Math.Max(PoeNinjaPriceFetcher.GetChaosPerDivine(), 1.0);
                if (this.Settings.PlayValueAlert && divineValue >= this.Settings.AlertMinDivine)
                {
                    var alertKey = string.IsNullOrEmpty(internalNameOnly) ? itemName : internalNameOnly;
                    if (this.alertedItemsThisSession.Add(alertKey))
                        this.pendingSoundPlayback = this.Settings.AlertSound;
                }

                var fontSize = ImGui.GetFontSize() * this.Settings.PriceFontScale;
                var valueText = displayCurrency switch
                {
                    "divine" => displayValue.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture),
                    "chaos" => displayValue.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture),
                    _ => displayValue.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture),
                };
                var textWidth = ImGui.CalcTextSize(valueText).X * this.Settings.PriceFontScale;
                var iconFile = displayCurrency switch
                {
                    "divine" => "divine.png",
                    "chaos" => "chaos.png",
                    _ => "exalted.png",
                };
                var iconWidth = fontSize;
                if (this.currencyIcons.TryGet(iconFile, out _, out var iconW, out var iconH) && iconH > 0)
                    iconWidth = fontSize * iconW / (float)iconH;

                var pos = new Vector2(
                    screenPos.X + this.Settings.PriceOffsetX,
                    screenPos.Y + size.Y - fontSize + this.Settings.PriceOffsetY);

                priceLabels.Add(new PriceLabelDraw
                {
                    Pos = pos,
                    IconFile = iconFile,
                    IconWidth = iconWidth,
                    IconHeight = fontSize,
                    TextWidth = textWidth,
                    ValueText = valueText,
                    TextColor = ImGui.ColorConvertFloat4ToU32(this.Settings.PriceTextColor),
                    FontSize = fontSize,
                    DebugText = this.Settings.DiagnosePricing
                        ? $"{itemRarity} OK {exValue:0.#} Ex\nbase:{(string.IsNullOrEmpty(baseItemName) ? "<none>" : baseItemName)}\nart:{(string.IsNullOrEmpty(artBasename) ? "<none>" : artBasename)}\nname:{itemName}\nint:{internalNameOnly}"
                        : null,
                    DebugPos = new Vector2(screenPos.X + 2f, screenPos.Y + 2f),
                    DebugFontSize = diagFontSize,
                });
            }

            this.DiagLog($"scan: tiles={itemUiElements.Length} labels={priceLabels.Count}");

            this.DrawPriceLabels(fgDraw, font, shadowColor, priceLabels);
        }

        private void DrawPriceLabels(ImDrawListPtr fgDraw, ImFontPtr font, uint shadowColor, List<PriceLabelDraw> priceLabels)
        {
            foreach (var label in priceLabels)
            {
                if (!string.IsNullOrEmpty(label.ValueText))
                {
                    var textPos = label.Pos;
                    fgDraw.AddText(font, label.FontSize, textPos + new Vector2(1f, 1f), shadowColor, label.ValueText);
                    fgDraw.AddText(font, label.FontSize, textPos, label.TextColor, label.ValueText);

                    if (this.currencyIcons.TryGet(label.IconFile, out var texPtr, out _, out _))
                    {
                        var iconPos = label.Pos + new Vector2(label.TextWidth + 3f, 0f);
                        var iconMax = iconPos + new Vector2(label.IconWidth, label.IconHeight);
                        fgDraw.AddImage(texPtr, iconPos, iconMax);
                    }
                }

                if (!string.IsNullOrEmpty(label.DebugText))
                {
                    // 0=no-price (red), otherwise ok (green). Distinguished by the "NO PRICE" marker.
                    var diagColor = label.DebugText.Contains("NO PRICE", StringComparison.Ordinal)
                        ? 0xFF4040FFu
                        : 0xFF40FF40u;
                    fgDraw.AddText(font, label.DebugFontSize, label.DebugPos + new Vector2(1f, 1f), shadowColor, label.DebugText);
                    fgDraw.AddText(font, label.DebugFontSize, label.DebugPos, diagColor, label.DebugText);
                }
            }
        }

        private void FlushPendingSound()
        {
            if (!this.pendingSoundPlayback.HasValue) return;

            var soundType = this.pendingSoundPlayback.Value;
            this.pendingSoundPlayback = null;
            AlertSoundPlayer.Play(soundType);
        }

        /// <summary>
        ///     Writes a line to <c>Plugins/RitualHelper/diag.log</c> while Diagnose Pricing is on. Detection
        ///     failures used to be completely silent (`catch { }` + a mis-read offset = zero labels and zero
        ///     trace), which made "the plugin doesn't work" impossible to debug in-game. Throttled to ~1/s.
        /// </summary>
        private void DiagLog(string message)
        {
            if (!this.Settings.DiagnosePricing) return;
            try
            {
                var now = DateTime.UtcNow;
                if (now - this.lastDiagUtc < TimeSpan.FromSeconds(1)) return;
                this.lastDiagUtc = now;
                this.AppendDiagLine(message);
            }
            catch
            {
                // Diagnostics must never break the overlay.
            }
        }

        /// <summary>Same as <see cref="DiagLog"/> but only the first time a given key is seen.</summary>
        private void DiagLogOnce(string key, string message)
        {
            if (!this.Settings.DiagnosePricing) return;
            if (!this.diagLoggedOnce.Add(key)) return;
            try
            {
                this.AppendDiagLine(message);
            }
            catch
            {
                // ignore
            }
        }

        private void AppendDiagLine(string message)
        {
            var path = Path.Join(this.DllDirectory, "diag.log");
            if (File.Exists(path) && new FileInfo(path).Length > 512 * 1024)
            {
                File.WriteAllText(path, string.Empty);
            }

            File.AppendAllText(path, $"{DateTime.Now:HH:mm:ss.fff} {message}{Environment.NewLine}");
        }

        // ---------------------------------------------------------------------------------------
        // TEMPORARY UI PROBE (diagnose mode only)
        //
        // Every offset in this plugin is a guess until the game proves it. This walks the visible UI
        // tree and reports, from the live client: which element offset actually decodes to displayed
        // text (histogram + samples), which offset holds item pointers on container children, and what
        // the fixed index chain currently resolves to. Output: Plugins/RitualHelper/ui_probe.txt.
        // ---------------------------------------------------------------------------------------
        private static readonly int[] ProbeTextOffsets = BuildProbeOffsets(0x300, 0x438, 8);
        private static readonly int[] ProbeItemOffsets = BuildProbeOffsets(0x470, 0x550, 8);

        private DateTime nextProbeUtc = DateTime.MinValue;
        private int probeCount;

        private static int[] BuildProbeOffsets(int start, int endInclusive, int step)
        {
            var list = new List<int>();
            for (var off = start; off <= endInclusive; off += step) list.Add(off);
            return list.ToArray();
        }

        private static bool IsPrintableText(string text)
        {
            if (text.Length < 4) return false;
            var letters = 0;
            foreach (var c in text)
            {
                if (c == '\n' || c == '\t' || c == ' ') continue;
                if (char.IsControl(c)) return false;
                if (char.IsLetterOrDigit(c)) letters++;
                else if (char.IsPunctuation(c) || char.IsSymbol(c)) continue;
                else if (c > 0x7E && !char.IsLetterOrDigit(c)) return false;
            }

            return letters >= 3;
        }

        private void ProbeUiThrottled(IntPtr gameUiRoot, int rootChildren)
        {
            if (!this.Settings.DiagnosePricing) return;
            var now = DateTime.UtcNow;
            if (now < this.nextProbeUtc) return;
            this.nextProbeUtc = now.AddSeconds(8);
            this.probeCount++;

            var lines = new List<string>();
            try
            {
                lines.Add($"### RitualHelper UI probe #{this.probeCount} at {DateTime.Now:HH:mm:ss}");
                lines.Add($"state={Core.States.GameCurrentState} root=0x{gameUiRoot.ToInt64():X} rootChildren={rootChildren}");

                // What does the fixed index chain resolve to right now?
                if (rootChildren > 76 &&
                    this.readUiOffsetMethod!.Invoke(this.handleObj, new object[] { gameUiRoot }) is UiElementBaseOffset rootOff &&
                    this.readStdVectorMethod!.Invoke(this.handleObj, new object[] { rootOff.ChildrensPtr }) is IntPtr[] rootKids)
                {
                    lines.Add($"root[76]=0x{rootKids[76].ToInt64():X}");
                    if (this.readUiOffsetMethod.Invoke(this.handleObj, new object[] { rootKids[76] }) is UiElementBaseOffset c76)
                    {
                        lines.Add($"  root[76]: flags=0x{c76.Flags:X8} visible={UiElementBaseFuncs.IsVisibleChecker(c76.Flags)}");
                        if (this.readStdVectorMethod.Invoke(this.handleObj, new object[] { c76.ChildrensPtr }) is IntPtr[] c76Kids)
                        {
                            lines.Add($"  root[76].children={c76Kids.Length} (chain wants index 13)");
                            if (c76Kids.Length > 13 &&
                                this.readUiOffsetMethod.Invoke(this.handleObj, new object[] { c76Kids[13] }) is UiElementBaseOffset c13 &&
                                this.readStdVectorMethod.Invoke(this.handleObj, new object[] { c13.ChildrensPtr }) is IntPtr[] c13Kids)
                            {
                                lines.Add($"  root[76][13]=0x{c76Kids[13].ToInt64():X}: flags=0x{c13.Flags:X8} visible={UiElementBaseFuncs.IsVisibleChecker(c13.Flags)} children={c13Kids.Length}");
                                var withItems = 0;
                                foreach (var k in c13Kids)
                                {
                                    if (this.TryReadTileItem(k, out _)) withItems++;
                                }

                                lines.Add($"  root[76][13] children holding a validated item: {withItems}");
                            }
                        }
                    }
                }
                else
                {
                    lines.Add("root[76] unavailable (rootChildren <= 76)");
                }

                var textHistogram = new Dictionary<int, int>();
                var textSamples = new Dictionary<int, List<string>>();
                var itemHistogram = new Dictionary<int, int>();
                var itemSamples = new Dictionary<int, List<string>>();
                var interesting = new List<string>();
                var queue = new Queue<(IntPtr Addr, int Depth)>();
                var visited = new HashSet<IntPtr>();
                queue.Enqueue((gameUiRoot, 0));
                var scanned = 0;
                var stopwatch = System.Diagnostics.Stopwatch.StartNew();

                while (queue.Count > 0 && visited.Count < 6000 && stopwatch.ElapsedMilliseconds < 1200)
                {
                    var (element, depth) = queue.Dequeue();
                    if (element == IntPtr.Zero || !visited.Add(element)) continue;
                    if (this.readUiOffsetMethod.Invoke(this.handleObj, new object[] { element }) is not UiElementBaseOffset offset) continue;
                    if (element != gameUiRoot && !UiElementBaseFuncs.IsVisibleChecker(offset.Flags)) continue;

                    IntPtr[] children = Array.Empty<IntPtr>();
                    if (this.readStdVectorMethod.Invoke(this.handleObj, new object[] { offset.ChildrensPtr }) is IntPtr[] kids)
                    {
                        children = kids;
                        foreach (var kid in kids) queue.Enqueue((kid, depth + 1));
                    }

                    scanned++;
                    if (depth > 12) continue;

                    // 1) Which offsets decode to real displayed text?
                    foreach (var textOffset in ProbeTextOffsets)
                    {
                        var text = this.ReadUiElementText(element, textOffset);
                        if (!IsPrintableText(text)) continue;

                        textHistogram.TryGetValue(textOffset, out var count);
                        textHistogram[textOffset] = count + 1;
                        if (!textSamples.TryGetValue(textOffset, out var samples))
                        {
                            samples = new List<string>();
                            textSamples[textOffset] = samples;
                        }

                        if (samples.Count < 4) samples.Add(text.Replace("\n", " / "));

                        // Shop-related strings get reported verbatim with their element + offset: this is
                        // what proves which offset carries the signature text (and that it exists at all).
                        if (text.Contains("tribute", StringComparison.OrdinalIgnoreCase) ||
                            text.Contains("favour", StringComparison.OrdinalIgnoreCase) ||
                            text.Contains("ritual", StringComparison.OrdinalIgnoreCase))
                        {
                            interesting.Add(
                                $"0x{element.ToInt64():X} depth={depth} off=0x{textOffset:X3} flags=0x{offset.Flags:X8} " +
                                $"vis={UiElementBaseFuncs.IsVisibleChecker(offset.Flags)} kids={children.Length} " +
                                $"parent=0x{offset.ParentPtr.ToInt64():X} text='{text.Replace("\n", " / ")}'");
                        }
                    }

                    // 2) Which offsets hold item pointers on a container's children?
                    if (children.Length is >= 1 and <= 32)
                    {
                        foreach (var itemOffset in ProbeItemOffsets)
                        {
                            var hits = 0;
                            string? sample = null;
                            foreach (var kid in children)
                            {
                                if (!this.LooksLikeItemPointer(kid + itemOffset, out var itemPtr)) continue;
                                hits++;
                                sample ??= $"0x{itemPtr.ToInt64():X}";
                            }

                            if (hits == 0) continue;
                            itemHistogram.TryGetValue(itemOffset, out var itemCount);
                            itemHistogram[itemOffset] = itemCount + hits;
                            if (!itemSamples.TryGetValue(itemOffset, out var itemSampleList))
                            {
                                itemSampleList = new List<string>();
                                itemSamples[itemOffset] = itemSampleList;
                            }

                            if (itemSampleList.Count < 8) itemSampleList.Add($"parent=0x{element.ToInt64():X} path=[{this.DescribePathFromRoot(element, gameUiRoot)}] kids={children.Length} hits={hits} flags=0x{offset.Flags:X8} vis={UiElementBaseFuncs.IsVisibleChecker(offset.Flags)} e.g. {sample}");
                        }
                    }
                }

                lines.Add($"scanned visible elements: {scanned} (visited {visited.Count}, {stopwatch.ElapsedMilliseconds} ms)");
                lines.Add(string.Empty);
                lines.Add("## text offsets (offset -> printable hits : samples)");
                foreach (var kvp in textHistogram.OrderByDescending(x => x.Value))
                {
                    lines.Add($"0x{kvp.Key:X3}: {kvp.Value}");
                    foreach (var sample in textSamples[kvp.Key])
                        lines.Add($"     '{sample}'");
                }

                lines.Add(string.Empty);
                lines.Add("## shop-related strings found");
                lines.AddRange(interesting);

                lines.Add(string.Empty);
                lines.Add("## item-pointer offsets on container children (offset -> hits : sample parent)");
                foreach (var kvp in itemHistogram.OrderByDescending(x => x.Value))
                {
                    lines.Add($"0x{kvp.Key:X3}: {kvp.Value}");
                    foreach (var sample in itemSamples[kvp.Key])
                        lines.Add($"     '{sample}'");
                }
            }
            catch (Exception ex)
            {
                lines.Add("probe failed: " + ex);
            }

            try
            {
                File.WriteAllLines(Path.Join(this.DllDirectory, "ui_probe.txt"), lines);
            }
            catch
            {
                // ignore
            }
        }

        /// <summary>
        ///     Rebuilds the child-index path from the UI root down to <paramref name="element"/> (e.g.
        ///     "76.13"), which is what a stable fast-path chain is made of. Empty when the chain can't be
        ///     walked (parent pointers broken / depth exceeded).
        /// </summary>
        private string DescribePathFromRoot(IntPtr element, IntPtr root, int maxDepth = 14)
        {
            try
            {
                var indices = new List<int>();
                var current = element;
                for (var i = 0; i < maxDepth; i++)
                {
                    if (current == root) break;
                    if (this.readUiOffsetMethod!.Invoke(this.handleObj!, new object[] { current }) is not UiElementBaseOffset offset) break;
                    var parent = offset.ParentPtr;
                    if (parent == IntPtr.Zero) break;
                    if (this.readUiOffsetMethod.Invoke(this.handleObj, new object[] { parent }) is not UiElementBaseOffset parentOffset) break;
                    if (this.readStdVectorMethod!.Invoke(this.handleObj, new object[] { parentOffset.ChildrensPtr }) is not IntPtr[] siblings) break;

                    var index = Array.IndexOf(siblings, current);
                    if (index < 0) break;
                    indices.Add(index);
                    current = parent;
                }

                indices.Reverse();
                return string.Join(".", indices);
            }
            catch
            {
                return "?";
            }
        }

        /// <summary>
        ///     "Does this field hold an item entity" test: cheap plausibility checks first, then the core's
        ///     own item-address validation (vtable inside the game module + a real Metadata/Items path).
        /// </summary>
        private bool LooksLikeItemPointer(IntPtr fieldAddress, out IntPtr itemPtr)
        {
            itemPtr = IntPtr.Zero;
            try
            {
                if (this.readIntPtrMethod!.Invoke(this.handleObj!, new object[] { fieldAddress }) is not IntPtr candidate ||
                    candidate.ToInt64() < 0x10000)
                {
                    return false;
                }

                // Cheap pre-filter: the pointed-to object must at least be readable and look like an object
                // with a vtable pointer, otherwise the full validation below would run on obvious garbage.
                if (this.readIntPtrMethod.Invoke(this.handleObj, new object[] { candidate }) is not IntPtr vtable ||
                    vtable.ToInt64() < 0x10000)
                {
                    return false;
                }

                if (!PluginUiElementReflection.TryValidateItemAddress(candidate, out _, out _)) return false;

                itemPtr = candidate;
                return true;
            }
            catch
            {
                return false;
            }
        }

        // Grid finder. Two stages, both structurally validated against live items:
        //   1) the known index chain (root[75].children[13] on the current patch, root[76] on the previous
        //      one) — cheap, and only accepted when the target really holds reward items;
        //   2) a structural walk over the visible top-level windows: the Favours window is the one whose
        //      small subtree carries the "Favours" title AND a child container of item-slot tiles.
        // The found grid address is then reused every frame for as long as it keeps validating; only a
        // stale address triggers a re-discovery, throttled with a backoff while the shop is closed.
        private bool TryResolveRitualGrid(IntPtr gameUiRoot, out IntPtr gridAddr)
        {
            if (this.scannedGridAddr != IntPtr.Zero && this.IsValidRewardGrid(this.scannedGridAddr))
            {
                gridAddr = this.scannedGridAddr;
                return true;
            }

            this.scannedGridAddr = IntPtr.Zero;
            var now = DateTime.UtcNow;
            if (now < this.nextScanUtc)
            {
                gridAddr = IntPtr.Zero;
                return false;
            }

            var found = this.FindRitualRewardGrid(gameUiRoot);
            if (found != IntPtr.Zero)
            {
                this.failedScanStreak = 0;
                this.nextScanUtc = now.AddMilliseconds(750);
                this.scannedGridAddr = found;
                this.DiagLogOnce("chain", $"reward grid 0x{found.ToInt64():X} (tiles with items: {this.CountRewardTiles(found)})");
            }
            else
            {
                this.failedScanStreak = Math.Min(this.failedScanStreak + 1, 6);
                this.nextScanUtc = now.AddMilliseconds(750 * this.failedScanStreak);
            }

            gridAddr = this.scannedGridAddr;
            return gridAddr != IntPtr.Zero;
        }

        private int CountRewardTiles(IntPtr gridAddr)
        {
            var count = 0;
            try
            {
                if (this.readUiOffsetMethod!.Invoke(this.handleObj, new object[] { gridAddr }) is UiElementBaseOffset off &&
                    this.readStdVectorMethod!.Invoke(this.handleObj, new object[] { off.ChildrensPtr }) is IntPtr[] tiles)
                {
                    foreach (var tile in tiles)
                    {
                        if (this.TryReadTileItem(tile, out _)) count++;
                    }
                }
            }
            catch
            {
                // ignore
            }

            return count;
        }

        // Cheap per-frame revalidation of a cached grid address: it must still read as a visible
        // UiElement that holds at least one item-slot tile carrying a VALIDATED reward item.
        // Any read failure => invalid.
        private bool IsValidRewardGrid(IntPtr gridAddr)
        {
            try
            {
                if (this.readUiOffsetMethod!.Invoke(this.handleObj, new object[] { gridAddr }) is not UiElementBaseOffset off ||
                    !UiElementBaseFuncs.IsVisibleChecker(off.Flags) ||
                    this.readStdVectorMethod!.Invoke(this.handleObj, new object[] { off.ChildrensPtr }) is not IntPtr[] tiles ||
                    tiles.Length is < 1 or > 32)
                {
                    return false;
                }

                foreach (var t in tiles)
                {
                    if (this.TryReadTileItem(t, out _))
                    {
                        return true;
                    }
                }

                return false;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        ///     True when <paramref name="address"/> is a container whose visible direct children include
        ///     at least one tile holding a validated reward item. This is what distinguishes the real
        ///     reward grid from "some other element the drifted index chain happens to point at", which
        ///     used to make the plugin believe the shop was closed and draw nothing.
        /// </summary>
        private bool IsRewardGrid(IntPtr address)
        {
            if (address == IntPtr.Zero) return false;
            try
            {
                if (this.readUiOffsetMethod!.Invoke(this.handleObj, new object[] { address }) is not UiElementBaseOffset off ||
                    !UiElementBaseFuncs.IsVisibleChecker(off.Flags) ||
                    this.readStdVectorMethod!.Invoke(this.handleObj, new object[] { off.ChildrensPtr }) is not IntPtr[] tiles ||
                    tiles.Length is < 1 or > 32)
                {
                    return false;
                }

                foreach (var tile in tiles)
                {
                    if (this.readUiOffsetMethod!.Invoke(this.handleObj, new object[] { tile }) is not UiElementBaseOffset tileOff ||
                        !UiElementBaseFuncs.IsVisibleChecker(tileOff.Flags))
                    {
                        continue;
                    }

                    if (this.TryReadTileItem(tile, out _)) return true;
                }

                return false;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        ///     Reads the item entity of an item-slot tile. The pointer field moves between patches
        ///     (0x4F8 before the 2026-09-05 league patch, 0x4E0 after), so every candidate is probed
        ///     and the value is accepted only when it validates as a real item entity. The first
        ///     candidate that works is latched for the rest of the session to keep per-frame reads low.
        /// </summary>
        private bool TryReadTileItem(IntPtr tile, out IntPtr itemAddress)
        {
            itemAddress = IntPtr.Zero;
            if (tile == IntPtr.Zero || this.readIntPtrMethod == null) return false;

            for (var attempt = 0; attempt < ItemPtrOffsetCandidates.Length; attempt++)
            {
                var idx = (this.itemPtrOffsetIndex + attempt) % ItemPtrOffsetCandidates.Length;
                var offset = ItemPtrOffsetCandidates[idx];

                IntPtr candidate;
                try
                {
                    candidate = this.readIntPtrMethod!.Invoke(this.handleObj, new object[] { tile + offset }) is IntPtr p ? p : IntPtr.Zero;
                }
                catch
                {
                    continue;
                }

                if (candidate == IntPtr.Zero) continue;
                if (!PluginUiElementReflection.TryValidateItemAddress(candidate, out _, out _)) continue;

                if (idx != this.itemPtrOffsetIndex)
                {
                    this.itemPtrOffsetIndex = idx;
                    this.DiagLogOnce("item-offset", $"item pointer offset latched at 0x{offset:X}");
                }

                itemAddress = candidate;
                return true;
            }

            return false;
        }

        /// <summary>
        ///     Finds the reward grid. Stage 1 tries the known index chain (cheap), stage 2 walks the visible
        ///     top-level windows looking for the Favours window (its subtree carries the "Favours" title and
        ///     a child container of item-slot tiles). Every candidate is validated by reading real items, so
        ///     a drifted/shifted window can never be mistaken for the shop.
        /// </summary>
        private IntPtr FindRitualRewardGrid(IntPtr gameUiRoot)
        {
            if (gameUiRoot == IntPtr.Zero || this.readUiOffsetMethod == null || this.readStdVectorMethod == null)
            {
                return IntPtr.Zero;
            }

            // --- Stage 1: fixed index chain, validated (root[75].children[13] on the current patch).
            if (!this.Settings.ForceBfsFallback && this.TryGetChildren(gameUiRoot, out var topLevel))
            {
                foreach (var windowIndex in RitualWindowRootIndices)
                {
                    if (windowIndex >= topLevel.Length) continue;
                    var window = topLevel[windowIndex];
                    if (!this.IsElementVisible(window, out _)) continue;

                    if (this.TryGetChildren(window, out var windowChildren))
                    {
                        if (RitualGridChildIndex < windowChildren.Length)
                        {
                            var chained = windowChildren[RitualGridChildIndex];
                            if (this.IsValidRewardGrid(chained)) return chained;
                        }

                        // The grid child index drifted: look for the item-tile container among the window's
                        // children before giving up on the chain.
                        var byStructure = this.FindRewardGridChild(window);
                        if (byStructure != IntPtr.Zero) return byStructure;
                    }
                }
            }

            // --- Stage 2: structural walk over the visible top-level windows.
            if (!this.TryGetChildren(gameUiRoot, out var windows)) return IntPtr.Zero;

            foreach (var window in windows)
            {
                if (!this.IsElementVisible(window, out _)) continue;

                // The shop window is shallow: title + panel + grid. A bounded subtree text search is enough
                // and keeps this cheap when the shop is closed.
                if (!this.SubtreeHasTitle(window, 0, 3)) continue;

                var grid = this.FindRewardGridChild(window);
                if (grid != IntPtr.Zero)
                {
                    this.DiagLogOnce("grid-structural", "reward grid found structurally (title + item tiles)");
                    return grid;
                }
            }

            return IntPtr.Zero;
        }

        private bool SubtreeHasTitle(IntPtr element, int depth, int maxDepth)
        {
            if (depth > maxDepth) return false;

            for (var attempt = 0; attempt < ShopTitleTexts.Length; attempt++)
            {
                var idx = (this.textOffsetIndex + attempt) % TextOffsetCandidates.Length;
                var text = this.ReadUiElementText(element, TextOffsetCandidates[idx]);
                if (text.Length < 4) continue;
                foreach (var title in ShopTitleTexts)
                {
                    if (!text.Contains(title, StringComparison.OrdinalIgnoreCase)) continue;
                    if (idx != this.textOffsetIndex)
                    {
                        this.textOffsetIndex = idx;
                        this.DiagLogOnce("text-offset", $"ui text offset latched at 0x{TextOffsetCandidates[idx]:X}");
                    }

                    return true;
                }
            }

            if (!this.TryGetChildren(element, out var children)) return false;
            foreach (var child in children)
            {
                if (!this.IsElementVisible(child, out _)) continue;
                if (this.SubtreeHasTitle(child, depth + 1, maxDepth)) return true;
            }

            return false;
        }

        private bool TryGetChildren(IntPtr element, out IntPtr[] children)
        {
            children = Array.Empty<IntPtr>();
            if (element == IntPtr.Zero || this.readUiOffsetMethod == null || this.readStdVectorMethod == null) return false;
            if (this.readUiOffsetMethod.Invoke(this.handleObj, new object[] { element }) is not UiElementBaseOffset offset) return false;
            children = this.readStdVectorMethod.Invoke(this.handleObj, new object[] { offset.ChildrensPtr }) as IntPtr[] ?? Array.Empty<IntPtr>();
            return true;
        }

        private bool IsElementVisible(IntPtr element, out uint flags)
        {
            flags = 0;
            if (element == IntPtr.Zero || this.readUiOffsetMethod == null) return false;
            if (this.readUiOffsetMethod.Invoke(this.handleObj, new object[] { element }) is not UiElementBaseOffset offset) return false;
            flags = offset.Flags;
            return UiElementBaseFuncs.IsVisibleChecker(offset.Flags);
        }

        // Among a parent's direct children, the one whose own children are mostly item-slot tiles
        // holding validated reward items. Returns the best (>=2 tiles) or zero. Excludes the flask bar by
        // virtue of being reached from the shop-signature ancestor, not the HUD.
        private IntPtr FindRewardGridChild(IntPtr parent)
        {
            if (this.readUiOffsetMethod!.Invoke(this.handleObj, new object[] { parent }) is not UiElementBaseOffset poff ||
                this.readStdVectorMethod!.Invoke(this.handleObj, new object[] { poff.ChildrensPtr }) is not IntPtr[] children)
            {
                return IntPtr.Zero;
            }

            var best = IntPtr.Zero;
            var bestItems = 0;
            foreach (var c in children)
            {
                if (this.readUiOffsetMethod.Invoke(this.handleObj, new object[] { c }) is not UiElementBaseOffset coff ||
                    this.readStdVectorMethod.Invoke(this.handleObj, new object[] { coff.ChildrensPtr }) is not IntPtr[] tiles ||
                    tiles.Length is < 1 or > 32)
                {
                    continue;
                }

                var items = 0;
                foreach (var t in tiles)
                {
                    if (this.TryReadTileItem(t, out _))
                    {
                        items++;
                    }
                }

                if (items >= 2 && items > bestItems && items * 2 >= tiles.Length)
                {
                    best = c;
                    bestItems = items;
                }
            }

            return best;
        }

        /// <summary>
        ///     Reads the element's displayed text at a specific offset. The caller decides which offset is
        ///     the right one (see <see cref="SubtreeHasTitle"/>).
        /// </summary>
        private string ReadUiElementText(IntPtr element, int offset)
        {
            if (element == IntPtr.Zero || this.readStdWStringStructMethod == null || this.readStdWStringMethod == null)
            {
                return string.Empty;
            }

            try
            {
                var ws = this.readStdWStringStructMethod.Invoke(this.handleObj, new object[] { element + offset });
                if (ws == null) return string.Empty;
                return this.readStdWStringMethod.Invoke(this.handleObj, new object[] { ws }) as string ?? string.Empty;
            }
            catch
            {
                return string.Empty;
            }
        }

        private string BuildScoutText(string itemName, string? baseType)
        {
            if (string.IsNullOrWhiteSpace(itemName)) return string.Empty;
            if (string.IsNullOrWhiteSpace(baseType)) return itemName.Trim();
            return $"{itemName.Trim()} {baseType.Trim()}";
        }

        // Keep the highest price seen this session for a given item so the label doesn't flicker
        // downward as the source data is re-fetched. Cleared when the ritual window closes.
        private double StabilizeSessionPrice(string internalNameOnly, double priceChaos)
        {
            if (string.IsNullOrWhiteSpace(internalNameOnly) || priceChaos <= 0)
            {
                return priceChaos;
            }

            if (this.sessionStablePriceChaos.TryGetValue(internalNameOnly, out var stable) && priceChaos < stable)
            {
                return stable;
            }

            this.sessionStablePriceChaos[internalNameOnly] = priceChaos;
            return priceChaos;
        }

        // "Art/2DItems/.../Uniques/Deidbell.dds" -> "Deidbell" (last path segment, no extension).
        // Matches the price index's IconUrl basename key.
        private static string ExtractArtBasename(string? artPath)
        {
            if (string.IsNullOrWhiteSpace(artPath)) return string.Empty;
            var slash = artPath.LastIndexOfAny(new[] { '/', '\\' });
            var file = slash >= 0 && slash < artPath.Length - 1 ? artPath[(slash + 1)..] : artPath;
            var dot = file.LastIndexOf('.');
            return dot > 0 ? file[..dot] : file;
        }

        // GGG art basenames and the price DB's keys are inconsistent about a leading "The"
        // (e.g. art "TheEmptyRoar" vs "DarkDefiler"), so yield the key both with and without it.
        private static IEnumerable<string> ArtKeyVariants(string artBasename)
        {
            if (string.IsNullOrWhiteSpace(artBasename)) yield break;
            yield return artBasename;
            if (artBasename.StartsWith("The", StringComparison.OrdinalIgnoreCase) && artBasename.Length > 3)
                yield return artBasename[3..];
            else
                yield return "The" + artBasename;
        }

        private string InferBaseTypeFromMetadataPath(string metadataPath)
        {
            if (string.IsNullOrWhiteSpace(metadataPath))
            {
                return string.Empty;
            }

            var parts = metadataPath.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2)
            {
                return string.Empty;
            }

            var parent = parts[^2];
            var spaced = Regex.Replace(parent, "([a-z])([A-Z])", "$1 $2");
            spaced = Regex.Replace(spaced, "([A-Z]+)([A-Z][a-z])", "$1 $2");
            return spaced.Trim();
        }

        private void EnsureNameCache()
        {
            if (this.customNamesCache != null) return;

            var dictionaryPath = Path.Combine(this.DllDirectory, "item_names.json");
            if (File.Exists(dictionaryPath))
            {
                try
                {
                    this.customNamesCache = JsonConvert.DeserializeObject<Dictionary<string, string>>(File.ReadAllText(dictionaryPath))
                        ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    return;
                }
                catch { }
            }

            this.customNamesCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }

        private static bool TrySplitRuneforgeSuffix(string internalName, out string baseInternalName, out string suffix)
        {
            baseInternalName = internalName;
            suffix = string.Empty;

            if (internalName.EndsWith("Runeforged", StringComparison.OrdinalIgnoreCase))
            {
                baseInternalName = internalName[..^"Runeforged".Length];
                suffix = "Runeforged";
                return true;
            }

            if (internalName.EndsWith("Runemastered", StringComparison.OrdinalIgnoreCase))
            {
                baseInternalName = internalName[..^"Runemastered".Length];
                suffix = "Runemastered";
                return true;
            }

            if (internalName.EndsWith("reforged", StringComparison.OrdinalIgnoreCase))
            {
                baseInternalName = internalName[..^"reforged".Length];
                suffix = "Runeforged";
                return true;
            }

            return false;
        }

        private string GetPrettyName(string internalName, out bool isMapped)
        {
            isMapped = false;
            this.EnsureNameCache();
            TrySplitRuneforgeSuffix(internalName, out var baseInternalName, out var suffix);

            if (this.customNamesCache!.TryGetValue(baseInternalName, out var pretty))
            {
                isMapped = true;
                return string.IsNullOrEmpty(suffix) ? pretty : $"{pretty} {suffix}";
            }

            if (PoeNinjaPriceFetcher.TryResolveDisplayName(internalName, out var scoutName))
            {
                isMapped = true;
                return scoutName;
            }

            var clean = System.Text.RegularExpressions.Regex.Replace(internalName, "([A-Z])", " $1").Trim();
            clean = clean.Replace("Four ", string.Empty, StringComparison.Ordinal);
            clean = System.Text.RegularExpressions.Regex.Replace(clean, @"\d+", string.Empty).Trim();
            if (PoeNinjaPriceFetcher.IsGenericLookupName(clean))
                return internalName;

            return clean;
        }

        private string ResolveItemDisplayName(string currentName, string internalNameOnly)
        {
            if (!string.IsNullOrWhiteSpace(currentName) &&
                !currentName.StartsWith("Item ", StringComparison.Ordinal) &&
                !PoeNinjaPriceFetcher.IsGenericLookupName(currentName))
            {
                return currentName;
            }

            if (!string.IsNullOrEmpty(internalNameOnly))
            {
                var mapped = this.GetPrettyName(internalNameOnly, out _);
                if (!string.IsNullOrWhiteSpace(mapped))
                    return mapped;
            }

            return currentName;
        }

        public override void OnDisable()
        {
            this.wasRitualWindowOpen = false;
            this.handleObj = null;
            this.uiParentsObj = null;
            this.cachedPriceLabels.Clear();
            this.alertedItemsThisSession.Clear();
        }

        public override void OnEnable(bool isGameOpened)
        {
            if (File.Exists(this.SettingPathname))
            {
                try
                {
                    var content = File.ReadAllText(this.SettingPathname);
                    this.Settings = JsonConvert.DeserializeObject<RitualHelperSettings>(content) ?? new RitualHelperSettings();
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[RitualHelper] Failed to load settings: {ex.Message}");
                    this.Settings = new RitualHelperSettings();
                }
            }

            this.NormalizePriceSourceSetting();
            LeagueProvider.EnsureLoaded();
            PoeNinjaPriceFetcher.Configure(this.Settings.PriceSource, this.Settings.League ?? string.Empty, this.Settings.RefreshIntervalMin);
            PoeNinjaPriceFetcher.Initialize(this.DllDirectory);
            this.currencyIcons.Initialize(this.DllDirectory);
            this.iconsReloadPending = true;
        }

        public override void SaveSettings()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(this.SettingPathname) ?? string.Empty);
                File.WriteAllText(this.SettingPathname, JsonConvert.SerializeObject(this.Settings, Formatting.Indented));
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[RitualHelper] Failed to save settings: {ex.Message}");
            }
        }

        private void UpdateDebugInventories()
        {
            try
            {
                var serverData = Core.States.InGameStateObject.CurrentAreaInstance.ServerDataObject;
                if (serverData == null || serverData.Address == IntPtr.Zero) return;

                var propInfo = typeof(ServerData).GetProperty("PlayerInventories", BindingFlags.Instance | BindingFlags.NonPublic);
                if (propInfo == null) return;

                var playerInventories = propInfo.GetValue(serverData) as Dictionary<InventoryName, IntPtr>;
                if (playerInventories == null) return;

                var handleProp = typeof(GameProcess).GetProperty("Handle", BindingFlags.Instance | BindingFlags.NonPublic);
                if (handleProp == null) return;
                var handleObj = handleProp.GetValue(Core.Process);
                if (handleObj == null) return;
                var handleType = handleObj.GetType();

                var readInvMethod = handleType.GetMethod("ReadMemory", BindingFlags.Instance | BindingFlags.NonPublic)?.MakeGenericMethod(typeof(InventoryStruct));
                var readVectorMethod = handleType.GetMethod("ReadStdVector", BindingFlags.Instance | BindingFlags.NonPublic)?.MakeGenericMethod(typeof(IntPtr));
                var readInvItemMethod = handleType.GetMethod("ReadMemory", BindingFlags.Instance | BindingFlags.NonPublic)?.MakeGenericMethod(typeof(InventoryItemStruct));
                if (readInvMethod == null || readVectorMethod == null || readInvItemMethod == null) return;

                this.debugInventories.Clear();
                foreach (var invKvp in playerInventories)
                {
                    if (invKvp.Value == IntPtr.Zero) continue;
                    var dbgInvObj = readInvMethod.Invoke(handleObj, new object[] { invKvp.Value });
                    if (dbgInvObj == null) continue;
                    var dbgInv = (InventoryStruct)dbgInvObj;
                    var dbgPtrArrayObj = readVectorMethod.Invoke(handleObj, new object[] { dbgInv.ItemList });
                    if (dbgPtrArrayObj is not IntPtr[] dbgArray || dbgArray.Length == 0) continue;

                    var itemNames = new List<string>();
                    foreach (var dbgInvItemPtr in dbgArray)
                    {
                        if (dbgInvItemPtr == IntPtr.Zero) continue;
                        var dbgInvItemObj = readInvItemMethod.Invoke(handleObj, new object[] { dbgInvItemPtr });
                        if (dbgInvItemObj == null) continue;
                        var dbgInvItem = (InventoryItemStruct)dbgInvItemObj;
                        if (dbgInvItem.Item == IntPtr.Zero) continue;
                        var itemInstance = Activator.CreateInstance(typeof(Item), BindingFlags.Instance | BindingFlags.NonPublic, null, new object[] { dbgInvItem.Item }, null) as Item;
                        if (itemInstance != null && !string.IsNullOrEmpty(itemInstance.Path))
                            itemNames.Add(GetReadableName(itemInstance.Path));
                    }

                    if (itemNames.Count > 0)
                        this.debugInventories[$"{invKvp.Key} ({(int)invKvp.Key})"] = itemNames;
                }
            }
            catch { }
        }

        private void DrawDebugOverlay()
        {
            ImGui.SetNextWindowSize(new Vector2(400, 400), ImGuiCond.FirstUseEver);
            var flags = ImGuiWindowFlags.NoFocusOnAppearing;
            if (ImGui.Begin(this.PluginText.Title("window.debug_inventories", "Ritual Debug Inventories", "RitualHelperDebug"), ref this.Settings.DebugMode, flags))
            {
                ImGui.TextWrapped(
                    this.PluginText.T("debug.inventories_help", "Showing all active ServerData PlayerInventories with >0 items."));

                if (ImGui.Button(this.PluginText.Label("button.dump_inventory", "Dump to inventory_dump.txt", "RitualHelperDumpInventory")))
                {
                    try
                    {
                        var dumpPath = Path.Join(this.DllDirectory, "inventory_dump.txt");
                        var lines = new List<string>();
                        foreach (var kvp in this.debugInventories)
                        {
                            lines.Add($"[{kvp.Key}] - {kvp.Value.Count} items:");
                            foreach (var itemName in kvp.Value)
                                lines.Add($"    - {itemName}");
                            lines.Add(string.Empty);
                        }

                        File.WriteAllLines(dumpPath, lines);
                    }
                    catch { }
                }

                ImGui.Separator();
                foreach (var kvp in this.debugInventories)
                {
                    if (ImGui.TreeNode($"{this.PluginText.F("debug.inventory_node", "{0} ({1} items)", kvp.Key, kvp.Value.Count)}##RitualHelperInventory_{kvp.Key}"))
                    {
                        foreach (var itemName in kvp.Value)
                            ImGui.Text($"  - {itemName}");
                        ImGui.TreePop();
                    }
                }
            }

            ImGui.End();
        }

        private static string GetReadableName(string path)
        {
            if (string.IsNullOrEmpty(path)) return "Unknown";
            var lastSlash = path.LastIndexOf('/');
            var name = lastSlash >= 0 && lastSlash < path.Length - 1 ? path[(lastSlash + 1)..] : path;
            var result = new System.Text.StringBuilder();
            for (var i = 0; i < name.Length; i++)
            {
                if (i > 0 && char.IsUpper(name[i]) && !char.IsUpper(name[i - 1])) result.Append(' ');
                result.Append(name[i]);
            }

            return result.ToString();
        }

        private struct PriceLabelDraw
        {
            public Vector2 Pos;
            public string IconFile;
            public float IconWidth;
            public float IconHeight;
            public string ValueText;
            public uint TextColor;
            public float FontSize;
            public float TextWidth;

            // Optional pricing-diagnostic overlay (set only when DiagnosePricing is on).
            public string? DebugText;
            public Vector2 DebugPos;
            public float DebugFontSize;
        }
    }
}
