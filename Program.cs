using System;
using System.IO;
using System.Windows.Forms;

[assembly: System.Reflection.AssemblyTitle("StrokeLink")]
[assembly: System.Reflection.AssemblyProduct("StrokeLink")]
[assembly: System.Reflection.AssemblyDescription("StrokeLink 三端行程控制上位机")]
[assembly: System.Reflection.AssemblyVersion("1.0.8.0")]
[assembly: System.Reflection.AssemblyFileVersion("1.0.8.0")]
[assembly: System.Reflection.AssemblyInformationalVersion("1.0.8")]

namespace StrokeController
{
    internal static class AppInfo
    {
        internal const string Version = "1.0.8";
    }

    internal static class Program
    {
        [STAThread]
        private static void Main(string[] args)
        {
            try { MainForm.SetProcessDPIAware(); } catch { }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            bool demo = Array.IndexOf(args, "--demo") >= 0;
            bool light = Array.IndexOf(args, "--light") >= 0;
            int snap = Array.IndexOf(args, "--snapshot");
            if (snap >= 0 && args.Length > snap + 1)
            {
                int width = 1136, height = 696;
                if (args.Length > snap + 3)
                {
                    Int32.TryParse(args[snap + 2], out width);
                    Int32.TryParse(args[snap + 3], out height);
                }
                int drawer = Array.IndexOf(args, "--monitor") >= 0 ? 2 : Array.IndexOf(args, "--settings") >= 0 ? 1 : 0;
                using (MainForm form = new MainForm(demo, true))
                {
                    form.SnapshotMaximized = Array.IndexOf(args, "--maximized") >= 0;
                    if (Array.IndexOf(args, "--motion") >= 0) form.SetSettingsGroup(1);
                    if (Array.IndexOf(args, "--current") >= 0) form.SetSettingsGroup(2);
                    if (Array.IndexOf(args, "--fault-demo") >= 0) form.ApplyFaultPreviewState();
                    if (Array.IndexOf(args, "--dirty-demo") >= 0) form.ApplySettingsDirtyPreviewState();
                    form.SavePreview(Path.GetFullPath(args[snap + 1]), Math.Max(600, width), Math.Max(420, height), drawer, light);
                }
                return;
            }
            using (MainForm form = new MainForm(demo, false))
            {
                if (light) form.SetTheme(true);
                Application.Run(form);
            }
        }
    }
}