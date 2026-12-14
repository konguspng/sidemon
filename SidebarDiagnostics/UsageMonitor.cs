using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using SidebarDiagnostics.Framework;

namespace SidebarDiagnostics.Monitoring
{
    // One row in the sidebar: a quota window ("5-hour 33% - 2h 10m") or a status line.
    // Rendered by the same metric template (label, value, accent bar) as every other
    // monitor; numeric rows also feed the bar and the alert color.
    public class UsageMetric : BaseMetric
    {
        public UsageMetric(MetricKey key, string label, bool round, double alertValue) : base(key, DataType.Percent, label, round, alertValue)
        {
        }

        public new void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        ~UsageMetric()
        {
            Dispose(false);
        }

        // quota rows are polled every few minutes: a history graph of them is meaningless,
        // and rows are rebuilt when the provider's window set changes
        public override bool IsNumeric
        {
            get { return false; }
        }

        private double _rowOpacity = 1.0;

        public double RowOpacity
        {
            get { return _rowOpacity; }
            set { if (_rowOpacity == value) return; _rowOpacity = value; NotifyPropertyChanged("RowOpacity"); }
        }

        // second, smaller line under the bar ("resets in 4h 24m"); null hides it
        private string _resetText;

        public string ResetText
        {
            get
            {
                return _resetText;
            }
            private set
            {
                if (string.Equals(_resetText, value, StringComparison.Ordinal))
                {
                    return;
                }

                _resetText = value;

                NotifyPropertyChanged("ResetText");
            }
        }

        private string _shortResetText;

        public string ShortResetText
        {
            get { return _shortResetText; }
            private set
            {
                if (string.Equals(_shortResetText, value, StringComparison.Ordinal)) return;
                _shortResetText = value;
                NotifyPropertyChanged("ShortResetText");
            }
        }

        private string _staleNoteText;

        public string StaleNoteText
        {
            get { return _staleNoteText; }
            private set
            {
                if (string.Equals(_staleNoteText, value, StringComparison.Ordinal)) return;
                _staleNoteText = value;
                NotifyPropertyChanged("StaleNoteText");
                NotifyPropertyChanged("HasStaleNote");
            }
        }

        public bool HasStaleNote => !string.IsNullOrEmpty(_staleNoteText);

        public bool HasUsageValue => _hasValue;

        public override bool HasBar => _hasValue;

        // used percentage (0..100); the reset countdown goes on its own line
        public void SetUsage(double percent, string resetText, string shortResetText = null, string staleNoteText = null)
        {
            if (_hasValue && _lastPercent == percent &&
                string.Equals(_lastSuffix, resetText, StringComparison.Ordinal) &&
                string.Equals(_shortResetText, shortResetText, StringComparison.Ordinal) &&
                string.Equals(_staleNoteText, staleNoteText, StringComparison.Ordinal))
            {
                return;
            }

            bool prevHasValue = _hasValue;
            _hasValue = true;
            _lastPercent = percent;
            _lastSuffix = resetText;
            _lastNote = null;

            Update(percent);

            Text = string.Format("{0:#,##0.##}%", percent.Round(_round));

            ResetText = string.IsNullOrEmpty(resetText) ? null : resetText;
            ShortResetText = string.IsNullOrEmpty(shortResetText) ? null : shortResetText;
            StaleNoteText = string.IsNullOrEmpty(staleNoteText) ? null : staleNoteText;

            if (!prevHasValue)
            {
                NotifyPropertyChanged("HasUsageValue");
                NotifyPropertyChanged("HasBar");
                NotifyPropertyChanged("BarPercent"); // value may have changed while HasBar was false (e.g. 100% -> reset -> 0%)
            }
        }

        // textual state ("Loading...", "N/A", "Not logged in"): no bar, no alert
        public void SetNote(string text)
        {
            if (!_hasValue && string.Equals(_lastNote, text, StringComparison.Ordinal))
            {
                return;
            }

            bool prevHasValue = _hasValue;
            _hasValue = false;
            _lastNote = text;

            Update(0d);

            Text = text;

            ResetText = null;
            ShortResetText = null;
            StaleNoteText = null;

            if (prevHasValue)
            {
                NotifyPropertyChanged("HasUsageValue");
                NotifyPropertyChanged("HasBar");
                NotifyPropertyChanged("BarPercent"); // value may have changed while HasBar was false (e.g. 100% -> reset -> 0%)
            }
        }

        private bool _hasValue;

        private double _lastPercent;

        private string _lastSuffix;

        private string _lastNote;

    }

    // One AI CLI provider (Claude Code, agy, Codex, Copilot...). Never talks to the
    // network itself: UsageRegistry polls enabled providers on a background task and
    // this monitor only turns the latest snapshot into rows during the normal sensor
    // update tick.
    public class UsageMonitor : BaseMonitor
    {
        private string _originalName;
        private bool? _showExtra;
        private HardwareConfig _hardwareConfig;
        private bool _showSignInButton;

        public bool ShowSignInButton => _showSignInButton;

        public string SignInTooltip => Framework.Resources.UsageSignInTooltip;

        private bool _showProviderIcon = true;

        private string _providerId => _provider != null ? _provider.Id : ID;

        public string ProviderName => _originalName;

        private string _planName;

        public string PlanName
        {
            get { return _planName; }
            private set
            {
                if (string.Equals(_planName, value, StringComparison.Ordinal)) return;
                _planName = value;
                NotifyPropertyChanged("PlanName");
                NotifyPropertyChanged("HasPlanName");
            }
        }

        public bool HasPlanName => !string.IsNullOrEmpty(_planName);

        private string _headlinePercentText;

        public string HeadlinePercentText
        {
            get { return _headlinePercentText; }
            private set
            {
                if (string.Equals(_headlinePercentText, value, StringComparison.Ordinal)) return;
                _headlinePercentText = value;
                NotifyPropertyChanged("HeadlinePercentText");
            }
        }

        private bool _headlineIsAlert;

        public bool HeadlineIsAlert
        {
            get { return _headlineIsAlert; }
            private set
            {
                if (_headlineIsAlert == value) return;
                _headlineIsAlert = value;
                NotifyPropertyChanged("HeadlineIsAlert");
            }
        }

        public string HeadlineAlertColor
        {
            get
            {
                UsageMetric first = _currentRows != null && _currentRows.Length > 0 ? _currentRows[0] : null;
                return first != null ? first.AlertColor : Framework.Settings.Instance.AlertFontColor;
            }
        }

        private double _providerOpacity = 1.0d;

        public double ProviderOpacity
        {
            get { return _providerOpacity; }
            private set
            {
                if (Math.Abs(_providerOpacity - value) < 0.001d) return;
                _providerOpacity = value;
                NotifyPropertyChanged("ProviderOpacity");
            }
        }

        public System.Windows.Media.Geometry IconGeometry => _showProviderIcon ? ProviderIcons.GetGeometry(_providerId) : null;

        public System.Windows.Media.Brush IconBrush => ProviderIcons.GetBrush(_providerId);

        public System.Windows.Media.Brush BadgeBackground => ProviderIcons.GetBadgeBackground(_providerId);

        public System.Windows.Media.Brush BadgeForeground => ProviderIcons.GetBadgeForeground(_providerId);

        public Visibility IconVisibility => IconGeometry != null ? Visibility.Visible : Visibility.Collapsed;

        private string _accountText;

        public string AccountText
        {
            get { return _accountText; }
            private set
            {
                if (string.Equals(_accountText, value, StringComparison.Ordinal)) return;
                _accountText = value;
                NotifyPropertyChanged("AccountText");
                NotifyPropertyChanged("AccountVisibility");
            }
        }

        public Visibility AccountVisibility
        {
            get
            {
                return (_hardwareConfig != null && _hardwareConfig.ShowAccount && !string.IsNullOrEmpty(_accountText))
                    ? Visibility.Visible
                    : Visibility.Collapsed;
            }
        }

        public Visibility SignInButtonVisibility
        {
            get
            {
                if (!_showSignInButton || _provider == null) return Visibility.Collapsed;
                bool isSigningIn = _hasSnapshotState ? _lastIsSigningIn : UsageRegistry.IsSigningIn(_provider.Id);
                UsageSnapshot snapshot = _hasSnapshotState && _lastSnapshot != null ? _lastSnapshot : UsageRegistry.GetSnapshot(_provider.Id);
                bool isExpired = snapshot.Status == UsageStatus.AuthExpired || snapshot.Status == UsageStatus.NotLoggedIn;
                return (isSigningIn || isExpired) ? Visibility.Visible : Visibility.Collapsed;
            }
        }

        public ICommand SignInCommand { get; }

        public void LaunchSignIn()
        {
            if (_provider == null) return;
            UsageRegistry.LaunchLogin(_provider.Id);
            Update();
        }

        public UsageMonitor(string providerId, string providerName, string plan, UsageMetric[] rows, bool isStale = false)
            : base(providerId, string.IsNullOrEmpty(plan) ? providerName : providerName + " - " + plan, true)
        {
            _originalName = providerName;
            _planName = plan;
            _showSignInButton = false;
            _currentRows = rows ?? Array.Empty<UsageMetric>();
            Metrics = _currentRows.Cast<iMetric>().ToArray();
            ProviderOpacity = isStale ? 0.5d : 1.0d;
            if (_currentRows.Length > 0 && _currentRows[0].HasUsageValue)
            {
                HeadlinePercentText = _currentRows[0].Text;
                HeadlineIsAlert = _currentRows[0].IsAlert;
            }
            SignInCommand = new SidebarDiagnostics.Commands.ActionCommand(() => { });
        }

        public UsageMonitor(IUsageProvider provider, HardwareConfig config, string name, bool? showExtra, MetricConfig[] metrics, bool showName, bool roundAll, double alertValue, bool showSignInButton = true) : base(provider.Id, name, showName)
        {
            _originalName = name;
            _hardwareConfig = config;
            _provider = provider;
            _showExtra = showExtra;
            _metricConfig = metrics;
            _roundAll = roundAll;
            _alertValue = alertValue;
            _showSignInButton = showSignInButton;
            SignInCommand = new SidebarDiagnostics.Commands.ActionCommand(() => LaunchSignIn());

            UsageRegistry.EnsureSeeded(provider);

            Metrics = new iMetric[0];
            ApplySnapshot(UsageRegistry.GetSnapshot(provider.Id), UsageRegistry.IsSigningIn(provider.Id));
        }

        public static iMonitor[] GetInstances(HardwareConfig[] hardwareConfig, MetricConfig[] metrics, ConfigParam[] parameters)
        {
            const bool _showName = true; // the service name is always shown on usage cards
            bool _roundAll = parameters.GetValue<bool>(ParamKey.RoundAll);
            int _alert = parameters.GetValue<int>(ParamKey.UsageAlert);
            bool _showSignIn = parameters.Any(p => p.Key == ParamKey.ShowSignInButton) ? parameters.GetValue<bool>(ParamKey.ShowSignInButton) : true;
            bool _showIcon = parameters.Any(p => p.Key == ParamKey.ShowProviderIcon) ? parameters.GetValue<bool>(ParamKey.ShowProviderIcon) : true;

            List<iMonitor> _list = new List<iMonitor>();

            // a provider is only polled when the user explicitly ticked it: an entry
            // that was never saved counts as disabled
            var _enabled = (
                from provider in UsageRegistry.Providers
                join c in hardwareConfig on provider.Id equals c.ID
                where c.Enabled
                orderby c.Order descending, provider.DisplayName ascending
                select new { provider, c }
                ).ToArray();

            // push every saved path to its provider (also for providers that are off, so the
            // Settings status column reflects it)
            foreach (HardwareConfig _c in hardwareConfig)
            {
                UsageRegistry.SetCustomPath(_c.ID, _c.CustomPath);
            }

            foreach (var _item in _enabled)
            {
                string _name = string.IsNullOrEmpty(_item.c.Name) ? _item.provider.DisplayName : _item.c.Name;

                if (_item.provider is Providers.ClaudeProvider _claude)
                {
                    _claude.AutoRefresh = _item.c.AutoRenew;
                }

                _list.Add(new UsageMonitor(_item.provider, _item.c, _name, _item.c.ShowExtra, metrics, _showName, _roundAll, _alert, _showSignIn) { _showProviderIcon = _showIcon });
            }

            return _list.ToArray();
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
        }

        ~UsageMonitor()
        {
            Dispose(false);
        }

        public static bool IsSnapshotVisible(UsageSnapshot snapshot, bool isSigningIn)
        {
            if (isSigningIn)
            {
                return true;
            }

            if (snapshot == null)
            {
                return false;
            }

            if (snapshot.Windows != null && snapshot.Windows.Count > 0)
            {
                return true;
            }

            if (!snapshot.HasAttempt)
            {
                return false;
            }

            return snapshot.Status != UsageStatus.NotInstalled
                && snapshot.Status != UsageStatus.NotLoggedIn;
        }

        protected override bool ComputeHasVisibleContent()
        {
            if (_hasSnapshotState && !IsSnapshotVisible(_lastSnapshot, _lastIsSigningIn))
            {
                return false;
            }

            return base.ComputeHasVisibleContent();
        }

        public override void Update()
        {
            if (_provider == null)
            {
                RefreshHasVisibleContent();
                if (Sparkline != null)
                {
                    RecordSparklineSample();
                }
                return;
            }

            UsageRegistry.PollIfDue(_provider);

            ApplySnapshot(UsageRegistry.GetSnapshot(_provider.Id), UsageRegistry.IsSigningIn(_provider.Id));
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
            iMetric[] metrics = Metrics;
            if (history == null || metrics == null || metrics.Length == 0)
            {
                return;
            }

            for (int i = 0; i < metrics.Length; i++)
            {
                iMetric m = metrics[i];
                if (m != null && m.IsVisible && m.HasBar)
                {
                    double pct = m.BarPercent;
                    history.Push(pct, pct, m.IsAlert);
                    return;
                }
            }
        }

        public void ApplySnapshot(UsageSnapshot snapshot, bool isSigningIn = false)
        {
            UsageSnapshot _snapshot = snapshot ?? UsageSnapshot.Empty;
            bool sameSnapshot = _hasSnapshotState
                && ReferenceEquals(_snapshot, _lastSnapshot)
                && isSigningIn == _lastIsSigningIn;

            if (sameSnapshot)
            {
                if (string.Equals(_currentSignature, "hidden", StringComparison.Ordinal) ||
                    string.Equals(_currentSignature, "status", StringComparison.Ordinal))
                {
                    return;
                }

                if (DateTimeOffset.UtcNow < _nextCountdownRefreshUtc)
                {
                    RefreshHeadlineAlertColorIfChanged();
                    return;
                }

                RefreshUsageRows(_snapshot, isSigningIn);
                return;
            }

            _hasSnapshotState = true;
            _lastSnapshot = _snapshot;
            _lastIsSigningIn = isSigningIn;

            if (!IsSnapshotVisible(_snapshot, isSigningIn))
            {
                if (!string.Equals(_currentSignature, "hidden", StringComparison.Ordinal))
                {
                    iMetric[] _old = Metrics;
                    _currentRows = Array.Empty<UsageMetric>();
                    _currentWindows = new List<UsageWindow>();
                    _currentSignature = "hidden";
                    Metrics = Array.Empty<iMetric>();
                    DisposeLater(_old);
                }

                AccountText = null;
                PlanName = _snapshot.Plan;
                ProviderOpacity = 1.0d;
                HeadlinePercentText = null;
                HeadlineIsAlert = false;
                _nextCountdownRefreshUtc = DateTimeOffset.MaxValue;
                NotifySignInButtonVisibilityIfChanged();
                RefreshHasVisibleContent();
                return;
            }

            AccountText = (_hardwareConfig != null && _hardwareConfig.ShowAccount && !string.IsNullOrEmpty(_snapshot.Account))
                ? _snapshot.Account
                : null;

            string prevPlan = _planName;
            PlanName = _snapshot.Plan;
            ProviderOpacity = _snapshot.IsStale ? 0.5d : 1.0d;

            if (_snapshot.Plan != null && !string.Equals(prevPlan, _snapshot.Plan, StringComparison.Ordinal))
            {
                string newName = _originalName + " - " + _snapshot.Plan;
                if (!string.Equals(Name, newName, StringComparison.Ordinal)) Name = newName;
            }

            var _rawWindows = _snapshot.Windows.AsEnumerable();
            if (_showExtra == false)
            {
                _rawWindows = _rawWindows.Where(w => !IsGroup(w.Slot, "Claude") && !IsGroup(w.Slot, "GPT"));
            }

            string[] _hidden = _hardwareConfig?.HiddenBars;
            if (_hidden != null && _hidden.Length > 0)
            {
                _rawWindows = _rawWindows.Where(w => Array.IndexOf(_hidden, BarKey(w)) < 0);
            }

            List<UsageWindow> _windows = _rawWindows
                .Where(w => IsKindEnabled(w.Kind))
                .OrderBy(w => SlotOrder(w.Slot))
                .ThenBy(w => w.Kind)
                .ToList();

            var _groups = _windows.Where(w => w.Slot != null && w.Slot.StartsWith("grp:")).Select(w => {
                if (IsGroup(w.Slot, "Gemini")) return "Gemini";
                if (IsGroup(w.Slot, "Claude") || IsGroup(w.Slot, "GPT")) return "ClaudeGpt";
                return w.Slot.Substring(4);
            }).Distinct().ToList();
            bool _multiGroup = _groups.Count > 1;

            bool _statusRow = _windows.Count == 0 && _snapshot.Windows.Count == 0;

            string _signature = _statusRow
                ? "status"
                : string.Join("|", _windows.Select(w => string.Format("{0}:{1}", w.Kind, w.Slot)));

            if (!string.Equals(_signature, _currentSignature, StringComparison.Ordinal))
            {
                iMetric[] _old = Metrics;

                List<UsageMetric> _rows = new List<UsageMetric>();

                if (_statusRow)
                {
                    _rows.Add(new UsageMetric(MetricKey.UsageStatus, Resources.UsageStatusLabel, _roundAll, 0d));
                }
                else
                {
                    foreach (UsageWindow _window in _windows)
                    {
                        _rows.Add(new UsageMetric(KindToKey(_window.Kind), GetLabel(_window, _multiGroup), _roundAll, _alertValue));
                    }
                }

                _currentRows = _rows.ToArray();
                _currentWindows = _windows;
                _currentSignature = _signature;

                Metrics = _currentRows.Cast<iMetric>().ToArray();

                // WPF may still be unbinding from the old rows: release them on the UI
                // thread once it is idle instead of from this polling thread
                DisposeLater(_old);
            }
            else
            {
                _currentWindows = _windows;
            }

            NotifySignInButtonVisibilityIfChanged();

            if (_statusRow)
            {
                if (isSigningIn)
                {
                    _currentRows[0].SetNote(Resources.UsageWaitingForSignIn);
                }
                else
                {
                    _currentRows[0].SetNote(_snapshot.HasAttempt ? UsageRegistry.StatusToText(_snapshot.Status) : Resources.UsageLoading);
                }

                HeadlinePercentText = null;
                HeadlineIsAlert = false;
                _nextCountdownRefreshUtc = DateTimeOffset.MaxValue;
                RefreshHasVisibleContent();
                return;
            }

            RefreshUsageRows(_snapshot, isSigningIn);
        }

        private void RefreshUsageRows(UsageSnapshot _snapshot, bool isSigningIn)
        {
            DateTimeOffset now = DateTimeOffset.Now;
            DateTimeOffset nextRefresh = DateTimeOffset.MaxValue;
            double rowOpacity = _snapshot.IsStale ? 0.5 : 1.0;

            for (int i = 0; i < _currentRows.Length; i++)
            {
                UsageWindow _window = _currentWindows[i];

                _currentRows[i].RowOpacity = rowOpacity;

                if (_window.UsedPercent.HasValue)
                {
                    if (_window.ResetsAt.HasValue && _window.ResetsAt.Value <= now)
                    {
                        _currentRows[i].SetNote("resets now - refreshing");
                    }
                    else
                    {
                        string _suffix = FormatReset(_window.ResetsAt);
                        string _shortReset = FormatShortReset(_window.ResetsAt);
                        string _staleNote = null;

                        if (_window.ResetsAt.HasValue)
                        {
                            TimeSpan left = _window.ResetsAt.Value - now;
                            DateTimeOffset candidate = left.TotalHours < 1d
                                ? now.UtcDateTime.AddSeconds(1)
                                : now.UtcDateTime.AddSeconds(Math.Max(1, left.Seconds > 0 ? left.Seconds : 60));
                            if (candidate < nextRefresh) nextRefresh = candidate;
                        }

                        if (_snapshot.IsStale)
                        {
                            DateTimeOffset staleCandidate = now.UtcDateTime.AddSeconds(30);
                            if (staleCandidate < nextRefresh) nextRefresh = staleCandidate;

                            string ageText = FormatAge(_snapshot.LastGoodAt);
                            if (isSigningIn)
                            {
                                _suffix = Resources.UsageWaitingForSignIn;
                                _staleNote = Resources.UsageWaitingForSignIn;
                            }
                            else if (_snapshot.Status == UsageStatus.AuthExpired && string.Equals(_providerId, "AIUsage_Claude", StringComparison.Ordinal))
                            {
                                _suffix = string.Format(Resources.UsageClaudeExpiredStaleNote, ageText);
                                _staleNote = _suffix;
                            }
                            else
                            {
                                string staleText = string.Format(Resources.SettingsUsageStaleNote, ageText);
                                _suffix = string.IsNullOrEmpty(_suffix) ? staleText : string.Format("{0} ({1})", _suffix, staleText);
                                _staleNote = staleText;
                            }
                        }

                        _currentRows[i].SetUsage(_window.UsedPercent.Value, _suffix, _shortReset, i == _currentRows.Length - 1 ? _staleNote : null);
                    }
                }
                else
                {
                    _currentRows[i].SetNote(string.IsNullOrEmpty(_window.Note) ? Resources.UsageNA : _window.Note);
                }
            }

            _nextCountdownRefreshUtc = nextRefresh;

            UsageMetric _first = _currentRows.Length > 0 ? _currentRows[0] : null;
            HeadlinePercentText = (_first != null && _first.HasUsageValue) ? _first.Text : null;
            HeadlineIsAlert = _first != null && _first.IsAlert;
            RefreshHeadlineAlertColorIfChanged();
            RefreshHasVisibleContent();
        }

        private void NotifySignInButtonVisibilityIfChanged()
        {
            Visibility current = SignInButtonVisibility;
            if (!_hasSignInVisCache || _lastSignInButtonVisibility != current)
            {
                _hasSignInVisCache = true;
                _lastSignInButtonVisibility = current;
                NotifyPropertyChanged("SignInButtonVisibility");
            }
        }

        private void RefreshHeadlineAlertColorIfChanged()
        {
            string current = HeadlineAlertColor;
            if (!string.Equals(_lastHeadlineAlertColor, current, StringComparison.Ordinal))
            {
                _lastHeadlineAlertColor = current;
                NotifyPropertyChanged("HeadlineAlertColor");
            }
        }

        private static void DisposeLater(iMetric[] metrics)
        {
            if (metrics == null || metrics.Length == 0)
            {
                return;
            }

            System.Windows.Threading.Dispatcher _dispatcher = System.Windows.Application.Current?.Dispatcher;

            Action _dispose = () =>
            {
                foreach (iMetric _metric in metrics)
                {
                    _metric.Dispose();
                }
            };

            if (_dispatcher == null)
            {
                _dispose();
            }
            else
            {
                _dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, _dispose);
            }
        }

        private bool IsKindEnabled(UsageKind kind)
        {
            return _metricConfig == null || _metricConfig.IsEnabled(KindToKey(kind));
        }

        private static MetricKey KindToKey(UsageKind kind)
        {
            switch (kind)
            {
                case UsageKind.Weekly:
                    return MetricKey.UsageWeekly;

                case UsageKind.Monthly:
                    return MetricKey.UsageMonthly;

                default:
                    return MetricKey.UsageFiveHour;
            }
        }

        // stable id of one bar of a provider, used for the per-bar on/off list in Settings
        public static string BarKey(UsageWindow w)
        {
            return w.Kind + "|" + (w.Slot ?? string.Empty);
        }

        public static string BarLabel(UsageWindow w)
        {
            string _label = GetLabel(w, true);
            return string.IsNullOrEmpty(_label) ? w.Kind.ToString() : _label;
        }

        private static int SlotOrder(string slot)
        {
            switch (slot)
            {
                case null:
                    return 0;

                case "premium":
                    return 1;

                case "chat":
                    return 2;

                case "completions":
                    return 3;

                case string _s when _s.StartsWith("model:", StringComparison.Ordinal) || _s.StartsWith("name:", StringComparison.Ordinal):
                    return 20;

                default:
                    // agy quota groups: Gemini first, then Claude/GPT, then anything else
                    if (IsGroup(slot, "Gemini")) return 10;
                    if (IsGroup(slot, "Claude") || IsGroup(slot, "GPT")) return 11;
                    return slot != null && slot.StartsWith("grp:", StringComparison.Ordinal) ? 12 : 4;
            }
        }

        private static bool IsGroup(string slot, string name)
        {
            return slot != null && slot.StartsWith("grp:", StringComparison.Ordinal) && slot.IndexOf(name, 4, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static string GetLabel(UsageWindow window, bool multiGroup)
        {
            switch (window.Slot)
            {
                case null:
                    return KindToKey(window.Kind).GetLabel();

                case "premium":
                    return Resources.UsageSlotPremium;

                case "chat":
                    return Resources.UsageSlotChat;

                case "completions":
                    return Resources.UsageSlotCompletions;

                case "auto":
                    return Resources.UsageSlotAuto;

                case "api":
                    return Resources.UsageSlotApi;

                case "credits":
                    return Resources.UsageSlotCredits;

                case string _n when _n.StartsWith("name:", StringComparison.Ordinal):
                    return _n.Substring(5);

                case string _s when _s.StartsWith("model:", StringComparison.Ordinal):
                    string _model = _s.Substring(6);
                    string _kindLabel = KindToKey(window.Kind).GetLabel();
                    // agy already puts the window in the name ("... Weekly"): don't repeat it
                    return _model.IndexOf(_kindLabel, StringComparison.OrdinalIgnoreCase) >= 0 ? _model : _model + " " + _kindLabel;

                default:
                    if (window.Slot != null && window.Slot.StartsWith("grp:", StringComparison.Ordinal))
                    {
                        if (!multiGroup) return KindToKey(window.Kind).GetLabel();

                        string _group = IsGroup(window.Slot, "Gemini") ? Resources.UsageGroupGemini
                            : (IsGroup(window.Slot, "Claude") || IsGroup(window.Slot, "GPT")) ? Resources.UsageGroupClaudeGpt
                            : window.Slot.Substring(4);

                        return string.Format("{0} {1}", _group, KindToKey(window.Kind).GetLabel());
                    }

                    return window.Slot;
            }
        }

        private static string FormatAge(DateTimeOffset? lastGoodAt)
        {
            if (!lastGoodAt.HasValue) return "unknown";
            TimeSpan _age = DateTimeOffset.Now - lastGoodAt.Value;
            if (_age.TotalDays >= 1d) return string.Format("{0}d {1}h ago", (int)_age.TotalDays, _age.Hours);
            if (_age.TotalHours >= 1d) return string.Format("{0}h {1}m ago", (int)_age.TotalHours, _age.Minutes);
            if (_age.TotalMinutes >= 1d) return string.Format("{0}m ago", (int)_age.TotalMinutes);
            return "just now";
        }

        // "2d 4h", "2h 10m", "35m"; empty when unknown or already past
        private static string FormatReset(DateTimeOffset? resetsAt)
        {
            if (!resetsAt.HasValue)
            {
                return null;
            }

            TimeSpan _left = resetsAt.Value - DateTimeOffset.Now;

            if (_left <= TimeSpan.Zero)
            {
                return null;
            }

            string _text;

            if (_left.TotalDays >= 1d)
            {
                _text = string.Format("{0}d {1}h", (int)_left.TotalDays, _left.Hours);
            }
            else if (_left.TotalHours >= 1d)
            {
                _text = string.Format("{0}h {1}m", (int)_left.TotalHours, _left.Minutes);
            }
            else
            {
                _text = string.Format("{0}m", Math.Max(1, (int)Math.Ceiling(_left.TotalMinutes)));
            }

            return string.Format(Resources.UsageResetsIn, _text);
        }

        // Compact reset countdown for Modern AI usage rows: "4d 7h", "2h 13m", "12m 5s"
        public static string FormatShortReset(DateTimeOffset? resetsAt)
        {
            if (!resetsAt.HasValue)
            {
                return null;
            }

            TimeSpan _left = resetsAt.Value - DateTimeOffset.Now;
            if (_left <= TimeSpan.Zero)
            {
                return null;
            }

            if (_left.TotalDays >= 1d)
            {
                return string.Format("{0}d {1}h", (int)_left.TotalDays, _left.Hours);
            }

            if (_left.TotalHours >= 1d)
            {
                return string.Format("{0}h {1}m", (int)_left.TotalHours, _left.Minutes);
            }

            return string.Format("{0}m {1}s", _left.Minutes, _left.Seconds);
        }

        private readonly IUsageProvider _provider;

        private readonly MetricConfig[] _metricConfig;

        private readonly bool _roundAll;

        private readonly double _alertValue;

        private string _currentSignature;

        private UsageMetric[] _currentRows = new UsageMetric[0];

        private List<UsageWindow> _currentWindows = new List<UsageWindow>();

        private bool _hasSnapshotState;

        private UsageSnapshot _lastSnapshot;

        private bool _lastIsSigningIn;

        private DateTimeOffset _nextCountdownRefreshUtc = DateTimeOffset.MinValue;

        private bool _hasSignInVisCache;

        private Visibility _lastSignInButtonVisibility;

        private string _lastHeadlineAlertColor;
    }
}
