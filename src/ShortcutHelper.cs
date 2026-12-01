using System;
using System.IO;
using System.Reflection;

namespace DeskHub
{
    public static class ShortcutHelper
    {
        public static bool CreateDesktopShortcut(string appName, string targetExePath, string description)
        {
            string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            string lnkPath = Path.Combine(desktop, SanitizeFileName(appName) + ".lnk");
            return CreateShortcutAt(lnkPath, targetExePath, description);
        }

        public static bool CreateStartMenuShortcut(string appName, string targetExePath, string description)
        {
            string programs = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
            string folder = Path.Combine(programs, "DeskHub Apps");
            if (!Directory.Exists(folder)) Directory.CreateDirectory(folder);
            string lnkPath = Path.Combine(folder, SanitizeFileName(appName) + ".lnk");
            return CreateShortcutAt(lnkPath, targetExePath, description);
        }

        public static void RemoveAppShortcuts(string appName)
        {
            try
            {
                string clean = SanitizeFileName(appName) + ".lnk";
                string desktopLnk = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                    clean);
                if (File.Exists(desktopLnk)) File.Delete(desktopLnk);

                string startMenuLnk = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.Programs),
                    "DeskHub Apps",
                    clean);
                if (File.Exists(startMenuLnk)) File.Delete(startMenuLnk);
            }
            catch
            {
            }
        }

        private static bool CreateShortcutAt(string lnkPath, string targetExePath, string description)
        {
            if (string.IsNullOrWhiteSpace(targetExePath) || !File.Exists(targetExePath)) return false;
            try
            {
                Type shellType = Type.GetTypeFromProgID("WScript.Shell");
                if (shellType == null) return false;
                object shell = Activator.CreateInstance(shellType);
                object shortcut = shellType.InvokeMember(
                    "CreateShortcut",
                    BindingFlags.InvokeMethod,
                    null,
                    shell,
                    new object[] { lnkPath });

                Type scType = shortcut.GetType();
                scType.InvokeMember("TargetPath", BindingFlags.SetProperty, null, shortcut, new object[] { targetExePath });
                scType.InvokeMember(
                    "WorkingDirectory",
                    BindingFlags.SetProperty,
                    null,
                    shortcut,
                    new object[] { Path.GetDirectoryName(targetExePath) ?? "" });
                scType.InvokeMember("IconLocation", BindingFlags.SetProperty, null, shortcut, new object[] { targetExePath + ",0" });
                scType.InvokeMember("Description", BindingFlags.SetProperty, null, shortcut, new object[] { description ?? "" });
                scType.InvokeMember("Save", BindingFlags.InvokeMethod, null, shortcut, null);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static string SanitizeFileName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "App";
            char[] invalid = Path.GetInvalidFileNameChars();
            string clean = name.Trim();
            foreach (char c in invalid)
            {
                clean = clean.Replace(c, '_');
            }
            return clean;
        }
    }
}
