using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Threading;
using System.Windows.Media;
using LibreHardwareMonitor.Hardware;
using SidebarDiagnostics.Framework;

namespace SidebarDiagnostics.Monitoring
{
    [Serializable]
    public enum MonitorType : byte
    {
        CPU,
        RAM,
        GPU,
        HD,
        Network,
        Motherboard,
        Battery,
        AIUsage,
        Fans,
        Devices
    }

    public class MonitorConfig : INotifyPropertyChanged, ICloneable
    {
        public void NotifyPropertyChanged(string propertyName)
        {
            if (PropertyChanged == null)
            {
                return;
            }

            UiNotify.Post(this, propertyName, () =>
            {
                var _h = PropertyChanged;
                if (_h != null) _h(this, new PropertyChangedEventArgs(propertyName));
            });
        }

        public event PropertyChangedEventHandler PropertyChanged;

        public MonitorConfig Clone()
        {
            MonitorConfig _clone = (MonitorConfig)MemberwiseClone();
            _clone.PropertyChanged = null;
            _clone.Hardware = _clone.Hardware.Select(h => h.Clone()).ToArray();
            _clone.Params = _clone.Params.Select(p => p.Clone()).ToArray();

            // Metrics must be deep-copied too: without this the Settings dialog's
            // working copy shares the same MetricConfig objects as the live settings,
            // so ticking a metric checkbox mutates Settings.Instance immediately and
            // Cancel can't undo it (and any later Settings.Save, e.g. from auto-fit,
            // silently persists the abandoned change).
            if (_clone.Metrics != null)
            {
                _clone.Metrics = _clone.Metrics.Select(m => m.Clone()).ToArray();
            }

            if (_clone.HardwareOC != null)
            {
                _clone.HardwareOC = new ObservableCollection<HardwareConfig>(_clone.HardwareOC.Select(h => h.Clone()));
            }

            return _clone;
        }

        object ICloneable.Clone()
        {
            return Clone();
        }

        private MonitorType _type { get; set; }

        public MonitorType Type
        {
            get
            {
                return _type;
            }
            set
            {
                _type = value;

                TagParams();

                NotifyPropertyChanged("Type");
            }
        }

        private bool _enabled { get; set; }

        public bool Enabled
        {
            get
            {
                return _enabled;
            }
            set
            {
                _enabled = value;

                NotifyPropertyChanged("Enabled");
            }
        }

        private bool _showGraph { get; set; } = false;

        [JsonPropertyName("ShowGraph")]
        public bool ShowGraph
        {
            get
            {
                return _showGraph;
            }
            set
            {
                if (_showGraph == value)
                {
                    return;
                }

                _showGraph = value;

                NotifyPropertyChanged("ShowGraph");
            }
        }

        private byte _order { get; set; }

        public byte Order
        {
            get
            {
                return _order;
            }
            set
            {
                _order = value;

                NotifyPropertyChanged("Order");
            }
        }

        private HardwareConfig[] _hardware { get; set; }

        public HardwareConfig[] Hardware
        {
            get
            {
                return _hardware;
            }
            set
            {
                _hardware = value;

                NotifyPropertyChanged("Hardware");
            }
        }

        private ObservableCollection<HardwareConfig> _hardwareOC { get; set; }

        [JsonIgnore]
        public ObservableCollection<HardwareConfig> HardwareOC
        {
            get
            {
                return _hardwareOC;
            }
            set
            {
                _hardwareOC = value;

                NotifyPropertyChanged("HardwareOC");
            }
        }

        private MetricConfig[] _metrics { get; set; }

        public MetricConfig[] Metrics
        {
            get
            {
                return _metrics;
            }
            set
            {
                _metrics = value;

                NotifyPropertyChanged("Metrics");
            }
        }

        private ConfigParam[] _params { get; set; }

        public ConfigParam[] Params
        {
            get
            {
                return _params;
            }
            set
            {
                _params = value;

                TagParams();

                NotifyPropertyChanged("Params");
                NotifyPropertyChanged("DisplayParams");
            }
        }

        [JsonIgnore]
        public ConfigParam[] DisplayParams
        {
            get
            {
                if (_params == null || _params.Length == 0)
                {
                    return Array.Empty<ConfigParam>();
                }

                return _params.Where(p => p != null && !ConfigParam.IsQuietModeKey(p.Key)).ToArray();
            }
        }

        // lets a parameter word its label for the monitor it belongs to
        // ("Show adapter names" on Network instead of a generic "Show hardware names")
        private void TagParams()
        {
            if (_params == null)
            {
                return;
            }

            foreach (ConfigParam _p in _params)
            {
                if (_p != null)
                {
                    _p.Owner = _type;
                }
            }
        }

        [JsonIgnore]
        public string Name
        {
            get
            {
                return Type.GetDescription();
            }
        }

        public static MonitorConfig[] CheckConfig(MonitorConfig[] config)
        {
            MonitorConfig[] _default = Default;

            if (config == null)
            {
                return _default;
            }

            config = (
                from def in _default
                join rec in config on def.Type equals rec.Type into merged
                from newrec in merged.DefaultIfEmpty(def)
                select newrec
                ).ToArray();

            foreach (MonitorConfig _record in config)
            {
                MonitorConfig _defaultRecord = _default.FirstOrDefault(d => d.Type == _record.Type) ?? _default[0];

                if (_record.Hardware == null)
                {
                    _record.Hardware = _defaultRecord.Hardware;
                }

                if (_record.Metrics == null)
                {
                    _record.Metrics = _defaultRecord.Metrics;
                }
                else
                {
                    _record.Metrics = (
                        from def in _defaultRecord.Metrics
                        join metric in _record.Metrics on def.Key equals metric.Key into merged
                        from newmetric in merged.DefaultIfEmpty(def)
                        select newmetric
                        ).ToArray();
                }

                if (_record.Params == null)
                {
                    _record.Params = _defaultRecord.Params;
                }
                else
                {
                    _record.Params = (
                        from def in _defaultRecord.Params
                        join param in _record.Params on def.Key equals param.Key into merged
                        from newparam in merged.DefaultIfEmpty(def)
                        select newparam
                        ).ToArray();
                }
            }

            return config;
        }

        public static MonitorConfig[] Default
        {
            get
            {
                return new MonitorConfig[10]
                {
                    new MonitorConfig()
                    {
                        Type = MonitorType.CPU,
                        Enabled = true,
                        Order = 5,
                        Hardware = new HardwareConfig[0],
                        Metrics = new MetricConfig[6]
                        {
                            new MetricConfig(MetricKey.CPUClock, true),
                            new MetricConfig(MetricKey.CPUTemp, true),
                            new MetricConfig(MetricKey.CPUVoltage, true),
                            new MetricConfig(MetricKey.CPUFan, true),
                            new MetricConfig(MetricKey.CPULoad, true),
                            new MetricConfig(MetricKey.CPUCoreLoad, true)
                        },
                        Params = new ConfigParam[14]
                        {
                            ConfigParam.Defaults.HardwareNames,
                            ConfigParam.Defaults.RoundAll,
                            ConfigParam.Defaults.AllCoreClocks,
                            ConfigParam.Defaults.UseGHz,
                            ConfigParam.Defaults.UseFahrenheit,
                            ConfigParam.Defaults.TempAlert,
                            ConfigParam.Defaults.UseWatts,
                            ConfigParam.Defaults.ShowFanRPM,
                            ConfigParam.Defaults.QuietScheduled,
                            ConfigParam.Defaults.QuietStartHour,
                            ConfigParam.Defaults.QuietEndHour,
                            ConfigParam.Defaults.QuietIdleMinutes,
                            ConfigParam.Defaults.QuietCpuMaxPercent,
                            ConfigParam.Defaults.QuietTurboOff
                        }
                    },
                    new MonitorConfig()
                    {
                        Type = MonitorType.RAM,
                        Enabled = true,
                        Order = 4,
                        Hardware = new HardwareConfig[0],
                        Metrics = new MetricConfig[5]
                        {
                            new MetricConfig(MetricKey.RAMClock, true),
                            new MetricConfig(MetricKey.RAMVoltage, true),
                            new MetricConfig(MetricKey.RAMLoad, true),
                            new MetricConfig(MetricKey.RAMUsed, true),
                            new MetricConfig(MetricKey.RAMFree, true)
                        },
                        Params = new ConfigParam[2]
                        {
                            ConfigParam.Defaults.NoHardwareNames,
                            ConfigParam.Defaults.RoundAll
                        }
                    },
                    new MonitorConfig()
                    {
                        Type = MonitorType.GPU,
                        Enabled = true,
                        Order = 3,
                        Hardware = new HardwareConfig[0],
                        Metrics = new MetricConfig[7]
                        {
                            new MetricConfig(MetricKey.GPUCoreClock, true),
                            new MetricConfig(MetricKey.GPUVRAMClock, true),
                            new MetricConfig(MetricKey.GPUCoreLoad, true),
                            new MetricConfig(MetricKey.GPUVRAMLoad, true),
                            new MetricConfig(MetricKey.GPUVoltage, true),
                            new MetricConfig(MetricKey.GPUTemp, true),
                            new MetricConfig(MetricKey.GPUFan, true)
                        },
                        Params = new ConfigParam[8]
                        {
                            ConfigParam.Defaults.HardwareNames,
                            ConfigParam.Defaults.RoundAll,
                            ConfigParam.Defaults.UseGHz,
                            ConfigParam.Defaults.UseFahrenheit,
                            ConfigParam.Defaults.TempAlert,
                            ConfigParam.Defaults.UseWatts,
                            ConfigParam.Defaults.ShowVRAMGB,
                            new ConfigParam() { Key = ParamKey.ShowFanRPM, Value = false }
                        }
                    },
                    new MonitorConfig()
                    {
                        Type = MonitorType.HD,
                        Enabled = true,
                        Order = 2,
                        Hardware = new HardwareConfig[0],
                        Metrics = new MetricConfig[6]
                        {
                            new MetricConfig(MetricKey.DriveLoadBar, true),
                            new MetricConfig(MetricKey.DriveLoad, true),
                            new MetricConfig(MetricKey.DriveUsed, true),
                            new MetricConfig(MetricKey.DriveFree, true),
                            new MetricConfig(MetricKey.DriveRead, true),
                            new MetricConfig(MetricKey.DriveWrite, true)
                        },
                        Params = new ConfigParam[2]
                        {
                            ConfigParam.Defaults.RoundAll,
                            ConfigParam.Defaults.UsedSpaceAlert
                        }
                    },
                    new MonitorConfig()
                    {
                        Type = MonitorType.Network,
                        Enabled = true,
                        Order = 1,
                        Hardware = new HardwareConfig[0],
                        Metrics = new MetricConfig[4]
                        {
                            new MetricConfig(MetricKey.NetworkIP, true),
                            new MetricConfig(MetricKey.NetworkExtIP, false),
                            new MetricConfig(MetricKey.NetworkIn, true),
                            new MetricConfig(MetricKey.NetworkOut, true)
                        },
                        Params = new ConfigParam[5]
                        {
                            ConfigParam.Defaults.HardwareNames,
                            ConfigParam.Defaults.RoundAll,
                            ConfigParam.Defaults.UseBytes,
                            ConfigParam.Defaults.BandwidthInAlert,
                            ConfigParam.Defaults.BandwidthOutAlert
                        }
                    },
                    new MonitorConfig()
                    {
                        Type = MonitorType.Motherboard,
                        Enabled = true,
                        Order = 7,
                        Hardware = new HardwareConfig[0],
                        Metrics = new MetricConfig[3]
                        {
                            new MetricConfig(MetricKey.MotherboardTemp, true),
                            new MetricConfig(MetricKey.MotherboardFan, true),
                            new MetricConfig(MetricKey.MotherboardVoltage, false)
                        },
                        Params = new ConfigParam[4]
                        {
                            ConfigParam.Defaults.HardwareNames,
                            ConfigParam.Defaults.RoundAll,
                            ConfigParam.Defaults.UseFahrenheit,
                            ConfigParam.Defaults.TempAlert
                        }
                    },
                    new MonitorConfig()
                    {
                        Type = MonitorType.Fans,
                        Enabled = false,
                        Order = 6,
                        Hardware = new HardwareConfig[0],
                        Metrics = new MetricConfig[0],
                        Params = new ConfigParam[4]
                        {
                            ConfigParam.Defaults.NoHardwareNames,
                            ConfigParam.Defaults.RoundAll,
                            ConfigParam.Defaults.HideStoppedFans,
                            ConfigParam.Defaults.ShowFanControl
                        }
                    },
                    new MonitorConfig()
                    {
                        Type = MonitorType.Battery,
                        Enabled = true,
                        Order = 0,
                        Hardware = new HardwareConfig[0],
                        Metrics = new MetricConfig[4]
                        {
                            new MetricConfig(MetricKey.BatteryLevel, true),
                            new MetricConfig(MetricKey.BatteryTimeRemaining, true),
                            new MetricConfig(MetricKey.BatteryRate, false),
                            new MetricConfig(MetricKey.BatteryVoltage, false)
                        },
                        Params = new ConfigParam[2]
                        {
                            ConfigParam.Defaults.HardwareNames,
                            ConfigParam.Defaults.RoundAll
                        }
                    },
                    new MonitorConfig()
                    {
                        Type = MonitorType.AIUsage,
                        // the card stays hidden until a provider is ticked in
                        // Settings > Monitors > AI CLI Usage; every provider starts off
                        Enabled = true,
                        Order = 0,
                        Hardware = new HardwareConfig[0],
                        Metrics = new MetricConfig[3]
                        {
                            new MetricConfig(MetricKey.UsageFiveHour, true),
                            new MetricConfig(MetricKey.UsageWeekly, true),
                            new MetricConfig(MetricKey.UsageMonthly, true)
                        },
                        // no "Show hardware names": usage cards always show the service name
                        Params = new ConfigParam[4]
                        {
                            ConfigParam.Defaults.RoundAll,
                            ConfigParam.Defaults.UsageAlert,
                            ConfigParam.Defaults.ShowSignInButton,
                            ConfigParam.Defaults.ShowProviderIcon
                        }
                    },
                    new MonitorConfig()
                    {
                        Type = MonitorType.Devices,
                        Enabled = false,
                        Order = 0,
                        Hardware = new HardwareConfig[0],
                        Metrics = new MetricConfig[0],
                        Params = new ConfigParam[3]
                        {
                            ConfigParam.Defaults.DeviceAskOnConnect,
                            ConfigParam.Defaults.DeviceLowBatteryAlert,
                            ConfigParam.Defaults.DeviceHideDisconnected
                        }
                    }
                };
            }
        }
    }

    public class UsageBarToggle : INotifyPropertyChanged
    {
        private readonly HardwareConfig _owner;

        public UsageBarToggle(HardwareConfig owner, string key, string label)
        {
            _owner = owner;
            Key = key;
            Label = label;
        }

        public string Key { get; }

        public string Label { get; }

        public bool IsOn
        {
            get
            {
                return _owner.HiddenBars == null || Array.IndexOf(_owner.HiddenBars, Key) < 0;
            }
            set
            {
                if (IsOn == value) return;
                var _list = new List<string>(_owner.HiddenBars ?? new string[0]);
                if (value) _list.Remove(Key); else _list.Add(Key);
                _owner.HiddenBars = _list.Count == 0 ? null : _list.ToArray();
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("IsOn"));
            }
        }

        public event PropertyChangedEventHandler PropertyChanged;
    }

    public class HardwareMetricToggle : INotifyPropertyChanged
    {
        private readonly HardwareConfig _owner;
        private readonly MetricConfig[] _globalMetrics;

        public HardwareMetricToggle(HardwareConfig owner, MetricConfig globalMetric, MetricConfig[] globalMetrics)
        {
            _owner = owner;
            GlobalMetric = globalMetric;
            _globalMetrics = globalMetrics;
        }

        public MetricConfig GlobalMetric { get; }

        public MetricKey Key => GlobalMetric.Key;

        public string Name => GlobalMetric.Name;

        public bool IsOverridden => _owner.HasMetricOverride(Key);

        public bool IsOn
        {
            get { return _owner.IsMetricEnabled(Key, _globalMetrics); }
            set
            {
                if (IsOn == value)
                {
                    return;
                }

                _owner.SetMetricOverride(Key, value, _globalMetrics);
                Refresh();
            }
        }

        public void Refresh()
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsOn)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsOverridden)));
        }

        public event PropertyChangedEventHandler PropertyChanged;
    }

    public class HardwareConfig : INotifyPropertyChanged, ICloneable
    {
        public void NotifyPropertyChanged(string propertyName)
        {
            if (PropertyChanged == null)
            {
                return;
            }

            UiNotify.Post(this, propertyName, () =>
            {
                var _h = PropertyChanged;
                if (_h != null) _h(this, new PropertyChangedEventArgs(propertyName));
            });
        }

        public event PropertyChangedEventHandler PropertyChanged;

        public HardwareConfig Clone()
        {
            HardwareConfig clone = (HardwareConfig)MemberwiseClone();
            clone.PropertyChanged = null;
            if (_metricOverrides != null)
            {
                clone._metricOverrides = new Dictionary<string, bool>(_metricOverrides, StringComparer.OrdinalIgnoreCase);
            }
            clone._metricToggles = null;
            return clone;
        }

        object ICloneable.Clone()
        {
            return Clone();
        }

        private string _id { get; set; }

        public string ID
        {
            get
            {
                return _id;
            }
            set
            {
                _id = value;

                NotifyPropertyChanged("ID");
            }
        }

        private string _name { get; set; }

        public string Name
        {
            get
            {
                return _name;
            }
            set
            {
                _name = value;

                NotifyPropertyChanged("Name");
            }
        }

        private string _actualName { get; set; }

        public string ActualName
        {
            get
            {
                return _actualName;
            }
            set
            {
                _actualName = value;

                NotifyPropertyChanged("ActualName");
            }
        }

        private bool _enabled { get; set; } = true;

        public bool Enabled
        {
            get
            {
                return _enabled;
            }
            set
            {
                _enabled = value;

                NotifyPropertyChanged("Enabled");
            }
        }

        // live detection text shown next to AI CLI providers in Settings; never saved
        private string _status { get; set; }

        [JsonIgnore]
        public string Status
        {
            get
            {
                return _status;
            }
            set
            {
                if (string.Equals(_status, value, StringComparison.Ordinal))
                {
                    return;
                }

                _status = value;

                NotifyPropertyChanged("Status");
            }
        }

        // default ON: SideMon keeps the Claude login fresh by letting the Claude CLI renew it
        // (stored under a new name so the old opt-in "false" from 4.5.x does not carry over)
        private bool _autoRenew { get; set; } = true;

        [JsonPropertyName("AutoRefreshLogin")]
        public bool AutoRenew
        {
            get { return _autoRenew; }
            set { if (_autoRenew == value) return; _autoRenew = value; NotifyPropertyChanged("AutoRenew"); }
        }

        private string _renewStatus { get; set; }

        [System.Text.Json.Serialization.JsonIgnore]
        public string RenewStatus
        {
            get { return _renewStatus; }
            set { if (_renewStatus == value) return; _renewStatus = value; NotifyPropertyChanged("RenewStatus"); }
        }

        private string _customPath { get; set; }

        // optional per-provider credentials path (AI CLI Usage only); null = defaults
        public string CustomPath
        {
            get
            {
                return _customPath;
            }
            set
            {
                if (string.Equals(_customPath, value, StringComparison.Ordinal))
                {
                    return;
                }

                _customPath = value;

                NotifyPropertyChanged("CustomPath");
            }
        }

        private string[] _hiddenBars { get; set; } = null;

        // AI CLI Usage only: bars of this provider the user switched off (UsageMonitor.BarKey)
        public string[] HiddenBars
        {
            get
            {
                return _hiddenBars;
            }
            set
            {
                _hiddenBars = value;

                NotifyPropertyChanged("HiddenBars");
            }
        }

        // Settings only: one checkbox per bar the provider reported in its last poll
        [JsonIgnore]
        public System.Collections.ObjectModel.ObservableCollection<UsageBarToggle> Bars { get; set; }

        private bool? _showExtra { get; set; } = null;

        // optional per-provider flag (AI CLI Usage only); null/true = show all bars, false = hide secondary bars
        public bool? ShowExtra
        {
            get
            {
                return _showExtra;
            }
            set
            {
                if (_showExtra == value)
                {
                    return;
                }

                _showExtra = value;

                NotifyPropertyChanged("ShowExtra");
            }
        }

        private bool _showAccount { get; set; } = false;

        // AI CLI Usage only: show signed-in account under provider name on the sidebar (default off)
        [JsonPropertyName("ShowAccount")]
        public bool ShowAccount
        {
            get
            {
                return _showAccount;
            }
            set
            {
                if (_showAccount == value)
                {
                    return;
                }

                _showAccount = value;

                NotifyPropertyChanged("ShowAccount");
            }
        }

        private string _accountStatus { get; set; }

        // live "Signed in as ..." caption shown in Settings; never saved
        [JsonIgnore]
        public string AccountStatus
        {
            get
            {
                return _accountStatus;
            }
            set
            {
                if (string.Equals(_accountStatus, value, StringComparison.Ordinal))
                {
                    return;
                }

                _accountStatus = value;

                NotifyPropertyChanged("AccountStatus");
            }
        }

        private byte _order { get; set; } = 0;

        public byte Order
        {
            get
            {
                return _order;
            }
            set
            {
                _order = value;

                NotifyPropertyChanged("Order");
            }
        }

        // Fans monitor only: whether this sensor was reading > 0 RPM at discovery time; never saved
        [JsonIgnore]
        internal bool IsSpinning { get; set; }

        private double _maxRpm { get; set; } = 0d;

        // Fans monitor only: highest RPM seen for this fan (persisted, updated at most once a minute)
        [JsonPropertyName("MaxRpm")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public double MaxRpm
        {
            get
            {
                return _maxRpm;
            }
            set
            {
                if (double.IsNaN(value) || double.IsInfinity(value) || value < 0d)
                {
                    value = 0d;
                }

                if (_maxRpm == value)
                {
                    return;
                }

                _maxRpm = value;

                NotifyPropertyChanged("MaxRpm");
            }
        }

        private bool _dismissed { get; set; } = false;

        // Devices monitor only: set true when the user chooses "Never for this device" on the first-connect prompt
        [JsonPropertyName("Dismissed")]
        public bool Dismissed
        {
            get
            {
                return _dismissed;
            }
            set
            {
                if (_dismissed == value)
                {
                    return;
                }

                _dismissed = value;

                NotifyPropertyChanged("Dismissed");
            }
        }

        private Dictionary<string, bool> _metricOverrides;

        // Optional per-hardware metric overrides (MetricKey name -> enabled); null = follow monitor's global metrics
        [JsonPropertyName("MetricOverrides")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public Dictionary<string, bool> MetricOverrides
        {
            get
            {
                return _metricOverrides;
            }
            set
            {
                _metricOverrides = (value != null && value.Count > 0)
                    ? new Dictionary<string, bool>(value, StringComparer.OrdinalIgnoreCase)
                    : null;

                NotifyPropertyChanged("MetricOverrides");
                NotifyPropertyChanged("HasMetricOverrides");
            }
        }

        [JsonIgnore]
        public bool HasMetricOverrides => _metricOverrides != null && _metricOverrides.Count > 0;

        private ObservableCollection<HardwareMetricToggle> _metricToggles;

        // Settings UI only: per-hardware metric toggle chips (generic, wired for Network now)
        [JsonIgnore]
        public ObservableCollection<HardwareMetricToggle> MetricToggles
        {
            get { return _metricToggles; }
            set
            {
                _metricToggles = value;
                NotifyPropertyChanged("MetricToggles");
                NotifyPropertyChanged("HasMetricToggles");
            }
        }

        [JsonIgnore]
        public bool HasMetricToggles => _metricToggles != null && _metricToggles.Count > 0;

        public bool HasMetricOverride(MetricKey key)
        {
            return _metricOverrides != null && _metricOverrides.ContainsKey(key.ToString());
        }

        public bool IsMetricEnabled(MetricKey key, MetricConfig[] globalMetrics)
        {
            if (_metricOverrides != null && _metricOverrides.TryGetValue(key.ToString(), out bool overridden))
            {
                return overridden;
            }

            return globalMetrics != null && globalMetrics.IsEnabled(key);
        }

        public MetricConfig[] ResolveMetrics(MetricConfig[] globalMetrics)
        {
            if (globalMetrics == null || globalMetrics.Length == 0)
            {
                return Array.Empty<MetricConfig>();
            }

            if (_metricOverrides == null || _metricOverrides.Count == 0)
            {
                return globalMetrics;
            }

            MetricConfig[] resolved = new MetricConfig[globalMetrics.Length];
            for (int i = 0; i < globalMetrics.Length; i++)
            {
                MetricConfig g = globalMetrics[i];
                resolved[i] = new MetricConfig(g.Key, IsMetricEnabled(g.Key, globalMetrics));
            }

            return resolved;
        }

        public bool HasAnyEffectiveMetric(MetricConfig[] globalMetrics)
        {
            if (globalMetrics == null || globalMetrics.Length == 0)
            {
                return false;
            }

            for (int i = 0; i < globalMetrics.Length; i++)
            {
                if (IsMetricEnabled(globalMetrics[i].Key, globalMetrics))
                {
                    return true;
                }
            }

            return false;
        }

        public void SetMetricOverride(MetricKey key, bool enabled, MetricConfig[] globalMetrics)
        {
            string keyName = key.ToString();
            bool globalValue = globalMetrics != null && globalMetrics.IsEnabled(key);

            Dictionary<string, bool> next = _metricOverrides != null
                ? new Dictionary<string, bool>(_metricOverrides, StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

            if (enabled == globalValue)
            {
                next.Remove(keyName);
            }
            else
            {
                next[keyName] = enabled;
            }

            MetricOverrides = next.Count > 0 ? next : null;
        }

        public void ResetMetricOverrides()
        {
            if (_metricOverrides == null)
            {
                return;
            }

            MetricOverrides = null;
            RefreshMetricToggles();
        }

        public void PopulateMetricToggles(MetricConfig[] globalMetrics)
        {
            if (globalMetrics == null || globalMetrics.Length == 0)
            {
                MetricToggles = null;
                return;
            }

            var toggles = new ObservableCollection<HardwareMetricToggle>();
            for (int i = 0; i < globalMetrics.Length; i++)
            {
                toggles.Add(new HardwareMetricToggle(this, globalMetrics[i], globalMetrics));
            }

            MetricToggles = toggles;
        }

        public void RefreshMetricToggles()
        {
            if (_metricToggles == null)
            {
                return;
            }

            for (int i = 0; i < _metricToggles.Count; i++)
            {
                _metricToggles[i].Refresh();
            }
        }
    }

    public class MetricConfig : INotifyPropertyChanged, ICloneable
    {
        public MetricConfig() { }

        public MetricConfig(MetricKey key, bool enabled)
        {
            Key = key;
            Enabled = enabled;
        }

        public void NotifyPropertyChanged(string propertyName)
        {
            if (PropertyChanged == null)
            {
                return;
            }

            UiNotify.Post(this, propertyName, () =>
            {
                var _h = PropertyChanged;
                if (_h != null) _h(this, new PropertyChangedEventArgs(propertyName));
            });
        }

        public event PropertyChangedEventHandler PropertyChanged;

        public MetricConfig Clone()
        {
            MetricConfig clone = (MetricConfig)MemberwiseClone();
            clone.PropertyChanged = null;
            return clone;
        }

        object ICloneable.Clone()
        {
            return Clone();
        }

        private MetricKey _key { get; set; }

        public MetricKey Key
        {
            get
            {
                return _key;
            }
            set
            {
                _key = value;

                NotifyPropertyChanged("Key");
            }
        }

        private bool _enabled { get; set; }

        public bool Enabled
        {
            get
            {
                return _enabled;
            }
            set
            {
                if (_enabled == value)
                {
                    return;
                }

                _enabled = value;

                NotifyPropertyChanged("Enabled");
            }
        }

        [JsonIgnore]
        public string Name
        {
            get
            {
                return Key.GetFullName();
            }
        }
    }

    [Serializable]
    public enum MetricKey : byte
    {
        CPUClock = 0,
        CPUTemp = 1,
        CPUVoltage = 2,
        CPUFan = 3,
        CPULoad = 4,
        CPUCoreLoad = 5,

        RAMClock = 6,
        RAMVoltage = 7,
        RAMLoad = 8,
        RAMUsed = 9,
        RAMFree = 10,

        GPUCoreClock = 11,
        GPUVRAMClock = 12,
        GPUCoreLoad = 13,
        GPUVRAMLoad = 14,
        GPUVoltage = 15,
        GPUTemp = 16,
        GPUFan = 17,

        NetworkIP = 26,
        NetworkExtIP = 27,
        NetworkIn = 18,
        NetworkOut = 19,

        DriveLoadBar = 20,
        DriveLoad = 21,
        DriveUsed = 22,
        DriveFree = 23,
        DriveRead = 24,
        DriveWrite = 25,

        MotherboardTemp = 28,
        MotherboardFan = 29,
        MotherboardVoltage = 30,

        BatteryLevel = 31,
        BatteryVoltage = 32,
        BatteryRate = 33,
        BatteryTimeRemaining = 34,

        UsageStatus = 35,
        UsageFiveHour = 36,
        UsageWeekly = 37,
        UsageMonthly = 38
    }
}
