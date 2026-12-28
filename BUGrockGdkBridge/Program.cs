using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace BUGrockGdkBridge
{
    internal static class Program
    {
        private static readonly Guid ClsidGameProtocolService = new Guid("DEA688F3-0625-45AB-AF1A-EFCF9BB440F6");
        private static readonly Guid IidGameProtocolV1 = new Guid("F58E3884-1F75-4C66-9127-A66161818693");
        private static readonly Guid IidGameProtocolV2 = new Guid("80BB78AD-711A-4BD6-A9FC-3C912AF1CB46");

        private const uint CLSCTX_LOCAL_SERVER = 0x4;
        private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

        [ComImport]
        [Guid("F58E3884-1F75-4C66-9127-A66161818693")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IBugrockGameProtocolV1
        {
            [PreserveSig]
            int NotifyGameProtocolActivation(uint titleId, IntPtr hstringUri, out int wasRegistered);

            [PreserveSig]
            int HandleStateShare(uint titleId, IntPtr arg1, IntPtr arg2, out int result);
        }

        [ComImport]
        [Guid("80BB78AD-711A-4BD6-A9FC-3C912AF1CB46")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IBugrockGameProtocolV2
        {
            [PreserveSig]
            int NotifyGameProtocolActivation(uint titleId, IntPtr hstringUri, out int wasRegistered);

            [PreserveSig]
            int HandleStateShare(uint titleId, IntPtr arg1, IntPtr arg2, out int result);

            [PreserveSig]
            int NotifyGameFileActivation(uint titleId, IntPtr hstringFilePath, out int wasRegistered);
        }

        [DllImport("ole32.dll", ExactSpelling = true)]
        private static extern int CoCreateInstance(
            ref Guid rclsid,
            IntPtr pUnkOuter,
            uint dwClsContext,
            ref Guid riid,
            [MarshalAs(UnmanagedType.IUnknown)] out object ppv);

        [DllImport("combase.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        private static extern int WindowsCreateString(string sourceString, uint length, out IntPtr hstring);

        [DllImport("combase.dll", ExactSpelling = true)]
        private static extern int WindowsDeleteString(IntPtr hstring);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, int dwProcessId);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool QueryFullProcessImageNameW(IntPtr hProcess, uint dwFlags, StringBuilder lpExeName, ref int lpdwSize);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);

        [STAThread]
        private static int Main(string[] args)
        {
            string instanceDir = AppDomain.CurrentDomain.BaseDirectory;
            if (!string.IsNullOrEmpty(instanceDir))
            {
                instanceDir = instanceDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            }
            if (string.IsNullOrEmpty(instanceDir))
            {
                string selfExe = Assembly.GetExecutingAssembly().Location;
                instanceDir = Path.GetDirectoryName(selfExe);
            }
            if (string.IsNullOrEmpty(instanceDir))
            {
                MessageBox.Show("Could not resolve BUGrockGdkBridge folder.", "BUGrock GDK Bridge", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return 1;
            }

            string gameExe = Path.Combine(instanceDir, "Minecraft.Windows.exe");
            string rawTail = ExtractRawArgumentsTail();

            if (IsInstanceProcessActive(gameExe))
            {
                if (!string.IsNullOrWhiteSpace(rawTail))
                {
                    uint titleId = ReadTitleIdHex(instanceDir);
                    if (titleId == 0) return 1;
                    return ForwardToRunningGame(rawTail.Trim(), titleId);
                }

                DialogResult confirm = MessageBox.Show(
                    "This Minecraft instance is already running. Launch an additional window?",
                    "BUGrock Launcher",
                    MessageBoxButtons.OKCancel,
                    MessageBoxIcon.Exclamation,
                    MessageBoxDefaultButton.Button2);
                if (confirm != DialogResult.OK)
                {
                    return 0;
                }
            }

            if (!File.Exists(gameExe))
            {
                MessageBox.Show("Minecraft.Windows.exe was not found in:\n" + instanceDir, "BUGrock GDK Bridge", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return 1;
            }

            try
            {
                ProcessStartInfo psi = new ProcessStartInfo
                {
                    FileName = gameExe,
                    Arguments = rawTail,
                    WorkingDirectory = instanceDir,
                    UseShellExecute = false
                };
                Process started = Process.Start(psi);
                if (started != null)
                {
                    started.WaitForExit();
                }
                return 0;
            }
            catch (Exception ex)
            {
                MessageBox.Show("Failed to start Minecraft.Windows.exe:\n" + ex.Message, "BUGrock GDK Bridge", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return 1;
            }
        }

        private static string ExtractRawArgumentsTail()
        {
            string cmd = Environment.CommandLine ?? string.Empty;
            cmd = cmd.TrimStart();
            if (cmd.Length == 0) return string.Empty;

            int idx = 0;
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

        private static bool IsInstanceProcessActive(string expectedExePath)
        {
            Process[] procs = Process.GetProcessesByName("Minecraft.Windows");
            foreach (Process p in procs)
            {
                IntPtr handle = IntPtr.Zero;
                try
                {
                    handle = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, p.Id);
                    if (handle == IntPtr.Zero) continue;

                    StringBuilder sb = new StringBuilder(1024);
                    int len = sb.Capacity;
                    if (QueryFullProcessImageNameW(handle, 0, sb, ref len) && len > 0)
                    {
                        string runningPath = sb.ToString(0, len);
                        if (string.Equals(runningPath, expectedExePath, StringComparison.OrdinalIgnoreCase))
                        {
                            return true;
                        }
                    }
                }
                catch
                {
                }
                finally
                {
                    if (handle != IntPtr.Zero) CloseHandle(handle);
                    p.Dispose();
                }
            }
            return false;
        }

        private static uint ReadTitleIdHex(string instanceDir)
        {
            string cfgPath = Path.Combine(instanceDir, "MicrosoftGame.Config");
            if (!File.Exists(cfgPath))
            {
                MessageBox.Show("MicrosoftGame.Config not found in:\n" + instanceDir, "BUGrock GDK Bridge", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return 0;
            }

            try
            {
                string xml = File.ReadAllText(cfgPath);
                const string openTag = "<TitleId>";
                const string closeTag = "</TitleId>";
                int start = xml.IndexOf(openTag, StringComparison.OrdinalIgnoreCase);
                if (start < 0) return 0;
                start += openTag.Length;
                int end = xml.IndexOf(closeTag, start, StringComparison.OrdinalIgnoreCase);
                if (end <= start) return 0;

                string hex = xml.Substring(start, end - start).Trim();
                uint parsed;
                if (uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out parsed))
                {
                    return parsed;
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show("Failed reading TitleId from MicrosoftGame.Config:\n" + ex.Message, "BUGrock GDK Bridge", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }

            return 0;
        }

        private static int ForwardToRunningGame(string rawPayload, uint titleId)
        {
            string payload = rawPayload.Trim('"');
            bool isUri = payload.IndexOf("://", StringComparison.Ordinal) >= 0;
            if (!isUri && (payload.StartsWith(@"\\?\", StringComparison.Ordinal) || payload.StartsWith(@"\??\", StringComparison.Ordinal)))
            {
                payload = payload.Substring(4);
            }

            Guid clsid = ClsidGameProtocolService;
            Guid iidV1 = IidGameProtocolV1;
            object rawObj;
            int hr = CoCreateInstance(ref clsid, IntPtr.Zero, CLSCTX_LOCAL_SERVER, ref iidV1, out rawObj);
            if (hr < 0 || rawObj == null)
            {
                MessageBox.Show(string.Format("Failed connecting to GamingServices protocol service (0x{0:X8}).", hr), "BUGrock GDK Bridge", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return hr;
            }

            IntPtr hstr = IntPtr.Zero;
            try
            {
                hr = WindowsCreateString(payload, (uint)payload.Length, out hstr);
                if (hr < 0) return hr;

                int wasRegistered;
                if (isUri)
                {
                    IBugrockGameProtocolV1 v1 = (IBugrockGameProtocolV1)rawObj;
                    hr = v1.NotifyGameProtocolActivation(titleId, hstr, out wasRegistered);
                }
                else
                {
                    IBugrockGameProtocolV2 v2 = rawObj as IBugrockGameProtocolV2;
                    if (v2 == null)
                    {
                        MessageBox.Show(
                            "Your installed GamingServices version does not support importing files while Minecraft is open. Close Minecraft and import the file again.",
                            "BUGrock GDK Bridge",
                            MessageBoxButtons.OK,
                            MessageBoxIcon.Warning);
                        return -1;
                    }
                    hr = v2.NotifyGameFileActivation(titleId, hstr, out wasRegistered);
                }

                if (hr < 0)
                {
                    MessageBox.Show(string.Format("Failed forwarding activation to Minecraft (0x{0:X8}).", hr), "BUGrock GDK Bridge", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
                return hr;
            }
            finally
            {
                if (hstr != IntPtr.Zero) WindowsDeleteString(hstr);
                if (Marshal.IsComObject(rawObj)) Marshal.ReleaseComObject(rawObj);
            }
        }
    }
}
