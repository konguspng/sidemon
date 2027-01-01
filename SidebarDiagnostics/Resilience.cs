using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;

namespace SidebarDiagnostics
{
    /// <summary>
    /// Boot-time hardening. When SideMon is launched right after Windows boots,
    /// antivirus scans, disk spin-up or a half-finished shell can make DLLs in the
    /// install folder briefly unreadable. WPF loads some of them lazily (Accessibility
    /// when the first popup opens, vcruntime140_cor3 when the process unloads), so a
    /// transient failure used to surface as a fatal crash. This loads and pins them
    /// up front, with retries, while the app is still starting.
    /// </summary>
    internal static class Resilience
    {
        private static readonly string[] ManagedAssemblies =
        {
            "Accessibility",
            "UIAutomationProvider",
            "UIAutomationTypes",
            "UIAutomationClient",
            "UIAutomationClientSideProviders",
            "System.IO.MemoryMappedFiles",
        };

        private static readonly string[] NativeLibraries =
        {
            "vcruntime140_cor3.dll",
            "wpfgfx_cor3.dll",
            "PresentationNative_cor3.dll",
            "D3DCompiler_47_cor3.dll",
            "PenImc_cor3.dll",
        };

        // handles are kept for the life of the process so the loader never needs the files again
        private static readonly List<IntPtr> _pinned = new List<IntPtr>();
        private static readonly List<Assembly> _pinnedAssemblies = new List<Assembly>();

        /// <summary>Right after a boot, wait (bounded) for the shell and the install folder to be usable.</summary>
        public static void WaitForBootSettle()
        {
            try
            {
                // only relevant in the first minutes after Windows started
                if (Environment.TickCount64 > 4 * 60 * 1000)
                {
                    return;
                }

                string dir = AppContext.BaseDirectory;
                DateTime deadline = DateTime.UtcNow.AddSeconds(30);

                while (DateTime.UtcNow < deadline)
                {
                    bool shell = Process.GetProcessesByName("explorer").Length > 0;
                    bool files = File.Exists(Path.Combine(dir, "vcruntime140_cor3.dll")) && File.Exists(Path.Combine(dir, "Accessibility.dll"));

                    if (shell && files)
                    {
                        break;
                    }

                    Thread.Sleep(500);
                }

                // short grace period for startup-time antivirus scans to finish with our files
                Thread.Sleep(2000);
            }
            catch { }
        }

        /// <summary>Load and pin the lazily-loaded runtime pieces, retrying while the disk settles.</summary>
        public static void PreloadRuntime()
        {
            string dir = AppContext.BaseDirectory;

            foreach (string name in NativeLibraries)
            {
                string path = Path.Combine(dir, name);

                for (int attempt = 0; attempt < 10; attempt++)
                {
                    try
                    {
                        if (NativeLibrary.TryLoad(path, out IntPtr handle))
                        {
                            _pinned.Add(handle);
                            break;
                        }
                    }
                    catch { }

                    Thread.Sleep(500);
                }
            }

            foreach (string name in ManagedAssemblies)
            {
                for (int attempt = 0; attempt < 10; attempt++)
                {
                    try
                    {
                        _pinnedAssemblies.Add(Assembly.Load(name));
                        break;
                    }
                    catch (Exception ex) when (ex is FileNotFoundException || ex is FileLoadException || ex is IOException)
                    {
                        Thread.Sleep(500);
                    }
                    catch
                    {
                        break;
                    }
                }
            }
        }

        /// <summary>True for failures to load a framework DLL, which must never take the whole app down.</summary>
        public static bool IsAssemblyLoadFailure(Exception ex)
        {
            for (Exception e = ex; e != null; e = e.InnerException)
            {
                if (e is FileNotFoundException f && f.FileName != null &&
                    (f.FileName.StartsWith("Accessibility", StringComparison.OrdinalIgnoreCase) ||
                     f.FileName.StartsWith("UIAutomation", StringComparison.OrdinalIgnoreCase) ||
                     f.FileName.StartsWith("System.IO.MemoryMappedFiles", StringComparison.OrdinalIgnoreCase)))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// End the process without running the C++/CLI module uninitializers, which is
        /// what raised "Unable to load DLL vcruntime140_cor3.dll" on the way out.
        /// </summary>
        // ---- Startup breadcrumbs + UI-thread watchdog ----------------------------------------
        // Writes the last startup stage reached to startup.log (overwritten each launch, a few
        // lines), so a launch that never shows can be diagnosed. During the first minutes a
        // background thread pings the UI thread; if it stays frozen it logs the stage and
        // relaunches SideMon so the user never has to end it from Task Manager.

        private static string _stage = "init";
        private static readonly object _stageLock = new object();
        private static volatile bool _uiAlive;
        private static volatile bool _watchdogStop;

        public static void Stage(string stage)
        {
            lock (_stageLock)
            {
                _stage = stage;
                try
                {
                    string dir = Utilities.Paths.LocalApp;
                    Directory.CreateDirectory(dir);
                    string line = string.Format(System.Globalization.CultureInfo.InvariantCulture, "[{0:yyyy-MM-dd HH:mm:ss.fff}] up={1}s {2}{3}", DateTime.Now, Environment.TickCount64 / 1000, stage, Environment.NewLine);
                    string file = Path.Combine(dir, "startup.log");
                    if (stage == "launch") File.WriteAllText(file, line); else File.AppendAllText(file, line);
                }
                catch { }
            }
        }

        public static void StartUiWatchdog(System.Windows.Threading.Dispatcher dispatcher, TimeSpan window, TimeSpan frozenLimit)
        {
            var t = new Thread(() =>
            {
                var sw = Stopwatch.StartNew();
                DateTime lastAlive = DateTime.UtcNow;
                while (!_watchdogStop && sw.Elapsed < window)
                {
                    _uiAlive = false;
                    try { dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Send, new Action(() => _uiAlive = true)); } catch { return; }
                    Thread.Sleep(2000);
                    if (_uiAlive) { lastAlive = DateTime.UtcNow; continue; }
                    if (DateTime.UtcNow - lastAlive >= frozenLimit)
                    {
                        string stage; lock (_stageLock) { stage = _stage; }
                        try { Utilities.ErrorLog.Write("Startup watchdog: UI thread frozen for " + (int)frozenLimit.TotalSeconds + " s at stage '" + stage + "' (uptime " + Environment.TickCount64 / 1000 + " s); restarting SideMon."); } catch { }
                        Stage("watchdog-restart (was: " + stage + ")");
                        try
                        {
                            Process.Start(new ProcessStartInfo(Environment.ProcessPath, "--wait-pid " + Environment.ProcessId) { UseShellExecute = false });
                        }
                        catch { }
                        FastExit(3);
                    }
                }
            }) { IsBackground = true, Name = "SideMon startup watchdog", Priority = ThreadPriority.BelowNormal };
            t.Start();
        }

        public static void StopUiWatchdog() { _watchdogStop = true; }

        // Called first thing by a relaunched instance: wait (max 15 s) for the frozen one to exit
        // so the single-instance guard does not reject this launch.
        public static void WaitForPreviousInstance(string[] args)
        {
            try
            {
                for (int i = 0; i + 1 < args.Length; i++)
                {
                    if (args[i] == "--wait-pid" && int.TryParse(args[i + 1], out int pid))
                    {
                        using Process p = Process.GetProcessById(pid);
                        p.WaitForExit(15000);
                    }
                }
            }
            catch { }
        }

        public static void FastExit(int code)
        {
            try
            {
                QuietMode.QuietModeService.RestoreIfCreated();
            }
            catch { }

            try
            {
                TerminateProcess(Process.GetCurrentProcess().Handle, (uint)code);
            }
            catch { }

            Environment.Exit(code);
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool TerminateProcess(IntPtr hProcess, uint uExitCode);
    }
}
