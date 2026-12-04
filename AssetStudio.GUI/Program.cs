using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AssetStudio.GUI
{
    static class Program
    {
        /// <summary>
        ///  The main entry point for the application.
        /// </summary>
        [STAThread]
        static void Main(string[] args)
        {
            Application.SetHighDpiMode(HighDpiMode.SystemAware);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            // Settings are stored per app version: after an update, carry over the
            // options from the last version that was run instead of starting from defaults
            if (Properties.Settings.Default.upgradeRequired)
            {
                Properties.Settings.Default.Upgrade();
                Properties.Settings.Default.upgradeRequired = false;
                Properties.Settings.Default.Save();
            }
            // A type added to the default type options after the user's were saved (Texture2DArray) joins them,
            // set as the defaults set it; turned off in Export options, it stays off
            Properties.Settings.Default.types = TypeFlags.AddMissingTypes(Properties.Settings.Default.types, Properties.Settings.Default.Properties["types"]?.DefaultValue as string);

            Theming.Theme.Initialize(Enum.TryParse<Theming.ThemeMode>(Properties.Settings.Default.theme, out var theme) ? theme : Theming.ThemeMode.System);

            Application.Run(new MainForm(args));
        }
    }
}