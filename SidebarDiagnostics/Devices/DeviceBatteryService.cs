using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using global::Windows.Gaming.Input;
using SidebarDiagnostics.Utilities;

namespace SidebarDiagnostics.Devices
{
    public sealed class SourcePollOutcome
    {
        public string SourceName { get; set; }
        public bool SkippedCooldown { get; set; }
        public string ErrorMessage { get; set; }
        public IReadOnlyList<DeviceBatteryReading> Readings { get; set; } = Array.Empty<DeviceBatteryReading>();
    }

    public sealed class DetailedBatteryPollResult
    {
        public IReadOnlyList<SourcePollOutcome> SourceOutcomes { get; set; } = Array.Empty<SourcePollOutcome>();
        public IReadOnlyList<DeviceBatteryReading> Merged { get; set; } = Array.Empty<DeviceBatteryReading>();
    }

    public sealed class DeviceBatteryService : IDisposable
    {
        public static readonly TimeSpan NormalPollInterval = TimeSpan.FromSeconds(60);
        public static readonly TimeSpan VisiblePanelPollInterval = TimeSpan.FromSeconds(30);
        public static readonly TimeSpan SourceCooldownDuration = TimeSpan.FromMinutes(10);
        private static readonly TimeSpan DeviceChangeDebounce = TimeSpan.FromMilliseconds(1500);

        private static readonly Lazy<DeviceBatteryService> _instance = new Lazy<DeviceBatteryService>(() => new DeviceBatteryService(CreateDefaultSources()));

        public static DeviceBatteryService Instance => _instance.Value;

        private readonly IReadOnlyList<IDeviceBatterySource> _sources;
        private readonly Func<DateTime> _utcNow;
        private readonly Action<string> _logError;
        private readonly ConcurrentDictionary<string, DateTime> _disabledUntilUtc = new ConcurrentDictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);

        private readonly object _stateLock = new object();
        private IReadOnlyList<DeviceBatteryReading> _latestReadings = Array.Empty<DeviceBatteryReading>();
        private readonly Dictionary<string, DeviceBatteryReading> _knownDevices = new Dictionary<string, DeviceBatteryReading>(StringComparer.OrdinalIgnoreCase);

        private readonly SemaphoreSlim _pollSemaphore = new SemaphoreSlim(1, 1);
        private readonly SemaphoreSlim _wakeSignal = new SemaphoreSlim(0, 1);

        private CancellationTokenSource _loopCts;
        private Task _loopTask;
        private CancellationTokenSource _debounceCts;
        private long _snapshotVersion;
        private volatile bool _panelVisible;
        private volatile bool _paused;
        private volatile bool _wgiHooked;
        private volatile bool _disposed;

        public long SnapshotVersion => Volatile.Read(ref _snapshotVersion);

        public bool IsPaused => _paused;

        public event Action<IReadOnlyList<DeviceBatteryReading>> DevicesUpdated;

        public DeviceBatteryService(
            IEnumerable<IDeviceBatterySource> sources,
            Func<DateTime> utcNow = null,
            Action<string> logError = null)
        {
            _sources = (sources ?? Array.Empty<IDeviceBatterySource>())
                .Where(s => s != null)
                .OrderBy(s => s.Priority)
                .ToArray();
            _utcNow = utcNow ?? (() => DateTime.UtcNow);
            _logError = logError ?? ErrorLog.Write;
        }

        public static IReadOnlyList<IDeviceBatterySource> CreateDefaultSources()
        {
            return new IDeviceBatterySource[]
            {
                new PnpDeviceBatterySource(),
                new BleGattBatterySource(),
                new WindowsGamingInputBatterySource(),
                new XInputBatterySource(),
                new HidControllerBatterySource()
            };
        }

        public IReadOnlyList<DeviceBatteryReading> GetSnapshot()
        {
            lock (_stateLock)
            {
                return _latestReadings.Select(r => r.Clone()).ToArray();
            }
        }

        public IReadOnlyList<DeviceBatteryReading> GetKnownDevices()
        {
            lock (_stateLock)
            {
                return _knownDevices.Values
                    .Select(r => r.Clone())
                    .OrderByDescending(r => r.IsConnected)
                    .ThenByDescending(r => r.HasBattery)
                    .ThenBy(r => r.Name ?? string.Empty, StringComparer.CurrentCultureIgnoreCase)
                    .ToArray();
            }
        }

        public void SetPanelVisible(bool visible)
        {
            bool changed = _panelVisible != visible;
            _panelVisible = visible;
            if (changed && visible && !_paused)
            {
                SignalWake();
            }
        }

        public void Pause()
        {
            if (_paused)
            {
                return;
            }

            _paused = true;

            CancellationTokenSource prevCts = Interlocked.Exchange(ref _debounceCts, null);
            try { prevCts?.Cancel(); } catch { }
            try { prevCts?.Dispose(); } catch { }

            SignalWake();
        }

        public void Resume()
        {
            if (!_paused)
            {
                return;
            }

            _paused = false;
            SignalWake();
        }

        public void Start()
        {
            if (_disposed)
            {
                return;
            }

            lock (_stateLock)
            {
                if (_loopTask != null && !_loopTask.IsCompleted)
                {
                    return;
                }

                _loopCts = new CancellationTokenSource();
                // Windows.Gaming.Input activation can block for a long time right after boot
                // (game input services still starting). Never do it on the UI thread or under
                // the state lock: a stuck hookup froze the whole app (no sidebar, no tray menu).
                _loopTask = Task.Run(() =>
                {
                    HookWgiEvents();
                    return RunLoopAsync(_loopCts.Token);
                });
            }
        }

        public void Stop()
        {
            UnhookWgiEvents();

            CancellationTokenSource cts;
            lock (_stateLock)
            {
                cts = _loopCts;
                _loopCts = null;
            }

            try { cts?.Cancel(); } catch { }
            try { cts?.Dispose(); } catch { }
        }

        public void NotifyDeviceChanged()
        {
            if (_disposed || _paused)
            {
                return;
            }

            CancellationTokenSource nextCts = new CancellationTokenSource();
            CancellationTokenSource prevCts = Interlocked.Exchange(ref _debounceCts, nextCts);
            try { prevCts?.Cancel(); } catch { }
            try { prevCts?.Dispose(); } catch { }

            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(DeviceChangeDebounce, nextCts.Token).ConfigureAwait(false);
                    SignalWake();
                }
                catch (OperationCanceledException)
                {
                }
                catch { }
            });
        }

        public async Task<IReadOnlyList<DeviceBatteryReading>> PollNowAsync(CancellationToken cancellationToken = default)
        {
            DetailedBatteryPollResult result = await PollDetailedAsync(cancellationToken).ConfigureAwait(false);
            return result.Merged;
        }

        public async Task<DetailedBatteryPollResult> PollDetailedAsync(CancellationToken cancellationToken = default)
        {
            await _pollSemaphore.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var context = new DeviceBatteryPollContext();
                var allRaw = new List<DeviceBatteryReading>();
                var outcomes = new List<SourcePollOutcome>();
                DateTime now = _utcNow();

                foreach (IDeviceBatterySource source in _sources)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    if (_disabledUntilUtc.TryGetValue(source.Name, out DateTime disabledUntil) && now < disabledUntil)
                    {
                        outcomes.Add(new SourcePollOutcome
                        {
                            SourceName = source.Name,
                            SkippedCooldown = true
                        });
                        continue;
                    }

                    try
                    {
                        IReadOnlyList<DeviceBatteryReading> list = await source.PollAsync(context, cancellationToken).ConfigureAwait(false);
                        IReadOnlyList<DeviceBatteryReading> safeList = list ?? Array.Empty<DeviceBatteryReading>();
                        allRaw.AddRange(safeList);
                        outcomes.Add(new SourcePollOutcome
                        {
                            SourceName = source.Name,
                            Readings = safeList
                        });
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        _disabledUntilUtc[source.Name] = _utcNow().Add(SourceCooldownDuration);
                        string sanitizedMsg = DeviceBatteryIdentity.SanitizeLogText(ex.Message);
                        _logError?.Invoke(string.Format(
                            "DeviceBatteryService: source '{0}' disabled for 10 minutes after {1}: {2}",
                            source.Name,
                            ex.GetType().Name,
                            sanitizedMsg));

                        outcomes.Add(new SourcePollOutcome
                        {
                            SourceName = source.Name,
                            ErrorMessage = ex.GetType().Name + ": " + sanitizedMsg
                        });
                    }
                }

                IReadOnlyList<DeviceBatteryReading> merged = DeviceBatteryMerger.Merge(allRaw);
                UpdateSnapshot(merged);

                return new DetailedBatteryPollResult
                {
                    SourceOutcomes = outcomes,
                    Merged = merged
                };
            }
            finally
            {
                _pollSemaphore.Release();
            }
        }

        private void UpdateSnapshot(IReadOnlyList<DeviceBatteryReading> merged)
        {
            IReadOnlyList<DeviceBatteryReading> snapshotCopy;

            lock (_stateLock)
            {
                var connectedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                foreach (DeviceBatteryReading reading in merged)
                {
                    if (reading.IsConnected)
                    {
                        connectedIds.Add(reading.Id);
                    }
                    _knownDevices[reading.Id] = reading.Clone();
                }

                foreach (KeyValuePair<string, DeviceBatteryReading> kv in _knownDevices)
                {
                    if (!connectedIds.Contains(kv.Key))
                    {
                        kv.Value.IsConnected = false;
                        kv.Value.IsCharging = false;
                    }
                }

                _latestReadings = merged.Select(r => r.Clone()).ToArray();
                Interlocked.Increment(ref _snapshotVersion);
                snapshotCopy = _latestReadings.Select(r => r.Clone()).ToArray();
            }

            Action<IReadOnlyList<DeviceBatteryReading>> handler = DevicesUpdated;
            if (handler != null)
            {
                try
                {
                    handler(snapshotCopy);
                }
                catch (Exception ex)
                {
                    _logError?.Invoke("DeviceBatteryService: subscriber error: " + DeviceBatteryIdentity.SanitizeLogText(ex.Message));
                }
            }
        }

        private async Task RunLoopAsync(CancellationToken cancellationToken)
        {
            // Small initial delay so startup UI renders smoothly before first PnP/BLE poll.
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            while (!cancellationToken.IsCancellationRequested)
            {
                if (_paused)
                {
                    try
                    {
                        await _wakeSignal.WaitAsync(Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                    continue;
                }

                try
                {
                    await PollNowAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logError?.Invoke("DeviceBatteryService loop error: " + DeviceBatteryIdentity.SanitizeLogText(ex.Message));
                }

                if (_paused)
                {
                    continue;
                }

                TimeSpan interval = _panelVisible ? VisiblePanelPollInterval : NormalPollInterval;
                try
                {
                    await _wakeSignal.WaitAsync(interval, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }

        private void SignalWake()
        {
            try
            {
                if (_wakeSignal.CurrentCount == 0)
                {
                    _wakeSignal.Release();
                }
            }
            catch { }
        }

        private void HookWgiEvents()
        {
            if (_wgiHooked)
            {
                return;
            }

            try
            {
                RawGameController.RawGameControllerAdded += OnWgiControllerChanged;
                RawGameController.RawGameControllerRemoved += OnWgiControllerChanged;
                Gamepad.GamepadAdded += OnWgiGamepadChanged;
                Gamepad.GamepadRemoved += OnWgiGamepadChanged;
                _wgiHooked = true;
            }
            catch
            {
                // Best-effort: polling still works if WGI events cannot be registered.
            }
        }

        private void UnhookWgiEvents()
        {
            if (!_wgiHooked)
            {
                return;
            }

            _wgiHooked = false;
            try
            {
                RawGameController.RawGameControllerAdded -= OnWgiControllerChanged;
                RawGameController.RawGameControllerRemoved -= OnWgiControllerChanged;
                Gamepad.GamepadAdded -= OnWgiGamepadChanged;
                Gamepad.GamepadRemoved -= OnWgiGamepadChanged;
            }
            catch { }
        }

        private void OnWgiControllerChanged(object sender, RawGameController e)
        {
            NotifyDeviceChanged();
        }

        private void OnWgiGamepadChanged(object sender, Gamepad e)
        {
            NotifyDeviceChanged();
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            Stop();

            CancellationTokenSource debounce = Interlocked.Exchange(ref _debounceCts, null);
            try { debounce?.Cancel(); } catch { }
            try { debounce?.Dispose(); } catch { }

            _pollSemaphore.Dispose();
            _wakeSignal.Dispose();
        }
    }
}
