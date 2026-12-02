using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;

namespace LSPDFRMobileCommandBridge
{
    // Shared, local RAGE CLI runner for read-only archive extraction tasks.
    internal sealed class NativeRageCli
    {
        private readonly string executable;
        private readonly string gameRoot;
        private readonly string keyCache;

        internal NativeRageCli(string executablePath, string gamePath, string cachePath)
        {
            executable = executablePath;
            gameRoot = gamePath;
            keyCache = cachePath;
        }

        internal void Run(int timeoutMilliseconds, Func<bool> isCancelled, params string[] args)
        {
            RunInternal(timeoutMilliseconds, isCancelled, args);
        }

        internal string RunAndCapture(int timeoutMilliseconds, Func<bool> isCancelled, params string[] args)
        {
            return RunInternal(timeoutMilliseconds, isCancelled, args);
        }

        private string RunInternal(int timeoutMilliseconds, Func<bool> isCancelled, string[] args)
        {
            Directory.CreateDirectory(keyCache);
            ProcessStartInfo start = new ProcessStartInfo(executable)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
                WorkingDirectory = Path.GetDirectoryName(executable),
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                Arguments = String.Join(" ", Array.ConvertAll(args, QuoteArgument))
            };
            start.EnvironmentVariables["GTAV_PATH"] = gameRoot;
            start.EnvironmentVariables["RAGE_KEYS_CACHE"] = keyCache;
            start.EnvironmentVariables["RAGE_NO_UPDATE_CHECK"] = "1";
            using (Process process = Process.Start(start))
            {
                try { process.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }
                StringBuilder stdout = new StringBuilder();
                StringBuilder stderr = new StringBuilder();
                object outputLock = new object();
                process.OutputDataReceived += delegate(object sender, DataReceivedEventArgs eventArgs)
                {
                    if (eventArgs.Data == null) return;
                    lock (outputLock) if (stdout.Length < 32 * 1024 * 1024) stdout.AppendLine(eventArgs.Data);
                };
                process.ErrorDataReceived += delegate(object sender, DataReceivedEventArgs eventArgs)
                {
                    if (eventArgs.Data == null) return;
                    lock (outputLock) if (stderr.Length < 8 * 1024 * 1024) stderr.AppendLine(eventArgs.Data);
                };
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
                DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMilliseconds);
                while (!process.WaitForExit(250))
                {
                    if (isCancelled != null && isCancelled())
                    {
                        try { process.Kill(); } catch { }
                        throw new OperationCanceledException("RAGE CLI task was cancelled during plugin shutdown.");
                    }
                    if (DateTime.UtcNow >= deadline)
                    {
                        try { process.Kill(); } catch { }
                        throw new TimeoutException("RAGE CLI task exceeded " + timeoutMilliseconds + " ms.");
                    }
                }
                process.WaitForExit();
                if (process.ExitCode != 0)
                {
                    string error;
                    string output;
                    lock (outputLock) { error = stderr.ToString().Trim(); output = stdout.ToString().Trim(); }
                    throw new InvalidOperationException("RAGE CLI exit " + process.ExitCode + ": " + error + " " + output);
                }
                lock (outputLock) return stdout.ToString();
            }
        }

        private static string QuoteArgument(string value)
        {
            string text = value ?? String.Empty;
            StringBuilder quoted = new StringBuilder(text.Length + 2);
            quoted.Append('"');
            int slashes = 0;
            foreach (char character in text)
            {
                if (character == '\\') { slashes++; continue; }
                if (character == '"')
                {
                    quoted.Append('\\', slashes * 2 + 1).Append('"');
                    slashes = 0;
                    continue;
                }
                if (slashes > 0) { quoted.Append('\\', slashes); slashes = 0; }
                quoted.Append(character);
            }
            if (slashes > 0) quoted.Append('\\', slashes * 2);
            return quoted.Append('"').ToString();
        }
    }
}
