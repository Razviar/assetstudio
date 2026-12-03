﻿using System;
using System.Threading;
using System.Windows.Forms;

namespace AssetStudio.GUI
{
    class GUILogger : ILogger
    {
        public bool ShowErrorMessage = true;
        private Action<string> action;

        // Errors come from loading and export threads, often many at once: show one box at a
        // time and put the rest in the status bar instead of opening one modal box per error.
        private int errorBoxOpen;
        private int errorsWhileOpen;

        public bool Silent { get; set; }
        public LoggerEvent Flags { get; set; }

        public GUILogger(Action<string> action)
        {
            this.action = action;
        }

        public void Log(LoggerEvent loggerEvent, string message)
        {
            if (!Flags.HasFlag(loggerEvent) || Silent)
                return;

            switch (loggerEvent)
            {
                case LoggerEvent.Error:
                    if (ShowErrorMessage)
                    {
                        ShowError(message);
                    }
                    break;
                default:
                    action(message);
                    break;
            }
        }

        private void ShowError(string message)
        {
            if (Interlocked.Exchange(ref errorBoxOpen, 1) != 0)
            {
                Interlocked.Increment(ref errorsWhileOpen);
                action("Error: " + FirstLine(message));
                return;
            }

            try
            {
                MessageBox.Show(message, "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                var more = Interlocked.Exchange(ref errorsWhileOpen, 0);
                Interlocked.Exchange(ref errorBoxOpen, 0);
                if (more > 0)
                {
                    action($"{more} more error(s) while the message was open. Turn on Debug > Enable file logging or Enable Console to see them all.");
                }
            }
        }

        private static string FirstLine(string message)
        {
            var end = message.IndexOfAny(new[] { '\r', '\n' });
            return end < 0 ? message : message[..end];
        }
    }
}
