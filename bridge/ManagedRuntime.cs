using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Threading;
using System.Web.Script.Serialization;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;

namespace LSPDFRMobileCommandBridge
{
    // Both bridge assemblies may run in separate AppDomains. Only one owns the runtime.
    internal static class ManagedRuntime
    {
        private static readonly object Gate = new object();
        private static volatile bool stopping;
        private static Thread worker;
        private static Process child;
        private static IntPtr job;
        private static readonly string ConfigPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LSPDFRMobileCommand", "config.json");

        internal static string GameRoot()
        {
            using (Process process = Process.GetCurrentProcess())
                return Path.GetDirectoryName(process.MainModule.FileName);
        }

        internal static void Start()
        {
            lock (Gate)
            {
                if (worker != null && worker.IsAlive) return;
                stopping = false;
                worker = new Thread(Run) { IsBackground = true, Name = "Police Tablet runtime supervisor" };
                worker.Start();
            }
        }

        internal static void Stop()
        {
            lock (Gate)
            {
                stopping = true;
                StopChild();
            }
        }

        private static void Run()
        {
            try
            {
                string root = GameRoot();
                string app = Path.Combine(root, "Plugins", "PoliceTablet");
                string executable = Path.Combine(app, "runtime", "node.exe");
                string entry = Path.Combine(app, "runtime-entry.js");
                // A source checkout still uses the existing manual development workflow.
                if (!File.Exists(executable) || !File.Exists(entry)) return;
                using (Process game = Process.GetCurrentProcess())
                using (Mutex ownership = new Mutex(false, @"Local\LSPDFRPoliceTablet-" + game.Id))
                {
                    while (!stopping)
                    {
                        bool owns = false;
                        try { owns = ownership.WaitOne(500); }
                        catch (AbandonedMutexException) { owns = true; }
                        if (!owns) continue;
                        try
                        {
                            while (!stopping)
                            {
                                if (ExistingServer()) { Thread.Sleep(1500); continue; }
                                try
                                {
                                    lock (Gate)
                                    {
                                        if (stopping) break;
                                        Launch(executable, entry, app, root);
                                    }
                                }
                                catch (Exception ex) { Bridge.Log("Runtime launch failed: " + ex.Message); }
                                while (!stopping)
                                {
                                    lock (Gate) { if (child == null || child.HasExited) break; }
                                    Thread.Sleep(500);
                                }
                                lock (Gate) StopChild();
                                // Backoff after failed startup or crash, never loop at game-frame speed.
                                for (int i = 0; i < 10 && !stopping; i++) Thread.Sleep(500);
                            }
                        }
                        finally { ownership.ReleaseMutex(); }
                    }
                }
            }
            catch (Exception ex) { Bridge.Log("Managed runtime unavailable: " + ex.Message); }
            finally { lock (Gate) StopChild(); }
        }

        private static bool ExistingServer()
        {
            // Never stop or take ownership of an already running developer server.
            try
            {
                var cfg = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(File.ReadAllText(ConfigPath));
                object port, secret;
                if (!cfg.TryGetValue("bridgePort", out port) || !cfg.TryGetValue("localBridgeSecret", out secret)) return false;
                int p = Convert.ToInt32(port, CultureInfo.InvariantCulture);
                if (p < 1024 || p > 65535 || String.IsNullOrEmpty(Convert.ToString(secret))) return false;
                var req = (HttpWebRequest)WebRequest.Create("http://127.0.0.1:" + p + "/health");
                req.Proxy = null; req.Timeout = 500; req.ReadWriteTimeout = 500;
                req.Headers[HttpRequestHeader.Authorization] = "Bearer " + secret;
                try { using (var response = (HttpWebResponse)req.GetResponse()) return response.StatusCode == HttpStatusCode.OK; }
                catch (WebException ex)
                {
                    // The preceding server version authenticated the request before returning this exact 404.
                    using (var response = ex.Response as HttpWebResponse)
                    {
                        if (response == null || response.StatusCode != HttpStatusCode.NotFound) return false;
                        using (var reader = new StreamReader(response.GetResponseStream()))
                            return reader.ReadToEnd().Contains("unknown bridge route");
                    }
                }
            }
            catch { return false; }
        }

        private static void Launch(string exe, string entry, string app, string root)
        {
            var info = new ProcessStartInfo(exe, "\"" + entry + "\"");
            info.WorkingDirectory = app;
            info.UseShellExecute = false;
            info.CreateNoWindow = true;
            info.RedirectStandardInput = true; // EOF is a second, independent lifetime guard.
            info.RedirectStandardOutput = true;
            info.RedirectStandardError = true;
            info.EnvironmentVariables["GTA_ROOT"] = root;
            info.EnvironmentVariables["POLICE_TABLET_MANAGED"] = "1";
            // Ignore inherited NODE_OPTIONS (including external loaders) for the packaged runtime.
            info.EnvironmentVariables.Remove("NODE_OPTIONS");
            info.EnvironmentVariables.Remove("NODE_PATH");
            var process = new Process { StartInfo = info };
            process.OutputDataReceived += delegate { };
            process.ErrorDataReceived += delegate(object sender, DataReceivedEventArgs args) { if (args.Data != null) Bridge.Log("Server: " + args.Data); };
            try
            {
                process.Start();
                child = process;
                job = KillOnCloseJob.Attach(process);
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
                Bridge.Log("Packaged tablet runtime launched.");
            }
            catch { if (child != null) StopChild(); else process.Dispose(); throw; }
        }

        private static void StopChild()
        {
            Process process = child;
            child = null;
            if (job != IntPtr.Zero) { KillOnCloseJob.CloseHandle(job); job = IntPtr.Zero; }
            if (process == null) return;
            try { process.StandardInput.Close(); } catch { }
            try { if (!process.HasExited) process.Kill(); } catch { }
            process.Dispose();
        }

        private static class KillOnCloseJob
        {
            [StructLayout(LayoutKind.Sequential)] private struct BasicLimits
            {
                public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
                public uint LimitFlags;
                public UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize;
                public uint ActiveProcessLimit;
                public UIntPtr Affinity;
                public uint PriorityClass, SchedulingClass;
            }
            [StructLayout(LayoutKind.Sequential)] private struct IoCounters { public ulong A, B, C, D, E, F; }
            [StructLayout(LayoutKind.Sequential)] private struct ExtendedLimits
            {
                public BasicLimits Basic; public IoCounters Io;
                public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
            }
            [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr CreateJobObject(IntPtr attributes, string name);
            [DllImport("kernel32.dll", SetLastError = true)] private static extern bool SetInformationJobObject(IntPtr handle, int informationClass, ref ExtendedLimits limits, uint size);
            [DllImport("kernel32.dll", SetLastError = true)] private static extern bool AssignProcessToJobObject(IntPtr handle, IntPtr process);
            [DllImport("kernel32.dll", SetLastError = true)] internal static extern bool CloseHandle(IntPtr handle);
            internal static IntPtr Attach(Process process)
            {
                IntPtr handle = CreateJobObject(IntPtr.Zero, null);
                if (handle == IntPtr.Zero) return IntPtr.Zero;
                var limits = new ExtendedLimits();
                limits.Basic.LimitFlags = 0x2000; // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
                if (SetInformationJobObject(handle, 9, ref limits, (uint)Marshal.SizeOf(typeof(ExtendedLimits))) && AssignProcessToJobObject(handle, process.Handle)) return handle;
                CloseHandle(handle);
                Bridge.Log("Job object unavailable; using parent stdin lease and explicit shutdown.");
                return IntPtr.Zero;
            }
        }
    }
}
