using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace LSPDFRMobileCommandBridge
{
    internal static class OpenIvEditMode
    {
        private delegate bool EnumWindowsProc(IntPtr handle, IntPtr parameter);

        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr parameter);
        [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr parent, EnumWindowsProc callback, IntPtr parameter);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr handle, out uint processId);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr handle, StringBuilder text, int maxCount);
        [DllImport("user32.dll")] private static extern int GetWindowTextLength(IntPtr handle);

        internal static bool IsActive()
        {
            HashSet<int> processIds;
            try { processIds = new HashSet<int>(Process.GetProcessesByName("OpenIV").Select(process => process.Id)); }
            catch { throw new InvalidOperationException("Impossible de vérifier l’état d’OpenIV; scan GTA annulé par sécurité."); }
            if (processIds.Count == 0) return false;
            bool found = false;
            EnumWindows(delegate(IntPtr window, IntPtr parameter)
            {
                if (HasEditModeTitle(window, processIds)) found = true;
                EnumChildWindows(window, delegate(IntPtr child, IntPtr childParameter)
                {
                    if (HasEditModeTitle(child, processIds)) found = true;
                    return !found;
                }, IntPtr.Zero);
                return !found;
            }, IntPtr.Zero);
            return found;
        }

        private static bool HasEditModeTitle(IntPtr handle, HashSet<int> processIds)
        {
            uint processId;
            GetWindowThreadProcessId(handle, out processId);
            if (!processIds.Contains((int)processId)) return false;
            int length = GetWindowTextLength(handle);
            if (length <= 0) return false;
            StringBuilder title = new StringBuilder(length + 1);
            GetWindowText(handle, title, title.Capacity);
            return title.ToString().IndexOf("[Edit mode]", StringComparison.OrdinalIgnoreCase) >= 0;
        }
    }
}
