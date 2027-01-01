using System;
using System.Linq;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Reflection;
using System.Windows;
using SidebarDiagnostics.Utilities;
using SidebarDiagnostics.Monitoring;
using SidebarDiagnostics.Windows;
using SidebarDiagnostics.Framework;

namespace SidebarDiagnostics.Models
{
    public enum SettingsApplyMode : byte
    {
        None = 0,
        LiveAppearance = 1,
        PositionAndHotkeys = 2,
        SeamlessReset = 3,
        SeamlessReload = 4
    }

    public sealed class MappedScalarProperty
    {
        public string Name { get; }
        public PropertyInfo SettingsProperty { get; }
        public PropertyInfo ModelProperty { get; }

        internal MappedScalarProperty(string name, PropertyInfo settingsProperty, PropertyInfo modelProperty)
        {
            Name = name;
            SettingsProperty = settingsProperty;
            ModelProperty = modelProperty;
        }

        public void CopyToModel(Framework.Settings source, SettingsModel target)
        {
            ModelProperty.SetValue(target, SettingsProperty.GetValue(source));
        }

        public void CopyToSettings(SettingsModel source, Framework.Settings target)
        {
            SettingsProperty.SetValue(target, ModelProperty.GetValue(source));
        }
    }

    public class SettingsModel : INotifyPropertyChanged
    {
        // Single list of plain scalar settings (bool, int, double, string, enum) copied 1:1
        // between Framework.Settings and SettingsModel. Non-trivial settings (ScreenIndex
        // fallback, Culture, UIScale/PreferredUIScale/MaxUIScale, RunAtStartup, background
        // mode flags GlassBackground/AutoBGColor, FontSetting/FontOption, DateSetting,
        // MonitorConfig/HardwareOC, Hotkeys, and live statuses) remain explicit.
        public static readonly string[] SimpleMappedPropertyNames = new string[]
        {
            nameof(DockEdge),
            nameof(AutoFitScale),
            nameof(XOffset),
            nameof(YOffset),
            nameof(PollingInterval),
            nameof(UseAppBar),
            nameof(AlwaysTop),
            nameof(ClickThrough),
            nameof(ShowTrayIcon),
            nameof(SidebarWidth),
            nameof(BGColor),
            nameof(BGOpacity),
            nameof(GlassBlurAmount),
            nameof(GlassScope),
            nameof(AppTheme),
            nameof(BlurAmount),
            nameof(BlurStrength),
            nameof(BlurWidth),
            nameof(FeatherDirection),
            nameof(FeatherSize),
            nameof(TextAlign),
            nameof(ContentVerticalAlign),
            nameof(ShowFpsOverlay),
            nameof(FpsOverlayCorner),
            nameof(FpsOverlayOpacity),
            nameof(SidebarTheme),
            nameof(ThemeStyle),
            nameof(TextShadow),
            nameof(UseCardStyle),
            nameof(ShowAccentBars),
            nameof(AccentBarStyle),
            nameof(AccentColor),
            nameof(FontColor),
            nameof(AlertFontColor),
            nameof(AlertBlink),
            nameof(CollapseMenuBar),
            nameof(InitiallyHidden),
            nameof(ShowMachineName),
            nameof(ShowClock),
            nameof(Clock24HR)
        };

        public static readonly MappedScalarProperty[] SimpleMappedProperties = BuildSimpleMappings();

        private static MappedScalarProperty[] BuildSimpleMappings()
        {
            Type _settingsType = typeof(Framework.Settings);
            Type _modelType = typeof(SettingsModel);
            List<MappedScalarProperty> _list = new List<MappedScalarProperty>(SimpleMappedPropertyNames.Length);

            foreach (string _name in SimpleMappedPropertyNames)
            {
                PropertyInfo _sp = _settingsType.GetProperty(_name, BindingFlags.Public | BindingFlags.Instance);
                PropertyInfo _mp = _modelType.GetProperty(_name, BindingFlags.Public | BindingFlags.Instance);

                if (_sp == null || _mp == null || !_sp.CanRead || !_sp.CanWrite || !_mp.CanRead || !_mp.CanWrite || _sp.PropertyType != _mp.PropertyType)
                {
                    throw new InvalidOperationException("SettingsModel simple mapping mismatch for property: " + _name);
                }

                _list.Add(new MappedScalarProperty(_name, _sp, _mp));
            }

            return _list.ToArray();
        }

        public void LoadSimpleSettings(Framework.Settings source)
        {
            foreach (MappedScalarProperty _prop in SimpleMappedProperties)
            {
                _prop.CopyToModel(source, this);
            }
        }

        public void SaveSimpleSettings(Framework.Settings target)
        {
            foreach (MappedScalarProperty _prop in SimpleMappedProperties)
            {
                _prop.CopyToSettings(this, target);
            }
        }

        public SettingsModel(Sidebar sidebar)
        {
            DockEdgeItems = new DockItem[2]
            {
                new DockItem() { Text = Resources.SettingsDockLeft, Value = DockEdge.Left },
                new DockItem() { Text = Resources.SettingsDockRight, Value = DockEdge.Right }
            };

            Monitor[] _monitors = Monitor.GetMonitors();

            ScreenItems = _monitors.Select((s, i) => new ScreenItem() { Index = i, Text = string.Format("#{0}", i + 1) }).ToArray();

            if (Framework.Settings.Instance.ScreenIndex < _monitors.Length)
            {
                ScreenIndex = Framework.Settings.Instance.ScreenIndex;
            }
            else
            {
                ScreenIndex = _monitors.Select((s, i) => new { s, i }).FirstOrDefault(x => x.s.IsPrimary)?.i ?? 0;
            }

            CultureItems = Utilities.Culture.GetAll();
            Culture = Framework.Settings.Instance.Culture;

            TextAlignItems = new TextAlignItem[2]
            {
                new TextAlignItem() { Text = Resources.SettingsTextAlignLeft, Value = TextAlign.Left },
                new TextAlignItem() { Text = Resources.SettingsTextAlignRight, Value = TextAlign.Right }
            };

            ContentVerticalAlignItems = new VerticalAlignItem[3]
            {
                new VerticalAlignItem() { Text = Resources.SettingsUiVerticalAlignTop, Value = System.Windows.VerticalAlignment.Top },
                new VerticalAlignItem() { Text = Resources.SettingsUiVerticalAlignMiddle, Value = System.Windows.VerticalAlignment.Center },
                new VerticalAlignItem() { Text = Resources.SettingsUiVerticalAlignBottom, Value = System.Windows.VerticalAlignment.Bottom }
            };

            OverlayCornerItems = new OverlayCornerItem[4]
            {
                new OverlayCornerItem() { Text = Resources.SettingsUiCornerTopLeft, Value = OverlayCorner.TopLeft },
                new OverlayCornerItem() { Text = Resources.SettingsUiCornerTopRight, Value = OverlayCorner.TopRight },
                new OverlayCornerItem() { Text = Resources.SettingsUiCornerBottomLeft, Value = OverlayCorner.BottomLeft },
                new OverlayCornerItem() { Text = Resources.SettingsUiCornerBottomRight, Value = OverlayCorner.BottomRight }
            };

            FontSettingItems = new FontSetting[5]
            {
                FontSetting.x10,
                FontSetting.x12,
                FontSetting.x14,
                FontSetting.x16,
                FontSetting.x18
            };

            FontFamilyItems = SidebarFonts.All;

            DateSettingItems = DateSetting.GetDropdownItems();

            QuietHourItems = Enumerable.Range(0, 24)
                .Select(h => new QuietHourItem { Value = h, Text = h.ToString("D2", System.Globalization.CultureInfo.InvariantCulture) + ":00" })
                .ToArray();

            LoadSimpleSettings(Framework.Settings.Instance);

            UIScale = Framework.Settings.Instance.PreferredUIScale > 0d ? Framework.Settings.Instance.PreferredUIScale : Framework.Settings.Instance.UIScale;
            MaxUIScale = Framework.Settings.Instance.MaxUIScale;
            RunAtStartup = Framework.Settings.Instance.RunAtStartup;
            PawnIODriverInstalled = PawnIO.IsInstalled;
            AutoBGColor = Framework.Settings.Instance.AutoBGColor;
            GlassBackground = Framework.Settings.Instance.GlassBackground;
            RTSSDetected = SidebarDiagnostics.Overlay.RTSSReader.IsAvailable;
            FontSetting = Framework.Settings.Instance.FontSetting;
            FontOption = FontFamilyItems.FirstOrDefault(f => string.Equals(f.Name, Framework.Settings.Instance.FontFamilyName, StringComparison.OrdinalIgnoreCase)) ?? FontFamilyItems[0];
            InitDateSetting(Framework.Settings.Instance.DateSetting);

            ObservableCollection<MonitorConfig> _config = new ObservableCollection<MonitorConfig>(Framework.Settings.Instance.MonitorConfig.Select(c => c.Clone()).OrderByDescending(c => c.Order));

            if (sidebar.Ready && sidebar.Model?.MonitorManager != null)
            {
                foreach (MonitorConfig _record in _config)
                {
                    bool _isFansFirstSetup = _record.Type == MonitorType.Fans && (_record.Hardware == null || _record.Hardware.Length == 0);

                    if (sidebar.Model.MonitorManager.TryGetHardwareCached(_record.Type, out HardwareConfig[] _discovered))
                    {
                        _record.HardwareOC = BuildMergedHardwareCollection(_record, _discovered, _record.Hardware);

                        if (_isFansFirstSetup)
                        {
                            if (_record.Enabled)
                            {
                                foreach (HardwareConfig _fan in _record.HardwareOC)
                                {
                                    if (_fan.IsSpinning)
                                    {
                                        _fan.Enabled = true;
                                    }
                                }
                            }
                            else
                            {
                                _fansNeedsFirstEnableDefaults = true;
                            }
                        }
                    }
                    else
                    {
                        // Offline probe not cached yet: show saved hardware immediately so Settings opens
                        // without blocking the UI thread, and fill in when the background probe completes.
                        _record.HardwareOC = BuildFallbackHardwareCollection(_record);
                        _pendingOfflineTypes.TryAdd(_record.Type, 0);

                        if (_isFansFirstSetup)
                        {
                            _fansPendingFirstSetup = true;
                            if (!_record.Enabled)
                            {
                                _fansNeedsFirstEnableDefaults = true;
                            }
                        }
                    }
                }
            }
            else
            {
                // sidebar still loading: show the saved hardware list so Apply keeps it
                foreach (MonitorConfig _record in _config)
                {
                    if (_record.HardwareOC == null)
                    {
                        _record.HardwareOC = BuildFallbackHardwareCollection(_record);
                    }
                }
            }

            MonitorConfig = _config;
            SelectedMonitorConfig = _config.FirstOrDefault(c => c.Enabled) ?? _config.FirstOrDefault();

            if (!_pendingOfflineTypes.IsEmpty && sidebar.Ready && sidebar.Model?.MonitorManager != null)
            {
                MonitorManager.OfflineHardwareCached += OnOfflineHardwareCached;
                sidebar.Model.MonitorManager.StartOfflineHardwarePrewarm();

                // Catch any type that finished caching between TryGetHardwareCached and subscribing.
                foreach (MonitorType _pendingType in _pendingOfflineTypes.Keys.ToArray())
                {
                    if (MonitorManager.TryGetCachedOfflineHardware(_pendingType, out _))
                    {
                        RefreshPendingHardware(_pendingType);
                    }
                }
            }

            if (Framework.Settings.Instance.Hotkeys != null)
            {
                ToggleKey = Framework.Settings.Instance.Hotkeys.FirstOrDefault(k => k.Action == Hotkey.KeyAction.Toggle);
                ShowKey = Framework.Settings.Instance.Hotkeys.FirstOrDefault(k => k.Action == Hotkey.KeyAction.Show);
                HideKey = Framework.Settings.Instance.Hotkeys.FirstOrDefault(k => k.Action == Hotkey.KeyAction.Hide);
                ReloadKey = Framework.Settings.Instance.Hotkeys.FirstOrDefault(k => k.Action == Hotkey.KeyAction.Reload);
                CloseKey = Framework.Settings.Instance.Hotkeys.FirstOrDefault(k => k.Action == Hotkey.KeyAction.Close);
                CycleEdgeKey = Framework.Settings.Instance.Hotkeys.FirstOrDefault(k => k.Action == Hotkey.KeyAction.CycleEdge);
                CycleScreenKey = Framework.Settings.Instance.Hotkeys.FirstOrDefault(k => k.Action == Hotkey.KeyAction.CycleScreen);
                ReserveSpaceKey = Framework.Settings.Instance.Hotkeys.FirstOrDefault(k => k.Action == Hotkey.KeyAction.ReserveSpace);
            }

            _initialMonitorConfigJson = SerializeMonitorConfig(BuildNormalizedMonitorConfig());
            _initialNonQuietMonitorConfigJson = SerializeMonitorConfigWithoutQuietParams(BuildNormalizedMonitorConfig());
            _nonTextShadowChanged = false;
            _nonLiveVisualChanged = false;
            _monitorConfigTouched = false;
            IsChanged = false;
            CaptureCurrentThemeSnapshot();
            _initialized = true;
            NotifyThemeLayoutUiState();

            _quietStatusText = QuietMode.QuietModeService.Instance.GetStatusSummary();
            QuietMode.QuietModeService.Instance.StateChanged += QuietMode_StateChanged;
        }

        // Settings that apply LIVE on the existing Sidebar with zero reload and zero sensor teardown.
        public static readonly string[] LiveAppearancePropertyNames = new string[]
        {
            nameof(BGColor),
            nameof(AutoBGColor),
            nameof(BGOpacity),
            nameof(GlassBackground),
            nameof(GlassBlurAmount),
            nameof(GlassScope),
            nameof(AppTheme),
            nameof(ThemeStyle),
            nameof(UseCardStyle),
            nameof(ShowAccentBars),
            nameof(AccentBarStyle),
            nameof(AccentColor),
            nameof(FontColor),
            nameof(AlertFontColor),
            nameof(AlertBlink),
            nameof(TextShadow),
            nameof(FontSetting),
            nameof(FontOption),
            nameof(TextAlign),
            nameof(ContentVerticalAlign),
            nameof(DateSetting),
            nameof(Clock24HR),
            nameof(ShowClock),
            nameof(ShowMachineName),
            nameof(AlwaysTop),
            nameof(ClickThrough),
            nameof(CollapseMenuBar),
            nameof(ShowTrayIcon),
            nameof(ShowFpsOverlay),
            nameof(FpsOverlayCorner),
            nameof(FpsOverlayOpacity),
            nameof(RunAtStartup),
            nameof(InitiallyHidden)
        };

        // Settings that still require repositioning or a seamless reload/reset.
        public static readonly string[] ReloadRequiredPropertyNames = new string[]
        {
            nameof(Culture),
            nameof(SidebarTheme),
            nameof(MonitorConfig),
            nameof(PollingInterval),
            nameof(ScreenIndex),
            nameof(DockEdge),
            nameof(UseAppBar),
            nameof(SidebarWidth),
            nameof(XOffset),
            nameof(YOffset),
            nameof(UIScale),
            nameof(AutoFitScale),
            "Hotkeys"
        };

        private MonitorConfig[] BuildNormalizedMonitorConfig()
        {
            MonitorConfig[] _config = MonitorConfig.Select(c => c.Clone()).ToArray();

            for (int i = 0; i < _config.Length; i++)
            {
                // HardwareOC is null when Settings was opened while the sidebar was still
                // loading/reloading (sidebar.Ready == false): keep the saved hardware list
                // instead of crashing on Apply (ArgumentNullException 'source').
                // Always clone HardwareConfig elements so normalizing Order/Name never mutates
                // live HardwareOC items or fires Child_PropertyChanged.
                HardwareConfig[] _hardware = _config[i].HardwareOC != null
                    ? _config[i].HardwareOC.Select(h => h.Clone()).ToArray()
                    : (_config[i].Hardware != null ? _config[i].Hardware.Select(h => h.Clone()).ToArray() : new HardwareConfig[0]);

                for (int v = 0; v < _hardware.Length; v++)
                {
                    _hardware[v].Order = Convert.ToByte(_hardware.Length - v);

                    if (string.IsNullOrEmpty(_hardware[v].Name) || string.Equals(_hardware[v].Name, _hardware[v].ActualName, StringComparison.Ordinal))
                    {
                        _hardware[v].Name = null;
                    }
                }

                if (_config[i].Type == MonitorType.Fans && !_config[i].Enabled && _fansNeedsFirstEnableDefaults && !_fansHardwareTouched)
                {
                    // Fans has never been enabled or customized yet; keep Hardware empty so the
                    // first-enable spinning-fan defaults still run when the user later turns Fans on.
                    _hardware = new HardwareConfig[0];
                }

                _config[i].Hardware = _hardware;
                _config[i].HardwareOC = null;

                _config[i].Order = Convert.ToByte(_config.Length - i);
            }

            return _config;
        }

        private static string SerializeMonitorConfig(MonitorConfig[] config)
        {
            try
            {
                return System.Text.Json.JsonSerializer.Serialize(config, Framework.Settings.JsonOptions);
            }
            catch
            {
                return string.Empty;
            }
        }

        private static string SerializeMonitorConfigWithoutQuietParams(MonitorConfig[] config)
        {
            try
            {
                if (config == null)
                {
                    return string.Empty;
                }

                MonitorConfig[] stripped = config.Select(c =>
                {
                    MonitorConfig copy = c.Clone();
                    if (copy.Params != null)
                    {
                        copy.Params = copy.Params.Where(p => p != null && !ConfigParam.IsQuietModeKey(p.Key)).ToArray();
                    }
                    return copy;
                }).ToArray();

                return System.Text.Json.JsonSerializer.Serialize(stripped, Framework.Settings.JsonOptions);
            }
            catch
            {
                return string.Empty;
            }
        }

        private Hotkey[] BuildHotkeysArray()
        {
            List<Hotkey> _hotkeys = new List<Hotkey>();

            if (ToggleKey != null) _hotkeys.Add(ToggleKey);
            if (ShowKey != null) _hotkeys.Add(ShowKey);
            if (HideKey != null) _hotkeys.Add(HideKey);
            if (ReloadKey != null) _hotkeys.Add(ReloadKey);
            if (CloseKey != null) _hotkeys.Add(CloseKey);
            if (CycleEdgeKey != null) _hotkeys.Add(CycleEdgeKey);
            if (CycleScreenKey != null) _hotkeys.Add(CycleScreenKey);
            if (ReserveSpaceKey != null) _hotkeys.Add(ReserveSpaceKey);

            return _hotkeys.ToArray();
        }

        private static bool HotkeysEqual(Hotkey[] a, Hotkey[] b)
        {
            a = a ?? Array.Empty<Hotkey>();
            b = b ?? Array.Empty<Hotkey>();
            if (a.Length != b.Length)
            {
                return false;
            }

            for (int i = 0; i < a.Length; i++)
            {
                if (a[i].Action != b[i].Action ||
                    a[i].VirtualKey != b[i].VirtualKey ||
                    a[i].AltMod != b[i].AltMod ||
                    a[i].CtrlMod != b[i].CtrlMod ||
                    a[i].ShiftMod != b[i].ShiftMod ||
                    a[i].WinMod != b[i].WinMod)
                {
                    return false;
                }
            }

            return true;
        }

        public SettingsApplyMode GetApplyMode(Framework.Settings current)
        {
            if (current == null)
            {
                return SettingsApplyMode.SeamlessReload;
            }

            // Full seamless reload (re-templates Classic <-> Modern or reloads localized resources + Settings UI)
            if (!string.Equals(Culture, current.Culture, StringComparison.Ordinal) ||
                SidebarTheme != current.SidebarTheme)
            {
                return SettingsApplyMode.SeamlessReload;
            }

            // Sensor/monitor graph rebuild (behind seamless bitmap overlay crossfade)
            // Quiet-mode params apply live to QuietModeService without rebuilding hardware monitors.
            bool monitorConfigChanged = _monitorConfigTouched &&
                !string.Equals(SerializeMonitorConfigWithoutQuietParams(BuildNormalizedMonitorConfig()), _initialNonQuietMonitorConfigJson, StringComparison.Ordinal);

            if (monitorConfigChanged || PollingInterval != current.PollingInterval)
            {
                return SettingsApplyMode.SeamlessReset;
            }

            // AppBar docking / monitor / width / scale / global hotkeys (re-binds without LHM teardown)
            double savedScale = current.PreferredUIScale > 0d ? current.PreferredUIScale : current.UIScale;
            if (ScreenIndex != current.ScreenIndex ||
                DockEdge != current.DockEdge ||
                UseAppBar != current.UseAppBar ||
                SidebarWidth != current.SidebarWidth ||
                XOffset != current.XOffset ||
                YOffset != current.YOffset ||
                AutoFitScale != current.AutoFitScale ||
                Math.Abs(Math.Round(UIScale, 2) - Math.Round(savedScale, 2)) > 0.001d ||
                !HotkeysEqual(BuildHotkeysArray(), current.Hotkeys))
            {
                return SettingsApplyMode.PositionAndHotkeys;
            }

            // Appearance-only / clock / date / overlay / chrome changes -> LIVE apply with ZERO reload
            string newFontFamily = FontOption != null ? FontOption.Name : SidebarFonts.DefaultName;
            string curFontFamily = string.IsNullOrEmpty(current.FontFamilyName) ? SidebarFonts.DefaultName : current.FontFamilyName;
            DateSetting curDate = current.DateSetting ?? DateSetting.Short;
            DateSetting newDate = DateSetting ?? DateSetting.Short;
            FontSetting curFont = current.FontSetting ?? FontSetting.x14;
            FontSetting newFont = FontSetting ?? FontSetting.x14;

            bool liveChanged =
                !string.Equals(BGColor, current.BGColor, StringComparison.OrdinalIgnoreCase) ||
                AutoBGColor != current.AutoBGColor ||
                Math.Abs(BGOpacity - current.BGOpacity) > 0.0001d ||
                GlassBackground != current.GlassBackground ||
                Math.Abs(GlassBlurAmount - current.GlassBlurAmount) > 0.0001d ||
                GlassScope != current.GlassScope ||
                AppTheme != current.AppTheme ||
                ThemeStyle != current.ThemeStyle ||
                UseCardStyle != current.UseCardStyle ||
                ShowAccentBars != current.ShowAccentBars ||
                AccentBarStyle != current.AccentBarStyle ||
                !string.Equals(AccentColor, current.AccentColor, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(FontColor, current.FontColor, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(AlertFontColor, current.AlertFontColor, StringComparison.OrdinalIgnoreCase) ||
                AlertBlink != current.AlertBlink ||
                TextShadow != current.TextShadow ||
                !newFont.Equals(curFont) ||
                !string.Equals(newFontFamily, curFontFamily, StringComparison.OrdinalIgnoreCase) ||
                TextAlign != current.TextAlign ||
                ContentVerticalAlign != current.ContentVerticalAlign ||
                !newDate.Equals(curDate) ||
                Clock24HR != current.Clock24HR ||
                ShowClock != current.ShowClock ||
                ShowMachineName != current.ShowMachineName ||
                AlwaysTop != current.AlwaysTop ||
                ClickThrough != current.ClickThrough ||
                CollapseMenuBar != current.CollapseMenuBar ||
                ShowTrayIcon != current.ShowTrayIcon ||
                ShowFpsOverlay != current.ShowFpsOverlay ||
                FpsOverlayCorner != current.FpsOverlayCorner ||
                Math.Abs(FpsOverlayOpacity - current.FpsOverlayOpacity) > 0.0001d ||
                RunAtStartup != current.RunAtStartup ||
                InitiallyHidden != current.InitiallyHidden;

            return liveChanged ? SettingsApplyMode.LiveAppearance : SettingsApplyMode.None;
        }

        public bool CanApplyLive => GetApplyMode(Framework.Settings.Instance) == SettingsApplyMode.LiveAppearance;

        public void Save()
        {

            bool _runAtStartupChanged = RunAtStartup != Framework.Settings.Instance.RunAtStartup;

            SaveSimpleSettings(Framework.Settings.Instance);

            Framework.Settings.Instance.ScreenIndex = ScreenIndex;
            Framework.Settings.Instance.Culture = Culture;
            Framework.Settings.Instance.UIScale = Math.Round(UIScale, 2);
            Framework.Settings.Instance.PreferredUIScale = Math.Round(UIScale, 2);
            Framework.Settings.Instance.RunAtStartup = RunAtStartup;
            Framework.Settings.Instance.AutoBGColor = AutoBGColor;
            Framework.Settings.Instance.GlassBackground = GlassBackground;
            Framework.Settings.Instance.FontSetting = FontSetting;
            Framework.Settings.Instance.FontFamilyName = FontOption != null ? FontOption.Name : SidebarFonts.DefaultName;
            Framework.Settings.Instance.DateSetting = DateSetting;

            MonitorConfig[] _config = BuildNormalizedMonitorConfig();
            ClampQuietParams(_config);
            Framework.Settings.Instance.MonitorConfig = _config;

            Framework.Settings.Instance.Hotkeys = BuildHotkeysArray();

            Framework.Settings.Instance.Save();

            QuietMode.QuietModeService.Instance.ApplySettings(QuietMode.QuietSettings.FromMonitorConfigs(Framework.Settings.Instance.MonitorConfig));
            RefreshQuietStatus();

            App.RefreshIcon();

            if (RunAtStartup)
            {
                bool _enabled = Startup.EnableStartupTask();

                if (_runAtStartupChanged)
                {
                    if (_enabled)
                    {
                        MessageBox.Show(Resources.SettingsUiStartupEnabledMsg, Resources.SettingsUiStartupEnabledTitle, MessageBoxButton.OK, MessageBoxImage.Information, MessageBoxResult.OK, MessageBoxOptions.DefaultDesktopOnly);
                    }
                    else
                    {
                        MessageBox.Show(Resources.SettingsUiStartupEnableFailedMsg, Resources.SettingsRunAtStartup, MessageBoxButton.OK, MessageBoxImage.Warning, MessageBoxResult.OK, MessageBoxOptions.DefaultDesktopOnly);
                    }
                }
            }
            else
            {
                bool _disabled = Startup.DisableStartupTask();

                if (_runAtStartupChanged && !_disabled)
                {
                    MessageBox.Show(Resources.SettingsUiStartupDisableFailedMsg, Resources.SettingsRunAtStartup, MessageBoxButton.OK, MessageBoxImage.Warning, MessageBoxResult.OK, MessageBoxOptions.DefaultDesktopOnly);
                }
            }

            _nonTextShadowChanged = false;
            _nonLiveVisualChanged = false;
            _monitorConfigTouched = false;
            _initialMonitorConfigJson = SerializeMonitorConfig(BuildNormalizedMonitorConfig());
            _initialNonQuietMonitorConfigJson = SerializeMonitorConfigWithoutQuietParams(BuildNormalizedMonitorConfig());
            IsChanged = false;
        }

        private bool _monitorConfigTouched = false;
        private string _initialMonitorConfigJson = string.Empty;
        private string _initialNonQuietMonitorConfigJson = string.Empty;

        public bool IsOnlyTextShadowChanged => !_nonTextShadowChanged && TextShadow != Framework.Settings.Instance.TextShadow;

        public bool IsOnlyLiveVisualChanged => !_nonLiveVisualChanged &&
            (TextShadow != Framework.Settings.Instance.TextShadow ||
             (SidebarTheme == SidebarTheme.Modern &&
              Framework.Settings.Instance.SidebarTheme == SidebarTheme.Modern &&
              (AccentBarStyle != Framework.Settings.Instance.AccentBarStyle ||
               ShowAccentBars != Framework.Settings.Instance.ShowAccentBars)));

        private bool _nonTextShadowChanged = false;
        private bool _nonLiveVisualChanged = false;

        public void NotifyPropertyChanged(string propertyName)
        {
            if (PropertyChanged != null)
            {
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
            }

            if (propertyName != "IsChanged")
            {
                if (propertyName != "TextShadow")
                {
                    _nonTextShadowChanged = true;
                }

                if (propertyName != "TextShadow" &&
                    !(SidebarTheme == SidebarTheme.Modern &&
                      (propertyName == "AccentBarStyle" ||
                       propertyName == "ShowAccentBars" ||
                       propertyName == "AccentColorEnabled" ||
                       propertyName == "IsAccentBarLeft" ||
                       propertyName == "IsAccentBarRight" ||
                       propertyName == "IsAccentBarOutline" ||
                       propertyName == "IsAccentBarOff")))
                {
                    _nonLiveVisualChanged = true;
                }

                IsChanged = true;
            }
        }

        public event PropertyChangedEventHandler PropertyChanged;

        public void Detach()
        {
            _detached = true;
            MonitorManager.OfflineHardwareCached -= OnOfflineHardwareCached;
            QuietMode.QuietModeService.Instance.StateChanged -= QuietMode_StateChanged;
        }

        private void QuietMode_StateChanged(object sender, EventArgs e)
        {
            if (_detached)
            {
                return;
            }

            UiNotify.Post(this, nameof(QuietStatusText), RefreshQuietStatus);
        }

        public void RefreshQuietStatus()
        {
            string next = QuietMode.QuietModeService.Instance.GetStatusSummary();
            if (!string.Equals(_quietStatusText, next, StringComparison.Ordinal))
            {
                _quietStatusText = next;
                RaiseUiOnlyPropertyChanged(nameof(QuietStatusText));
            }
        }

        private static void ClampQuietParams(MonitorConfig[] configs)
        {
            MonitorConfig cpu = configs?.FirstOrDefault(c => c != null && c.Type == MonitorType.CPU);
            if (cpu?.Params == null)
            {
                return;
            }

            QuietMode.QuietSettings clamped = QuietMode.QuietSettings.FromParams(cpu.Params);
            SetParamValue(cpu, ParamKey.QuietScheduled, clamped.Scheduled);
            SetParamValue(cpu, ParamKey.QuietStartHour, clamped.StartHour);
            SetParamValue(cpu, ParamKey.QuietEndHour, clamped.EndHour);
            SetParamValue(cpu, ParamKey.QuietIdleMinutes, clamped.IdleMinutes);
            SetParamValue(cpu, ParamKey.QuietCpuMaxPercent, clamped.CpuMaxPercent);
            SetParamValue(cpu, ParamKey.QuietTurboOff, clamped.TurboOff);
        }

        private MonitorConfig GetCpuMonitorConfig()
        {
            return _monitorConfig?.FirstOrDefault(c => c != null && c.Type == MonitorType.CPU);
        }

        private ConfigParam GetQuietParam(ParamKey key)
        {
            MonitorConfig cpu = GetCpuMonitorConfig();
            return cpu?.Params?.FirstOrDefault(p => p != null && p.Key == key);
        }

        private static void SetParamValue(MonitorConfig cpu, ParamKey key, object value)
        {
            ConfigParam param = cpu?.Params?.FirstOrDefault(p => p != null && p.Key == key);
            if (param != null && !Equals(param.Value, value))
            {
                param.Value = value;
            }
        }

        public QuietHourItem[] QuietHourItems { get; private set; }

        private string _quietStatusText = string.Empty;

        public string QuietStatusText
        {
            get { return _quietStatusText; }
        }

        public bool QuietScheduled
        {
            get
            {
                ConfigParam p = GetQuietParam(ParamKey.QuietScheduled);
                return p?.Value is bool b && b;
            }
            set
            {
                MonitorConfig cpu = GetCpuMonitorConfig();
                if (cpu == null || QuietScheduled == value)
                {
                    return;
                }

                SetParamValue(cpu, ParamKey.QuietScheduled, value);
                NotifyPropertyChanged(nameof(QuietScheduled));
            }
        }

        public int QuietStartHour
        {
            get
            {
                return QuietMode.QuietSettings.FromParams(GetCpuMonitorConfig()?.Params).StartHour;
            }
            set
            {
                int clamped = QuietMode.QuietSettings.ClampHour(value);
                MonitorConfig cpu = GetCpuMonitorConfig();
                if (cpu == null || QuietStartHour == clamped)
                {
                    return;
                }

                SetParamValue(cpu, ParamKey.QuietStartHour, clamped);
                NotifyPropertyChanged(nameof(QuietStartHour));
            }
        }

        public int QuietEndHour
        {
            get
            {
                return QuietMode.QuietSettings.FromParams(GetCpuMonitorConfig()?.Params).EndHour;
            }
            set
            {
                int clamped = QuietMode.QuietSettings.ClampHour(value);
                MonitorConfig cpu = GetCpuMonitorConfig();
                if (cpu == null || QuietEndHour == clamped)
                {
                    return;
                }

                SetParamValue(cpu, ParamKey.QuietEndHour, clamped);
                NotifyPropertyChanged(nameof(QuietEndHour));
            }
        }

        public int QuietIdleMinutes
        {
            get
            {
                return QuietMode.QuietSettings.FromParams(GetCpuMonitorConfig()?.Params).IdleMinutes;
            }
            set
            {
                int clamped = QuietMode.QuietSettings.ClampIdleMinutes(value);
                MonitorConfig cpu = GetCpuMonitorConfig();
                if (cpu == null)
                {
                    return;
                }

                if (QuietIdleMinutes == clamped)
                {
                    RaiseUiOnlyPropertyChanged(nameof(QuietIdleMinutes));
                    return;
                }

                SetParamValue(cpu, ParamKey.QuietIdleMinutes, clamped);
                NotifyPropertyChanged(nameof(QuietIdleMinutes));
            }
        }

        public int QuietCpuMaxPercent
        {
            get
            {
                return QuietMode.QuietSettings.FromParams(GetCpuMonitorConfig()?.Params).CpuMaxPercent;
            }
            set
            {
                int clamped = QuietMode.QuietSettings.ClampCpuMaxPercent(value);
                MonitorConfig cpu = GetCpuMonitorConfig();
                if (cpu == null || QuietCpuMaxPercent == clamped)
                {
                    return;
                }

                SetParamValue(cpu, ParamKey.QuietCpuMaxPercent, clamped);
                NotifyPropertyChanged(nameof(QuietCpuMaxPercent));
            }
        }

        public bool QuietTurboOff
        {
            get
            {
                return QuietMode.QuietSettings.FromParams(GetCpuMonitorConfig()?.Params).TurboOff;
            }
            set
            {
                MonitorConfig cpu = GetCpuMonitorConfig();
                if (cpu == null || QuietTurboOff == value)
                {
                    return;
                }

                SetParamValue(cpu, ParamKey.QuietTurboOff, value);
                NotifyPropertyChanged(nameof(QuietTurboOff));
            }
        }

        private static ObservableCollection<HardwareConfig> BuildMergedHardwareCollection(MonitorConfig record, HardwareConfig[] discovered, HardwareConfig[] saved)
        {
            HardwareConfig[] _saved = saved ?? Array.Empty<HardwareConfig>();

            if (record.Type == MonitorType.Devices)
            {
                Dictionary<string, HardwareConfig> discoveredById = new Dictionary<string, HardwareConfig>(StringComparer.OrdinalIgnoreCase);
                foreach (HardwareConfig hw in discovered ?? Array.Empty<HardwareConfig>())
                {
                    if (hw != null && !string.IsNullOrEmpty(hw.ID) && !discoveredById.ContainsKey(hw.ID))
                    {
                        discoveredById[hw.ID] = hw;
                    }
                }

                var mergedList = new List<HardwareConfig>();
                var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                foreach (HardwareConfig cfg in _saved)
                {
                    if (cfg == null || string.IsNullOrEmpty(cfg.ID) || !seenIds.Add(cfg.ID))
                    {
                        continue;
                    }

                    if (discoveredById.TryGetValue(cfg.ID, out HardwareConfig live))
                    {
                        cfg.ActualName = live.ActualName;
                        cfg.Status = live.Status;
                    }
                    else
                    {
                        cfg.Status = Resources.DeviceDisconnected;
                    }

                    if (string.IsNullOrEmpty(cfg.Name))
                    {
                        cfg.Name = cfg.ActualName;
                    }

                    mergedList.Add(cfg);
                }

                foreach (HardwareConfig hw in discoveredById.Values)
                {
                    if (!seenIds.Add(hw.ID))
                    {
                        continue;
                    }

                    if (string.IsNullOrEmpty(hw.Name))
                    {
                        hw.Name = hw.ActualName;
                    }

                    mergedList.Add(hw);
                }

                return new ObservableCollection<HardwareConfig>(
                    mergedList.OrderByDescending(h => h.Order).ThenBy(h => h.Name, StringComparer.CurrentCultureIgnoreCase));
            }

            var result = new ObservableCollection<HardwareConfig>(
                from hw in discovered
                join config in _saved on hw.ID equals config.ID into merged
                from newhw in merged.DefaultIfEmpty(hw).Select(newhw => { newhw.ActualName = hw.ActualName; newhw.Status = hw.Status; newhw.IsSpinning = hw.IsSpinning; if (record.Type == MonitorType.AIUsage) { UsageRegistry.SetCustomPath(newhw.ID, newhw.CustomPath); newhw.Bars = UsageRegistry.GetBarToggles(newhw); newhw.Status = UsageRegistry.GetStatusText(newhw.ID); newhw.AccountStatus = UsageRegistry.GetAccountText(newhw.ID); if (UsageRegistry.IsSigningIn(newhw.ID)) newhw.RenewStatus = Resources.UsageWaitingForSignIn; } if (string.IsNullOrEmpty(newhw.Name)) { newhw.Name = hw.ActualName; } return newhw; })
                orderby newhw.Order descending, newhw.Name ascending
                select newhw
                );

            PopulateHardwareMetricToggles(record, result);
            return result;
        }

        private static ObservableCollection<HardwareConfig> BuildFallbackHardwareCollection(MonitorConfig record)
        {
            var result = new ObservableCollection<HardwareConfig>(
                (record.Hardware ?? new HardwareConfig[0]).Select(h => { if (string.IsNullOrEmpty(h.Name)) { h.Name = h.ActualName; } if (record.Type == MonitorType.AIUsage) { h.AccountStatus = UsageRegistry.GetAccountText(h.ID); } return h; }).OrderByDescending(h => h.Order));

            PopulateHardwareMetricToggles(record, result);
            return result;
        }

        private static void PopulateHardwareMetricToggles(MonitorConfig record, ObservableCollection<HardwareConfig> hardware)
        {
            if (record == null || hardware == null || record.Type != MonitorType.Network)
            {
                return;
            }

            foreach (HardwareConfig hw in hardware)
            {
                hw.PopulateMetricToggles(record.Metrics);
            }
        }

        private void OnOfflineHardwareCached(MonitorType type)
        {
            if (_detached || !_pendingOfflineTypes.ContainsKey(type))
            {
                return;
            }

            UiNotify.Post(this, "OfflineHardware:" + type, () => RefreshPendingHardware(type));
        }

        private void RefreshPendingHardware(MonitorType type)
        {
            if (_detached || !_pendingOfflineTypes.TryRemove(type, out _))
            {
                return;
            }

            if (!MonitorManager.TryGetCachedOfflineHardware(type, out HardwareConfig[] _discovered))
            {
                return;
            }

            MonitorConfig _record = _monitorConfig?.FirstOrDefault(c => c.Type == type);
            if (_record == null)
            {
                return;
            }

            bool _prevSuppress = _suppressChildChanges;
            _suppressChildChanges = true;
            try
            {
                ObservableCollection<HardwareConfig> _oldOC = _record.HardwareOC;
                HardwareConfig[] _baseline = _oldOC != null ? _oldOC.ToArray() : _record.Hardware;

                if (_oldOC != null)
                {
                    _oldOC.CollectionChanged -= Child_CollectionChanged;
                    foreach (HardwareConfig _hw in _oldOC)
                    {
                        _hw.PropertyChanged -= Child_PropertyChanged;
                    }
                }

                ObservableCollection<HardwareConfig> _newOC = BuildMergedHardwareCollection(_record, _discovered, _baseline);
                _newOC.CollectionChanged += Child_CollectionChanged;
                foreach (HardwareConfig _hw in _newOC)
                {
                    _hw.PropertyChanged += Child_PropertyChanged;
                }

                _record.HardwareOC = _newOC;

                if (type == MonitorType.Fans && _fansPendingFirstSetup)
                {
                    _fansPendingFirstSetup = false;

                    if (_record.Enabled && !_fansHardwareTouched && !_newOC.Any(h => h.Enabled))
                    {
                        foreach (HardwareConfig _fan in _newOC)
                        {
                            if (_fan.IsSpinning)
                            {
                                _fan.Enabled = true;
                            }
                        }

                        _fansNeedsFirstEnableDefaults = false;
                    }
                    else if (!_record.Enabled && !_fansHardwareTouched)
                    {
                        _fansNeedsFirstEnableDefaults = true;
                    }
                }
            }
            finally
            {
                _suppressChildChanges = _prevSuppress;
            }

            if (!_monitorConfigTouched)
            {
                _initialMonitorConfigJson = SerializeMonitorConfig(BuildNormalizedMonitorConfig());
                _initialNonQuietMonitorConfigJson = SerializeMonitorConfigWithoutQuietParams(BuildNormalizedMonitorConfig());
            }

            if (_pendingOfflineTypes.IsEmpty)
            {
                MonitorManager.OfflineHardwareCached -= OnOfflineHardwareCached;
            }
        }

        private readonly ConcurrentDictionary<MonitorType, byte> _pendingOfflineTypes = new ConcurrentDictionary<MonitorType, byte>();
        private bool _fansPendingFirstSetup = false;
        private bool _suppressChildChanges = false;
        private volatile bool _detached = false;

        private void Child_PropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (_suppressChildChanges)
            {
                return;
            }
            // the live provider only learns the new path on Save (the sidebar is rebuilt
            // then); until then say so instead of showing a stale detection result
            if (sender is HardwareConfig _hw)
            {
                if (string.Equals(e.PropertyName, "CustomPath", StringComparison.Ordinal))
                {
                    _hw.Status = Resources.UsageAppliesAfterSave;
                }

                MonitorConfig _fansConfig = _monitorConfig?.FirstOrDefault(c => c.Type == MonitorType.Fans);
                if (_fansConfig?.HardwareOC != null && _fansConfig.HardwareOC.Contains(_hw))
                {
                    _fansHardwareTouched = true;
                    _fansNeedsFirstEnableDefaults = false;
                }

                if (string.Equals(e.PropertyName, "Enabled", StringComparison.Ordinal) && _hw.Enabled && _hw.Dismissed)
                {
                    _hw.Dismissed = false;
                }
            }
            else if (sender is MetricConfig _metric && _monitorConfig != null)
            {
                foreach (MonitorConfig _owner in _monitorConfig)
                {
                    if (_owner.Metrics != null && Array.IndexOf(_owner.Metrics, _metric) >= 0 && _owner.HardwareOC != null)
                    {
                        foreach (HardwareConfig _ownerHw in _owner.HardwareOC)
                        {
                            _ownerHw.RefreshMetricToggles();
                        }
                    }
                }
            }
            else if (sender is MonitorConfig _mc && _mc.Type == MonitorType.Fans && string.Equals(e.PropertyName, "Enabled", StringComparison.Ordinal) && _mc.Enabled && _fansNeedsFirstEnableDefaults)
            {
                // Very first enable of Fans: enable every fan currently reading > 0 RPM.
                _fansNeedsFirstEnableDefaults = false;

                if (_mc.HardwareOC != null && !_mc.HardwareOC.Any(h => h.Enabled))
                {
                    foreach (HardwareConfig _fan in _mc.HardwareOC)
                    {
                        if (_fan.IsSpinning)
                        {
                            _fan.Enabled = true;
                        }
                    }
                }
            }

            _nonTextShadowChanged = true;
            _monitorConfigTouched = true;
            IsChanged = true;
        }

        private bool _fansNeedsFirstEnableDefaults { get; set; } = false;

        private bool _fansHardwareTouched { get; set; } = false;

        private void Child_CollectionChanged(object sender, NotifyCollectionChangedEventArgs e)
        {
            if (_suppressChildChanges)
            {
                return;
            }
            MonitorConfig _fansConfig = _monitorConfig?.FirstOrDefault(c => c.Type == MonitorType.Fans);
            if (_fansConfig?.HardwareOC != null && ReferenceEquals(sender, _fansConfig.HardwareOC))
            {
                _fansHardwareTouched = true;
                _fansNeedsFirstEnableDefaults = false;
            }

            _nonTextShadowChanged = true;
            _monitorConfigTouched = true;
            IsChanged = true;
        }

        private bool _isChanged { get; set; } = false;

        public bool IsChanged
        {
            get
            {
                return _isChanged;
            }
            set
            {
                _isChanged = value;

                NotifyPropertyChanged("IsChanged");
            }
        }

        private DockEdge _dockEdge { get; set; }

        public DockEdge DockEdge
        {
            get
            {
                return _dockEdge;
            }
            set
            {
                _dockEdge = value;

                NotifyPropertyChanged("DockEdge");
            }
        }

        private DockItem[] _dockEdgeItems { get; set; }

        public DockItem[] DockEdgeItems
        {
            get
            {
                return _dockEdgeItems;
            }
            set
            {
                _dockEdgeItems = value;

                NotifyPropertyChanged("DockEdgeItems");
            }
        }

        private int _screenIndex { get; set; }

        public int ScreenIndex
        {
            get
            {
                return _screenIndex;
            }
            set
            {
                _screenIndex = value;

                NotifyPropertyChanged("ScreenIndex");
            }
        }

        private ScreenItem[] _screenItems { get; set; }

        public ScreenItem[] ScreenItems
        {
            get
            {
                return _screenItems;
            }
            set
            {
                _screenItems = value;

                NotifyPropertyChanged("ScreenItems");
            }
        }

        private string _culture { get; set; }

        public string Culture
        {
            get
            {
                return _culture;
            }
            set
            {
                _culture = value;

                NotifyPropertyChanged("Culture");
            }
        }

        private CultureItem[] _cultureItems { get; set; }

        public CultureItem[] CultureItems
        {
            get
            {
                return _cultureItems;
            }
            set
            {
                _cultureItems = value;

                NotifyPropertyChanged("CultureItems");
            }
        }

        private double _uiScale { get; set; }

        private bool _autoFitScale;

        public bool AutoFitScale
        {
            get
            {
                return _autoFitScale;
            }
            set
            {
                _autoFitScale = value;

                NotifyPropertyChanged("AutoFitScale");
            }
        }

        public double UIScale
        {
            get
            {
                return _uiScale;
            }
            set
            {
                _uiScale = value;

                NotifyPropertyChanged("UIScale");
            }
        }

        private double _maxUIScale { get; set; } = 3d;

        public double MaxUIScale
        {
            get
            {
                return _maxUIScale;
            }
            set
            {
                _maxUIScale = value;

                NotifyPropertyChanged("MaxUIScale");
                NotifyPropertyChanged("UIScaleCapped");
            }
        }

        public bool UIScaleCapped
        {
            get
            {
                return MaxUIScale < 2.999d;
            }
        }

        private int _xOffset { get; set; }

        public int XOffset
        {
            get
            {
                return _xOffset;
            }
            set
            {
                _xOffset = value;

                NotifyPropertyChanged("XOffset");
            }
        }

        private int _yOffset { get; set; }

        public int YOffset
        {
            get
            {
                return _yOffset;
            }
            set
            {
                _yOffset = value;

                NotifyPropertyChanged("YOffset");
            }
        }

        private int _pollingInterval { get; set; }

        public int PollingInterval
        {
            get
            {
                return _pollingInterval;
            }
            set
            {
                _pollingInterval = value;

                NotifyPropertyChanged("PollingInterval");
            }
        }

        private bool _useAppBar { get; set; }

        public bool UseAppBar
        {
            get
            {
                return _useAppBar;
            }
            set
            {
                _useAppBar = value;

                NotifyPropertyChanged("UseAppBar");
            }
        }

        private bool _alwaysTop { get; set; }

        public bool AlwaysTop
        {
            get
            {
                return _alwaysTop;
            }
            set
            {
                _alwaysTop = value;

                NotifyPropertyChanged("AlwaysTop");
            }
        }

        private bool _clickThrough { get; set; }

        public bool ClickThrough
        {
            get
            {
                return _clickThrough;
            }
            set
            {
                _clickThrough = value;

                NotifyPropertyChanged("ClickThrough");
            }
        }

        private bool _showTrayIcon { get; set; }

        public bool ShowTrayIcon
        {
            get
            {
                return _showTrayIcon;
            }
            set
            {
                _showTrayIcon = value;

                NotifyPropertyChanged("ShowTrayIcon");
            }
        }

        private bool _runAtStartup { get; set; }

        public bool RunAtStartup
        {
            get
            {
                return _runAtStartup;
            }
            set
            {
                _runAtStartup = value;

                NotifyPropertyChanged("RunAtStartup");
            }
        }

        // not a persisted setting: reflects live driver state so the General tab can
        // offer a manual install trigger when the automatic startup prompt was
        // missed, declined, or (as happened once) never managed to appear at all
        private bool _pawnIODriverInstalled { get; set; }

        public bool PawnIODriverInstalled
        {
            get
            {
                return _pawnIODriverInstalled;
            }
            set
            {
                _pawnIODriverInstalled = value;

                NotifyPropertyChanged("PawnIODriverInstalled");
            }
        }

        private bool _pawnIODriverInstalling { get; set; }

        public bool PawnIODriverInstalling
        {
            get
            {
                return _pawnIODriverInstalling;
            }
            set
            {
                _pawnIODriverInstalling = value;

                NotifyPropertyChanged("PawnIODriverInstalling");
            }
        }

        private bool _hasUpdate { get; set; }

        public bool HasUpdate
        {
            get { return _hasUpdate; }
            set { _hasUpdate = value; NotifyPropertyChanged("HasUpdate"); }
        }

        private string _availableUpdateText { get; set; }

        public string AvailableUpdateText
        {
            get { return _availableUpdateText; }
            set { _availableUpdateText = value; NotifyPropertyChanged("AvailableUpdateText"); }
        }

        public bool IsReportFeatureAvailable
        {
            get
            {
#if HAS_REPORT_SECRET
                return true;
#else
                return false;
#endif
            }
        }

        private bool _buildingHardwareReport;

        public bool BuildingHardwareReport
        {
            get
            {
                return _buildingHardwareReport;
            }
            set
            {
                if (_buildingHardwareReport == value)
                {
                    return;
                }

                _buildingHardwareReport = value;
                NotifyPropertyChanged("BuildingHardwareReport");
                NotifyPropertyChanged("CanBuildHardwareReport");
                NotifyPropertyChanged("HardwareReportButtonText");
            }
        }

        public bool CanBuildHardwareReport
        {
            get { return !_buildingHardwareReport; }
        }

        public string HardwareReportButtonText
        {
            get
            {
                return _buildingHardwareReport
                    ? Framework.Resources.SettingsUiBuildingHardwareReport
                    : Framework.Resources.SettingsUiSendReport;
            }
        }

        private int _sidebarWidth { get; set; }

        public int SidebarWidth
        {
            get
            {
                return _sidebarWidth;
            }
            set
            {
                _sidebarWidth = value;

                NotifyPropertyChanged("SidebarWidth");
            }
        }

        private bool _autoBGColor { get; set; }

        public bool AutoBGColor
        {
            get
            {
                return _autoBGColor;
            }
            set
            {
                _autoBGColor = value;

                NotifyPropertyChanged("AutoBGColor");
                NotifyThemeLayoutUiState();
            }
        }

        private bool _glassBackground { get; set; }

        public bool GlassBackground
        {
            get
            {
                return _glassBackground;
            }
            set
            {
                bool _turnedOn = value && !_glassBackground;

                _glassBackground = value;

                NotifyPropertyChanged("GlassBackground");

                // a heavy tint hides the blur entirely; ease it when the user opts in
                if (_turnedOn && _initialized && !_suppressThemeSideEffects && BGOpacity > 0.6d)
                {
                    BGOpacity = 0.35d;
                }

                NotifyThemeLayoutUiState();
            }
        }

        private bool _initialized = false;
        private bool _suppressThemeSideEffects = false;

        // one background style at a time: solid color, accent color, or desktop blur
        public bool BGModeSolid
        {
            get
            {
                return !GlassBackground && !AutoBGColor;
            }
            set
            {
                if (value)
                {
                    GlassBackground = false;
                    AutoBGColor = false;
                    NotifyBGMode();
                }
            }
        }

        public bool BGModeAccent
        {
            get
            {
                return !GlassBackground && AutoBGColor;
            }
            set
            {
                if (value)
                {
                    GlassBackground = false;
                    AutoBGColor = true;
                    NotifyBGMode();
                }
            }
        }

        public bool BGModeBlur
        {
            get
            {
                return GlassBackground;
            }
            set
            {
                if (value)
                {
                    GlassBackground = true;
                    AutoBGColor = false;

                    // glass blends into the desktop, which is incompatible with
                    // floating above other windows
                    if (AlwaysTop)
                    {
                        AlwaysTop = false;
                    }

                    NotifyBGMode();
                }
            }
        }

        private void NotifyBGMode()
        {
            NotifyPropertyChanged("BGModeSolid");
            NotifyPropertyChanged("BGModeAccent");
            NotifyPropertyChanged("BGModeBlur");
        }

        private string _bgColor { get; set; }

        public string BGColor
        {
            get
            {
                return _bgColor;
            }
            set
            {
                _bgColor = value;

                NotifyPropertyChanged("BGColor");
                NotifyThemeLayoutUiState();
            }
        }

        private double _bgOpacity { get; set; }

        public double BGOpacity
        {
            get
            {
                return _bgOpacity;
            }
            set
            {
                _bgOpacity = value;

                NotifyPropertyChanged("BGOpacity");
                NotifyThemeLayoutUiState();
            }
        }

        private double _glassBlurAmount { get; set; } = 0.50d;

        public double GlassBlurAmount
        {
            get
            {
                return _glassBlurAmount;
            }
            set
            {
                _glassBlurAmount = Math.Max(0d, Math.Min(1d, value));

                NotifyPropertyChanged("GlassBlurAmount");
            }
        }

        private GlassScope _glassScope { get; set; } = GlassScope.WholeSidebar;

        public GlassScope GlassScope
        {
            get
            {
                return _glassScope;
            }
            set
            {
                if (_glassScope == value)
                {
                    return;
                }

                _glassScope = value;

                NotifyPropertyChanged("GlassScope");
                RaiseUiOnlyPropertyChanged("IsGlassScopeWholeSidebar");
                RaiseUiOnlyPropertyChanged("IsGlassScopeCardsOnly");
            }
        }

        public bool IsGlassScopeWholeSidebar
        {
            get { return _glassScope == GlassScope.WholeSidebar; }
            set { if (value) { GlassScope = GlassScope.WholeSidebar; } }
        }

        public bool IsGlassScopeCardsOnly
        {
            get { return _glassScope == GlassScope.CardsOnly; }
            set { if (value) { GlassScope = GlassScope.CardsOnly; } }
        }

        private AppTheme _appTheme { get; set; } = AppTheme.System;

        public AppTheme AppTheme
        {
            get
            {
                return _appTheme;
            }
            set
            {
                if (_appTheme == value)
                {
                    return;
                }

                _appTheme = value;

                NotifyPropertyChanged("AppTheme");
                RaiseUiOnlyPropertyChanged("IsAppThemeSystem");
                RaiseUiOnlyPropertyChanged("IsAppThemeLight");
                RaiseUiOnlyPropertyChanged("IsAppThemeDark");
            }
        }

        public bool IsAppThemeSystem
        {
            get { return _appTheme == AppTheme.System; }
            set { if (value) { AppTheme = AppTheme.System; } }
        }

        public bool IsAppThemeLight
        {
            get { return _appTheme == AppTheme.Light; }
            set { if (value) { AppTheme = AppTheme.Light; } }
        }

        public bool IsAppThemeDark
        {
            get { return _appTheme == AppTheme.Dark; }
            set { if (value) { AppTheme = AppTheme.Dark; } }
        }

        public string[] BlurAmountItems { get; } = new string[] { "Standard", "Strong" };

        private string _blurAmount { get; set; }

        public string BlurAmount
        {
            get
            {
                return _blurAmount;
            }
            set
            {
                _blurAmount = value;

                NotifyPropertyChanged("BlurAmount");
            }
        }

        private double _blurStrength { get; set; }

        public double BlurStrength
        {
            get
            {
                return _blurStrength;
            }
            set
            {
                _blurStrength = value;

                NotifyPropertyChanged("BlurStrength");
            }
        }

        private int _blurWidth { get; set; }

        public int BlurWidth
        {
            get
            {
                return _blurWidth;
            }
            set
            {
                _blurWidth = value;

                NotifyPropertyChanged("BlurWidth");
            }
        }

        public string[] FeatherDirectionItems { get; } = new string[] { "Auto", "Left", "Right", "Top", "Bottom", "None" };

        private string _featherDirection { get; set; }

        public string FeatherDirection
        {
            get
            {
                return _featherDirection;
            }
            set
            {
                _featherDirection = value;

                NotifyPropertyChanged("FeatherDirection");
            }
        }

        private double _featherSize { get; set; }

        public double FeatherSize
        {
            get
            {
                return _featherSize;
            }
            set
            {
                _featherSize = value;

                NotifyPropertyChanged("FeatherSize");
            }
        }


        private TextAlign _textAlign { get; set; }

        public TextAlign TextAlign
        {
            get
            {
                return _textAlign;
            }
            set
            {
                _textAlign = value;

                NotifyPropertyChanged("TextAlign");
            }
        }

        private TextAlignItem[] _textAlignItems { get; set; }

        public TextAlignItem[] TextAlignItems
        {
            get
            {
                return _textAlignItems;
            }
            set
            {
                _textAlignItems = value;

                NotifyPropertyChanged("TextAlignItems");
            }
        }

        private System.Windows.VerticalAlignment _contentVerticalAlign { get; set; }

        public System.Windows.VerticalAlignment ContentVerticalAlign
        {
            get
            {
                return _contentVerticalAlign;
            }
            set
            {
                _contentVerticalAlign = value;

                NotifyPropertyChanged("ContentVerticalAlign");
            }
        }

        private VerticalAlignItem[] _contentVerticalAlignItems { get; set; }

        public VerticalAlignItem[] ContentVerticalAlignItems
        {
            get
            {
                return _contentVerticalAlignItems;
            }
            set
            {
                _contentVerticalAlignItems = value;

                NotifyPropertyChanged("ContentVerticalAlignItems");
            }
        }

        private bool _showFpsOverlay { get; set; }

        public bool ShowFpsOverlay
        {
            get
            {
                return _showFpsOverlay;
            }
            set
            {
                _showFpsOverlay = value;

                NotifyPropertyChanged("ShowFpsOverlay");
            }
        }

        private OverlayCorner _fpsOverlayCorner { get; set; }

        public OverlayCorner FpsOverlayCorner
        {
            get
            {
                return _fpsOverlayCorner;
            }
            set
            {
                _fpsOverlayCorner = value;

                NotifyPropertyChanged("FpsOverlayCorner");
            }
        }

        private OverlayCornerItem[] _overlayCornerItems { get; set; }

        public OverlayCornerItem[] OverlayCornerItems
        {
            get
            {
                return _overlayCornerItems;
            }
            set
            {
                _overlayCornerItems = value;

                NotifyPropertyChanged("OverlayCornerItems");
            }
        }

        private double _fpsOverlayOpacity { get; set; }

        public double FpsOverlayOpacity
        {
            get
            {
                return _fpsOverlayOpacity;
            }
            set
            {
                _fpsOverlayOpacity = value;

                NotifyPropertyChanged("FpsOverlayOpacity");
            }
        }

        private bool _rtssDetected { get; set; }

        public bool RTSSDetected
        {
            get
            {
                return _rtssDetected;
            }
            set
            {
                _rtssDetected = value;

                NotifyPropertyChanged("RTSSDetected");
            }
        }

        private FontSetting _fontSetting { get; set; }

        public FontSetting FontSetting
        {
            get
            {
                return _fontSetting;
            }
            set
            {
                _fontSetting = value;

                NotifyPropertyChanged("FontSize");
            }
        }

        private FontSetting[] _fontSettingItems { get;  set;}

        public FontSetting[] FontSettingItems
        {
            get
            {
                return _fontSettingItems;
            }
            set
            {
                _fontSettingItems = value;

                NotifyPropertyChanged("FontSizeItems");
            }
        }

        private struct ThemeAppearanceSnapshot
        {
            public string BGColor;
            public bool AutoBGColor;
            public double BGOpacity;
            public bool GlassBackground;
            public double GlassBlurAmount;
            public bool UseCardStyle;
            public bool ShowAccentBars;
            public string FontColor;
            public bool TextShadow;
            public bool AlwaysTop;
        }

        private ThemeAppearanceSnapshot _classicSnapshot;
        private bool _hasClassicSnapshot = false;
        private ThemeAppearanceSnapshot _modernSnapshot;
        private bool _hasModernSnapshot = false;

        private ThemeAppearanceSnapshot CreateThemeSnapshot()
        {
            return new ThemeAppearanceSnapshot
            {
                BGColor = _bgColor,
                AutoBGColor = _autoBGColor,
                BGOpacity = _bgOpacity,
                GlassBackground = _glassBackground,
                GlassBlurAmount = _glassBlurAmount,
                UseCardStyle = _useCardStyle,
                ShowAccentBars = _showAccentBars,
                FontColor = _fontColor,
                TextShadow = _textShadow,
                AlwaysTop = _alwaysTop
            };
        }

        private void CaptureCurrentThemeSnapshot()
        {
            if (_sidebarTheme == SidebarTheme.Classic)
            {
                _classicSnapshot = CreateThemeSnapshot();
                _hasClassicSnapshot = true;
            }
            else
            {
                _modernSnapshot = CreateThemeSnapshot();
                _hasModernSnapshot = true;
            }
        }

        private void RestoreThemeSnapshot(ThemeAppearanceSnapshot snap)
        {
            _suppressThemeSideEffects = true;
            try
            {
                GlassBackground = snap.GlassBackground;
                AutoBGColor = snap.AutoBGColor;
                BGColor = snap.BGColor;
                BGOpacity = snap.BGOpacity;
                GlassBlurAmount = snap.GlassBlurAmount;
                UseCardStyle = snap.UseCardStyle;
                ShowAccentBars = snap.ShowAccentBars;
                FontColor = snap.FontColor;
                TextShadow = snap.TextShadow;
                AlwaysTop = snap.AlwaysTop;
                NotifyBGMode();
            }
            finally
            {
                _suppressThemeSideEffects = false;
            }
        }

        private SidebarTheme _sidebarTheme { get; set; }

        public SidebarTheme SidebarTheme
        {
            get
            {
                return _sidebarTheme;
            }
            set
            {
                if (_sidebarTheme == value)
                {
                    return;
                }

                bool _switchingToModern = _initialized && value == SidebarTheme.Modern && _sidebarTheme != SidebarTheme.Modern;
                bool _switchingToClassic = _initialized && value == SidebarTheme.Classic && _sidebarTheme != SidebarTheme.Classic;

                if (_initialized)
                {
                    CaptureCurrentThemeSnapshot();
                }

                _sidebarTheme = value;

                NotifyPropertyChanged("SidebarTheme");
                NotifyPropertyChanged("IsThemeClassic");
                NotifyPropertyChanged("IsThemeModern");

                if (_switchingToModern)
                {
                    if (_hasModernSnapshot)
                    {
                        RestoreThemeSnapshot(_modernSnapshot);
                    }
                    else
                    {
                        ApplyThemeStylePreset(_themeStyle);
                        CaptureCurrentThemeSnapshot();
                    }
                }
                else if (_switchingToClassic)
                {
                    if (_hasClassicSnapshot)
                    {
                        RestoreThemeSnapshot(_classicSnapshot);
                    }
                    else
                    {
                        CaptureCurrentThemeSnapshot();
                    }
                }

                NotifyThemeLayoutUiState();
            }
        }

        public bool IsThemeClassic
        {
            get { return _sidebarTheme == SidebarTheme.Classic; }
            set { if (value) { SidebarTheme = SidebarTheme.Classic; } }
        }

        public bool IsThemeModern
        {
            get { return _sidebarTheme == SidebarTheme.Modern; }
            set { if (value) { SidebarTheme = SidebarTheme.Modern; } }
        }

        private ThemeStyle _themeStyle { get; set; }

        public ThemeStyle ThemeStyle
        {
            get
            {
                return _themeStyle;
            }
            set
            {
                if (_themeStyle == value)
                {
                    return;
                }

                _themeStyle = value;

                NotifyPropertyChanged("ThemeStyle");
                NotifyPropertyChanged("IsStyleFrostedGlass");
                NotifyPropertyChanged("IsStyleSolid");
                NotifyPropertyChanged("IsStyleTransparent");
                NotifyPropertyChanged("IsStyleLight");

                if (_initialized && _sidebarTheme == SidebarTheme.Modern)
                {
                    ApplyThemeStylePreset(value);
                }

                NotifyThemeLayoutUiState();
            }
        }

        public void SelectThemeStylePreset(ThemeStyle style)
        {
            bool changed = _themeStyle != style;
            _themeStyle = style;

            if (changed)
            {
                NotifyPropertyChanged("ThemeStyle");
                NotifyPropertyChanged("IsStyleFrostedGlass");
                NotifyPropertyChanged("IsStyleSolid");
                NotifyPropertyChanged("IsStyleTransparent");
                NotifyPropertyChanged("IsStyleLight");
            }

            if (_initialized && _sidebarTheme == SidebarTheme.Modern)
            {
                ApplyThemeStylePreset(style);
            }

            NotifyThemeLayoutUiState();
        }

        public bool IsStyleFrostedGlass
        {
            get { return _themeStyle == ThemeStyle.FrostedGlass; }
            set { if (value) { SelectThemeStylePreset(ThemeStyle.FrostedGlass); } }
        }

        public bool IsStyleSolid
        {
            get { return _themeStyle == ThemeStyle.Solid; }
            set { if (value) { SelectThemeStylePreset(ThemeStyle.Solid); } }
        }

        public bool IsStyleTransparent
        {
            get { return _themeStyle == ThemeStyle.Transparent; }
            set { if (value) { SelectThemeStylePreset(ThemeStyle.Transparent); } }
        }

        public bool IsStyleLight
        {
            get { return _themeStyle == ThemeStyle.Light; }
            set { if (value) { SelectThemeStylePreset(ThemeStyle.Light); } }
        }

        public bool MatchesThemeStylePreset(ThemeStyle style)
        {
            bool expectedShadow = Framework.Settings.DefaultTextShadowForStyle(style);
            if (_textShadow != expectedShadow || _autoBGColor)
            {
                return false;
            }

            switch (style)
            {
                case ThemeStyle.FrostedGlass:
                    return _glassBackground &&
                           string.Equals(_bgColor, "#0E121A", StringComparison.OrdinalIgnoreCase) &&
                           Math.Abs(_bgOpacity - 0.40d) < 0.005d &&
                           string.Equals(_fontColor, "#F2F5F9", StringComparison.OrdinalIgnoreCase) &&
                           _useCardStyle;

                case ThemeStyle.Solid:
                    return !_glassBackground &&
                           string.Equals(_bgColor, "#111419", StringComparison.OrdinalIgnoreCase) &&
                           Math.Abs(_bgOpacity - 1.00d) < 0.005d &&
                           string.Equals(_fontColor, "#F2F5F9", StringComparison.OrdinalIgnoreCase) &&
                           _useCardStyle;

                case ThemeStyle.Transparent:
                    return !_glassBackground &&
                           string.Equals(_bgColor, "#000000", StringComparison.OrdinalIgnoreCase) &&
                           Math.Abs(_bgOpacity - 0.00d) < 0.005d &&
                           string.Equals(_fontColor, "#F2F5F9", StringComparison.OrdinalIgnoreCase) &&
                           !_useCardStyle;

                case ThemeStyle.Light:
                    return _glassBackground &&
                           string.Equals(_bgColor, "#F3F4F7", StringComparison.OrdinalIgnoreCase) &&
                           Math.Abs(_bgOpacity - 0.85d) < 0.005d &&
                           string.Equals(_fontColor, "#1A1E25", StringComparison.OrdinalIgnoreCase) &&
                           _useCardStyle;

                default:
                    return false;
            }
        }

        public bool IsStyleCustom => _sidebarTheme == SidebarTheme.Modern && !MatchesThemeStylePreset(_themeStyle);

        public string ThemeStyleHeaderLabel => IsStyleCustom
            ? string.Format(Resources.SettingsUiThemeStyleCustomHeaderFormat, Resources.SettingsUiThemeStyleHeader, Resources.SettingsUiStyleCustom)
            : Resources.SettingsUiThemeStyleHeader;

        public bool IsStylePresetFrostedGlass
        {
            get { return _themeStyle == ThemeStyle.FrostedGlass && !IsStyleCustom; }
            set { if (value) { SelectThemeStylePreset(ThemeStyle.FrostedGlass); } }
        }

        public bool IsStylePresetSolid
        {
            get { return _themeStyle == ThemeStyle.Solid && !IsStyleCustom; }
            set { if (value) { SelectThemeStylePreset(ThemeStyle.Solid); } }
        }

        public bool IsStylePresetTransparent
        {
            get { return _themeStyle == ThemeStyle.Transparent && !IsStyleCustom; }
            set { if (value) { SelectThemeStylePreset(ThemeStyle.Transparent); } }
        }

        public bool IsStylePresetLight
        {
            get { return _themeStyle == ThemeStyle.Light && !IsStyleCustom; }
            set { if (value) { SelectThemeStylePreset(ThemeStyle.Light); } }
        }

        public bool ShowModernBgOpacity => _sidebarTheme == SidebarTheme.Modern &&
            (_themeStyle == ThemeStyle.Solid || _themeStyle == ThemeStyle.FrostedGlass);

        public bool ShowGlassScope => _glassBackground && _useCardStyle;

        public bool ShowModernGlassBlur => _sidebarTheme == SidebarTheme.Modern && _glassBackground;

        private void NotifyThemeLayoutUiState()
        {
            if (!_initialized)
            {
                return;
            }

            RaiseUiOnlyPropertyChanged("IsStyleCustom");
            RaiseUiOnlyPropertyChanged("ThemeStyleHeaderLabel");
            RaiseUiOnlyPropertyChanged("IsStylePresetFrostedGlass");
            RaiseUiOnlyPropertyChanged("IsStylePresetSolid");
            RaiseUiOnlyPropertyChanged("IsStylePresetTransparent");
            RaiseUiOnlyPropertyChanged("IsStylePresetLight");
            RaiseUiOnlyPropertyChanged("ShowModernBgOpacity");
            RaiseUiOnlyPropertyChanged("ShowGlassScope");
            RaiseUiOnlyPropertyChanged("ShowModernGlassBlur");
        }

        private bool _textShadow { get; set; }

        public bool TextShadow
        {
            get
            {
                return _textShadow;
            }
            set
            {
                if (_textShadow == value)
                {
                    return;
                }

                _textShadow = value;

                NotifyPropertyChanged("TextShadow");
                NotifyThemeLayoutUiState();
            }
        }

        public void ApplyThemeStylePreset(ThemeStyle style)
        {
            _suppressThemeSideEffects = true;
            try
            {
                TextShadow = Framework.Settings.DefaultTextShadowForStyle(style);

                switch (style)
                {
                    case ThemeStyle.FrostedGlass:
                        GlassBackground = true;
                        AutoBGColor = false;
                        BGColor = "#0E121A";
                        BGOpacity = 0.40d;
                        FontColor = "#F2F5F9";
                        UseCardStyle = true;
                        ShowAccentBars = true;
                        if (AlwaysTop) { AlwaysTop = false; }
                        break;

                    case ThemeStyle.Solid:
                        GlassBackground = false;
                        AutoBGColor = false;
                        BGColor = "#111419";
                        BGOpacity = 1.00d;
                        FontColor = "#F2F5F9";
                        UseCardStyle = true;
                        ShowAccentBars = true;
                        break;

                    case ThemeStyle.Transparent:
                        GlassBackground = false;
                        AutoBGColor = false;
                        BGColor = "#000000";
                        BGOpacity = 0.00d;
                        FontColor = "#F2F5F9";
                        UseCardStyle = false;
                        ShowAccentBars = true;
                        break;

                    case ThemeStyle.Light:
                        GlassBackground = true;
                        AutoBGColor = false;
                        BGColor = "#F3F4F7";
                        BGOpacity = 0.85d;
                        FontColor = "#1A1E25";
                        UseCardStyle = true;
                        ShowAccentBars = true;
                        if (AlwaysTop) { AlwaysTop = false; }
                        break;
                }

                NotifyBGMode();
            }
            finally
            {
                _suppressThemeSideEffects = false;
            }

            NotifyThemeLayoutUiState();
        }

        private bool _useCardStyle { get; set; }

        public bool UseCardStyle
        {
            get { return _useCardStyle; }
            set
            {
                _useCardStyle = value;
                NotifyPropertyChanged("UseCardStyle");
                NotifyPropertyChanged("AccentColorEnabled");
                NotifyThemeLayoutUiState();
            }
        }

        private bool _showAccentBars { get; set; }

        public bool AccentColorEnabled => ShowAccentBars || UseCardStyle;

        public bool ShowAccentBars
        {
            get
            {
                return _showAccentBars;
            }
            set
            {
                bool changed = _showAccentBars != value;
                _showAccentBars = value;

                if (!value && _accentBarStyle != AccentBarStyle.Off)
                {
                    _accentBarStyle = AccentBarStyle.Off;
                    NotifyAccentBarStyleProperties();
                }
                else if (value && _accentBarStyle == AccentBarStyle.Off)
                {
                    _accentBarStyle = AccentBarStyle.Left;
                    NotifyAccentBarStyleProperties();
                }

                if (changed)
                {
                    NotifyPropertyChanged("ShowAccentBars");
                    NotifyPropertyChanged("AccentColorEnabled");
                }
            }
        }

        private AccentBarStyle _accentBarStyle { get; set; } = AccentBarStyle.Left;

        public AccentBarStyle AccentBarStyle
        {
            get
            {
                return _accentBarStyle;
            }
            set
            {
                bool shouldShow = value != AccentBarStyle.Off;
                if (_accentBarStyle == value)
                {
                    if (_showAccentBars != shouldShow)
                    {
                        _showAccentBars = shouldShow;
                        NotifyPropertyChanged("ShowAccentBars");
                        NotifyPropertyChanged("AccentColorEnabled");
                    }
                    return;
                }

                _accentBarStyle = value;

                if (_showAccentBars != shouldShow)
                {
                    _showAccentBars = shouldShow;
                    NotifyPropertyChanged("ShowAccentBars");
                    NotifyPropertyChanged("AccentColorEnabled");
                }

                NotifyAccentBarStyleProperties();
            }
        }

        private void NotifyAccentBarStyleProperties()
        {
            NotifyPropertyChanged("AccentBarStyle");
            NotifyPropertyChanged("IsAccentBarLeft");
            NotifyPropertyChanged("IsAccentBarRight");
            NotifyPropertyChanged("IsAccentBarOutline");
            NotifyPropertyChanged("IsAccentBarOff");
        }

        public bool IsAccentBarLeft
        {
            get { return _accentBarStyle == AccentBarStyle.Left; }
            set { if (value) { AccentBarStyle = AccentBarStyle.Left; } }
        }

        public bool IsAccentBarRight
        {
            get { return _accentBarStyle == AccentBarStyle.Right; }
            set { if (value) { AccentBarStyle = AccentBarStyle.Right; } }
        }

        public bool IsAccentBarOutline
        {
            get { return _accentBarStyle == AccentBarStyle.Outline; }
            set { if (value) { AccentBarStyle = AccentBarStyle.Outline; } }
        }

        public bool IsAccentBarOff
        {
            get { return _accentBarStyle == AccentBarStyle.Off; }
            set { if (value) { AccentBarStyle = AccentBarStyle.Off; } }
        }

        private string _accentColor { get; set; }

        public string AccentColor
        {
            get
            {
                return _accentColor;
            }
            set
            {
                _accentColor = value;

                NotifyPropertyChanged("AccentColor");
            }
        }

        private FontOption _fontOption { get; set; }

        public FontOption FontOption
        {
            get
            {
                return _fontOption;
            }
            set
            {
                _fontOption = value;

                NotifyPropertyChanged("FontOption");
            }
        }

        private FontOption[] _fontFamilyItems { get; set; }

        public FontOption[] FontFamilyItems
        {
            get
            {
                return _fontFamilyItems;
            }
            set
            {
                _fontFamilyItems = value;

                NotifyPropertyChanged("FontFamilyItems");
            }
        }

        private string _fontColor { get; set; }

        public string FontColor
        {
            get
            {
                return _fontColor;
            }
            set
            {
                _fontColor = value;

                NotifyPropertyChanged("FontColor");
                NotifyThemeLayoutUiState();
            }
        }

        private string _alertFontColor { get; set; }

        public string AlertFontColor
        {
            get
            {
                return _alertFontColor;
            }
            set
            {
                _alertFontColor = value;

                NotifyPropertyChanged("AlertFontColor");
            }
        }

        private bool _alertBlink { get; set; } = true;
        
        public bool AlertBlink
        {
            get
            {
                return _alertBlink;
            }
            set
            {
                _alertBlink = value;

                NotifyPropertyChanged("AlertBlink");
            }
        }

        private void RaiseUiOnlyPropertyChanged(string propertyName)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }

        private void InitDateSetting(DateSetting current)
        {
            DateSetting effective = (current == null || string.IsNullOrEmpty(current.Format)) ? DateSetting.Short : current;
            _dateSetting = effective;

            if (DateSetting.IsBuiltInPreset(effective.Format))
            {
                _selectedDateSetting = DateSettingItems.FirstOrDefault(d => d.Equals(effective)) ?? DateSetting.Short;
                _isCustomDateFormat = false;
                _customDateFormat = string.Equals(effective.Format, DateSetting.Disabled.Format, StringComparison.Ordinal)
                    ? DateSetting.DayFirstFull.Format
                    : effective.Format;
            }
            else
            {
                _selectedDateSetting = DateSetting.Custom;
                _isCustomDateFormat = true;
                _customDateFormat = effective.Format;
            }

            ApplyCustomDateFormat(_customDateFormat, updateDateSetting: false);
        }

        private void ApplyCustomDateFormat(string candidate, bool updateDateSetting)
        {
            if (DateSetting.TryFormatDate(DateTime.Today, candidate, out string preview))
            {
                _isCustomDateFormatValid = true;
                _customDatePreview = preview;
                RaiseUiOnlyPropertyChanged(nameof(IsCustomDateFormatValid));
                RaiseUiOnlyPropertyChanged(nameof(CustomDatePreview));

                if (updateDateSetting && _isCustomDateFormat)
                {
                    DateSetting = new DateSetting(candidate);
                }
            }
            else
            {
                _isCustomDateFormatValid = false;
                string prevPreview = (_dateSetting != null && !_dateSetting.Equals(DateSetting.Disabled))
                    ? _dateSetting.FormatDate(DateTime.Today)
                    : string.Empty;
                _customDatePreview = string.IsNullOrEmpty(prevPreview)
                    ? Resources.SettingsDateFormatCustomInvalid
                    : $"{Resources.SettingsDateFormatCustomInvalid} ({prevPreview})";
                RaiseUiOnlyPropertyChanged(nameof(IsCustomDateFormatValid));
                RaiseUiOnlyPropertyChanged(nameof(CustomDatePreview));
            }
        }

        private DateSetting _dateSetting { get; set; }

        public DateSetting DateSetting
        {
            get
            {
                return _dateSetting;
            }
            set
            {
                DateSetting next = (value == null || string.IsNullOrEmpty(value.Format)) ? DateSetting.Short : value;
                if (Equals(_dateSetting, next))
                {
                    return;
                }

                _dateSetting = next;

                NotifyPropertyChanged("DateSetting");
            }
        }

        private DateSetting _selectedDateSetting { get; set; }

        public DateSetting SelectedDateSetting
        {
            get
            {
                return _selectedDateSetting;
            }
            set
            {
                DateSetting next = value ?? DateSetting.Short;
                if (Equals(_selectedDateSetting, next))
                {
                    return;
                }

                _selectedDateSetting = next;
                RaiseUiOnlyPropertyChanged(nameof(SelectedDateSetting));

                if (_selectedDateSetting.Equals(DateSetting.Custom))
                {
                    _isCustomDateFormat = true;
                    RaiseUiOnlyPropertyChanged(nameof(IsCustomDateFormat));

                    if (string.IsNullOrWhiteSpace(_customDateFormat))
                    {
                        _customDateFormat = (_dateSetting != null && !_dateSetting.Equals(DateSetting.Disabled) && !string.IsNullOrWhiteSpace(_dateSetting.Format))
                            ? _dateSetting.Format
                            : DateSetting.DayFirstFull.Format;
                        RaiseUiOnlyPropertyChanged(nameof(CustomDateFormat));
                    }

                    ApplyCustomDateFormat(_customDateFormat, updateDateSetting: _dateSetting == null || _dateSetting.Equals(DateSetting.Disabled));
                }
                else
                {
                    _isCustomDateFormat = false;
                    RaiseUiOnlyPropertyChanged(nameof(IsCustomDateFormat));

                    if (!string.Equals(_selectedDateSetting.Format, DateSetting.Disabled.Format, StringComparison.Ordinal))
                    {
                        _customDateFormat = _selectedDateSetting.Format;
                        RaiseUiOnlyPropertyChanged(nameof(CustomDateFormat));
                    }

                    DateSetting = _selectedDateSetting;
                }
            }
        }

        private bool _isCustomDateFormat { get; set; }

        public bool IsCustomDateFormat
        {
            get
            {
                return _isCustomDateFormat;
            }
        }

        private string _customDateFormat { get; set; }

        public string CustomDateFormat
        {
            get
            {
                return _customDateFormat;
            }
            set
            {
                if (string.Equals(_customDateFormat, value, StringComparison.Ordinal))
                {
                    return;
                }

                _customDateFormat = value;
                RaiseUiOnlyPropertyChanged(nameof(CustomDateFormat));
                ApplyCustomDateFormat(value, updateDateSetting: true);
            }
        }

        private string _customDatePreview { get; set; }

        public string CustomDatePreview
        {
            get
            {
                return _customDatePreview;
            }
        }

        private bool _isCustomDateFormatValid { get; set; } = true;

        public bool IsCustomDateFormatValid
        {
            get
            {
                return _isCustomDateFormatValid;
            }
        }

        private DateSetting[] _dateSettingItems { get; set; }

        public DateSetting[] DateSettingItems
        {
            get
            {
                return _dateSettingItems;
            }
            set
            {
                _dateSettingItems = value;

                NotifyPropertyChanged("DateSettingItems");
            }
        }

        private bool _collapseMenuBar { get; set; }

        public bool CollapseMenuBar
        {
            get
            {
                return _collapseMenuBar;
            }
            set
            {
                _collapseMenuBar = value;

                NotifyPropertyChanged("CollapseMenuBar");
            }
        }

        private bool _initiallyHidden { get; set; }
        
        public bool InitiallyHidden
        {
            get
            {
                return _initiallyHidden;
            }
            set
            {
                _initiallyHidden = value;

                NotifyPropertyChanged("InitiallyHidden");
            }
        }

        private bool _showMachineName { get; set; } = true;

        public bool ShowMachineName
        {
            get
            {
                return _showMachineName;
            }
            set
            {
                _showMachineName = value;

                NotifyPropertyChanged("ShowMachineName");
            }
        }

        private bool _showClock { get; set; }

        public bool ShowClock
        {
            get
            {
                return _showClock;
            }
            set
            {
                _showClock = value;

                NotifyPropertyChanged("ShowClock");
            }
        }

        private bool _clock24HR { get; set; }

        public bool Clock24HR
        {
            get
            {
                return _clock24HR;
            }
            set
            {
                _clock24HR = value;

                NotifyPropertyChanged("Clock24HR");
            }
        }

        private ObservableCollection<MonitorConfig> _monitorConfig { get; set; }

        public ObservableCollection<MonitorConfig> MonitorConfig
        {
            get
            {
                return _monitorConfig;
            }
            set
            {
                _monitorConfig = value;

                _monitorConfig.CollectionChanged += Child_CollectionChanged;

                foreach (MonitorConfig _config in _monitorConfig)
                {
                    _config.PropertyChanged += Child_PropertyChanged;

                    if (_config.HardwareOC != null)
                    {
                        _config.HardwareOC.CollectionChanged += Child_CollectionChanged;

                        foreach (HardwareConfig _hardware in _config.HardwareOC)
                        {
                            _hardware.PropertyChanged += Child_PropertyChanged;
                        }
                    }

                    foreach (MetricConfig _metric in _config.Metrics)
                    {
                        _metric.PropertyChanged += Child_PropertyChanged;
                    }

                    foreach (ConfigParam _param in _config.Params)
                    {
                        _param.PropertyChanged += Child_PropertyChanged;
                    }
                }

                NotifyPropertyChanged("MonitorConfig");
            }
        }

        private MonitorConfig _selectedMonitorConfig { get; set; }

        public MonitorConfig SelectedMonitorConfig
        {
            get
            {
                return _selectedMonitorConfig;
            }
            set
            {
                _selectedMonitorConfig = value;

                NotifyPropertyChanged("SelectedMonitorConfig");
            }
        }

        private Hotkey _toggleKey { get; set; }

        public Hotkey ToggleKey
        {
            get
            {
                return _toggleKey;
            }
            set
            {
                _toggleKey = value;

                NotifyPropertyChanged("ToggleKey");
            }
        }

        private Hotkey _showKey { get; set; }

        public Hotkey ShowKey
        {
            get
            {
                return _showKey;
            }
            set
            {
                _showKey = value;

                NotifyPropertyChanged("ShowKey");
            }
        }

        private Hotkey _hideKey { get; set; }

        public Hotkey HideKey
        {
            get
            {
                return _hideKey;
            }
            set
            {
                _hideKey = value;

                NotifyPropertyChanged("HideKey");
            }
        }

        private Hotkey _reloadKey { get; set; }

        public Hotkey ReloadKey
        {
            get
            {
                return _reloadKey;
            }
            set
            {
                _reloadKey = value;

                NotifyPropertyChanged("ReloadKey");
            }
        }

        private Hotkey _closeKey { get; set; }

        public Hotkey CloseKey
        {
            get
            {
                return _closeKey;
            }
            set
            {
                _closeKey = value;

                NotifyPropertyChanged("CloseKey");
            }
        }

        private Hotkey _cycleEdgeKey { get; set; }

        public Hotkey CycleEdgeKey
        {
            get
            {
                return _cycleEdgeKey;
            }
            set
            {
                _cycleEdgeKey = value;

                NotifyPropertyChanged("CycleEdgeKey");
            }
        }

        private Hotkey _cycleScreenKey { get; set; }

        public Hotkey CycleScreenKey
        {
            get
            {
                return _cycleScreenKey;
            }
            set
            {
                _cycleScreenKey = value;

                NotifyPropertyChanged("CycleScreenKey");
            }
        }

        private Hotkey _reserveSpaceKey { get; set; }

        public Hotkey ReserveSpaceKey
        {
            get
            {
                return _reserveSpaceKey;
            }
            set
            {
                _reserveSpaceKey = value;

                NotifyPropertyChanged("ReserveSpaceKey");
            }
        }
    }

    public class DockItem
    {
        public DockEdge Value { get; set; }

        public string Text { get; set; }
    }

    public class ScreenItem
    {
        public int Index { get; set; }

        public string Text { get; set; }
    }

    public class TextAlignItem
    {
        public TextAlign Value { get; set; }

        public string Text { get; set; }
    }

    public class VerticalAlignItem
    {
        public System.Windows.VerticalAlignment Value { get; set; }

        public string Text { get; set; }
    }

    public class OverlayCornerItem
    {
        public OverlayCorner Value { get; set; }

        public string Text { get; set; }
    }

    public class QuietHourItem
    {
        public int Value { get; set; }

        public string Text { get; set; }
    }
}