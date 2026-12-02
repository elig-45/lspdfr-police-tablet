using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;

namespace LSPDFRMobileCommandBridge
{
    internal static class DevelopmentReload
    {
        private const int ContractVersion = 1;
        private const int MaxModulesPerSession = 24;
        private static readonly string ModulePath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "LSPDFRMobileCommand", "dev", "LSPDFRMobileCommandLogic.dll");
        private static DateTime nextCheck;
        private static DateTime lastWrite;
        private static long lastLength;
        private static int modulesLoaded;
        private static bool limitLogged;
        private static string lastHash;
        private static volatile Logic candidate;

        internal static Logic Candidate { get { return candidate; } }

        // Runs on the HTTP worker. Only the game fiber invokes Capture and Execute.
        internal static void CheckForUpdate(string gamePath)
        {
            DateTime now = DateTime.UtcNow;
            if (now < nextCheck) return;
            nextCheck = now.AddSeconds(2);
            try
            {
                var file = new FileInfo(ModulePath);
                if (!file.Exists)
                {
                    candidate = null;
                    lastHash = null;
                    lastWrite = DateTime.MinValue;
                    lastLength = 0;
                    return;
                }
                if (lastWrite == file.LastWriteTimeUtc && lastLength == file.Length) return;
                lastWrite = file.LastWriteTimeUtc;
                lastLength = file.Length;
                if (lastLength <= 0 || lastLength > 1024 * 1024)
                    throw new InvalidDataException("The development module must be a DLL under 1 MiB.");

                byte[] bytes = File.ReadAllBytes(ModulePath);
                string hash;
                using (var sha = SHA256.Create()) hash = BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "");
                if (hash == lastHash) return;
                if (modulesLoaded >= MaxModulesPerSession)
                {
                    if (!limitLogged) Bridge.Log("Development module limit reached for this LSPDFR session.");
                    limitLogged = true;
                    return;
                }

                lastHash = hash;
                Assembly assembly = Assembly.Load(bytes);
                modulesLoaded++;
                if (assembly.GetName().Name != "LSPDFRMobileCommandLogic")
                    throw new InvalidDataException("Unexpected development assembly name.");
                Type entry = assembly.GetType("LSPDFRMobileCommandBridge.ReloadableLogic", true);
                FieldInfo version = entry.GetField("ContractVersion");
                if (version == null || !version.IsLiteral || !Equals(version.GetRawConstantValue(), ContractVersion))
                    throw new InvalidDataException("Incompatible development module contract.");

                var configure = (Action<string>)Delegate.CreateDelegate(typeof(Action<string>), entry.GetMethod("Configure"));
                var capture = (Func<Dictionary<string, object>>)Delegate.CreateDelegate(
                    typeof(Func<Dictionary<string, object>>), entry.GetMethod("Capture"));
                var execute = (Func<Dictionary<string, object>, string>)Delegate.CreateDelegate(
                    typeof(Func<Dictionary<string, object>, string>), entry.GetMethod("Execute"));
                configure(gamePath);
                candidate = new Logic(hash.Substring(0, 12), capture, execute);
            }
            catch (Exception ex) { Bridge.Log("Development module load failed: " + ex.Message); }
        }

        internal sealed class Logic
        {
            internal readonly string Revision;
            internal readonly Func<Dictionary<string, object>> Capture;
            internal readonly Func<Dictionary<string, object>, string> Execute;

            internal Logic(string revision, Func<Dictionary<string, object>> capture,
                Func<Dictionary<string, object>, string> execute)
            {
                Revision = revision;
                Capture = capture;
                Execute = execute;
            }
        }
    }
}
