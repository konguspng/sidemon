using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using SidebarDiagnostics.Monitoring;

namespace SidebarDiagnostics.QuietMode
{
    public enum QuietAction
    {
        Stay,
        Enter,
        Leave
    }

    public readonly struct QuietDecision
    {
        public QuietAction Action { get; }
        public string Reason { get; }

        public QuietDecision(QuietAction action, string reason)
        {
            Action = action;
            Reason = reason ?? string.Empty;
        }
    }

    public sealed class QuietSettings
    {
        public bool Scheduled { get; set; } = false;
        public int StartHour { get; set; } = 23;
        public int EndHour { get; set; } = 9;
        public int IdleMinutes { get; set; } = 20;
        public int CpuMaxPercent { get; set; } = 60;
        public bool TurboOff { get; set; } = true;

        public QuietSettings Clamped()
        {
            return new QuietSettings
            {
                Scheduled = Scheduled,
                StartHour = ClampHour(StartHour),
                EndHour = ClampHour(EndHour),
                IdleMinutes = ClampIdleMinutes(IdleMinutes),
                CpuMaxPercent = ClampCpuMaxPercent(CpuMaxPercent),
                TurboOff = TurboOff
            };
        }

        public static int ClampHour(int value)
        {
            if (value < 0) return 0;
            if (value > 23) return 23;
            return value;
        }

        public static int ClampIdleMinutes(int value)
        {
            if (value < 1) return 1;
            if (value > 240) return 240;
            return value;
        }

        public static int ClampCpuMaxPercent(int value)
        {
            if (value < 30) return 30;
            if (value > 100) return 100;
            return value;
        }

        public static QuietSettings FromMonitorConfigs(MonitorConfig[] configs)
        {
            if (configs == null)
            {
                return new QuietSettings();
            }

            MonitorConfig cpu = configs.FirstOrDefault(c => c != null && c.Type == MonitorType.CPU);
            return FromParams(cpu?.Params);
        }

        public static QuietSettings FromParams(ConfigParam[] parameters)
        {
            var s = new QuietSettings();
            if (parameters == null)
            {
                return s;
            }

            if (parameters.Any(p => p != null && p.Key == ParamKey.QuietScheduled))
            {
                s.Scheduled = ReadBool(parameters, ParamKey.QuietScheduled, s.Scheduled);
            }
            if (parameters.Any(p => p != null && p.Key == ParamKey.QuietStartHour))
            {
                s.StartHour = ReadInt(parameters, ParamKey.QuietStartHour, s.StartHour);
            }
            if (parameters.Any(p => p != null && p.Key == ParamKey.QuietEndHour))
            {
                s.EndHour = ReadInt(parameters, ParamKey.QuietEndHour, s.EndHour);
            }
            if (parameters.Any(p => p != null && p.Key == ParamKey.QuietIdleMinutes))
            {
                s.IdleMinutes = ReadInt(parameters, ParamKey.QuietIdleMinutes, s.IdleMinutes);
            }
            if (parameters.Any(p => p != null && p.Key == ParamKey.QuietCpuMaxPercent))
            {
                s.CpuMaxPercent = ReadInt(parameters, ParamKey.QuietCpuMaxPercent, s.CpuMaxPercent);
            }
            if (parameters.Any(p => p != null && p.Key == ParamKey.QuietTurboOff))
            {
                s.TurboOff = ReadBool(parameters, ParamKey.QuietTurboOff, s.TurboOff);
            }

            return s.Clamped();
        }

        private static bool ReadBool(ConfigParam[] parameters, ParamKey key, bool fallback)
        {
            ConfigParam p = parameters.FirstOrDefault(x => x != null && x.Key == key);
            if (p?.Value is bool b)
            {
                return b;
            }
            return fallback;
        }

        private static int ReadInt(ConfigParam[] parameters, ParamKey key, int fallback)
        {
            ConfigParam p = parameters.FirstOrDefault(x => x != null && x.Key == key);
            if (p?.Value == null)
            {
                return fallback;
            }
            if (p.Value is int i) return i;
            if (p.Value is long l) return (int)l;
            if (p.Value is double d) return (int)Math.Round(d);
            return int.TryParse(p.Value.ToString(), out int parsed) ? parsed : fallback;
        }
    }

    public interface IQuietSignals
    {
        double GetIdleMinutes();
        bool IsFullscreenOrPresenting();
        bool IsAudioPlaying();
    }

    public static class QuietConditions
    {
        public static bool IsInWindow(int hour, int startHour, int endHour)
        {
            hour = QuietSettings.ClampHour(hour);
            startHour = QuietSettings.ClampHour(startHour);
            endHour = QuietSettings.ClampHour(endHour);

            if (startHour > endHour)
            {
                return hour >= startHour || hour < endHour;
            }

            return hour >= startHour && hour < endHour;
        }

        public static DateTime GetCurrentWindowEnd(DateTime localNow, int startHour, int endHour)
        {
            startHour = QuietSettings.ClampHour(startHour);
            endHour = QuietSettings.ClampHour(endHour);

            if (startHour > endHour)
            {
                if (localNow.Hour >= startHour)
                {
                    return localNow.Date.AddDays(1).AddHours(endHour);
                }

                return localNow.Date.AddHours(endHour);
            }

            return localNow.Date.AddHours(endHour);
        }

        public static bool NeedsAudioCheck(
            int currentHour,
            double idleMinutes,
            bool isFullscreen,
            bool isActive,
            bool isManualActive,
            bool isSuppressedForWindow,
            QuietSettings settings)
        {
            if (isActive || isManualActive || isSuppressedForWindow || settings == null)
            {
                return false;
            }

            QuietSettings s = settings.Clamped();
            if (!s.Scheduled)
            {
                return false;
            }

            if (!IsInWindow(currentHour, s.StartHour, s.EndHour))
            {
                return false;
            }

            if (idleMinutes < s.IdleMinutes)
            {
                return false;
            }

            if (isFullscreen)
            {
                return false;
            }

            return true;
        }

        public static QuietDecision Evaluate(
            int currentHour,
            double idleMinutes,
            bool isFullscreen,
            bool isAudioPlaying,
            bool isActive,
            double minutesSinceQuietStarted,
            bool isManualActive,
            bool isSuppressedForWindow,
            QuietSettings settings,
            bool isTrialExpired = false)
        {
            QuietSettings s = (settings ?? new QuietSettings()).Clamped();
            bool inWindow = IsInWindow(currentHour, s.StartHour, s.EndHour);

            if (isActive)
            {
                if (isManualActive)
                {
                    if (isTrialExpired)
                    {
                        return new QuietDecision(QuietAction.Leave, "trial ended");
                    }

                    return new QuietDecision(QuietAction.Stay, "manual quiet active");
                }

                if (!s.Scheduled)
                {
                    return new QuietDecision(QuietAction.Leave, "scheduled mode disabled");
                }

                if (!inWindow)
                {
                    return new QuietDecision(QuietAction.Leave, "quiet window ended");
                }

                if (isFullscreen)
                {
                    return new QuietDecision(QuietAction.Leave, "fullscreen app detected");
                }

                double elapsed = minutesSinceQuietStarted < 0 ? 0 : minutesSinceQuietStarted;
                if (idleMinutes < elapsed)
                {
                    return new QuietDecision(QuietAction.Leave, "input detected");
                }

                return new QuietDecision(QuietAction.Stay, "quiet active");
            }

            if (!s.Scheduled)
            {
                return new QuietDecision(QuietAction.Stay, "scheduled mode off");
            }

            if (!inWindow)
            {
                return new QuietDecision(QuietAction.Stay, "outside quiet window");
            }

            if (isSuppressedForWindow)
            {
                return new QuietDecision(QuietAction.Stay, "suppressed until window ends");
            }

            if (idleMinutes < s.IdleMinutes)
            {
                return new QuietDecision(QuietAction.Stay, "waiting for idle");
            }

            if (isFullscreen)
            {
                return new QuietDecision(QuietAction.Stay, "fullscreen app active");
            }

            if (isAudioPlaying)
            {
                return new QuietDecision(QuietAction.Stay, "audio playing");
            }

            return new QuietDecision(QuietAction.Enter, "scheduled");
        }
    }

    public sealed class WindowsQuietSignals : IQuietSignals
    {
        private const float AudioPeakThreshold = 0.002f;
        private const int AudioSampleCount = 10;
        private const int AudioSampleDelayMs = 100;

        [StructLayout(LayoutKind.Sequential)]
        private struct LASTINPUTINFO
        {
            public uint cbSize;
            public uint dwTime;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool GetLastInputInfo(ref LASTINPUTINFO plii);

        [DllImport("shell32.dll")]
        private static extern int SHQueryUserNotificationState(out int pquns);

        [ComImport]
        [Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
        private class MMDeviceEnumeratorCom { }

        [ComImport]
        [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceEnumerator
        {
            int EnumAudioEndpoints(int dataFlow, int dwStateMask, out IntPtr ppDevices);
            int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice ppEndpoint);
        }

        [ComImport]
        [Guid("D666063F-1587-4E43-81F1-B948E807363F")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDevice
        {
            int Activate(ref Guid iid, int dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
        }

        [ComImport]
        [Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioMeterInformation
        {
            int GetPeakValue(out float pfPeak);
        }

        private static readonly Guid IID_IAudioMeterInformation = new Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064");

        public double GetIdleMinutes()
        {
            LASTINPUTINFO lii = new LASTINPUTINFO
            {
                cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>()
            };

            if (!GetLastInputInfo(ref lii))
            {
                return 0;
            }

            uint elapsedMs = unchecked((uint)Environment.TickCount - lii.dwTime);
            return elapsedMs / 60000.0;
        }

        public bool IsFullscreenOrPresenting()
        {
            try
            {
                int hr = SHQueryUserNotificationState(out int state);
                if (hr != 0)
                {
                    return false;
                }

                // 2 = QUNS_BUSY, 3 = QUNS_RUNNING_D3D_FULL_SCREEN, 4 = QUNS_PRESENTATION_MODE
                return state == 2 || state == 3 || state == 4;
            }
            catch
            {
                return false;
            }
        }

        public bool IsAudioPlaying()
        {
            object enumeratorObj = null;
            IMMDevice device = null;
            object meterObj = null;

            try
            {
                enumeratorObj = new MMDeviceEnumeratorCom();
                var enumerator = (IMMDeviceEnumerator)enumeratorObj;
                int hr = enumerator.GetDefaultAudioEndpoint(0 /* eRender */, 1 /* eMultimedia */, out device);
                if (hr != 0 || device == null)
                {
                    return false;
                }

                Guid iid = IID_IAudioMeterInformation;
                hr = device.Activate(ref iid, 23 /* CLSCTX_ALL */, IntPtr.Zero, out meterObj);
                if (hr != 0 || meterObj == null)
                {
                    return false;
                }

                var meter = (IAudioMeterInformation)meterObj;
                for (int i = 0; i < AudioSampleCount; i++)
                {
                    if (meter.GetPeakValue(out float peak) == 0 && peak > AudioPeakThreshold)
                    {
                        return true;
                    }

                    if (i + 1 < AudioSampleCount)
                    {
                        Thread.Sleep(AudioSampleDelayMs);
                    }
                }

                return false;
            }
            catch
            {
                return false;
            }
            finally
            {
                if (meterObj != null && Marshal.IsComObject(meterObj))
                {
                    try { Marshal.FinalReleaseComObject(meterObj); } catch { }
                }
                if (device != null && Marshal.IsComObject(device))
                {
                    try { Marshal.FinalReleaseComObject(device); } catch { }
                }
                if (enumeratorObj != null && Marshal.IsComObject(enumeratorObj))
                {
                    try { Marshal.FinalReleaseComObject(enumeratorObj); } catch { }
                }
            }
        }
    }
}
