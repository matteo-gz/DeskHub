using System;
using System.Runtime.InteropServices;

namespace DeskHub
{
    internal static class NativeMethods
    {
        public static readonly IntPtr HWND_BROADCAST = new IntPtr(0xffff);
        private const int UOI_NAME = 2;

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern uint RegisterWindowMessage(string lpString);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool DestroyIcon(IntPtr hIcon);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr OpenInputDesktop(uint dwFlags, bool fInherit, uint dwDesiredAccess);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool CloseDesktop(IntPtr hDesktop);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool GetUserObjectInformation(
            IntPtr hObj,
            int nIndex,
            IntPtr pvInfo,
            uint nLength,
            out uint lpnLengthNeeded);

        public static string GetCurrentDesktopName()
        {
            IntPtr hDesk = IntPtr.Zero;
            IntPtr buffer = IntPtr.Zero;
            try
            {
                hDesk = OpenInputDesktop(0, false, 0x0001);
                if (hDesk == IntPtr.Zero) return "Default";

                uint needed = 0;
                GetUserObjectInformation(hDesk, UOI_NAME, IntPtr.Zero, 0, out needed);
                if (needed == 0) return "Default";

                buffer = Marshal.AllocHGlobal((int)needed);
                if (GetUserObjectInformation(hDesk, UOI_NAME, buffer, needed, out needed))
                {
                    string name = Marshal.PtrToStringUni(buffer);
                    if (!string.IsNullOrEmpty(name)) return name;
                }
            }
            catch
            {
            }
            finally
            {
                if (buffer != IntPtr.Zero) Marshal.FreeHGlobal(buffer);
                if (hDesk != IntPtr.Zero) CloseDesktop(hDesk);
            }
            return "Default";
        }
    }
}
