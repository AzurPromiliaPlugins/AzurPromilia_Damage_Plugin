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
            // The desktop reads its artwork and build catalogs directly from the DLL.
            // Only send resources used by the Python model through the host descriptor.
            return PluginManifest.Describe(Assembly.GetExecutingAssembly(), "dps_plugin", false, new[]
            {
                "dps_plugin.py", "combat_builds.py", "combat_history.py", "damage_encounters.py",
                "damage_packets.py", "local_text.py", "damage-names.json", "damage-names.ja.json",
                "publisher-names.tsv", "interface.tsv",
            });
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
