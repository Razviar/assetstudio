using System;
using System.Collections.Generic;
using System.Linq;
using AssetStudio;
using Xunit;

namespace AssetStudio.Tests
{
    // Logger is static: tests that read what was logged run on their own
    [CollectionDefinition(nameof(LogCapture), DisableParallelization = true)]
    public class LogCaptureCollection
    {
    }

    // Collects every log message while it is alive, then puts the previous logger back
    public sealed class LogCapture : ILogger, IDisposable
    {
        private readonly ILogger previous;
        private readonly LoggerEvent previousFlags;
        private readonly bool previousSilent;
        private readonly List<(LoggerEvent level, string message)> messages = new();

        public LogCapture()
        {
            previous = Logger.Default;
            previousFlags = Logger.Flags;
            previousSilent = Logger.Silent;
            Logger.Default = this;
            Logger.Flags = LoggerEvent.All;
            Logger.Silent = false;
        }

        public void Log(LoggerEvent loggerEvent, string message)
        {
            lock (messages)
            {
                messages.Add((loggerEvent, message));
            }
        }

        public string[] Of(LoggerEvent level)
        {
            lock (messages)
            {
                return messages.Where(x => x.level == level).Select(x => x.message).ToArray();
            }
        }

        public void Dispose()
        {
            Logger.Default = previous;
            Logger.Flags = previousFlags;
            Logger.Silent = previousSilent;
        }
    }
}
