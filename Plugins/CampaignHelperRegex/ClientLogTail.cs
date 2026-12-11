// <copyright file="ClientLogTail.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace CampaignHelperRegex
{
    using System;
    using System.Collections.Concurrent;
    using System.IO;
    using System.Threading;

    /// <summary>
    ///     Tails the Path of Exile 2 client log and hands new lines to the plugin.
    ///     Same approach as Poe2AutoSplit: open the file read-only with FileShare.ReadWrite, seek to the
    ///     end and keep reading. The log carries area changes, boss voice lines and the
    ///     "&lt;character&gt; has received ..." reward lines.
    /// </summary>
    public sealed class ClientLogTail : IDisposable
    {
        private readonly ConcurrentQueue<string> lines = new();
        private readonly string path;
        private Thread? thread;
        private volatile bool running;

        /// <summary>Initializes a new instance of the <see cref="ClientLogTail"/> class.</summary>
        /// <param name="path">Full path to Client.txt.</param>
        public ClientLogTail(string path) => this.path = path;

        /// <summary>Gets a value indicating whether the reader is running.</summary>
        public bool Running => this.running;

        /// <summary>Gets the log path.</summary>
        public string Path => this.path;

        /// <summary>Starts reading from the current end of the file.</summary>
        public void Start()
        {
            if (this.running || string.IsNullOrEmpty(this.path) || !File.Exists(this.path))
            {
                return;
            }

            this.running = true;
            this.thread = new Thread(this.Run) { IsBackground = true, Name = "CampaignHelperRegexLogTail" };
            this.thread.Start();
        }

        /// <summary>Takes the next pending line, if any.</summary>
        public bool TryDequeue(out string line) => this.lines.TryDequeue(out line!);

        /// <inheritdoc/>
        public void Dispose()
        {
            this.running = false;
            this.thread?.Join(500);
            this.thread = null;
        }

        private void Run()
        {
            try
            {
                using var stream = new FileStream(this.path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                stream.Seek(0, SeekOrigin.End);
                using var reader = new StreamReader(stream);

                while (this.running)
                {
                    var line = reader.ReadLine();
                    if (line == null)
                    {
                        Thread.Sleep(150);
                        continue;
                    }

                    // Keep memory bounded if nothing is consuming the queue.
                    if (this.lines.Count > 5000)
                    {
                        this.lines.TryDequeue(out _);
                    }

                    this.lines.Enqueue(line);
                }
            }
            catch
            {
                this.running = false;
            }
        }
    }
}
