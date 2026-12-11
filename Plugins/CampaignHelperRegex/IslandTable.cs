// <copyright file="IslandTable.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace CampaignHelperRegex
{
    using System;
    using System.Collections.Generic;

    /// <summary>One Act 4 island / location that the player sails to.</summary>
    public sealed class IslandEntry
    {
        /// <summary>Gets or sets the stable id used for the saved progress.</summary>
        public string Id { get; set; } = string.Empty;

        /// <summary>Gets or sets the label shown in the window.</summary>
        public string Name { get; set; } = string.Empty;

        /// <summary>Gets or sets the area ids that count as a visit.</summary>
        public string[] Areas { get; set; } = Array.Empty<string>();
    }

    /// <summary>
    ///     Act 4 sailing list, in the order the player usually goes through it.
    ///     Area ids come from GameHelper's WorldAreaNames.tsv.
    /// </summary>
    public static class IslandTable
    {
        /// <summary>Gets the islands in order.</summary>
        public static IReadOnlyList<IslandEntry> All { get; } = new List<IslandEntry>
        {
            new() { Id = "i_kedge", Name = "Kedge Bay", Areas = new[] { "G4_2_1" } },
            new() { Id = "i_whakapanu", Name = "Whakapanu Island", Areas = new[] { "G4_3_1" } },
            new() { Id = "i_prison", Name = "Abandoned Prison", Areas = new[] { "G4_5_1" } },
            new() { Id = "i_shrike", Name = "Shrike Island", Areas = new[] { "G4_7" } },
            new() { Id = "i_hinekora", Name = "Eye of Hinekora", Areas = new[] { "G4_4_1" } },
            new() { Id = "i_kin", Name = "Isle of Kin", Areas = new[] { "G4_1_1" } },
            new() { Id = "i_arastas", Name = "Arastas", Areas = new[] { "G4_8a", "G4_8b" } },
            new() { Id = "i_ngakanu", Name = "Ngakanu", Areas = new[] { "G4_11_1a", "G4_11_1b" } },
        };

        /// <summary>Finds the island that the given area id belongs to.</summary>
        public static IslandEntry? Match(string areaId)
        {
            if (string.IsNullOrEmpty(areaId))
            {
                return null;
            }

            foreach (var island in All)
            {
                foreach (var area in island.Areas)
                {
                    if (string.Equals(area, areaId, StringComparison.OrdinalIgnoreCase))
                    {
                        return island;
                    }
                }
            }

            return null;
        }
    }
}
