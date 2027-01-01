using System;
using System.Diagnostics;
using System.IO;
using System.Windows.Forms;

namespace BUGrockBootstrap
{
    internal static class Program
    {
        [STAThread]
        private static int Main()
        {
            string rootDir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string binDir = Path.Combine(rootDir, "BUGrock_Launcher_Bin");
            string targetExe = Path.Combine(binDir, "BUGrock_Launcher.exe");

            if (!File.Exists(targetExe))
            {
                MessageBox.Show(
                    "Could not find BUGrock_Launcher_Bin\\BUGrock_Launcher.exe.\n\nPlease re-extract the archive cleanly.",
                    "BUGrock Launcher",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
                return 1;
            }

            try
            {
                string rawArgs = ExtractRawArgumentsTail();
                var psi = new ProcessStartInfo
                {
                    FileName = targetExe,
                    Arguments = rawArgs,
                    WorkingDirectory = rootDir,
                    UseShellExecute = true
                };
                Process.Start(psi);
                return 0;
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    "Failed to launch BUGrock Launcher:\n" + ex.Message,
                    "BUGrock Launcher",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
                return 1;
            }
        }

        private static string ExtractRawArgumentsTail()
        {
            string cmd = Environment.CommandLine ?? string.Empty;
            cmd = cmd.TrimStart();
            if (cmd.Length == 0) return string.Empty;

            int idx;
            if (cmd[0] == '"')
            {
                idx = cmd.IndexOf('"', 1);
                if (idx < 0) return string.Empty;
                idx++;
            }
            else
            {
                idx = cmd.IndexOf(' ');
                if (idx < 0) return string.Empty;
            }

            return idx < cmd.Length ? cmd.Substring(idx).Trim() : string.Empty;
        }
    }
}
