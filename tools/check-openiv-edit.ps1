$ErrorActionPreference = 'Stop'
$typeName = 'Lspdfcm.Security.OpenIVWindowProbe'

if (-not ($typeName -as [type])) {
  Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace Lspdfcm.Security
{
    public static class OpenIVWindowProbe
    {
        private delegate bool EnumWindowsProc(IntPtr handle, IntPtr parameter);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr parameter);

        [DllImport("user32.dll")]
        private static extern bool EnumChildWindows(IntPtr parent, EnumWindowsProc callback, IntPtr parameter);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr handle, out uint processId);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowText(IntPtr handle, StringBuilder text, int maxCount);

        [DllImport("user32.dll")]
        private static extern int GetWindowTextLength(IntPtr handle);

        public static string[] GetEditModeTitles()
        {
            var processIds = new HashSet<int>(Process.GetProcessesByName("OpenIV").Select(process => process.Id));
            var titles = new List<string>();
            EnumWindows((window, parameter) =>
            {
                AddTitle(window, processIds, titles);
                EnumChildWindows(window, (child, childParameter) =>
                {
                    AddTitle(child, processIds, titles);
                    return true;
                }, IntPtr.Zero);
                return true;
            }, IntPtr.Zero);

            return titles
                .Where(title => title.IndexOf("[Edit mode]", StringComparison.OrdinalIgnoreCase) >= 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }

        private static void AddTitle(IntPtr handle, HashSet<int> processIds, List<string> titles)
        {
            uint processId;
            GetWindowThreadProcessId(handle, out processId);
            if (!processIds.Contains((int)processId)) return;

            int length = GetWindowTextLength(handle);
            if (length <= 0) return;
            var text = new StringBuilder(length + 1);
            GetWindowText(handle, text, text.Capacity);
            if (text.Length > 0) titles.Add(text.ToString());
        }
    }
}
'@ -ErrorAction Stop
}

$editWindows = [Lspdfcm.Security.OpenIVWindowProbe]::GetEditModeTitles()
if ($editWindows.Count -gt 0) {
  $editWindows | ForEach-Object { Write-Output $_ }
  exit 9
}

exit 0
