using System;
using System.Collections.Generic;
using System.Linq;
using SidebarDiagnostics.Devices;
using SidebarDiagnostics.Framework;

namespace SidebarDiagnostics.Monitoring
{
    public class DeviceMetric : BaseMetric
    {
        public DeviceMetric(string deviceId, string label, DeviceKind kind, int lowBatteryAlert, bool hideDisconnected)
            : base(MetricKey.BatteryLevel, DataType.Percent, label, round: true, alertValue: 0)
        {
            DeviceId = deviceId;
            _lowBatteryAlert = lowBatteryAlert;
            _hideDisconnected = hideDisconnected;
            _kind = kind;
            _kindGlyph = DeviceBatteryIdentity.GetGlyphForKind(kind);

            ApplyReading(null);
        }

        public string DeviceId { get; }

        private DeviceKind _kind;
        private string _kindGlyph;
        private bool _isCharging;
        private bool _isConnected;
        private double _rowOpacity = 1.0d;
        private readonly int _lowBatteryAlert;
        private readonly bool _hideDisconnected;

        public DeviceKind Kind
        {
            get { return _kind; }
            private set
            {
                if (_kind == value) return;
                _kind = value;
                NotifyPropertyChanged("Kind");
                KindGlyph = DeviceBatteryIdentity.GetGlyphForKind(value);
            }
        }

        public string KindGlyph
        {
            get { return _kindGlyph; }
            private set
            {
                if (string.Equals(_kindGlyph, value, StringComparison.Ordinal)) return;
                _kindGlyph = value;
                NotifyPropertyChanged("KindGlyph");
            }
        }

        public bool IsCharging
        {
            get { return _isCharging; }
            private set
            {
                if (_isCharging == value) return;
                _isCharging = value;
                NotifyPropertyChanged("IsCharging");
            }
        }

        public bool IsConnected
        {
            get { return _isConnected; }
            private set
            {
                if (_isConnected == value) return;
                _isConnected = value;
                NotifyPropertyChanged("IsConnected");
            }
        }

        public double RowOpacity
        {
            get { return _rowOpacity; }
            private set
            {
                if (Math.Abs(_rowOpacity - value) < 0.001d) return;
                _rowOpacity = value;
                NotifyPropertyChanged("RowOpacity");
            }
        }

        public void ApplyReading(DeviceBatteryReading reading)
        {
            if (reading != null && reading.IsConnected)
            {
                if (reading.Kind != DeviceKind.Other)
                {
                    Kind = reading.Kind;
                }

                IsConnected = true;
                RowOpacity = 1.0d;
                IsVisible = true;
                IsCharging = reading.IsCharging == true;

                if (reading.HasBattery && reading.LevelUncertain)
                {
                    // the device's sources contradict each other (e.g. third-party battery pack):
                    // no bar and no low-battery alert rather than a confident wrong number
                    Value = 0;
                    nValue = 0;
                    Append = string.Empty;
                    Text = Resources.DeviceBatteryUncertain;
                    IsAlert = false;
                }
                else if (reading.HasBattery && reading.EffectivePercent.HasValue)
                {
                    int pct = reading.EffectivePercent.Value;
                    Value = pct;
                    nValue = pct;
                    Append = "%";
                    Text = DeviceBatteryIdentity.FormatBatteryText(reading.Percent, reading.CoarseLevel);
                    IsAlert = _lowBatteryAlert > 0 && !IsCharging && pct <= _lowBatteryAlert;
                }
                else
                {
                    Value = 0;
                    nValue = 0;
                    Append = string.Empty;
                    Text = Resources.DeviceNoBatteryInfo;
                    IsAlert = false;
                }
            }
            else
            {
                IsConnected = false;
                IsCharging = false;
                IsAlert = false;
                RowOpacity = 0.5d;
                Value = 0;
                nValue = 0;
                Append = string.Empty;
                Text = Resources.DeviceDisconnected;
                IsVisible = !_hideDisconnected;
            }
        }
    }

    public class DeviceMonitor : BaseMonitor
    {
        // 24x24 stroke-outline Bluetooth glyph matching the other sidebar panel icons
        public const string IconPathData = "M7 7l10 10-5 5V2l5 5L7 17";

        private readonly DeviceMetric[] _deviceMetrics;
        private readonly bool _subscribed;
        private long _lastSnapshotVersion = -1;
        private bool _disposed;

        public DeviceMonitor(DeviceMetric[] metrics, bool subscribeToService = true)
            : base("Devices", Resources.Devices, showName: false)
        {
            _deviceMetrics = metrics ?? Array.Empty<DeviceMetric>();
            Metrics = _deviceMetrics.Cast<iMetric>().ToArray();
            _subscribed = subscribeToService;

            if (subscribeToService)
            {
                _lastSnapshotVersion = DeviceBatteryService.Instance.SnapshotVersion;
                ApplySnapshot(DeviceBatteryService.Instance.GetSnapshot());
                DeviceBatteryService.Instance.DevicesUpdated += OnDevicesUpdated;
                DeviceBatteryService.Instance.SetPanelVisible(true);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (!_disposed)
            {
                if (disposing && _subscribed)
                {
                    DeviceBatteryService.Instance.DevicesUpdated -= OnDevicesUpdated;
                    DeviceBatteryService.Instance.SetPanelVisible(false);
                }

                _disposed = true;
            }

            base.Dispose(disposing);
        }

        public override void Update()
        {
            if (!_subscribed)
            {
                if (Sparkline != null)
                {
                    RecordSparklineSample();
                }
                return;
            }

            long version = DeviceBatteryService.Instance.SnapshotVersion;
            if (version == _lastSnapshotVersion)
            {
                if (Sparkline != null)
                {
                    RecordSparklineSample();
                }
                return;
            }

            _lastSnapshotVersion = version;
            ApplySnapshot(DeviceBatteryService.Instance.GetSnapshot());
            if (Sparkline != null)
            {
                RecordSparklineSample();
            }
        }

        protected override SparklineHistory CreateSparklineHistory()
        {
            return new SparklineHistory(
                isDualSeries: false,
                isPercentScale: true,
                labelMode: SparklineLabelMode.Percent,
                unitSuffix: "%");
        }

        protected override void RecordSparklineSample()
        {
            SparklineHistory history = Sparkline;
            if (history == null || _deviceMetrics == null || _deviceMetrics.Length == 0)
            {
                return;
            }

            for (int i = 0; i < _deviceMetrics.Length; i++)
            {
                DeviceMetric m = _deviceMetrics[i];
                if (m != null && m.IsVisible && m.HasBar)
                {
                    double pct = m.BarPercent;
                    history.Push(pct, pct, m.IsAlert);
                    return;
                }
            }
        }

        private void OnDevicesUpdated(IReadOnlyList<DeviceBatteryReading> snapshot)
        {
            if (_disposed)
            {
                return;
            }

            _lastSnapshotVersion = DeviceBatteryService.Instance.SnapshotVersion;
            ApplySnapshot(snapshot);
        }

        public void ApplySnapshot(IReadOnlyList<DeviceBatteryReading> snapshot)
        {
            int snapshotCount = snapshot?.Count ?? 0;

            // One physical device = one row. When two saved entries point at the same reading (an
            // older Gaming.Input id plus the Bluetooth id it now merges into), the entry whose id IS
            // the reading's primary id keeps it; the other is treated as not connected.
            var claimedByPrimary = new HashSet<DeviceBatteryReading>();
            for (int j = 0; j < snapshotCount; j++)
            {
                DeviceBatteryReading r = snapshot[j];
                if (r == null) continue;
                for (int i = 0; i < _deviceMetrics.Length; i++)
                {
                    if (string.Equals(_deviceMetrics[i].DeviceId, r.Id, StringComparison.OrdinalIgnoreCase)) { claimedByPrimary.Add(r); break; }
                }
            }
            var claimedBySecondary = new HashSet<DeviceBatteryReading>();

            for (int i = 0; i < _deviceMetrics.Length; i++)
            {
                DeviceMetric metric = _deviceMetrics[i];
                DeviceBatteryReading match = null;

                // Match the saved device by its id OR any merge key: the same controller can be
                // reported under a different primary id (Bluetooth address, container, Gaming.Input,
                // XInput) depending on which sources answered this poll. Prefer a connected match.
                for (int j = 0; j < snapshotCount; j++)
                {
                    DeviceBatteryReading candidate = snapshot[j];
                    if (candidate == null || !ReadingMatches(candidate, metric.DeviceId))
                    {
                        continue;
                    }

                    bool isPrimary = string.Equals(candidate.Id, metric.DeviceId, StringComparison.OrdinalIgnoreCase);
                    if (!isPrimary && (claimedByPrimary.Contains(candidate) || claimedBySecondary.Contains(candidate)))
                    {
                        continue;
                    }

                    if (match == null || (!match.IsConnected && candidate.IsConnected))
                    {
                        match = candidate;
                    }
                }

                if (match != null && !string.Equals(match.Id, metric.DeviceId, StringComparison.OrdinalIgnoreCase))
                {
                    claimedBySecondary.Add(match);
                }

                metric.ApplyReading(match);
            }

            RefreshHasVisibleContent();
        }

        private static bool ReadingMatches(DeviceBatteryReading reading, string deviceId)
        {
            if (string.IsNullOrEmpty(deviceId))
            {
                return false;
            }

            if (string.Equals(reading.Id, deviceId, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (reading.MergeKeys != null)
            {
                foreach (string key in reading.MergeKeys)
                {
                    if (string.Equals(key, deviceId, StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        public static HardwareConfig[] DiscoverDevices()
        {
            IReadOnlyList<DeviceBatteryReading> known = DeviceBatteryService.Instance.GetKnownDevices();
            if (known == null || known.Count == 0)
            {
                return Array.Empty<HardwareConfig>();
            }

            return known
                .Select(d => new HardwareConfig
                {
                    ID = d.Id,
                    Name = d.Name,
                    ActualName = d.Name,
                    Enabled = false,
                    Status = FormatSettingsStatus(d)
                })
                .ToArray();
        }

        public static string FormatSettingsStatus(DeviceBatteryReading reading)
        {
            if (reading == null || !reading.IsConnected)
            {
                return Resources.DeviceDisconnected;
            }

            if (!reading.HasBattery)
            {
                return Resources.DeviceNoBatteryInfo;
            }

            if (reading.LevelUncertain)
            {
                return Resources.DeviceBatteryUncertain;
            }

            string pct = DeviceBatteryIdentity.FormatBatteryText(reading.Percent, reading.CoarseLevel);
            if (reading.IsCharging == true)
            {
                return pct + " \u26A1";
            }

            return pct;
        }

        public static iMonitor[] GetInstances(HardwareConfig[] hardwareConfig, ConfigParam[] parameters)
        {
            if (hardwareConfig == null || hardwareConfig.Length == 0)
            {
                return Array.Empty<iMonitor>();
            }

            int lowAlert = parameters != null && parameters.Any(p => p.Key == ParamKey.DeviceLowBatteryAlert)
                ? parameters.GetValue<int>(ParamKey.DeviceLowBatteryAlert)
                : 20;

            bool hideDisconnected = parameters == null ||
                !parameters.Any(p => p.Key == ParamKey.DeviceHideDisconnected) ||
                parameters.GetValue<bool>(ParamKey.DeviceHideDisconnected);

            IReadOnlyList<DeviceBatteryReading> known = DeviceBatteryService.Instance.GetKnownDevices();
            Dictionary<string, DeviceBatteryReading> knownById = new Dictionary<string, DeviceBatteryReading>(StringComparer.OrdinalIgnoreCase);
            foreach (DeviceBatteryReading r in known)
            {
                if (r != null && !string.IsNullOrEmpty(r.Id))
                {
                    knownById[r.Id] = r;
                }
            }

            DeviceMetric[] metrics = hardwareConfig
                .Where(h => h != null && h.Enabled && !string.IsNullOrWhiteSpace(h.ID))
                .OrderByDescending(h => h.Order)
                .ThenBy(h => h.Name ?? h.ActualName ?? string.Empty, StringComparer.CurrentCultureIgnoreCase)
                .Select(h =>
                {
                    knownById.TryGetValue(h.ID, out DeviceBatteryReading match);
                    string label = !string.IsNullOrWhiteSpace(h.Name) ? h.Name : (h.ActualName ?? match?.Name ?? "Device");
                    DeviceKind kind = match != null ? match.Kind : DeviceBatteryIdentity.ClassifyKind(label);
                    return new DeviceMetric(h.ID, label, kind, lowAlert, hideDisconnected);
                })
                .ToArray();

            if (metrics.Length == 0)
            {
                return Array.Empty<iMonitor>();
            }

            return new iMonitor[]
            {
                new DeviceMonitor(metrics)
            };
        }
    }
}
