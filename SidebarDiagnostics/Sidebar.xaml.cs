using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using SidebarDiagnostics.Windows;
using SidebarDiagnostics.Models;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Runtime.InteropServices;

namespace SidebarDiagnostics
{
    public struct WorkAreaInfo
    {
        public RECT Bounds;
        public RECT WorkArea;
        public double ScaleX;
        public double ScaleY;
        public bool IsAutoHide;

        public double InverseScaleY => ScaleY > 0 ? 1.0 / ScaleY : 1.0;
        public double InverseScaleX => ScaleX > 0 ? 1.0 / ScaleX : 1.0;

        public double UsableHeightDips
        {
            get
            {
                RECT rect = IsAutoHide ? Bounds : WorkArea;
                return (rect.Bottom - rect.Top) * InverseScaleY;
            }
        }
    }

    /// <summary>
    /// Interaction logic for Sidebar.xaml
    /// </summary>
    public partial class Sidebar : AppBarWindow
    {
        public Sidebar(bool openSettings, bool initiallyHidden)
        {
            Microsoft.Win32.SystemEvents.SessionSwitch += SystemEvents_SessionSwitch;
            Microsoft.Win32.SystemEvents.PowerModeChanged += SystemEvents_PowerModeChanged;
            // Always enable transparency (layered window) so that legacy blur-behind
            // composition and custom alpha-feathered gradients render correctly.
            AllowsTransparency = true;

            InitializeComponent();

            _openSettings = openSettings;
            _initiallyHidden = initiallyHidden;

            // Content can grow after the first fit (usage rows arrive from the network,
            // drives appear, text wraps): re-check the fit whenever the unscaled content
            // height really changes. The window scale is a LayoutTransform, so changing
            // it does not resize ContentStack and cannot retrigger this.
            ContentStack.SizeChanged += (s, e) =>
            {
                if (e.HeightChanged && Math.Abs(e.NewSize.Height - e.PreviousSize.Height) > 1d)
                {
                    ScheduleAutoFit();
                }
            };
        }

        public void Reload()
        {
            if (!Ready)
            {
                return;
            }

            _ = ReloadSeamlessAsync();
        }

        private async Task ReloadSeamlessAsync()
        {
            if (!Ready)
            {
                return;
            }

            CaptureReloadOverlay();

            Ready = false;

            await BindSettings(true);

            RefreshThemeTemplates();

            await BindModel();
        }

        public async Task Reset(bool enableHotkeys)
        {
            if (!Ready)
            {
                return;
            }

            CaptureReloadOverlay();

            Ready = false;

            await BindSettings(enableHotkeys);

            RefreshThemeTemplates();

            await BindModel();
        }

        public async Task ApplyPositionAndHotkeysAsync(bool enableHotkeys)
        {
            if (!Ready)
            {
                return;
            }

            await BindSettings(enableHotkeys);

            ApplyLiveAppearance();
        }

        // Applies appearance-only settings live (colours, accent bar style, text shadow,
        // theme style, glass/blur, opacity, font colour/family/size, alignment, date format,
        // clock format, chrome toggles) with zero reload and zero sensor teardown.
        public void ApplyLiveAppearance()
        {
            Framework.Settings settings = Framework.Settings.Instance;

            FontFamily = settings.IsModernTheme
                ? settings.ModernFontFamily
                : Framework.SidebarFonts.GetFamily(settings.FontFamilyName);

            ApplyGlassStyling();
            ApplyZOrderPolicy();

            if (settings.ClickThrough)
            {
                SetClickThrough();
            }
            else
            {
                ClearClickThrough();
            }

            if (WindowControls != null && WindowControls.Visibility != Visibility.Visible)
            {
                WindowControls.Visibility = settings.CollapseMenuBar ? Visibility.Collapsed : Visibility.Hidden;
            }

            SkeletonShimmer.Instance.UpdateTheme(settings.IsModernLight, settings.IsModernTransparent);

            Model?.RefreshClockAndHeader();
            Model?.RefreshAlertAppearance();

            ScheduleAutoFit();
        }

        public async Task Reposition()
        {
            if (!Ready)
            {
                return;
            }

            Ready = false;

            await BindPosition();

            Ready = true;

            ScheduleAutoFit();
        }

        public void ContentReload()
        {
            if (!Ready)
            {
                return;
            }

            _ = ContentReloadSeamlessAsync();
        }

        private async Task ContentReloadSeamlessAsync()
        {
            if (!Ready || Model == null)
            {
                return;
            }

            CaptureReloadOverlay();

            Ready = false;

            SidebarModel currentModel = Model;
            currentModel.Pause();

            Monitoring.MonitorManager rebuilt = await Task.Run(() => currentModel.RebuildMonitorsOffUiThread());

            if (_isHiding || Model != currentModel)
            {
                rebuilt?.Dispose();
                ClearReloadOverlayImmediate();
                return;
            }

            currentModel.AttachRebuiltMonitorManager(rebuilt);
            if (!ShouldBePaused)
            {
                currentModel.Resume();
            }

            Ready = true;

            Model?.MonitorManager?.StartOfflineHardwarePrewarm();

            ScheduleAutoFit();

            CrossfadeReloadOverlay();
        }

        private bool _hasReloadOverlay = false;

        // Captures the current sidebar visuals as a DPI-matched RenderTargetBitmap and places
        // it in ReloadOverlay on top of MainContent while monitors tear down and rebuild.
        public bool CaptureReloadOverlay()
        {
            if (ReloadOverlay == null || MainContent == null)
            {
                return false;
            }

            double w = MainContent.ActualWidth;
            double h = MainContent.ActualHeight;
            if (w < 1d || h < 1d)
            {
                return false;
            }

            try
            {
                DpiScale dpi = VisualTreeHelper.GetDpi(this);
                double sx = dpi.DpiScaleX > 0d ? dpi.DpiScaleX : 1d;
                double sy = dpi.DpiScaleY > 0d ? dpi.DpiScaleY : 1d;
                double dpiX = dpi.PixelsPerInchX > 0d ? dpi.PixelsPerInchX : 96d;
                double dpiY = dpi.PixelsPerInchY > 0d ? dpi.PixelsPerInchY : 96d;

                int pxW = Math.Max(1, (int)Math.Ceiling(w * sx));
                int pxH = Math.Max(1, (int)Math.Ceiling(h * sy));

                var rtb = new RenderTargetBitmap(pxW, pxH, dpiX, dpiY, PixelFormats.Pbgra32);
                rtb.Render(MainContent);
                rtb.Freeze();

                ReloadOverlay.BeginAnimation(UIElement.OpacityProperty, null);
                ReloadOverlay.Width = w;
                ReloadOverlay.Height = h;
                ReloadOverlay.Source = rtb;
                ReloadOverlay.Opacity = 1.0d;
                ReloadOverlay.Visibility = Visibility.Visible;

                MainContent.BeginAnimation(UIElement.OpacityProperty, null);
                MainContent.Opacity = 0.0d;

                _hasReloadOverlay = true;
                return true;
            }
            catch
            {
                ClearReloadOverlayImmediate();
                return false;
            }
        }

        // Crossfades ReloadOverlay -> live MainContent over 200 ms, then removes the overlay
        // and frees the bitmap. Respects SystemParameters.ClientAreaAnimation ("reduce motion").
        public void CrossfadeReloadOverlay()
        {
            if (!_hasReloadOverlay || ReloadOverlay == null || MainContent == null)
            {
                if (MainContent != null)
                {
                    MainContent.BeginAnimation(UIElement.OpacityProperty, null);
                    MainContent.Opacity = 1.0d;
                }
                return;
            }

            _hasReloadOverlay = false;

            if (!SystemParameters.ClientAreaAnimation || !ModernBar.AnimationsEnabled)
            {
                ClearReloadOverlayImmediate();
                return;
            }

            // Wait for the new live visual tree to lay out before starting the 200 ms crossfade
            Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(() =>
            {
                if (_isHiding || ReloadOverlay == null || MainContent == null)
                {
                    ClearReloadOverlayImmediate();
                    return;
                }

                var ease = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut };
                ease.Freeze();

                var fadeOut = new System.Windows.Media.Animation.DoubleAnimation(1.0d, 0.0d, TimeSpan.FromMilliseconds(200))
                {
                    EasingFunction = ease
                };
                System.Windows.Media.Animation.Timeline.SetDesiredFrameRate(fadeOut, 30);

                var fadeIn = new System.Windows.Media.Animation.DoubleAnimation(0.0d, 1.0d, TimeSpan.FromMilliseconds(200))
                {
                    EasingFunction = ease
                };
                System.Windows.Media.Animation.Timeline.SetDesiredFrameRate(fadeIn, 30);

                fadeOut.Completed += (s, e) => ClearReloadOverlayImmediate();

                MainContent.BeginAnimation(UIElement.OpacityProperty, fadeIn);
                ReloadOverlay.BeginAnimation(UIElement.OpacityProperty, fadeOut);
            }));
        }

        private void ClearReloadOverlayImmediate()
        {
            _hasReloadOverlay = false;

            if (MainContent != null)
            {
                MainContent.BeginAnimation(UIElement.OpacityProperty, null);
                MainContent.Opacity = 1.0d;
            }

            if (ReloadOverlay != null)
            {
                ReloadOverlay.BeginAnimation(UIElement.OpacityProperty, null);
                ReloadOverlay.Opacity = 1.0d;
                ReloadOverlay.Source = null;
                ReloadOverlay.Visibility = Visibility.Collapsed;
            }
        }

        private void RefreshThemeTemplates()
        {
            if (MachineNameControl != null)
            {
                var sel = MachineNameControl.ContentTemplateSelector;
                MachineNameControl.ContentTemplateSelector = null;
                MachineNameControl.ContentTemplateSelector = sel;
            }

            if (ClockControl != null)
            {
                var sel = ClockControl.ContentTemplateSelector;
                ClockControl.ContentTemplateSelector = null;
                ClockControl.ContentTemplateSelector = sel;
            }

            if (PanelsItemsControl != null)
            {
                var sel = PanelsItemsControl.ItemTemplateSelector;
                PanelsItemsControl.ItemTemplateSelector = null;
                PanelsItemsControl.ItemTemplateSelector = sel;
            }
        }

        // Updates the Devices monitor panel in-place without reopening LibreHardwareMonitor
        // or doing a full sidebar reload; falls back to ContentReload if needed.
        public void RefreshDevicesPanel()
        {
            if (!Ready)
            {
                return;
            }

            if (Model?.MonitorManager != null)
            {
                Model.MonitorManager.RefreshDevicesPanel(Framework.Settings.Instance.MonitorConfig);
                ScheduleAutoFit();
            }
            else
            {
                ContentReload();
            }
        }

        // While a fullscreen app (game, video) is on this screen, stop polling sensors
        // and rendering updates entirely so the sidebar costs no CPU or GPU time.
        protected override void OnFullScreenAppChanged(bool active)
        {
            if (Model == null || !Ready)
            {
                return;
            }

            if (active)
            {
                if (!_pausedForFullscreen && Visibility == Visibility.Visible)
                {
                    _pausedForFullscreen = true;
                    Model.Pause();
                }
            }
            else if (_pausedForFullscreen)
            {
                _pausedForFullscreen = false;

                if (!ShouldBePaused)
                {
                    Model?.Resume();
                }
            }
        }

        private bool _pausedForFullscreen = false;
        private bool _pausedForLock = false;
        private bool _pausedForSuspend = false;
        private bool _pausedForDisplayOff = false;
        private IntPtr _displayPowerNotifyHandle = IntPtr.Zero;
        private bool _powerHookAdded = false;

        private const int WM_POWERBROADCAST = 0x0218;
        private const int PBT_POWERSETTINGCHANGE = 0x8013;
        private const uint DEVICE_NOTIFY_WINDOW_HANDLE = 0x00000000u;
        private static readonly Guid GUID_CONSOLE_DISPLAY_STATE = new Guid("6FE69556-704A-47A0-8F24-C28D936FDA47");

        private bool ShouldBePaused => _pausedForFullscreen || _pausedForLock || _pausedForSuspend || _pausedForDisplayOff || Visibility != Visibility.Visible;

        private void RegisterDisplayPowerNotification()
        {
            if (_displayPowerNotifyHandle != IntPtr.Zero || HwndSource == null)
            {
                return;
            }

            try
            {
                Guid guid = GUID_CONSOLE_DISPLAY_STATE;
                _displayPowerNotifyHandle = NativeMethods.RegisterPowerSettingNotification(HwndSource.Handle, ref guid, DEVICE_NOTIFY_WINDOW_HANDLE);
                if (!_powerHookAdded)
                {
                    HwndSource.AddHook(PowerBroadcastHook);
                    _powerHookAdded = true;
                }
            }
            catch { }
        }

        private void UnregisterDisplayPowerNotification()
        {
            if (_powerHookAdded && HwndSource != null)
            {
                try { HwndSource.RemoveHook(PowerBroadcastHook); } catch { }
                _powerHookAdded = false;
            }

            if (_displayPowerNotifyHandle != IntPtr.Zero)
            {
                try { NativeMethods.UnregisterPowerSettingNotification(_displayPowerNotifyHandle); } catch { }
                _displayPowerNotifyHandle = IntPtr.Zero;
            }
        }

        private IntPtr PowerBroadcastHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == AppThemeManager.WM_SETTINGCHANGE)
            {
                AppThemeManager.HandleSettingChange(lParam);
            }
            else if (msg == WM_POWERBROADCAST && wParam.ToInt32() == PBT_POWERSETTINGCHANGE && lParam != IntPtr.Zero)
            {
                try
                {
                    NativeMethods.POWERBROADCAST_SETTING setting = Marshal.PtrToStructure<NativeMethods.POWERBROADCAST_SETTING>(lParam);
                    if (setting.PowerSetting == GUID_CONSOLE_DISPLAY_STATE && setting.DataLength >= 1)
                    {
                        bool displayOff = setting.Data == 0;
                        OnDisplayPowerStateChanged(displayOff);
                    }
                }
                catch { }
            }

            return IntPtr.Zero;
        }

        internal void OnDisplayPowerStateChanged(bool displayOff)
        {
            if (displayOff)
            {
                if (!_pausedForDisplayOff)
                {
                    _pausedForDisplayOff = true;
                    Model?.Pause();
                }
            }
            else if (_pausedForDisplayOff)
            {
                _pausedForDisplayOff = false;
                if (!ShouldBePaused)
                {
                    Model?.Resume();
                    SidebarDiagnostics.Monitoring.UsageRegistry.OnPowerResume();
                }
            }
        }

        private void SystemEvents_SessionSwitch(object sender, Microsoft.Win32.SessionSwitchEventArgs e)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (e.Reason == Microsoft.Win32.SessionSwitchReason.SessionLock)
                {
                    _pausedForLock = true;
                    Model?.Pause();
                }
                else if (e.Reason == Microsoft.Win32.SessionSwitchReason.SessionUnlock)
                {
                    _pausedForLock = false;
                    if (!ShouldBePaused)
                    {
                        Model?.Resume();
                        SidebarDiagnostics.Monitoring.UsageRegistry.OnPowerResume();
                    }
                }
            }));
        }

        private void SystemEvents_PowerModeChanged(object sender, Microsoft.Win32.PowerModeChangedEventArgs e)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (e.Mode == Microsoft.Win32.PowerModes.Suspend)
                {
                    _pausedForSuspend = true;
                    Model?.Pause();
                }
                else if (e.Mode == Microsoft.Win32.PowerModes.Resume)
                {
                    _pausedForSuspend = false;
                    _pausedForDisplayOff = false;
                    SidebarDiagnostics.Monitoring.MonitorManager.InvalidateOfflineHardwareCache();

                    if (!ShouldBePaused)
                    {
                        Model?.Resume();
                        SidebarDiagnostics.Monitoring.UsageRegistry.OnPowerResume();
                    }

                    if (Ready)
                    {
                        Model?.MonitorManager?.StartOfflineHardwarePrewarm();
                    }
                }
            }));
        }

        public override async Task AppBarShow()
        {
            await base.AppBarShow();

            // Window.Show() re-activates and raises the window to the top of its
            // z-band regardless of prior state, silently undoing the bottom/non-topmost
            // policy set at bind time; reassert it every time we come back from Hide()
            ApplyZOrderPolicy();

            if (!ShouldBePaused)
            {
                Model?.Resume();
            }

            // Force every AI usage provider (Claude, agy/Gemini, Codex, Copilot, Gemini)
            // to repoll immediately so an account switch made outside SideMon is reflected
            // without waiting up to the 5-minute normal poll interval.
            SidebarDiagnostics.Monitoring.UsageRegistry.OnPowerResume();

            if (IsCardsOnlyGlassActive)
            {
                AttachGlassRegionHooks();
                ScheduleGlassRegionUpdate(invalidateFingerprint: true);
            }
        }

        public void ApplyZOrderPolicy()
        {
            if (Framework.Settings.Instance.AlwaysTop && !Framework.Settings.Instance.GlassBackground)
            {
                SetTopMost(false);
            }
            else
            {
                // If there are no normal windows visible (e.g. Win+D was pressed),
                // lift the sidebar above the desktop so it is not hidden behind it, but only
                // to the top of the NORMAL band (SetTop): that is always below the taskbar and
                // every tray flyout, so SideMon can never cover the "^" overflow popup.
                // Otherwise, pin it to the bottom of the window stack.
                IntPtr _hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
                if (ShowDesktop.ShouldLiftAboveDesktop(_hwnd) || !ShowDesktop.AnyNormalWindowVisible())
                {
                    SetTop(false);
                }
                else
                {
                    ClearTopMost(false);
                    SetBottom(false);
                }
            }
        }

        public override void AppBarHide()
        {
            base.AppBarHide();

            StopGlassRegionTimer();
            DetachGlassRegionHooks();
            Model?.Pause();
        }

        private async Task Initialize()
        {
            Ready = false;

            Resilience.Stage("sidebar-init");
            Windows.Devices.AddHook(this);
            RegisterDisplayPowerNotification();

            DisableAeroPeek();

            // Render the instant shell (clock + skeletons from layout-cache.json + cached AI usage)
            // immediately before any hardware initialization begins.
            DataContext = Model = SidebarModel.CreateInstantShell();

            Resilience.Stage("instant-shell");
            await BindSettings(true);
            Resilience.Stage("settings-bound");

            ScheduleAutoFit();

            StartSlowInitHintTimer();

            await BindInitialLiveModel();
        }

        private DispatcherTimer _slowInitTimer;

        private void StartSlowInitHintTimer()
        {
            StopSlowInitHintTimer();

            // One-shot 8 s watchdog during initial sensor load only; stopped immediately
            // when live monitors arrive or the window closes (never runs while idle).
            _slowInitTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
            _slowInitTimer.Tick += (s, e) =>
            {
                StopSlowInitHintTimer();
                if (!_ready && !_isHiding && Model != null)
                {
                    Model.SensorStatusText = Framework.Resources.SidebarStillReadingSensors;
                }
            };
            _slowInitTimer.Start();
        }

        private void StopSlowInitHintTimer()
        {
            if (_slowInitTimer != null)
            {
                _slowInitTimer.Stop();
                _slowInitTimer = null;
            }
        }

        private bool _hasShownInitialFade = false;

        private void BeginStartupFadeIn()
        {
            if (_hasShownInitialFade)
            {
                return;
            }

            _hasShownInitialFade = true;

            if (_initiallyHidden || !SystemParameters.ClientAreaAnimation || !ModernBar.AnimationsEnabled)
            {
                BeginAnimation(UIElement.OpacityProperty, null);
                Opacity = 1.0d;
                return;
            }

            Opacity = 0.0d;
            var anim = new System.Windows.Media.Animation.DoubleAnimation(0.0d, 1.0d, TimeSpan.FromMilliseconds(250))
            {
                EasingFunction = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut }
            };
            System.Windows.Media.Animation.Timeline.SetDesiredFrameRate(anim, 30);
            anim.Completed += (s, e) =>
            {
                BeginAnimation(UIElement.OpacityProperty, null);
                Opacity = 1.0d;
            };
            BeginAnimation(UIElement.OpacityProperty, anim);
        }

        private async Task BindSettings(bool enableHotkeys)
        {
            await BindPosition();

            // The tool-window style (out of Alt+Tab, all virtual desktops) is set
            // once in AppBarWindow.OnSourceInitialized before the window is first
            // shown; this is a cheap no-op re-assert on later reloads.
            HideInAltTab();

            ApplyZOrderPolicy();

            ShowDesktop.AddHook(this);

            if (Framework.Settings.Instance.ClickThrough)
            {
                SetClickThrough();
            }
            else
            {
                ClearClickThrough();
            }

            FontFamily = Framework.Settings.Instance.IsModernTheme
                ? Framework.Settings.Instance.ModernFontFamily
                : Framework.SidebarFonts.GetFamily(Framework.Settings.Instance.FontFamilyName);

            MainContent.Width = double.NaN;
            MainContent.HorizontalAlignment = HorizontalAlignment.Stretch;

            ApplyGlassStyling();
            if (!_hasShownInitialFade)
            {
                BeginStartupFadeIn();
            }
            else
            {
                Opacity = 1.0d;
            }

            if (WindowControls.Visibility != Visibility.Visible)
            {
                if (Framework.Settings.Instance.CollapseMenuBar)
                {
                    WindowControls.Visibility = Visibility.Collapsed;
                }
                else
                {
                    WindowControls.Visibility = Visibility.Hidden;
                }
            }

            Hotkey.Initialize(this, Framework.Settings.Instance.Hotkeys);

            if (enableHotkeys)
            {
                Hotkey.Enable();
            }
        }

        private async Task BindPosition()
        {
            await SetAppBar();
        }

        private async Task BindInitialLiveModel()
        {
            Monitoring.MonitorManager liveManager = await Task.Run(() =>
            {
                var mgr = new Monitoring.MonitorManager(Framework.Settings.Instance.MonitorConfig);
                mgr.Update();
                return mgr;
            });

            if (_isHiding)
            {
                liveManager?.Dispose();
                return;
            }

            if (Model != null && Model.IsInstantShell)
            {
                if (!ShouldBePaused)
                {
                    SidebarModel.ResumeGlobalRendering();
                }

                Model.ApplyLiveMonitorManager(liveManager);
                if (ShouldBePaused)
                {
                    Model.Pause();
                }
                CompleteModelReady();
            }
            else
            {
                liveManager?.Dispose();
            }
        }
        
        private async Task BindModel()
        {
            SidebarModel oldModel = Model;
            Model = null;
            oldModel?.Pause();

            SidebarModel newModel = await Task.Run(() =>
            {
                // Dispose the old monitors (and LibreHardwareMonitor Computer) completely
                // BEFORE constructing the new one so two Computers never run at the same time.
                oldModel?.Dispose();
                return new SidebarModel();
            });

            if (_isHiding)
            {
                newModel?.Dispose();
                ClearReloadOverlayImmediate();
                return;
            }

            ModelReady(newModel);
        }

        private void SignInButton_MouseEnter(object sender, System.Windows.Input.MouseEventArgs e)
        {
            if (Framework.Settings.Instance.ClickThrough)
            {
                ClearClickThrough();
            }
        }

        private void SignInButton_MouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
        {
            if (Framework.Settings.Instance.ClickThrough)
            {
                SetClickThrough();
            }
        }

        private void ModelReady(SidebarModel model)
        {
            if (!ShouldBePaused)
            {
                SidebarModel.ResumeGlobalRendering();
            }

            DataContext = Model = model;
            model.Start();

            if (ShouldBePaused)
            {
                model.Pause();
            }

            if (model.MonitorManager != null)
            {
                Monitoring.LayoutCache.Save(model.MonitorManager);
            }

            CompleteModelReady();
        }

        private void CompleteModelReady()
        {
            Resilience.Stage("live-ready");
            StopSlowInitHintTimer();

            Ready = true;

            Model?.MonitorManager?.StartOfflineHardwarePrewarm();

            CrossfadeReloadOverlay();

            SettingsRestoreState _restore = App.PendingSettingsRestore;
            if (_restore != null)
            {
                App.PendingSettingsRestore = null;
                _openSettings = false;

                App.Current.RestoreSettings(_restore, this);
            }
            else if (_openSettings)
            {
                _openSettings = false;

                App.Current.OpenSettings();
            }

            if (_initiallyHidden)
            {
                _initiallyHidden = false;

                AppBarHide();
            }

            ScheduleAutoFit();
            SchedulePostLoadMemoryTrim();

            if (IsCardsOnlyGlassActive)
            {
                ScheduleGlassRegionUpdate(invalidateFingerprint: true);
            }
        }

        private DispatcherTimer _postLoadTrimTimer;

        // One-off working-set trim once startup or reload settles (never periodic).
        private void SchedulePostLoadMemoryTrim()
        {
            StopPostLoadMemoryTrim();

            _postLoadTrimTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(2500)
            };
            _postLoadTrimTimer.Tick += (s, e) =>
            {
                StopPostLoadMemoryTrim();
                _ = Task.Run(TrimWorkingSetOnce);
            };
            _postLoadTrimTimer.Start();
        }

        private void StopPostLoadMemoryTrim()
        {
            if (_postLoadTrimTimer != null)
            {
                _postLoadTrimTimer.Stop();
                _postLoadTrimTimer = null;
            }
        }

        internal static void TrimWorkingSetOnce()
        {
            try
            {
                GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
                GC.WaitForPendingFinalizers();
                GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
                using (var proc = System.Diagnostics.Process.GetCurrentProcess())
                {
                    NativeMethods.SetProcessWorkingSetSize(proc.Handle, (IntPtr)(-1), (IntPtr)(-1));
                }
            }
            catch { }
        }

        private DispatcherTimer _autoFitSettleTimer;

        private EventHandler _autoFitLayoutHandler;

        // ItemsControl content bound via DataContext isn't realized synchronously,
        // and a single LayoutUpdated event isn't a reliable "fully settled" signal -
        // it can fire multiple times as items are incrementally realized. Instead,
        // restart a short timer on every LayoutUpdated; once layout goes quiet for
        // that long, it's actually settled, and only then do we measure.
        private void ScheduleAutoFit()
        {
            if (_autoFitLayoutHandler == null)
            {
                _autoFitLayoutHandler = (s, e) => RestartAutoFitSettleTimer();

                LayoutUpdated += _autoFitLayoutHandler;
            }

            RestartAutoFitSettleTimer();
        }

        private void RestartAutoFitSettleTimer()
        {
            if (_autoFitSettleTimer == null)
            {
                _autoFitSettleTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };

                _autoFitSettleTimer.Tick += (s, e) =>
                {
                    _autoFitSettleTimer.Stop();

                    if (_autoFitLayoutHandler != null)
                    {
                        LayoutUpdated -= _autoFitLayoutHandler;
                        _autoFitLayoutHandler = null;
                    }

                    AutoFitUIScale();
                };
            }

            _autoFitSettleTimer.Stop();
            _autoFitSettleTimer.Start();
        }

        public static Func<int, WorkAreaInfo> WorkAreaProvider { get; set; } = DefaultWorkAreaProvider;

        public static WorkAreaInfo DefaultWorkAreaProvider(int screenIndex)
        {
            Windows.Monitor _monitor = Windows.Monitor.GetMonitorFromIndex(screenIndex);

            bool _isAutoHide = false;
            try
            {
                var _data = new APPBARDATA { cbSize = Marshal.SizeOf(typeof(APPBARDATA)) };
                UIntPtr _state = Windows.NativeMethods.SHAppBarMessage(APPBARMSG.ABM_GETSTATE, ref _data);
                if (((ulong)_state.ToUInt64() & 0x01) != 0) // ABS_AUTOHIDE
                {
                    _isAutoHide = true;
                }
            }
            catch { }

            return new WorkAreaInfo
            {
                Bounds = _monitor.Size,
                WorkArea = _monitor.WorkArea,
                ScaleX = _monitor.ScaleX,
                ScaleY = _monitor.ScaleY,
                IsAutoHide = _isAutoHide
            };
        }

        public static double ComputeAutoFitScale(double totalUnscaledHeight, double userTargetScale, WorkAreaInfo info, int yOffset = 0)
        {
            double usableHeight = Math.Max(0d, info.UsableHeightDips - Math.Abs(yOffset));
            if (usableHeight <= 0d || totalUnscaledHeight <= 0d)
            {
                return userTargetScale;
            }

            if (totalUnscaledHeight * userTargetScale <= usableHeight)
            {
                return userTargetScale;
            }

            double rawScale = usableHeight / totalUnscaledHeight;
            double rounded = Math.Round(rawScale, 2);
            if (rounded * totalUnscaledHeight > usableHeight + 1.0)
            {
                rounded = Math.Floor(rawScale * 100d) / 100d;
            }

            return Math.Min(userTargetScale, Math.Max(0.5d, rounded));
        }

        // If the enabled monitors/drives don't fit the screen at their natural size,
        // shrink the whole sidebar just enough to fit by writing the required scale
        // into the real UI Scale setting (Advanced tab) - the same setting a user
        // would drag manually, so it renders and persists exactly the same way.
        // Unscaled height the sidebar needs for its current content (menu bar + margins + monitors).
        private double MeasureUnscaledHeight()
        {
            if (ContentStack == null || WindowControls == null)
            {
                return 0d;
            }

            if (Framework.Settings.Instance.IsModernTheme)
            {
                double _modernWidth = Math.Max(0d, Framework.Settings.Instance.SidebarWidth - 24d);
                ContentStack.Measure(new Size(_modernWidth, double.PositiveInfinity));
                double _modernHeight = ContentStack.DesiredSize.Height;
                return _modernHeight > 0d ? 16d + _modernHeight : 0d;
            }

            double _availableWidth = Math.Max(0d, Framework.Settings.Instance.SidebarWidth - 30d);
            ContentStack.Measure(new Size(_availableWidth, double.PositiveInfinity));
            double _naturalHeight = ContentStack.DesiredSize.Height;
            if (_naturalHeight <= 0d)
            {
                return 0d;
            }

            double _menuHeight = WindowControls.Visibility == Visibility.Collapsed ? 0d : (WindowControls.ActualHeight > 0d ? WindowControls.ActualHeight : 32d);
            return _menuHeight + 30d + _naturalHeight;
        }

        private double PreferredScale
        {
            get
            {
                double _p = Framework.Settings.Instance.PreferredUIScale;
                return _p > 0d ? _p : Framework.Settings.Instance.UIScale;
            }
        }

        private void ApplyScale(double scale, double reducedScale)
        {
            bool _scaleChanged = Math.Abs(Framework.Settings.Instance.UIScale - scale) > 0.01d;
            bool _changed = _scaleChanged;

            if (_scaleChanged)
            {
                Framework.Settings.Instance.UIScale = scale;
            }

            // MaxUIScale tells SettingsModel whether to show the "auto-fit reduced the scale" note
            if (Math.Abs(Framework.Settings.Instance.MaxUIScale - reducedScale) > 0.01d)
            {
                Framework.Settings.Instance.MaxUIScale = reducedScale;
                _changed = true;
            }

            if (_changed)
            {
                Framework.Settings.Instance.Save();
            }

            // the saved scale alone does not resize the docked window: re-dock right away
            if (_scaleChanged)
            {
                Dispatcher.BeginInvoke(new Action(async () =>
                {
                    try { await Reposition(); }
                    catch (Exception _ex) { Utilities.ErrorLog.Write(_ex); }
                }));
            }
        }

        // Auto-fit (when ticked): keep the sidebar at the user's preferred scale, but shrink it
        // just enough when the monitors no longer fit the screen, and grow it back (never above
        // the preferred scale) when monitors are removed. Runs after every reload/content change.
        private void AutoFitUIScale()
        {
            if (!Framework.Settings.Instance.AutoFitScale)
            {
                // auto-fit off: return to the user's own scale if an earlier fit lowered it
                ApplyScale(PreferredScale, 3.0d);
                return;
            }

            double _total = MeasureUnscaledHeight();
            if (_total <= 0d)
            {
                return;
            }

            WorkAreaInfo _info = WorkAreaProvider(Framework.Settings.Instance.ScreenIndex);
            double _preferred = PreferredScale;
            double _scale = ComputeAutoFitScale(_total, _preferred, _info, Framework.Settings.Instance.YOffset);

            ApplyScale(_scale, _scale < _preferred - 0.005d ? _scale : 3.0d);
        }

        // "Fit to screen now" in Settings: size the sidebar so its content fills the screen
        // height exactly (bigger or smaller), and make that the preferred scale.
        public double FitToScreenNow()
        {
            double _total = MeasureUnscaledHeight();
            if (_total <= 0d)
            {
                return Framework.Settings.Instance.UIScale;
            }

            WorkAreaInfo _info = WorkAreaProvider(Framework.Settings.Instance.ScreenIndex);
            double _scale = ComputeAutoFitScale(_total, 3.0d, _info, Framework.Settings.Instance.YOffset);

            Framework.Settings.Instance.PreferredUIScale = _scale;
            ApplyScale(_scale, 3.0d);

            return _scale;
        }

        private void SettingsButton_Click(object sender, RoutedEventArgs e)
        {
            App.Current.OpenSettings();
        }

        private void CloseButton_Click(object sender, RoutedEventArgs e)
        {
            App.Current.Shutdown();
        }
        
        private void Window_MouseEnter(object sender, MouseEventArgs e)
        {
            WindowControls.Visibility = Visibility.Visible;
            if (IsCardsOnlyGlassActive)
            {
                ScheduleGlassRegionUpdate(invalidateFingerprint: true);
            }
        }

        private void Window_MouseLeave(object sender, MouseEventArgs e)
        {
            WindowControls.Visibility = Framework.Settings.Instance.CollapseMenuBar ? Visibility.Collapsed : Visibility.Hidden;
            if (IsCardsOnlyGlassActive)
            {
                ScheduleGlassRegionUpdate(invalidateFingerprint: true);
            }
        }

        private async void Window_Loaded(object sender, RoutedEventArgs e)
        {
            await Initialize();
        }

        private void Window_StateChanged(object sender, EventArgs e)
        {
            if (WindowState != WindowState.Normal)
            {
                WindowState = WindowState.Normal;
                ApplyZOrderPolicy();
            }
        }

        private void Window_Closing(object sender, CancelEventArgs e)
        {
            _isHiding = true;

            Microsoft.Win32.SystemEvents.SessionSwitch -= SystemEvents_SessionSwitch;
            Microsoft.Win32.SystemEvents.PowerModeChanged -= SystemEvents_PowerModeChanged;
            UnregisterDisplayPowerNotification();

            StopSlowInitHintTimer();
            StopPostLoadMemoryTrim();
            StopGlassRegionTimer();
            DetachGlassRegionHooks();
            ResetWindowRegion();
            SkeletonShimmer.Instance.Stop();
            ClearReloadOverlayImmediate();

            Ready = false;

            DataContext = null;

            if (Model != null)
            {
                Model.Dispose();
                Model = null;
            }

            ClearAppBar();

            Windows.Devices.RemoveHook(this);
            ShowDesktop.RemoveHook();
            Hotkey.Dispose();
        }

        private void Window_Closed(object sender, EventArgs e)
        {
            if (App._reloading)
            {
                App._reloading = false;

                bool _openSettings = App._reloadOpenSettings;
                App._reloadOpenSettings = false;

                new Sidebar(_openSettings, false).Show();
            }
            else
            {
                App.Current.Shutdown();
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
                if (Model != null)
                {
                    Model.Ready = value;
                }
            }
        }

        public SidebarModel Model { get; private set; }

        private bool _openSettings { get; set; } = false;

        private bool _initiallyHidden { get; set; } = false;

        [DllImport("gdi32.dll", EntryPoint = "DeleteObject")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DeleteObject([In] IntPtr hObject);

        private static class NativeMethods
        {
            [DllImport("user32.dll")]
            public static extern int GetSystemMetrics(int nIndex);

            [StructLayout(LayoutKind.Sequential)]
            public struct WINRECT
            {
                public int Left;
                public int Top;
                public int Right;
                public int Bottom;
            }

            [StructLayout(LayoutKind.Sequential)]
            public struct POWERBROADCAST_SETTING
            {
                public Guid PowerSetting;
                public uint DataLength;
                public byte Data;
            }

            [DllImport("user32.dll")]
            [return: MarshalAs(UnmanagedType.Bool)]
            public static extern bool GetWindowRect(IntPtr hWnd, out WINRECT lpRect);

            [DllImport("user32.dll", SetLastError = true)]
            public static extern IntPtr RegisterPowerSettingNotification(IntPtr hRecipient, ref Guid PowerSettingGuid, uint Flags);

            [DllImport("user32.dll", SetLastError = true)]
            [return: MarshalAs(UnmanagedType.Bool)]
            public static extern bool UnregisterPowerSettingNotification(IntPtr Handle);

            [DllImport("kernel32.dll", SetLastError = true)]
            [return: MarshalAs(UnmanagedType.Bool)]
            public static extern bool SetProcessWorkingSetSize(IntPtr hProcess, IntPtr dwMinimumWorkingSetSize, IntPtr dwMaximumWorkingSetSize);
        }

        // paints the region [x,y,w,h] (virtual-screen pixels) of the desktop wallpaper
        // as Windows composes it for the sidebar's monitor: Fill/Fit/Stretch/Center/Tile/Span
        private System.Drawing.Bitmap RenderWallpaperRegion(int x, int y, int w, int h)
        {
            try
            {
                string _path = null;
                int _style = 10;
                bool _tile = false;

                using (Microsoft.Win32.RegistryKey _key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop"))
                {
                    if (_key != null)
                    {
                        _path = _key.GetValue("WallPaper") as string;

                        int _parsed;
                        if (int.TryParse(_key.GetValue("WallpaperStyle") as string, out _parsed))
                        {
                            _style = _parsed;
                        }

                        _tile = string.Equals(_key.GetValue("TileWallpaper") as string, "1", StringComparison.Ordinal);
                    }
                }

                System.Drawing.Color _bgColor = System.Drawing.Color.Black;

                using (Microsoft.Win32.RegistryKey _key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Control Panel\Colors"))
                {
                    string[] _rgb = (_key?.GetValue("Background") as string)?.Split(' ');

                    int _r, _g, _b;
                    if (_rgb != null && _rgb.Length == 3 && int.TryParse(_rgb[0], out _r) && int.TryParse(_rgb[1], out _g) && int.TryParse(_rgb[2], out _b))
                    {
                        _bgColor = System.Drawing.Color.FromArgb(_r, _g, _b);
                    }
                }

                Windows.Monitor _monitor = Windows.Monitor.GetMonitorFromIndex(Framework.Settings.Instance.ScreenIndex);

                int _areaX = _monitor.Size.Left;
                int _areaY = _monitor.Size.Top;
                int _areaW = _monitor.Size.Right - _monitor.Size.Left;
                int _areaH = _monitor.Size.Bottom - _monitor.Size.Top;

                if (_style == 22) // span: one image across the whole virtual desktop
                {
                    _areaX = NativeMethods.GetSystemMetrics(76);
                    _areaY = NativeMethods.GetSystemMetrics(77);
                    _areaW = NativeMethods.GetSystemMetrics(78);
                    _areaH = NativeMethods.GetSystemMetrics(79);
                }

                var _dest = new System.Drawing.Bitmap(w, h);

                using (var _gfx = System.Drawing.Graphics.FromImage(_dest))
                {
                    _gfx.Clear(_bgColor);

                    if (!string.IsNullOrEmpty(_path) && System.IO.File.Exists(_path))
                    {
                        using (var _wall = new System.Drawing.Bitmap(_path))
                        {
                            _gfx.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                            _gfx.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;

                            // shift so that drawing in monitor-area coordinates lands on our region
                            _gfx.TranslateTransform(_areaX - x, _areaY - y);

                            if (_tile && _style == 0)
                            {
                                using (var _brush = new System.Drawing.TextureBrush(_wall))
                                {
                                    _gfx.FillRectangle(_brush, 0, 0, _areaW, _areaH);
                                }
                            }
                            else
                            {
                                float _dw, _dh;

                                switch (_style)
                                {
                                    case 2: // stretch
                                        _dw = _areaW;
                                        _dh = _areaH;
                                        break;
                                    case 6: // fit
                                        float _fit = Math.Min((float)_areaW / _wall.Width, (float)_areaH / _wall.Height);
                                        _dw = _wall.Width * _fit;
                                        _dh = _wall.Height * _fit;
                                        break;
                                    case 0: // center
                                        _dw = _wall.Width;
                                        _dh = _wall.Height;
                                        break;
                                    default: // fill (10) and span (22)
                                        float _fill = Math.Max((float)_areaW / _wall.Width, (float)_areaH / _wall.Height);
                                        _dw = _wall.Width * _fill;
                                        _dh = _wall.Height * _fill;
                                        break;
                                }

                                _gfx.DrawImage(_wall, (_areaW - _dw) / 2f, (_areaH - _dh) / 2f, _dw, _dh);
                            }
                        }
                    }
                }

                return _dest;
            }
            catch
            {
                return null;
            }
        }

        private static readonly SolidColorBrush AcrylicHitTestBrush = CreateFrozenBrush(1, 0, 0, 0);

        private static SolidColorBrush CreateFrozenBrush(byte a, byte r, byte g, byte b)
        {
            var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
            brush.Freeze();
            return brush;
        }

        // Real glass: Windows' own acrylic compositor blur (the same effect as the taskbar and
        // Start menu) is applied to this window, so it blurs whatever is really behind the
        // sidebar, live. The tint is the configured colour; opacity is its alpha.
        private void ApplyGlassStyling()
        {
            var settings = Framework.Settings.Instance;

            // the window itself stays transparent; BackgroundBorder (or the acrylic) is the background
            this.Background = Brushes.Transparent;

            if (LayoutRoot != null)
            {
                LayoutRoot.OpacityMask = null;
            }

            Color tintColor;
            try
            {
                tintColor = settings.AutoBGColor ? SystemParameters.WindowGlassColor : (Color)ColorConverter.ConvertFromString(settings.BGColor);
            }
            catch
            {
                tintColor = Colors.Black;
            }

            bool _acrylic = settings.GlassBackground && GlassSupported;
            bool _cardsOnly = IsCardsOnlyGlassActive;

            if (BackgroundBorder != null)
            {
                if (_acrylic)
                {
                    // near-invisible fill keeps the whole area clickable
                    BackgroundBorder.Background = AcrylicHitTestBrush;
                }
                else
                {
                    var bgBrush = new SolidColorBrush(tintColor) { Opacity = settings.BGOpacity };
                    bgBrush.Freeze();
                    BackgroundBorder.Background = bgBrush;
                }

                if (settings.IsModernTheme && !_cardsOnly)
                {
                    BackgroundBorder.BorderBrush = settings.ModernEdgeBorderBrush;
                    BackgroundBorder.BorderThickness = settings.DockEdge == DockEdge.Left
                        ? new Thickness(0, 0, 1, 0)
                        : new Thickness(1, 0, 0, 0);
                }
                else
                {
                    BackgroundBorder.BorderBrush = Brushes.Transparent;
                    BackgroundBorder.BorderThickness = new Thickness(0);
                }
            }

            if (_acrylic)
            {
                SetGlass(tintColor, settings.BGOpacity, settings.GlassBlurAmount);
            }
            else
            {
                ClearGlass();
            }

            if (_cardsOnly)
            {
                AttachGlassRegionHooks();
                ScheduleGlassRegionUpdate(invalidateFingerprint: true);
            }
            else
            {
                StopGlassRegionTimer();
                DetachGlassRegionHooks();
                _lastAppliedGlassRegionRects.Clear();
                _lastGlassLayoutFingerprint = 0L;
                ResetWindowRegion();
            }
        }

        public bool IsCardsOnlyGlassActive
        {
            get
            {
                Framework.Settings settings = Framework.Settings.Instance;
                return settings.GlassBackground &&
                       GlassSupported &&
                       settings.UseCardStyle &&
                       settings.GlassScope == Framework.GlassScope.CardsOnly;
            }
        }

        private DispatcherTimer _glassRegionTimer;
        private bool _glassRegionHooksAttached = false;
        private long _lastGlassLayoutFingerprint = 0L;
        private readonly List<GlassRegionRect> _lastAppliedGlassRegionRects = new List<GlassRegionRect>(16);

        protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
        {
            base.OnDpiChanged(oldDpi, newDpi);

            if (IsCardsOnlyGlassActive)
            {
                ScheduleGlassRegionUpdate(invalidateFingerprint: true);
            }
        }

        protected override void OnScaleUpdated()
        {
            base.OnScaleUpdated();

            if (IsCardsOnlyGlassActive)
            {
                ScheduleGlassRegionUpdate(invalidateFingerprint: true);
            }
        }

        private void AttachGlassRegionHooks()
        {
            if (_glassRegionHooksAttached)
            {
                return;
            }

            _glassRegionHooksAttached = true;
            SizeChanged += GlassRegion_SizeChanged;
            if (ContentStack != null)
            {
                ContentStack.SizeChanged += GlassRegion_SizeChanged;
            }
            LayoutUpdated += GlassRegion_LayoutUpdated;
        }

        private void DetachGlassRegionHooks()
        {
            if (!_glassRegionHooksAttached)
            {
                return;
            }

            _glassRegionHooksAttached = false;
            SizeChanged -= GlassRegion_SizeChanged;
            if (ContentStack != null)
            {
                ContentStack.SizeChanged -= GlassRegion_SizeChanged;
            }
            LayoutUpdated -= GlassRegion_LayoutUpdated;
        }

        private void StopGlassRegionTimer()
        {
            if (_glassRegionTimer != null)
            {
                _glassRegionTimer.Stop();
                _glassRegionTimer = null;
            }
        }

        private void GlassRegion_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (IsCardsOnlyGlassActive)
            {
                ScheduleGlassRegionUpdate(invalidateFingerprint: true);
            }
        }

        private void GlassRegion_LayoutUpdated(object sender, EventArgs e)
        {
            if (!IsCardsOnlyGlassActive || Visibility != Visibility.Visible || _isHiding)
            {
                return;
            }

            // Zero-allocation layout fingerprint check so sensor ticks never restart the timer.
            long fp = ComputeGlassLayoutFingerprint();
            if (fp == _lastGlassLayoutFingerprint)
            {
                return;
            }

            _lastGlassLayoutFingerprint = fp;
            ScheduleGlassRegionUpdate(invalidateFingerprint: false);
        }

        private long ComputeGlassLayoutFingerprint()
        {
            unchecked
            {
                long h = 17L;
                h = h * 31L + (long)Math.Round(ActualWidth * 2d);
                h = h * 31L + (long)Math.Round(ActualHeight * 2d);
                if (ContentStack != null)
                {
                    h = h * 31L + (long)Math.Round(ContentStack.ActualWidth * 2d);
                    h = h * 31L + (long)Math.Round(ContentStack.ActualHeight * 2d);
                }
                if (ClockControl != null)
                {
                    h = h * 31L + (ClockControl.IsVisible ? 1L : 0L);
                    h = h * 31L + (long)Math.Round(ClockControl.ActualHeight * 2d);
                }
                if (MachineNameControl != null)
                {
                    h = h * 31L + (MachineNameControl.IsVisible ? 1L : 0L);
                    h = h * 31L + (long)Math.Round(MachineNameControl.ActualHeight * 2d);
                }
                if (SensorStatusHint != null)
                {
                    h = h * 31L + (SensorStatusHint.IsVisible ? 1L : 0L);
                }
                if (WindowControls != null)
                {
                    h = h * 31L + (WindowControls.Visibility == Visibility.Visible ? 1L : 0L);
                }
                if (PanelsItemsControl != null)
                {
                    int count = PanelsItemsControl.Items.Count;
                    h = h * 31L + count;
                    for (int i = 0; i < count; i++)
                    {
                        var container = PanelsItemsControl.ItemContainerGenerator.ContainerFromIndex(i) as FrameworkElement;
                        if (container != null && container.IsVisible)
                        {
                            h = h * 31L + 1L;
                            h = h * 31L + (long)Math.Round(container.ActualHeight * 2d);
                        }
                        else
                        {
                            h = h * 31L;
                        }
                    }
                }
                return h;
            }
        }

        private void ScheduleGlassRegionUpdate(bool invalidateFingerprint)
        {
            if (invalidateFingerprint)
            {
                _lastGlassLayoutFingerprint = 0L;
            }

            if (_isHiding || !IsCardsOnlyGlassActive)
            {
                StopGlassRegionTimer();
                return;
            }

            if (_glassRegionTimer == null)
            {
                _glassRegionTimer = new DispatcherTimer(DispatcherPriority.Render, Dispatcher)
                {
                    Interval = TimeSpan.FromMilliseconds(100)
                };
                _glassRegionTimer.Tick += GlassRegionTimer_Tick;
            }

            _glassRegionTimer.Stop();
            _glassRegionTimer.Start();
        }

        private void GlassRegionTimer_Tick(object sender, EventArgs e)
        {
            if (_glassRegionTimer != null)
            {
                _glassRegionTimer.Stop();
            }

            if (_isHiding || Visibility != Visibility.Visible)
            {
                return;
            }

            ApplyCardsOnlyGlassRegionNow();
        }

        public bool ApplyCardsOnlyGlassRegionNow()
        {
            if (!IsCardsOnlyGlassActive)
            {
                _lastAppliedGlassRegionRects.Clear();
                ResetWindowRegion();
                return false;
            }

            List<GlassRegionRect> rects = ComputeCardsGlassRegionRects();
            _lastGlassLayoutFingerprint = ComputeGlassLayoutFingerprint();

            if (rects.Count == 0)
            {
                return false;
            }

            if (AreGlassRegionRectsEqual(_lastAppliedGlassRegionRects, rects))
            {
                return true;
            }

            if (ApplyWindowRegion(rects))
            {
                _lastAppliedGlassRegionRects.Clear();
                _lastAppliedGlassRegionRects.AddRange(rects);
                return true;
            }

            return false;
        }

        private static bool AreGlassRegionRectsEqual(List<GlassRegionRect> a, List<GlassRegionRect> b)
        {
            if (a.Count != b.Count)
            {
                return false;
            }

            for (int i = 0; i < a.Count; i++)
            {
                if (!a[i].Equals(b[i]))
                {
                    return false;
                }
            }

            return true;
        }

        public List<GlassRegionRect> ComputeCardsGlassRegionRects()
        {
            var rects = new List<GlassRegionRect>(16);

            if (ActualWidth < 1d || ActualHeight < 1d || ContentStack == null)
            {
                return rects;
            }

            DpiScale dpi = VisualTreeHelper.GetDpi(this);
            double dpiX = dpi.DpiScaleX > 0d ? dpi.DpiScaleX : 1d;
            double dpiY = dpi.DpiScaleY > 0d ? dpi.DpiScaleY : 1d;
            int winPxW = Math.Max(1, (int)Math.Ceiling(ActualWidth * dpiX));
            int winPxH = Math.Max(1, (int)Math.Ceiling(ActualHeight * dpiY));

            bool isModern = Framework.Settings.Instance.IsModernTheme;

            // 1. Header / Clock block
            if (isModern)
            {
                AddModernHeaderBlockRect(rects, dpiX, dpiY, winPxW, winPxH);
            }
            else
            {
                if (MachineNameControl != null && MachineNameControl.IsVisible && MachineNameControl.ActualHeight >= 1d)
                {
                    AddElementRegionRect(rects, MachineNameControl, 8d, dpiX, dpiY, winPxW, winPxH, padX: 4d, padY: 2d);
                }

                if (ClockControl != null && ClockControl.IsVisible && ClockControl.ActualHeight >= 1d)
                {
                    System.Windows.Controls.Border clockCard = FindFirstDescendant<System.Windows.Controls.Border>(ClockControl);
                    if (clockCard != null && clockCard.IsVisible && clockCard.ActualHeight >= 1d)
                    {
                        double r = clockCard.CornerRadius.TopLeft > 0d ? clockCard.CornerRadius.TopLeft : 8d;
                        AddElementRegionRect(rects, clockCard, r, dpiX, dpiY, winPxW, winPxH);
                    }
                    else
                    {
                        AddElementRegionRect(rects, ClockControl, 8d, dpiX, dpiY, winPxW, winPxH);
                    }
                }

                if (SensorStatusHint != null && SensorStatusHint.IsVisible && SensorStatusHint.ActualHeight >= 1d)
                {
                    AddElementRegionRect(rects, SensorStatusHint, 6d, dpiX, dpiY, winPxW, winPxH, padX: 6d, padY: 2d);
                }
            }

            // 2. Every visible monitor card
            if (PanelsItemsControl != null)
            {
                int count = PanelsItemsControl.Items.Count;
                for (int i = 0; i < count; i++)
                {
                    var container = PanelsItemsControl.ItemContainerGenerator.ContainerFromIndex(i) as FrameworkElement;
                    if (container == null || !container.IsVisible || container.ActualHeight < 1d)
                    {
                        continue;
                    }

                    System.Windows.Controls.Border cardBorder = isModern
                        ? FindDescendantByName<System.Windows.Controls.Border>(container, "ModernCardBorder")
                        : FindFirstDescendant<System.Windows.Controls.Border>(container);

                    if (cardBorder != null && cardBorder.IsVisible && cardBorder.ActualWidth >= 1d && cardBorder.ActualHeight >= 1d)
                    {
                        double radius = cardBorder.CornerRadius.TopLeft > 0d ? cardBorder.CornerRadius.TopLeft : (isModern ? 9d : 8d);
                        AddElementRegionRect(rects, cardBorder, radius, dpiX, dpiY, winPxW, winPxH);
                    }
                }
            }

            // 3. Hover toolbar (if visible so Settings / Close remain clickable even when clock is off)
            if (WindowControls != null && WindowControls.Visibility == Visibility.Visible && WindowControls.ActualWidth >= 1d && WindowControls.ActualHeight >= 1d)
            {
                AddElementRegionRect(rects, WindowControls, 6d, dpiX, dpiY, winPxW, winPxH, padX: 3d, padY: 2d);
            }

            return rects;
        }

        private void AddModernHeaderBlockRect(List<GlassRegionRect> rects, double dpiX, double dpiY, int winPxW, int winPxH)
        {
            if (ContentStack == null || !ContentStack.IsVisible || ContentStack.ActualWidth < 1d)
            {
                return;
            }

            Rect? headerUnion = null;
            FrameworkElement[] headerParts = new FrameworkElement[] { MachineNameControl, ClockControl, SensorStatusHint };
            for (int i = 0; i < headerParts.Length; i++)
            {
                FrameworkElement part = headerParts[i];
                if (part == null || !part.IsVisible || part.ActualHeight < 1d)
                {
                    continue;
                }

                try
                {
                    GeneralTransform tx = part.TransformToAncestor(this);
                    Rect b = tx.TransformBounds(new Rect(0d, 0d, part.ActualWidth, part.ActualHeight));
                    headerUnion = headerUnion.HasValue ? Rect.Union(headerUnion.Value, b) : b;
                }
                catch { }
            }

            if (!headerUnion.HasValue)
            {
                return;
            }

            try
            {
                GeneralTransform stackTx = ContentStack.TransformToAncestor(this);
                Rect stackBounds = stackTx.TransformBounds(new Rect(0d, 0d, ContentStack.ActualWidth, ContentStack.ActualHeight));
                Point p0 = stackTx.Transform(new Point(0d, 0d));
                Point p1 = stackTx.Transform(new Point(1d, 1d));
                double scaleX = Math.Abs(p1.X - p0.X);
                double scaleY = Math.Abs(p1.Y - p0.Y);
                if (scaleX <= 0.01d) scaleX = 1d;
                if (scaleY <= 0.01d) scaleY = 1d;

                // Keep a clean ~5px gap below the clock block matching the 5px card gap.
                double topDip = Math.Max(0d, headerUnion.Value.Top - 2d * scaleY);
                double bottomDip = Math.Max(topDip + 4d, headerUnion.Value.Bottom - 4d * scaleY);
                int left = Math.Max(0, (int)Math.Floor(stackBounds.Left * dpiX));
                int top = Math.Max(0, (int)Math.Floor(topDip * dpiY));
                int right = Math.Min(winPxW, (int)Math.Ceiling(stackBounds.Right * dpiX));
                int bottom = Math.Min(winPxH, (int)Math.Ceiling(bottomDip * dpiY));
                int rx = Math.Max(0, (int)Math.Round(9d * scaleX * dpiX));
                int ry = Math.Max(0, (int)Math.Round(9d * scaleY * dpiY));

                if (right > left && bottom > top)
                {
                    rects.Add(new GlassRegionRect(left, top, right, bottom, rx, ry));
                }
            }
            catch { }
        }

        private void AddElementRegionRect(List<GlassRegionRect> rects, FrameworkElement element, double radiusDips, double dpiX, double dpiY, int winPxW, int winPxH, double padX = 0d, double padY = 0d)
        {
            try
            {
                GeneralTransform tx = element.TransformToAncestor(this);
                Rect dipRect = tx.TransformBounds(new Rect(-padX, -padY, element.ActualWidth + padX * 2d, element.ActualHeight + padY * 2d));
                Point p0 = tx.Transform(new Point(0d, 0d));
                Point p1 = tx.Transform(new Point(1d, 1d));
                double scaleX = Math.Abs(p1.X - p0.X);
                double scaleY = Math.Abs(p1.Y - p0.Y);
                if (scaleX <= 0.01d) scaleX = 1d;
                if (scaleY <= 0.01d) scaleY = 1d;

                int left = Math.Max(0, (int)Math.Floor(dipRect.Left * dpiX));
                int top = Math.Max(0, (int)Math.Floor(dipRect.Top * dpiY));
                int right = Math.Min(winPxW, (int)Math.Ceiling(dipRect.Right * dpiX));
                int bottom = Math.Min(winPxH, (int)Math.Ceiling(dipRect.Bottom * dpiY));
                int rx = Math.Max(0, (int)Math.Round(radiusDips * scaleX * dpiX));
                int ry = Math.Max(0, (int)Math.Round(radiusDips * scaleY * dpiY));

                if (right > left && bottom > top)
                {
                    rects.Add(new GlassRegionRect(left, top, right, bottom, rx, ry));
                }
            }
            catch { }
        }

        private static T FindFirstDescendant<T>(DependencyObject root) where T : DependencyObject
        {
            if (root == null)
            {
                return null;
            }

            int count = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(root, i);
                if (child is T match)
                {
                    return match;
                }

                T nested = FindFirstDescendant<T>(child);
                if (nested != null)
                {
                    return nested;
                }
            }

            return null;
        }

        private static T FindDescendantByName<T>(DependencyObject root, string name) where T : FrameworkElement
        {
            if (root == null)
            {
                return null;
            }

            int count = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(root, i);
                if (child is T match && string.Equals(match.Name, name, StringComparison.Ordinal))
                {
                    return match;
                }

                T nested = FindDescendantByName<T>(child, name);
                if (nested != null)
                {
                    return nested;
                }
            }

            return null;
        }


    }
}