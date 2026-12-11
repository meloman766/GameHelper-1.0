// <copyright file="DiagnosticLog.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace CampaignHelperRegex
{
    using System;
    using System.Globalization;
    using System.IO;
    using System.Text;

    /// <summary>
    ///     Small rotating file log so a first test run can be diagnosed offline.
    ///     Writes synchronously (very low volume), never throws into the caller.
    /// </summary>
    public sealed class DiagnosticLog
    {
        private const long MaxBytes = 2L * 1024 * 1024;
        private const int MaxFiles = 5;

        private readonly object gate = new();
        private readonly string directory;

        /// <summary>Initializes a new instance of the <see cref="DiagnosticLog"/> class.</summary>
        public DiagnosticLog(string pluginDirectory)
        {
            this.directory = Path.Join(pluginDirectory, "config", "logs");
        }

        /// <summary>Gets or sets a value indicating whether lines are written.</summary>
        public bool Enabled { get; set; } = true;

        /// <summary>Gets the folder the log files live in.</summary>
        public string Directory => this.directory;

        /// <summary>Gets the path of the active log file.</summary>
        public string CurrentFile => Path.Join(this.directory, "campaignhelperregex.log");

        /// <summary>Writes an informational line.</summary>
        public void Info(string message) => this.Write("INFO", message, null);

        /// <summary>Writes a warning line.</summary>
        public void Warn(string message) => this.Write("WARN", message, null);

        /// <summary>Writes an error line including the exception.</summary>
        public void Error(string message, Exception? exception = null) => this.Write("ERR ", message, exception);

        /// <summary>Rotates the active file when it grows too large.</summary>
        public void RotateIfNeeded()
        {
            try
            {
                var current = this.CurrentFile;
                if (!File.Exists(current) || new FileInfo(current).Length < MaxBytes)
                {
                    return;
                }

                for (var i = MaxFiles - 1; i >= 1; i--)
                {
                    var from = Path.Join(this.directory, $"campaignhelperregex.{i}.log");
                    var to = Path.Join(this.directory, $"campaignhelperregex.{i + 1}.log");
                    if (i == MaxFiles - 1 && File.Exists(to))
                    {
                        File.Delete(to);
                    }

                    if (File.Exists(from))
                    {
                        File.Move(from, to, true);
                    }
                }

                File.Move(current, Path.Join(this.directory, "campaignhelperregex.1.log"), true);
            }
            catch
            {
                // logging must never break the plugin
            }
        }

        private void Write(string level, string message, Exception? exception)
        {
            if (!this.Enabled)
            {
                return;
            }

            try
            {
                lock (this.gate)
                {
                    System.IO.Directory.CreateDirectory(this.directory);
                    this.RotateIfNeeded();

                    var builder = new StringBuilder(160);
                    builder.Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture))
                        .Append(" [").Append(level).Append("] ")
                        .Append(message)
                        .AppendLine();

                    if (exception != null)
                    {
                        builder.AppendLine(exception.ToString());
                    }

                    File.AppendAllText(this.CurrentFile, builder.ToString(), Encoding.UTF8);
                }
            }
            catch
            {
                // ignored on purpose
            }
        }
    }
}
