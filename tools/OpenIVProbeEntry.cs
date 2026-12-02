using System;

// Compiled with the exact existing OpenIVWindowProbe C# body at package build time.
internal static class OpenIVProbeEntry
{
    public static int Main()
    {
        try
        {
            string[] windows = Lspdfcm.Security.OpenIVWindowProbe.GetEditModeTitles();
            foreach (string title in windows) Console.WriteLine(title);
            return windows.Length == 0 ? 0 : 9;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex.Message); return 1; }
    }
}
