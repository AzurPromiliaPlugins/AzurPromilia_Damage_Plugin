using System;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

[assembly: AssemblyTitle("Azur Promilia Damage Counter")]
[assembly: AssemblyProduct("Azur Promilia Damage Counter")]

namespace AzurPacketPlugin
{
    public static class Entry
    {
        [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int SetCurrentProcessExplicitAppUserModelID(string appId);

        public static string Describe()
        {
            return PluginManifest.Describe(Assembly.GetExecutingAssembly(), "dps_plugin", false);
        }

        public static void Run(bool live)
        {
            // The plugin host starts a separate process for each plugin, using the same executable.
            SetCurrentProcessExplicitAppUserModelID("AzurPromilia.DamageCounter");
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("plugin.ico"))
            using (var icon = new Icon(stream))
            using (var overlay = new DamageOverlay { Icon = icon })
            {
                overlay.Begin(!live);
                overlay.Shown += delegate
                {
                    var reader = new Thread(() => ReadSummaries(overlay, live)) { IsBackground = true };
                    reader.Start();
                };
                Application.Run(overlay);
            }
        }

        private static void ReadSummaries(DamageOverlay overlay, bool live)
        {
            try
            {
                var hasSummary = false;
                for (var line = Console.ReadLine(); line != null; line = Console.ReadLine())
                {
                    DamageSummary summary;
                    bool equipmentInventoryReceived;
                    if (DamageSummary.TryRead(line, out summary, out equipmentInventoryReceived))
                    {
                        hasSummary = true;
                        overlay.Invoke((MethodInvoker)(() => overlay.AddEncounterUpdate(summary)));
                    }
                    else if (equipmentInventoryReceived)
                        overlay.Invoke((MethodInvoker)overlay.EquipmentInventoryReceived);
                }
                if (hasSummary)
                    overlay.Invoke((MethodInvoker)(() => overlay.End(0, false)));
                else if (!live)
                    overlay.Invoke((MethodInvoker)(() => overlay.ShowHistory(true)));
                else
                    overlay.Invoke((MethodInvoker)overlay.Close);
            }
            catch (IOException) { }
            catch (InvalidOperationException) { }
        }
    }
}
