using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using SidebarDiagnostics.Framework;
using SidebarDiagnostics.Utilities;

namespace SidebarDiagnostics.QuietMode
{
    public sealed class QuietStateRecord
    {
        [JsonPropertyName("active")]
        public bool Active { get; set; }

        [JsonPropertyName("previousScheme")]
        public string PreviousScheme { get; set; }

        [JsonPropertyName("quietScheme")]
        public string QuietScheme { get; set; }

        [JsonPropertyName("since")]
        public string Since { get; set; }

        [JsonPropertyName("reason")]
        public string Reason { get; set; }

        [JsonPropertyName("previousOverlay")]
        public string PreviousOverlay { get; set; }
    }

    public sealed class QuietModeService : IDisposable
    {
        public const string QuietPlanFriendlyName = "SideMon Quiet";
        public const string LegacyQuietPlanFriendlyName = "NightQuiet";
        private const string StateFileName = "quiet-state.json";
        private const int IdleCheckIntervalMs = 60_000;
        private const int ActiveCheckIntervalMs = 10_000;
        private const int TrialCheckIntervalMs = 1_000;

        private static readonly Lazy<QuietModeService> _instance = new Lazy<QuietModeService>(() => new QuietModeService());
        public static QuietModeService Instance => _instance.Value;

        public static void RestoreIfCreated()
        {
            if (_instance.IsValueCreated)
            {
                _instance.Value.RestoreOnExit();
            }
        }

        private readonly object _lock = new object();
        private readonly IPowerPlanApi _powerApi;
        private readonly IQuietSignals _signals;
        private readonly Func<DateTime> _clock;
        private readonly Action<string> _logger;
        private readonly string _stateFilePath;

        private QuietSettings _settings = new QuietSettings();
        private Timer _timer;
        private int _timerIntervalMs;
        private bool _disposed;
        private bool _tickInFlight;

        private bool _isActive;
        private bool _isManualActive;
        private Guid _previousScheme;
        private Guid _quietScheme;
        private Guid? _previousOverlay;
        private DateTime _sinceLocal;
        private string _activeReason = string.Empty;
        private DateTime? _manualTrialEndsLocal;
        private DateTime? _suppressedUntilLocal;

        public event EventHandler StateChanged;

        public QuietModeService()
            : this(new PowrprofPowerPlanApi(), new WindowsQuietSignals(), () => DateTime.Now, ErrorLog.Write, null)
        {
        }

        public QuietModeService(
            IPowerPlanApi powerApi,
            IQuietSignals signals,
            Func<DateTime> clock = null,
            Action<string> logger = null,
            string stateDirectory = null)
        {
            _powerApi = powerApi ?? throw new ArgumentNullException(nameof(powerApi));
            _signals = signals ?? throw new ArgumentNullException(nameof(signals));
            _clock = clock ?? (() => DateTime.Now);
            _logger = logger ?? ErrorLog.Write;
            string dir = string.IsNullOrEmpty(stateDirectory) ? Paths.LocalApp : stateDirectory;
            _stateFilePath = Path.Combine(dir, StateFileName);
        }

        public bool IsActive
        {
            get { lock (_lock) { return _isActive; } }
        }

        public bool IsManualActive
        {
            get { lock (_lock) { return _isManualActive; } }
        }

        public bool IsTrialActive
        {
            get { lock (_lock) { return _isActive && _isManualActive && _manualTrialEndsLocal.HasValue; } }
        }

        public bool IsTimerRunning
        {
            get { lock (_lock) { return _timer != null; } }
        }

        public Guid PreviousScheme
        {
            get { lock (_lock) { return _previousScheme; } }
        }

        public Guid QuietScheme
        {
            get { lock (_lock) { return _quietScheme; } }
        }

        public DateTime? SinceLocal
        {
            get { lock (_lock) { return _isActive ? _sinceLocal : (DateTime?)null; } }
        }

        public DateTime? TrialEndsLocal
        {
            get { lock (_lock) { return _isActive && _isManualActive ? _manualTrialEndsLocal : null; } }
        }

        public QuietSettings CurrentSettings
        {
            get { lock (_lock) { return _settings.Clamped(); } }
        }

        public string StateFilePath => _stateFilePath;

        public void RecoverOnStartup()
        {
            bool changed = false;

            lock (_lock)
            {
                try
                {
                    QuietStateRecord saved = ReadStateFile();
                    if (saved != null && saved.Active)
                    {
                        Guid prev = ParseGuidOrEmpty(saved.PreviousScheme);
                        Guid quiet = ParseGuidOrEmpty(saved.QuietScheme);
                        Guid target = (prev != Guid.Empty && _powerApi.SchemeExists(prev))
                            ? prev
                            : PowerPlanGuids.BalancedScheme;

                        _powerApi.SetActiveScheme(target);
                        if (quiet != Guid.Empty)
                        {
                            _powerApi.DeleteScheme(quiet);
                        }
                        Guid savedOverlay = ParseGuidOrEmpty(saved.PreviousOverlay);
                        if (!string.IsNullOrEmpty(saved.PreviousOverlay) && savedOverlay != Guid.Empty)
                        {
                            _powerApi.SetActiveOverlay(savedOverlay);
                        }

                        WriteStateFile(new QuietStateRecord
                        {
                            Active = false,
                            PreviousScheme = string.Empty,
                            QuietScheme = string.Empty,
                            Since = string.Empty,
                            Reason = "startup recovery"
                        });

                        Log("Quiet mode off: startup recovery");
                        changed = true;
                    }
                }
                catch (Exception ex)
                {
                    Log("Quiet mode startup recovery failed: " + ex.Message);
                }

                // Delete any leftover plan named "SideMon Quiet" that is not currently active.
                try
                {
                    Guid active = _powerApi.GetActiveScheme();
                    IReadOnlyList<Guid> schemes = _powerApi.EnumerateSchemes();
                    if (schemes != null)
                    {
                        for (int i = 0; i < schemes.Count; i++)
                        {
                            Guid candidate = schemes[i];
                            if (candidate == active)
                            {
                                continue;
                            }

                            string name = _powerApi.GetFriendlyName(candidate);
                            if (string.Equals(name, QuietPlanFriendlyName, StringComparison.OrdinalIgnoreCase))
                            {
                                _powerApi.DeleteScheme(candidate);
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    Log("Quiet mode leftover plan cleanup failed: " + ex.Message);
                }
            }

            if (changed)
            {
                RaiseStateChanged();
            }
        }

        public void ApplySettings(QuietSettings settings)
        {
            QuietSettings clamped = (settings ?? new QuietSettings()).Clamped();
            bool shouldExit = false;
            bool stateChanged = false;

            lock (_lock)
            {
                bool windowChanged = clamped.StartHour != _settings.StartHour || clamped.EndHour != _settings.EndHour;
                bool limitsChanged = clamped.CpuMaxPercent != _settings.CpuMaxPercent || clamped.TurboOff != _settings.TurboOff;
                bool wasScheduled = _settings.Scheduled;

                _settings = clamped;

                if (!clamped.Scheduled || windowChanged)
                {
                    _suppressedUntilLocal = null;
                }

                if (_isActive && !_isManualActive && !clamped.Scheduled)
                {
                    shouldExit = true;
                }
                else if (_isActive && limitsChanged && _quietScheme != Guid.Empty)
                {
                    try
                    {
                        ApplyLimitsToQuietScheme(_quietScheme, _previousScheme, clamped, isReapply: true);
                        _powerApi.SetActiveScheme(_quietScheme);
                        Log($"Quiet mode updated: cap {clamped.CpuMaxPercent}%, {(clamped.TurboOff ? "turbo off" : "turbo on")}");
                        stateChanged = true;
                    }
                    catch (Exception ex)
                    {
                        Log("Quiet mode reapply failed: " + ex.Message);
                    }
                }
                else if (wasScheduled != clamped.Scheduled || windowChanged)
                {
                    stateChanged = true;
                }

                if (!shouldExit)
                {
                    SyncTimerLocked();
                }
            }

            if (shouldExit)
            {
                ExitQuiet("scheduled mode disabled");
            }
            else if (stateChanged)
            {
                RaiseStateChanged();
            }
        }

        public void SetManual(bool enable)
        {
            if (enable)
            {
                EnterQuiet("manual", isManual: true, trialDuration: null);
            }
            else
            {
                bool wasActive;
                lock (_lock)
                {
                    wasActive = _isActive;
                    DateTime now = _clock();
                    if (_settings.Scheduled && QuietConditions.IsInWindow(now.Hour, _settings.StartHour, _settings.EndHour))
                    {
                        _suppressedUntilLocal = QuietConditions.GetCurrentWindowEnd(now, _settings.StartHour, _settings.EndHour);
                    }
                }

                if (wasActive)
                {
                    ExitQuiet("manual off");
                }
                else
                {
                    lock (_lock) { SyncTimerLocked(); }
                    RaiseStateChanged();
                }
            }
        }

        public void ToggleManual()
        {
            SetManual(!IsActive);
        }

        public void StartTrial(TimeSpan? duration = null, int? overrideCpuMaxPercent = null, bool? overrideTurboOff = null)
        {
            TimeSpan span = duration ?? TimeSpan.FromSeconds(60);
            if (span <= TimeSpan.Zero)
            {
                span = TimeSpan.FromSeconds(60);
            }

            EnterQuiet("trial", isManual: true, trialDuration: span, overrideCpuMaxPercent: overrideCpuMaxPercent, overrideTurboOff: overrideTurboOff);
        }

        public void RestoreOnExit()
        {
            lock (_lock)
            {
                DisposeTimerLocked();
                if (!_isActive)
                {
                    return;
                }
            }

            ExitQuiet("application exiting");
        }

        public void Tick()
        {
            int currentHour;
            bool isActive;
            bool isManual;
            bool isSuppressed;
            bool isTrialExpired;
            double minutesSinceStart;
            QuietSettings settingsSnapshot;
            DateTime now;

            lock (_lock)
            {
                if (_disposed || _tickInFlight)
                {
                    return;
                }

                _tickInFlight = true;
                now = _clock();
                currentHour = now.Hour;
                settingsSnapshot = _settings.Clamped();

                if (_suppressedUntilLocal.HasValue &&
                    (now >= _suppressedUntilLocal.Value || !QuietConditions.IsInWindow(currentHour, settingsSnapshot.StartHour, settingsSnapshot.EndHour)))
                {
                    _suppressedUntilLocal = null;
                }

                isActive = _isActive;
                isManual = _isManualActive;
                isSuppressed = _suppressedUntilLocal.HasValue;
                isTrialExpired = isActive && isManual && _manualTrialEndsLocal.HasValue && now >= _manualTrialEndsLocal.Value;
                minutesSinceStart = isActive ? Math.Max(0, (now - _sinceLocal).TotalMinutes) : 0;
            }

            try
            {
                // The user picked another power plan while quiet: keep it and stop quiet mode.
                if (isActive)
                {
                    Guid quietNow;
                    lock (_lock) { quietNow = _quietScheme; }
                    if (quietNow != Guid.Empty && _powerApi.GetActiveScheme() != quietNow)
                    {
                        ExitQuiet("power plan changed by the user");
                        return;
                    }
                }

                // Trial expiry does not need input/fullscreen/audio checks.
                if (isActive && isManual)
                {
                    if (isTrialExpired)
                    {
                        ExitQuiet("trial ended");
                    }
                    return;
                }

                double idleMinutes = _signals.GetIdleMinutes();
                bool isFullscreen = _signals.IsFullscreenOrPresenting();

                // Check audio LAST, only when the cheaper conditions already hold.
                bool isAudioPlaying = false;
                if (QuietConditions.NeedsAudioCheck(currentHour, idleMinutes, isFullscreen, isActive, isManual, isSuppressed, settingsSnapshot))
                {
                    isAudioPlaying = _signals.IsAudioPlaying();
                }

                QuietDecision decision = QuietConditions.Evaluate(
                    currentHour,
                    idleMinutes,
                    isFullscreen,
                    isAudioPlaying,
                    isActive,
                    minutesSinceStart,
                    isManual,
                    isSuppressed,
                    settingsSnapshot,
                    isTrialExpired);

                if (decision.Action == QuietAction.Enter)
                {
                    EnterQuiet(decision.Reason, isManual: false, trialDuration: null);
                }
                else if (decision.Action == QuietAction.Leave)
                {
                    ExitQuiet(decision.Reason);
                }
            }
            catch (Exception ex)
            {
                Log("Quiet mode tick failed: " + ex.Message);
            }
            finally
            {
                lock (_lock)
                {
                    _tickInFlight = false;
                }
            }
        }

        public string GetStatusSummary()
        {
            lock (_lock)
            {
                DateTime now = _clock();
                QuietSettings s = _settings.Clamped();

                if (_isActive)
                {
                    if (_isManualActive && _manualTrialEndsLocal.HasValue)
                    {
                        int secondsLeft = Math.Max(0, (int)Math.Ceiling((_manualTrialEndsLocal.Value - now).TotalSeconds));
                        return string.Format(CultureInfo.CurrentCulture, Resources.QuietStatusTrial, secondsLeft);
                    }

                    if (_isManualActive)
                    {
                        return Resources.QuietStatusOnManual;
                    }

                    return string.Format(CultureInfo.CurrentCulture, Resources.QuietStatusOnScheduled, _sinceLocal.ToString("HH:mm", CultureInfo.CurrentCulture));
                }

                if (!s.Scheduled)
                {
                    return Resources.QuietStatusOff;
                }

                if (_suppressedUntilLocal.HasValue && now < _suppressedUntilLocal.Value && QuietConditions.IsInWindow(now.Hour, s.StartHour, s.EndHour))
                {
                    return Resources.QuietStatusOff;
                }

                if (!QuietConditions.IsInWindow(now.Hour, s.StartHour, s.EndHour))
                {
                    return string.Format(CultureInfo.CurrentCulture, Resources.QuietStatusWaitingWindow, s.StartHour.ToString("D2", CultureInfo.InvariantCulture) + ":00");
                }

                return string.Format(CultureInfo.CurrentCulture, Resources.QuietStatusWaitingIdle, s.IdleMinutes);
            }
        }

        private void EnterQuiet(string reason, bool isManual, TimeSpan? trialDuration, int? overrideCpuMaxPercent = null, bool? overrideTurboOff = null)
        {
            bool changed = false;

            lock (_lock)
            {
                if (_disposed)
                {
                    return;
                }

                DateTime now = _clock();
                QuietSettings s = _settings.Clamped();
                if (overrideCpuMaxPercent.HasValue)
                {
                    s.CpuMaxPercent = QuietSettings.ClampCpuMaxPercent(overrideCpuMaxPercent.Value);
                }
                if (overrideTurboOff.HasValue)
                {
                    s.TurboOff = overrideTurboOff.Value;
                }

                // Already active: allow switching between scheduled/manual/trial without duplicating another plan.
                if (_isActive)
                {
                    _isManualActive = isManual;
                    _manualTrialEndsLocal = (isManual && trialDuration.HasValue) ? now.Add(trialDuration.Value) : (DateTime?)null;
                    if (isManual)
                    {
                        _suppressedUntilLocal = null;
                    }

                    if ((overrideCpuMaxPercent.HasValue || overrideTurboOff.HasValue) && _quietScheme != Guid.Empty)
                    {
                        try
                        {
                            ApplyLimitsToQuietScheme(_quietScheme, _previousScheme, s, isReapply: true);
                            _powerApi.SetActiveScheme(_quietScheme);
                        }
                        catch (Exception ex)
                        {
                            Log("Quiet mode trial reapply failed: " + ex.Message);
                        }
                    }

                    SyncTimerLocked();
                    changed = true;
                }
                else
                {
                    try
                    {
                        Guid activeScheme = _powerApi.GetActiveScheme();
                        string activeName = _powerApi.GetFriendlyName(activeScheme);
                        Guid previousScheme = IsQuietPlanName(activeName)
                            ? PowerPlanGuids.BalancedScheme
                            : activeScheme;

                        // Windows "Power mode" = Best performance would push the CPU back up, so it is set to
                        // Balanced while quiet and the user's choice is put back afterwards.
                        Guid? previousOverlay = _powerApi.GetActiveOverlay();

                        Guid quietScheme = _powerApi.DuplicateScheme(activeScheme);
                        _powerApi.WriteFriendlyName(quietScheme, QuietPlanFriendlyName);
                        ApplyLimitsToQuietScheme(quietScheme, previousScheme, s, isReapply: false);
                        _powerApi.SetActiveScheme(quietScheme);
                        if (previousOverlay.HasValue && previousOverlay.Value != Guid.Empty)
                        {
                            _powerApi.SetActiveOverlay(Guid.Empty);
                        }

                        _previousOverlay = previousOverlay;
                        _isActive = true;
                        _isManualActive = isManual;
                        _previousScheme = previousScheme;
                        _quietScheme = quietScheme;
                        _sinceLocal = now;
                        _activeReason = reason ?? string.Empty;
                        _manualTrialEndsLocal = (isManual && trialDuration.HasValue) ? now.Add(trialDuration.Value) : (DateTime?)null;
                        if (isManual)
                        {
                            _suppressedUntilLocal = null;
                        }

                        WriteStateFile(new QuietStateRecord
                        {
                            Active = true,
                            PreviousScheme = previousScheme.ToString(),
                            QuietScheme = quietScheme.ToString(),
                            Since = now.ToString("o", CultureInfo.InvariantCulture),
                            Reason = _activeReason,
                            PreviousOverlay = previousOverlay?.ToString() ?? string.Empty
                        });

                        Log($"Quiet mode on: cap {s.CpuMaxPercent}%, {(s.TurboOff ? "turbo off" : "turbo on")}");
                        SyncTimerLocked();
                        changed = true;
                    }
                    catch (Exception ex)
                    {
                        Log("Quiet mode enter failed: " + ex.Message);
                    }
                }
            }

            if (changed)
            {
                RaiseStateChanged();
            }
        }

        private void ExitQuiet(string reason)
        {
            bool changed = false;

            lock (_lock)
            {
                if (!_isActive)
                {
                    SyncTimerLocked();
                    return;
                }

                try
                {
                    Guid target = (_previousScheme != Guid.Empty && _powerApi.SchemeExists(_previousScheme))
                        ? _previousScheme
                        : PowerPlanGuids.BalancedScheme;

                    // Only switch back if the quiet plan is still the active one; if the user picked
                    // another plan meanwhile, keep their choice.
                    Guid activeNow = _powerApi.GetActiveScheme();
                    if (_quietScheme == Guid.Empty || activeNow == _quietScheme)
                    {
                        _powerApi.SetActiveScheme(target);
                    }

                    if (_previousOverlay.HasValue && _previousOverlay.Value != Guid.Empty)
                    {
                        _powerApi.SetActiveOverlay(_previousOverlay.Value);
                    }

                    if (_quietScheme != Guid.Empty)
                    {
                        _powerApi.DeleteScheme(_quietScheme);
                    }
                }
                catch (Exception ex)
                {
                    Log("Quiet mode exit failed: " + ex.Message);
                }
                finally
                {
                    _isActive = false;
                    _isManualActive = false;
                    _manualTrialEndsLocal = null;
                    _quietScheme = Guid.Empty;
                    _previousScheme = Guid.Empty;
                    _previousOverlay = null;
                    _activeReason = string.Empty;

                    try
                    {
                        WriteStateFile(new QuietStateRecord
                        {
                            Active = false,
                            PreviousScheme = string.Empty,
                            QuietScheme = string.Empty,
                            Since = string.Empty,
                            Reason = reason ?? string.Empty
                        });
                    }
                    catch { }

                    Log($"Quiet mode off: {reason}");
                    SyncTimerLocked();
                    changed = true;
                }
            }

            if (changed)
            {
                RaiseStateChanged();
            }
        }

        private void ApplyLimitsToQuietScheme(Guid quietScheme, Guid previousScheme, QuietSettings settings, bool isReapply)
        {
            Guid subgroup = PowerPlanGuids.ProcessorSettingsSubgroup;
            uint cap = (uint)settings.CpuMaxPercent;

            _powerApi.WriteAcValueIndex(quietScheme, subgroup, PowerPlanGuids.ProcThrottleMax, cap);
            _powerApi.WriteDcValueIndex(quietScheme, subgroup, PowerPlanGuids.ProcThrottleMax, cap);

            if (settings.TurboOff)
            {
                _powerApi.WriteAcValueIndex(quietScheme, subgroup, PowerPlanGuids.PerfBoostMode, 0);
                _powerApi.WriteDcValueIndex(quietScheme, subgroup, PowerPlanGuids.PerfBoostMode, 0);
            }
            else if (isReapply)
            {
                uint acBoost = (previousScheme != Guid.Empty ? _powerApi.ReadAcValueIndex(previousScheme, subgroup, PowerPlanGuids.PerfBoostMode) : null) ?? 2;
                uint dcBoost = (previousScheme != Guid.Empty ? _powerApi.ReadDcValueIndex(previousScheme, subgroup, PowerPlanGuids.PerfBoostMode) : null) ?? 2;
                _powerApi.WriteAcValueIndex(quietScheme, subgroup, PowerPlanGuids.PerfBoostMode, acBoost);
                _powerApi.WriteDcValueIndex(quietScheme, subgroup, PowerPlanGuids.PerfBoostMode, dcBoost);
            }
        }

        private static bool IsQuietPlanName(string friendlyName)
        {
            if (string.IsNullOrWhiteSpace(friendlyName))
            {
                return false;
            }

            string trimmed = friendlyName.Trim();
            return string.Equals(trimmed, QuietPlanFriendlyName, StringComparison.OrdinalIgnoreCase)
                || string.Equals(trimmed, LegacyQuietPlanFriendlyName, StringComparison.OrdinalIgnoreCase);
        }

        private void SyncTimerLocked()
        {
            if (_disposed)
            {
                DisposeTimerLocked();
                return;
            }

            bool needTimer = _settings.Scheduled || (_isActive && _isManualActive && _manualTrialEndsLocal.HasValue);
            if (!needTimer)
            {
                DisposeTimerLocked();
                return;
            }

            int desiredInterval;
            if (_isActive && _isManualActive && _manualTrialEndsLocal.HasValue)
            {
                desiredInterval = TrialCheckIntervalMs;
            }
            else if (_isActive)
            {
                desiredInterval = ActiveCheckIntervalMs;
            }
            else
            {
                desiredInterval = IdleCheckIntervalMs;
            }

            if (_timer == null)
            {
                _timerIntervalMs = desiredInterval;
                _timer = new Timer(OnTimerCallback, null, desiredInterval, desiredInterval);
            }
            else if (_timerIntervalMs != desiredInterval)
            {
                _timerIntervalMs = desiredInterval;
                _timer.Change(desiredInterval, desiredInterval);
            }
        }

        private void DisposeTimerLocked()
        {
            if (_timer != null)
            {
                try { _timer.Dispose(); } catch { }
                _timer = null;
                _timerIntervalMs = 0;
            }
        }

        private void OnTimerCallback(object state)
        {
            Tick();
        }

        private QuietStateRecord ReadStateFile()
        {
            if (!File.Exists(_stateFilePath))
            {
                return null;
            }

            string json = File.ReadAllText(_stateFilePath);
            if (string.IsNullOrWhiteSpace(json))
            {
                return null;
            }

            return JsonSerializer.Deserialize<QuietStateRecord>(json);
        }

        private void WriteStateFile(QuietStateRecord record)
        {
            string dir = Path.GetDirectoryName(_stateFilePath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }

            string json = JsonSerializer.Serialize(record, new JsonSerializerOptions { WriteIndented = true });
            string tempPath = _stateFilePath + ".tmp";
            File.WriteAllText(tempPath, json);
            File.Move(tempPath, _stateFilePath, overwrite: true);
        }

        private static Guid ParseGuidOrEmpty(string value)
        {
            return Guid.TryParse(value, out Guid g) ? g : Guid.Empty;
        }

        private void Log(string message)
        {
            try
            {
                _logger?.Invoke(message);
            }
            catch { }
        }

        private void RaiseStateChanged()
        {
            try
            {
                StateChanged?.Invoke(this, EventArgs.Empty);
            }
            catch { }
        }

        public void Dispose()
        {
            lock (_lock)
            {
                _disposed = true;
                DisposeTimerLocked();
            }
        }
    }
}
