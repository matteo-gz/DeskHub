using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace DeskHub
{
    public static class ProcessManager
    {
        public static bool IsAppRunning(string fullExePath)
        {
            List<Process> list = FindMatchingProcesses(fullExePath);
            bool running = list.Count > 0;
            foreach (Process p in list)
            {
                p.Dispose();
            }
            return running;
        }

        public static bool StopAppGracefully(string fullExePath, int waitTimeoutMs)
        {
            List<Process> list = FindMatchingProcesses(fullExePath);
            if (list.Count == 0) return false;

            try
            {
                foreach (Process proc in list)
                {
                    try
                    {
                        if (!proc.HasExited && proc.MainWindowHandle != IntPtr.Zero)
                        {
                            proc.CloseMainWindow();
                        }
                    }
                    catch
                    {
                    }
                }

                Thread.Sleep(550);

                foreach (Process proc in list)
                {
                    try
                    {
                        if (!proc.HasExited)
                        {
                            proc.Kill();
                            proc.WaitForExit(waitTimeoutMs);
                        }
                    }
                    catch
                    {
                    }
                }
            }
            finally
            {
                foreach (Process p in list)
                {
                    p.Dispose();
                }
            }

            // 等待操作系统彻底释放文件句柄锁
            for (int retry = 0; retry < 8; retry++)
            {
                if (!IsFileLocked(fullExePath)) break;
                Thread.Sleep(180);
            }

            return true;
        }

        public static void StartApp(string fullExePath)
        {
            if (string.IsNullOrWhiteSpace(fullExePath) || !File.Exists(fullExePath))
            {
                throw new FileNotFoundException("未找到可执行程序: " + fullExePath);
            }

            ProcessStartInfo psi = new ProcessStartInfo();
            psi.FileName = fullExePath;
            psi.WorkingDirectory = Path.GetDirectoryName(fullExePath) ?? "";
            psi.UseShellExecute = true;
            Process proc = Process.Start(psi);
            if (proc != null) proc.Dispose();
        }

        public static void OpenFolderInExplorer(string folderPath)
        {
            if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath)) return;
            ProcessStartInfo psi = new ProcessStartInfo();
            psi.FileName = "explorer.exe";
            psi.Arguments = "\"" + folderPath + "\"";
            psi.UseShellExecute = true;
            Process proc = Process.Start(psi);
            if (proc != null) proc.Dispose();
        }

        private static List<Process> FindMatchingProcesses(string fullExePath)
        {
            List<Process> result = new List<Process>();
            if (string.IsNullOrWhiteSpace(fullExePath)) return result;

            string processName = Path.GetFileNameWithoutExtension(fullExePath);
            if (string.IsNullOrEmpty(processName)) return result;

            string normalizedTarget = NormalizeFullPath(fullExePath);
            Process[] candidates = Process.GetProcessesByName(processName);

            foreach (Process p in candidates)
            {
                bool matched = false;
                try
                {
                    if (!p.HasExited && p.MainModule != null)
                    {
                        string modPath = NormalizeFullPath(p.MainModule.FileName);
                        if (string.Equals(modPath, normalizedTarget, StringComparison.OrdinalIgnoreCase))
                        {
                            matched = true;
                        }
                    }
                }
                catch
                {
                    // 若由于权限无法读取 MainModule，但在目标安装文件确实存在时谨慎跳过非同路径进程
                }

                if (matched)
                {
                    result.Add(p);
                }
                else
                {
                    p.Dispose();
                }
            }

            return result;
        }

        private static string NormalizeFullPath(string path)
        {
            try
            {
                return Path.GetFullPath(path).TrimEnd('\\', '/');
            }
            catch
            {
                return path ?? "";
            }
        }

        private static bool IsFileLocked(string filePath)
        {
            if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath)) return false;
            try
            {
                using (FileStream fs = new FileStream(filePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                    return false;
                }
            }
            catch
            {
                return true;
            }
        }
    }
}
