// <copyright file="VendorSettings.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace CampaignHelperRegex
{
    /// <summary>
    ///     All knobs of the vendor regex, mirroring poe2.re's vendor page.
    ///     Public fields on purpose: ImGui needs ref-access from the settings window, and Newtonsoft
    ///     serializes fields just as well as properties.
    /// </summary>
    public sealed class VendorSettings
    {
        // ---- rarities and properties ----
        public bool Rare;
        public bool Magic;
        public bool Normal;
        public bool Quality;
        public bool Sockets;

        // ---- item classes ----
        public bool ClassSceptres = true;
        public bool ClassFoci;
        public bool ClassHelmets = true;
        public bool ClassBodyArmours;
        public bool ClassGloves;
        public bool ClassBoots = true;
        public bool ClassShields;
        public bool ClassBucklers;
        public bool ClassAmulets = true;
        public bool ClassRings;
        public bool ClassBelts;
        public bool ClassQuivers;
        public bool ClassWands;
        public bool ClassDaggers;
        public bool ClassOneHandMaces;
        public bool ClassTwoHandMaces;
        public bool ClassBows;
        public bool ClassStaves;
        public bool ClassQuarterstaves;
        public bool ClassSpears;
        public bool ClassCrossbows;
        public bool ClassTalismans;

        // ---- resistances ----
        public bool ResFire;
        public bool ResCold;
        public bool ResLightning;
        public bool ResChaos;

        // ---- movement speed tiers ----
        public bool Move30;
        public bool Move25;
        public bool Move20;
        public bool Move15;
        public bool Move10;

        // ---- explicit mods ----
        public bool PhysicalDamage;
        public bool SpellDamage;
        public bool ElementalDamage;
        public bool ColdDamage;
        public bool FireDamage;
        public bool LightningDamage;
        public bool ChaosDamage;
        public bool SkillLevel;
        public bool SkillLevelMinion;
        public bool SkillLevelMelee;
        public bool SkillLevelSpell;
        public bool SkillLevelFire;
        public bool SkillLevelCold;
        public bool SkillLevelLightning;
        public bool SkillLevelPhysical;
        public bool SkillLevelChaos;
        public bool SkillLevelProjectile;
        /// <summary>Match the bare "spiri" token (poe2.re behaviour): any Spirit, 5 chars.</summary>
        public bool SpiritAny;

        /// <summary>Minimum Spirit property value to match (0 = off). Takes precedence over SpiritAny.</summary>
        public int SpiritMin = 0;
        public bool Rarity;
        public bool AttackSpeed;
        public bool CastSpeed;
        public bool MaxLife;
        public bool MaxMana;
        public bool Strength;
        public bool Dexterity;
        public bool Intelligence;

        // ---- levels and composition ----
        public int ItemLevelMin;
        public int ItemLevelMax;
        public int CharacterLevelMin;
        public int CharacterLevelMax;
        /// <summary>Max characters the search box accepts. PoE2 0.5.0+ allows 250, older clients 50.</summary>
        public int MaxLength = 250;

        public bool OrMode = true;
        public bool Round10;
        public string CustomText = string.Empty;
    }
}
