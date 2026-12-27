using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace BUGrockStageCopy
{
    internal static class Program
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CopyFileW(string lpExistingFileName, string lpNewFileName, bool bFailIfExists);

        [STAThread]
        private static int Main(string[] args)
        {
            if (args == null || args.Length < 4)
            {
                MessageBox.Show(
                    "Usage: BUGrockStageCopy <sourceExe> <destinationExe> <logFile> <signalFile>",
                    "BUGrock Stage Copy",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
                return 1;
            }

            string sourceFile = args[0];
            string destinationFile = args[1];
            string logFile = args[2];
            string signalFile = args[3];
            string partialFile = destinationFile + ".part";

            try
            {
                string parent = Path.GetDirectoryName(destinationFile);
                if (!string.IsNullOrEmpty(parent) && !Directory.Exists(parent))
                {
                    Directory.CreateDirectory(parent);
                }

                if (File.Exists(partialFile)) File.Delete(partialFile);

                string methodUsed = "CopyFileW";
                if (!CopyFileW(sourceFile, partialFile, false))
                {
                    int win32Err = Marshal.GetLastWin32Error();
                    AppendLog(logFile, "CopyFileW failed with Win32 error " + win32Err + "; trying FileStream read/write.");
                    CopyViaFileStream(sourceFile, partialFile);
                    methodUsed = "FileStream";
                }
                else if (!HasMzHeader(partialFile))
                {
                    string copyHex = ReadFirstBytesHex(partialFile, 8);
                    AppendLog(logFile, "CopyFileW produced non-MZ header [" + copyHex + "]; trying FileStream read/write.");
                    try { File.Delete(partialFile); } catch { }
                    CopyViaFileStream(sourceFile, partialFile);
                    methodUsed = "FileStream";
                }

                if (File.Exists(destinationFile)) File.Delete(destinationFile);
                File.Move(partialFile, destinationFile);

                long size = new FileInfo(destinationFile).Length;
                string hex = ReadFirstBytesHex(destinationFile, 8);
                AppendLog(logFile, string.Format("BUGrockStageCopy completed via {0} (size={1} bytes, header=[{2}]).", methodUsed, size, hex));
                WriteSignal(signalFile);
                return 0;
            }
            catch (Exception ex)
            {
                try { if (File.Exists(partialFile)) File.Delete(partialFile); } catch { }
                AppendLog(logFile, "BUGrockStageCopy failed: " + ex.Message);
                WriteSignal(signalFile);
                return 1;
            }
        }

        private static void CopyViaFileStream(string sourceFile, string destFile)
        {
            byte[] buffer = new byte[1024 * 1024];
            using (FileStream input = new FileStream(sourceFile, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (FileStream output = new FileStream(destFile, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                int read;
                while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                {
                    output.Write(buffer, 0, read);
                }
            }
        }

        private static bool HasMzHeader(string filePath)
        {
            try
            {
                using (FileStream fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    if (fs.Length < 2) return false;
                    return fs.ReadByte() == 0x4D && fs.ReadByte() == 0x5A;
                }
            }
            catch
            {
                return false;
            }
        }

        private static string ReadFirstBytesHex(string filePath, int count)
        {
            try
            {
                using (FileStream fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    byte[] buf = new byte[count];
                    int read = fs.Read(buf, 0, count);
                    if (read <= 0) return "empty";
                    return BitConverter.ToString(buf, 0, read).Replace("-", " ");
                }
            }
            catch (Exception ex)
            {
                return "err:" + ex.Message;
            }
        }

        private static void AppendLog(string path, string message)
        {
            try
            {
                File.AppendAllText(path, message + Environment.NewLine);
            }
            catch
            {
            }
        }

        private static void WriteSignal(string path)
        {
            try
            {
                File.WriteAllText(path, "OK");
            }
            catch
            {
            }
        }
    }
}
