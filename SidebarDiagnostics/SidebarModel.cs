using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Windows.Threading;
using SidebarDiagnostics.Monitoring;
using SidebarDiagnostics.Utilities;

namespace SidebarDiagnostics.Models
{
    public class SidebarModel : INotifyPropertyChanged, IDisposable
    {
        public SidebarModel()
        {
            InitMachineName();
            InitClock();
            InitMonitors();
            HasShellContent = true;
        }

        // Constructor for offline UI previews/tests using synthetic panels without touching hardware.
        public SidebarModel(MonitorPanel[] panels, string time, string modernTime, string date, bool showClock = true, bool showDate = true, bool showMachineName = false, string machineName = null)
        {
            ShowMachineName = showMachineName;
            MachineName = machineName ?? Environment.MachineName;
            ShowClock = showClock;
            ShowDate = showDate;
            Time = time;
            ModernTime = modernTime;
            Date = date;
            MonitorPanel[] arr = panels ?? Array.Empty<MonitorPanel>();
            MonitorManager = new MonitorManager(arr);
            DisplayPanels = new ObservableCollection<MonitorPanel>(arr);
            HasShellContent = true;
            Ready = true;
        }

        // Private constructor for instant shell startup (clock + skeletons + cached AI usage, zero hardware init).
        private SidebarModel(bool instantShell)
        {
            IsInstantShell = instantShell;
            DisplayPanels = new ObservableCollection<MonitorPanel>();
            HasShellContent = true;
        }

        public static SidebarModel CreateInstantShell()
        {
            var model = new SidebarModel(true);
            model.InitMachineName();
            model.InitClock();
            model.StartClock();

            Framework.Settings settings = Framework.Settings.Instance;
            LayoutCacheDocument doc = LayoutCache.Load();
            MonitorPanel immediateUsage = MonitorManager.CreateImmediateUsagePanel(settings.MonitorConfig);

            model.PopulateShellPanels(doc, immediateUsage, settings.MonitorConfig, startShimmer: true);
            return model;
        }

        // Offline/test helper to build the exact instant-shell state from a supplied layout cache document
        // without touching hardware or %LOCALAPPDATA%\SideMon.
        public static SidebarModel CreateInstantShellForTests(
            LayoutCacheDocument doc,
            MonitorPanel immediateUsage = null,
            MonitorConfig[] config = null,
            string time = null,
            string modernTime = null,
            string date = null,
            bool startShimmer = false)
        {
            var model = new SidebarModel(true);
            model.InitMachineName();
            if (time != null || modernTime != null || date != null)
            {
                model.ShowClock = true;
                model.ShowDate = !string.IsNullOrEmpty(date);
                model.Time = time ?? "12:00:00 PM";
                model.ModernTime = modernTime ?? "12:00";
                model.Date = date;
            }
            else
            {
                model.InitClock();
            }

            model.PopulateShellPanels(doc, immediateUsage, config ?? Framework.Settings.Instance.MonitorConfig, startShimmer);
            return model;
        }

        private void PopulateShellPanels(LayoutCacheDocument doc, MonitorPanel immediateUsage, MonitorConfig[] config, bool startShimmer)
        {
            MonitorPanel[] skeletons = LayoutCache.BuildSkeletonPanels(doc);
            var combined = new List<MonitorPanel>(skeletons.Length + 1);
            bool hasSkeleton = false;

            for (int i = 0; i < skeletons.Length; i++)
            {
                if (skeletons[i] != null)
                {
                    combined.Add(skeletons[i]);
                    hasSkeleton = true;
                }
            }

            if (immediateUsage != null && immediateUsage.HasVisibleContent)
            {
                combined.Add(immediateUsage);
            }
            else
            {
                immediateUsage?.Dispose();
            }

            // Order shell panels to match MonitorConfig descending Order
            if (config != null && combined.Count > 1)
            {
                var orderMap = new Dictionary<MonitorType, int>();
                for (int i = 0; i < config.Length; i++)
                {
                    if (config[i] != null)
                    {
                        orderMap[config[i].Type] = config[i].Order;
                    }
                }

                combined.Sort((a, b) =>
                {
                    int oa = orderMap.TryGetValue(a.PanelType, out int va) ? va : -1;
                    int ob = orderMap.TryGetValue(b.PanelType, out int vb) ? vb : -1;
                    return ob.CompareTo(oa);
                });
            }

            DisplayPanels.Clear();
            for (int i = 0; i < combined.Count; i++)
            {
                DisplayPanels.Add(combined[i]);
            }

            AttachMonitorManager(new MonitorManager(combined.ToArray()));

            if (hasSkeleton)
            {
                Framework.Settings settings = Framework.Settings.Instance;
                SkeletonShimmer.Instance.UpdateTheme(settings.IsModernLight, settings.IsModernTransparent);
                if (startShimmer)
                {
                    SkeletonShimmer.Instance.Start();
                }

                SensorStatusText = null;
            }
            else if (DisplayPanels.Count == 0)
            {
                // First run / no cache: show only clock + subtle dim "Reading sensors..." line
                SensorStatusText = Framework.Resources.SidebarReadingSensors;
            }
            else
            {
                SensorStatusText = null;
            }
        }

        // Transitions an instant-shell SidebarModel to the real live MonitorManager built in background:
        // - stops shimmer immediately
        // - fades in live values on matched cached sections (150 ms)
        // - fades in newly discovered sections not in cache (150 ms)
        // - smoothly collapses cached sections that turned out empty (150 ms height animation, STAGE 12 rule)
        // - writes layout-cache.json (unless saveLayoutCache is false in synthetic tests)
        public void ApplyLiveMonitorManager(MonitorManager liveManager, bool startPolling = true, bool saveLayoutCache = true)
        {
            SkeletonShimmer.Instance.Stop();
            SensorStatusText = null;
            IsInstantShell = false;

            if (liveManager == null)
            {
                return;
            }

            MonitorPanel[] incoming = liveManager.MonitorPanels ?? Array.Empty<MonitorPanel>();
            MonitorPanel[] finalPanels = new MonitorPanel[incoming.Length];

            // Index current shell panels by MonitorType for in-place adoption
            var existingByType = new Dictionary<MonitorType, MonitorPanel>();
            var existingList = new List<MonitorPanel>(DisplayPanels);
            for (int i = 0; i < existingList.Count; i++)
            {
                MonitorPanel p = existingList[i];
                if (p != null && !existingByType.ContainsKey(p.PanelType))
                {
                    existingByType[p.PanelType] = p;
                }
            }

            var adoptedSet = new HashSet<MonitorPanel>();

            for (int i = 0; i < incoming.Length; i++)
            {
                MonitorPanel livePanel = incoming[i];
                if (livePanel == null)
                {
                    continue;
                }

                if (existingByType.TryGetValue(livePanel.PanelType, out MonitorPanel existing) &&
                    !adoptedSet.Contains(existing) &&
                    livePanel.HasVisibleContent)
                {
                    bool wasSkeleton = existing.IsSkeleton;
                    existing.AdoptLivePanel(livePanel, fadeValues: wasSkeleton);
                    livePanel.Dispose();
                    finalPanels[i] = existing;
                    adoptedSet.Add(existing);
                }
                else
                {
                    finalPanels[i] = livePanel;
                    DisplayPanels.Add(livePanel);
                    if (livePanel.HasVisibleContent)
                    {
                        livePanel.TriggerPanelFadeIn();
                    }
                }
            }

            // Smoothly collapse cached sections that turned out empty (STAGE 12 rule)
            for (int i = 0; i < existingList.Count; i++)
            {
                MonitorPanel leftover = existingList[i];
                if (leftover != null && !adoptedSet.Contains(leftover))
                {
                    MonitorPanel toCollapse = leftover;
                    toCollapse.BeginCollapse(() =>
                    {
                        DisplayPanels.Remove(toCollapse);
                        toCollapse.Dispose();
                    });
                }
            }

            // Reorder non-collapsing panels to match liveManager's configured order
            int targetIndex = 0;
            for (int i = 0; i < finalPanels.Length; i++)
            {
                MonitorPanel panel = finalPanels[i];
                if (panel == null)
                {
                    continue;
                }

                int currentIndex = DisplayPanels.IndexOf(panel);
                if (currentIndex >= 0 && currentIndex != targetIndex && targetIndex < DisplayPanels.Count)
                {
                    DisplayPanels.Move(currentIndex, targetIndex);
                }

                targetIndex++;
            }

            // Detach shell MonitorManager without disposing adopted panels (now owned by liveManager)
            if (_monitorManager != null)
            {
                _monitorManager.PropertyChanged -= MonitorManager_PropertyChanged;
                _monitorManager.AttachAdoptedPanels(Array.Empty<MonitorPanel>());
                _monitorManager.Dispose();
                _monitorManager = null;
            }

            liveManager.AttachAdoptedPanels(finalPanels);
            AttachMonitorManager(liveManager);

            if (startPolling)
            {
                StartMonitors();
            }

            if (saveLayoutCache)
            {
                LayoutCache.Save(liveManager);
            }
        }

        private void AttachMonitorManager(MonitorManager manager)
        {
            if (_monitorManager != null)
            {
                _monitorManager.PropertyChanged -= MonitorManager_PropertyChanged;
            }

            MonitorManager = manager;

            if (_monitorManager != null)
            {
                _monitorManager.PropertyChanged += MonitorManager_PropertyChanged;
            }
        }

        private void MonitorManager_PropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e != null && string.Equals(e.PropertyName, "MonitorPanels", StringComparison.Ordinal))
            {
                MonitorPanel[] panels = _monitorManager?.MonitorPanels;
                var dispatcher = System.Windows.Application.Current?.Dispatcher;
                if (dispatcher != null && !dispatcher.CheckAccess())
                {
                    dispatcher.BeginInvoke(new Action(() => SyncDisplayPanels(panels)));
                }
                else
                {
                    SyncDisplayPanels(panels);
                }
            }
        }

        private void SyncDisplayPanels(MonitorPanel[] panels)
        {
            if (DisplayPanels == null)
            {
                DisplayPanels = new ObservableCollection<MonitorPanel>();
            }

            DisplayPanels.Clear();
            if (panels != null)
            {
                for (int i = 0; i < panels.Length; i++)
                {
                    if (panels[i] != null)
                    {
                        DisplayPanels.Add(panels[i]);
                    }
                }
            }
        }

        public void RefreshClockAndHeader()
        {
            ShowMachineName = Framework.Settings.Instance.ShowMachineName;
            MachineName = Environment.MachineName;

            bool wantClock = Framework.Settings.Instance.ShowClock;
            ShowClock = wantClock;

            Framework.DateSetting dateSetting = Framework.Settings.Instance.DateSetting ?? Framework.DateSetting.Short;
            ShowDate = wantClock && !dateSetting.Equals(Framework.DateSetting.Disabled);

            NotifyPropertyChanged("TimeTitle");

            if (wantClock)
            {
                _lastDateDay = DateTime.MinValue;
                UpdateClock();
                if (_clockTimer == null && !_disposed)
                {
                    StartClock();
                }
                else if (_clockTimer != null && _clockTimer.IsEnabled)
                {
                    _clockTimer.Interval = GetClockInterval(DateTime.Now);
                }
            }
            else
            {
                DisposeClock();
            }
        }

        public void RefreshAlertAppearance()
        {
            MonitorManager?.RefreshAlertAppearance();
        }

        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        protected virtual void Dispose(bool disposing)
        {
            if (!_disposed)
            {
                if (disposing)
                {
                    if (IsInstantShell)
                    {
                        SkeletonShimmer.Instance.Stop();
                    }

                    DisposeClock();
                    DisposeMonitors();
                }

                _disposed = true;
            }
        }

        ~SidebarModel()
        {
            Dispose(false);
        }

        public void Start()
        {
            if (_clockTimer == null)
            {
                StartClock();
            }

            if (_monitorTimer == null)
            {
                StartMonitors();
            }
        }

        public void Reload()
        {
            DisposeMonitors();
            InitMonitors();
            StartMonitors();
        }

        // Background-safe reload of monitors only (never touches UI thread): disposes old monitors
        // first so two LibreHardwareMonitor Computers never run simultaneously, then returns the
        // new MonitorManager for the UI thread to attach and start.
        internal MonitorManager RebuildMonitorsOffUiThread()
        {
            DisposeMonitors();
            var manager = new MonitorManager(Framework.Settings.Instance.MonitorConfig);
            manager.Update();
            return manager;
        }

        internal void AttachRebuiltMonitorManager(MonitorManager manager, bool saveLayoutCache = true)
        {
            lock (_updateLock)
            {
                AttachMonitorManager(manager);
            }

            SyncDisplayPanels(manager?.MonitorPanels);
            StartMonitors();

            if (saveLayoutCache && manager != null)
            {
                LayoutCache.Save(manager);
            }
        }

        private volatile bool _isPaused;

        public void Pause()
        {
            _isPaused = true;
            ModernBar.AnimationsEnabled = false;
            Sparkline.RenderingEnabled = false;
            SkeletonShimmer.Instance.Stop();
            AlertBlinker.SetPaused(true);
            Devices.DeviceBatteryService.Instance.Pause();
            // The clock is NOT paused: a 1 s text update costs nothing, and every pause
            // reason (fullscreen, lock, display off) that failed to clear used to leave
            // a frozen clock on screen.
            PauseMonitors();
        }

        internal static void ResumeGlobalRendering()
        {
            ModernBar.AnimationsEnabled = true;
            Sparkline.RenderingEnabled = true;
            AlertBlinker.SetPaused(false);
            Devices.DeviceBatteryService.Instance.Resume();
        }

        public void Resume()
        {
            _isPaused = false;
            ResumeGlobalRendering();
            if (IsInstantShell && !Ready && DisplayPanels != null && DisplayPanels.Any(p => p != null && p.IsSkeleton))
            {
                SkeletonShimmer.Instance.Start();
            }

            ResumeClock();
            ResumeMonitors();
        }

        public void NotifyPropertyChanged(string propertyName)
        {
            PropertyChangedEventHandler handler = PropertyChanged;
            if (handler == null)
            {
                return;
            }

            UiNotify.PostPropertyChanged(this, handler, propertyName);
        }

        public event PropertyChangedEventHandler PropertyChanged;

        private void InitMachineName()
        {
            ShowMachineName = Framework.Settings.Instance.ShowMachineName;

            MachineName = Environment.MachineName;
        }

        private void InitClock()
        {
            ShowClock = Framework.Settings.Instance.ShowClock;

            if (!ShowClock)
            {
                return;
            }

            Framework.DateSetting _dateSetting = Framework.Settings.Instance.DateSetting ?? Framework.DateSetting.Short;
            ShowDate = !_dateSetting.Equals(Framework.DateSetting.Disabled);

            UpdateClock();
        }

        private void InitMonitors()
        {
            lock (_updateLock)
            {
                var manager = new MonitorManager(Framework.Settings.Instance.MonitorConfig);
                manager.Update();
                AttachMonitorManager(manager);
            }

            SyncDisplayPanels(_monitorManager?.MonitorPanels);
        }

        private static bool ClockShowsSeconds => !Framework.Settings.Instance.IsModernTheme;

        private static TimeSpan GetClockInterval(DateTime now)
        {
            if (ClockShowsSeconds)
            {
                return TimeSpan.FromSeconds(1);
            }

            int msUntilNextMinute = (60 - now.Second) * 1000 - now.Millisecond + 50;
            if (msUntilNextMinute < 250)
            {
                msUntilNextMinute += 60000;
            }
            return TimeSpan.FromMilliseconds(msUntilNextMinute);
        }

        private void StartClock()
        {
            if (!ShowClock)
            {
                return;
            }

            DisposeClock();

            // Normal, not Background: a Background timer only ticks when the dispatcher is
            // idle, so a busy UI (glass region updates, animations, reloads) could starve
            // it and the clock visibly stopped.
            _clockTimer = new DispatcherTimer(DispatcherPriority.Normal);
            _clockTimer.Interval = GetClockInterval(DateTime.Now);
            _clockTimer.Tick += ClockTimer_Tick;
            _clockTimer.Start();
        }

        // Sensor polling runs on a threadpool timer so slow hardware reads never
        // stall the UI; bindings marshal the resulting scalar changes themselves.
        private void StartMonitors()
        {
            _monitorTimer = new System.Timers.Timer(Framework.Settings.Instance.PollingInterval);
            _monitorTimer.AutoReset = true;
            _monitorTimer.Elapsed += MonitorTimer_Elapsed;
            _monitorTimer.Start();
        }

        private DateTime _lastDateDay = DateTime.MinValue;
        private string _lastDateFormat;
        private string _lastDateCultureName;

        private void UpdateClock()
        {
            DateTime _now = DateTime.Now;

            Time = _now.ToString(Framework.Settings.Instance.Clock24HR ? "H:mm:ss" : "h:mm:ss tt", Culture.CultureInfo);
            ModernTime = _now.ToString(Framework.Settings.Instance.Clock24HR ? "HH:mm" : "h:mm tt", Culture.CultureInfo);

            if (ShowDate)
            {
                Framework.DateSetting _dateSetting = Framework.Settings.Instance.DateSetting ?? Framework.DateSetting.Short;
                string fmt = _dateSetting.Format;
                string cultureName = Culture.CultureInfo?.Name ?? string.Empty;

                if (_now.Date != _lastDateDay ||
                    !string.Equals(fmt, _lastDateFormat, StringComparison.Ordinal) ||
                    !string.Equals(cultureName, _lastDateCultureName, StringComparison.Ordinal) ||
                    string.IsNullOrEmpty(Date))
                {
                    _lastDateDay = _now.Date;
                    _lastDateFormat = fmt;
                    _lastDateCultureName = cultureName;

                    if (Framework.DateSetting.TryFormatDate(_now, fmt, out string _formattedDate))
                    {
                        Date = _formattedDate;
                    }
                    else if (string.IsNullOrEmpty(Date))
                    {
                        Date = _dateSetting.FormatDate(_now);
                    }
                }
            }
        }

        private void PauseClock()
        {
            if (_clockTimer != null)
            {
                _clockTimer.Stop();
            }
        }

        private void PauseMonitors()
        {
            if (_monitorTimer != null)
            {
                _monitorTimer.Stop();
            }
        }

        private void ResumeClock()
        {
            if (_clockTimer != null)
            {
                UpdateClock();
                _clockTimer.Interval = GetClockInterval(DateTime.Now);
                _clockTimer.Start();
            }
        }

        private void ResumeMonitors()
        {
            if (_monitorTimer != null)
            {
                _monitorTimer.Start();
            }
        }

        private void DisposeClock()
        {
            if (_clockTimer != null)
            {
                _clockTimer.Stop();
                _clockTimer.Tick -= ClockTimer_Tick;
                _clockTimer = null;
            }
        }

        private void DisposeMonitors()
        {
            if (_monitorTimer != null)
            {
                _monitorTimer.Stop();
                _monitorTimer.Elapsed -= MonitorTimer_Elapsed;
                _monitorTimer.Dispose();
                _monitorTimer = null;
            }

            lock (_updateLock)
            {
                if (_monitorManager != null)
                {
                    _monitorManager.PropertyChanged -= MonitorManager_PropertyChanged;
                    _monitorManager.Dispose();
                    _monitorManager = null;
                }
            }
        }

        private void ClockTimer_Tick(object sender, EventArgs e)
        {
            UpdateClock();
            if (_clockTimer != null && _clockTimer.IsEnabled && !ClockShowsSeconds)
            {
                _clockTimer.Interval = GetClockInterval(DateTime.Now);
            }
        }

        private void MonitorTimer_Elapsed(object sender, System.Timers.ElapsedEventArgs e)
        {
            // skip the tick if the previous update is still running
            if (!System.Threading.Monitor.TryEnter(_updateLock))
            {
                return;
            }

            try
            {
                MonitorManager _manager = _monitorManager;

                if (_manager != null && !_disposed)
                {
                    _manager.Update();

                    // This timer only runs while this model is live and not paused. If a stale
                    // Pause() (an old model during a reload, overlapping pause reasons) left the
                    // shared rendering flags off, turn them back on so graphs and bar animations
                    // cannot silently stop while values keep updating.
                    if (!Sparkline.RenderingEnabled || !ModernBar.AnimationsEnabled || Devices.DeviceBatteryService.Instance.IsPaused)
                    {
                        System.Windows.Application.Current?.Dispatcher.BeginInvoke(new Action(() =>
                        {
                            if (!_disposed && !_isPaused)
                            {
                                ResumeGlobalRendering();
                            }
                        }));
                    }
                }
            }
            catch (Exception ex)
            {
                ErrorLog.Write(ex);
            }
            finally
            {
                System.Threading.Monitor.Exit(_updateLock);
            }
        }

        private bool _ready { get; set; } = false;

        public bool Ready
        {
            get
            {
                return _ready;
            }
            set
            {
                _ready = value;

                NotifyPropertyChanged("Ready");
            }
        }

        private bool _showMachineName { get; set; }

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

        private string _machineName { get; set; }

        public string MachineName
        {
            get
            {
                return _machineName;
            }
            set
            {
                _machineName = value;

                NotifyPropertyChanged("MachineName");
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

        private string _time { get; set; }

        public string Time
        {
            get
            {
                return _time;
            }
            set
            {
                if (string.Equals(_time, value, StringComparison.Ordinal))
                {
                    return;
                }

                _time = value;

                NotifyPropertyChanged("Time");
            }
        }

        private string _modernTime { get; set; }

        public string ModernTime
        {
            get
            {
                return _modernTime;
            }
            set
            {
                if (string.Equals(_modernTime, value, StringComparison.Ordinal))
                {
                    return;
                }

                _modernTime = value;

                NotifyPropertyChanged("ModernTime");
            }
        }

        private bool _showDate { get; set; }

        public bool ShowDate
        {
            get
            {
                return _showDate;
            }
            set
            {
                _showDate = value;

                NotifyPropertyChanged("ShowDate");
            }
        }

        private string _date { get; set; }

        public string Date
        {
            get
            {
                return _date;
            }
            set
            {
                if (string.Equals(_date, value, StringComparison.Ordinal))
                {
                    return;
                }

                _date = value;

                NotifyPropertyChanged("Date");
            }
        }

        public string TimeTitle => Framework.Resources.Time;

        private bool _hasShellContent { get; set; } = false;

        public bool HasShellContent
        {
            get { return _hasShellContent; }
            set
            {
                if (_hasShellContent == value) return;
                _hasShellContent = value;
                NotifyPropertyChanged("HasShellContent");
            }
        }

        public bool IsInstantShell { get; private set; } = false;

        private string _sensorStatusText;

        public string SensorStatusText
        {
            get { return _sensorStatusText; }
            set
            {
                if (string.Equals(_sensorStatusText, value, StringComparison.Ordinal)) return;
                _sensorStatusText = value;
                NotifyPropertyChanged("SensorStatusText");
                NotifyPropertyChanged("HasSensorStatusText");
            }
        }

        public bool HasSensorStatusText => !string.IsNullOrEmpty(_sensorStatusText);

        private ObservableCollection<MonitorPanel> _displayPanels;

        public ObservableCollection<MonitorPanel> DisplayPanels
        {
            get { return _displayPanels; }
            private set
            {
                _displayPanels = value;
                NotifyPropertyChanged("DisplayPanels");
            }
        }

        private MonitorManager _monitorManager { get; set; }

        public MonitorManager MonitorManager
        {
            get
            {
                return _monitorManager;
            }
            set
            {
                _monitorManager = value;

                NotifyPropertyChanged("MonitorManager");
            }
        }

        private DispatcherTimer _clockTimer { get; set; }

        private System.Timers.Timer _monitorTimer { get; set; }

        private readonly object _updateLock = new object();

        private volatile bool _disposed = false;
    }
}
