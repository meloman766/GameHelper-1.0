// <copyright file="CampaignHelperRegexSettings.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace CampaignHelperRegex
{
    using System.Collections.Generic;
    using System.Numerics;
    using GameHelper.Plugin;

    /// <summary>Plugin settings: the visible button plus the whole vendor regex configuration.</summary>
    public sealed class CampaignHelperRegexSettings : IPSettings
    {
        /// <summary>Gets or sets a value indicating whether the button is drawn in game.</summary>
        public bool ShowButton = true;

        /// <summary>Gets or sets a value indicating whether Ctrl+F and typing are sent automatically.</summary>
        public bool AutoPaste = true;

        /// <summary>Gets or sets the button label scale.</summary>
        public float ButtonScale = 1f;

        /// <summary>Gets or sets the button background opacity.</summary>
        public float ButtonAlpha = 0.88f;

        /// <summary>Gets or sets the button position on screen.</summary>
        public Vector2 ButtonPosition = new(700f, 800f);

        /// <summary>Gets or sets a value indicating whether the button was placed once already.</summary>
        public bool PositionsInitialized = false;

        /// <summary>Gets or sets the placement schema version, so new defaults can reposition old installs.</summary>
        public int PlacementVersion = 0;

        /// <summary>Gets or sets a value indicating whether the act bonus checklist is drawn.</summary>
        public bool ShowBonuses = true;

        /// <summary>Gets or sets a value indicating whether bonuses are ticked from the client log.</summary>
        public bool AutoTrack = true;

        /// <summary>Gets or sets an explicit path to Client.txt (empty = next to the game exe).</summary>
        public string LogPathOverride = string.Empty;

        /// <summary>Gets or sets a value indicating whether the bonus text is shown in the row.</summary>
        public bool ShowBonusText = true;

        /// <summary>Gets or sets a value indicating whether the zone is shown in the row.</summary>
        public bool ShowZone;

        /// <summary>Gets or sets a value indicating whether the boss/task is shown in the row.</summary>
        public bool ShowBoss;

        /// <summary>Gets or sets the font scale of the checklist window.</summary>
        public float BonusFontScale = 0.85f;

        /// <summary>Gets or sets the bonus window position.</summary>
        public Vector2 BonusPosition = new(700f, 300f);

        /// <summary>Gets or sets a value indicating whether the bonus window was placed already.</summary>
        public bool BonusPlaced = false;

        /// <summary>Gets or sets a value indicating whether the window is pinned (only pin and regex stay usable).</summary>
        public bool Pinned;

        /// <summary>Gets or sets a value indicating whether the main window is collapsed to its header.</summary>
        public bool MainCollapsed;

        /// <summary>Gets or sets a value indicating whether the islands panel is collapsed.</summary>
        public bool IslandsCollapsed;

        /// <summary>Gets the ids of visited Act 4 islands.</summary>
        public List<string> DoneIslands = new();

        /// <summary>Gets the death counter per character name.</summary>
        public Dictionary<string, int> Deaths = new();

        /// <summary>Gets the collected bonus ids per character.</summary>
        public Dictionary<string, List<string>> BonusByCharacter = new();

        /// <summary>Gets or sets a forced character name (empty = detect from the log).</summary>
        public string CharacterOverride = string.Empty;

        /// <summary>Gets the visited Act 4 island ids per character.</summary>
        public Dictionary<string, List<string>> IslandsByCharacter = new();

        /// <summary>Gets or sets the ids of collected bonuses.</summary>
        public List<string> DoneBonuses = new();

        /// <summary>Gets or sets the vendor regex configuration.</summary>
        public VendorSettings? Vendor = new();
    }
}
