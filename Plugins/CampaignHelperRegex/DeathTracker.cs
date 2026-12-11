// <copyright file="DeathTracker.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace CampaignHelperRegex
{
    using System;
    using System.Text.RegularExpressions;

    /// <summary>
    ///     Death counting from the client log.
    ///     <para>
    ///     The log writes "&lt;character&gt; has been slain." on every death, so normal counting needs
    ///     nothing else. A character that the plugin has never seen has no baseline, which is when the
    ///     game's own "/deaths" chat command is used: the reply contains the total, and it is adopted as
    ///     the starting value.
    ///     </para>
    /// </summary>
    public static class DeathTracker
    {
        private static readonly Regex SlainRegex = new(
            "\\] : (?<name>.+?) has been slain",
            RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

        private static readonly Regex[] ReplyRegexes =
        {
            new("died (?<n>\\d+) time", RegexOptions.Compiled | RegexOptions.IgnoreCase),
            new("deaths?[:\\s]+(?<n>\\d+)", RegexOptions.Compiled | RegexOptions.IgnoreCase),
            new("(?<n>\\d+) deaths?", RegexOptions.Compiled | RegexOptions.IgnoreCase),
        };

        /// <summary>Parses a "has been slain" line.</summary>
        public static bool TryParseSlain(string line, out string character)
        {
            character = string.Empty;
            if (string.IsNullOrEmpty(line) || !line.Contains("has been slain", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            var match = SlainRegex.Match(line);
            if (!match.Success)
            {
                return false;
            }

            character = match.Groups["name"].Value.Trim();
            return character.Length > 0;
        }

        /// <summary>Parses the total from a "/deaths" chat reply.</summary>
        public static bool TryParseDeathsReply(string line, out int deaths)
        {
            deaths = 0;
            if (string.IsNullOrEmpty(line))
            {
                return false;
            }

            foreach (var regex in ReplyRegexes)
            {
                var match = regex.Match(line);
                if (!match.Success)
                {
                    continue;
                }

                if (int.TryParse(match.Groups["n"].Value, out deaths) && deaths >= 0)
                {
                    return true;
                }
            }

            return false;
        }
    }
}
