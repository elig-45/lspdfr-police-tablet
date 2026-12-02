using System.Collections.Generic;

namespace LSPDFRMobileCommandBridge
{
    public static class ReloadableLogic
    {
        public const int ContractVersion = 1;

        public static void Configure(string gamePath) { Bridge.ConfigureGameplay(gamePath); }

        public static Dictionary<string, object> Capture() { return Bridge.CaptureGameState(); }

        public static string Execute(Dictionary<string, object> command) { return Bridge.ExecuteCommand(command); }
    }
}
