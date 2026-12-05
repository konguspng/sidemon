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
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Threading;
using System.Windows.Media;
using LibreHardwareMonitor.Hardware;
using SidebarDiagnostics.Framework;

namespace SidebarDiagnostics.Monitoring
{
    // Drive space comes from GetDiskFreeSpaceExW (zero-allocation, admin-independent, immune
    // to broken perf-counter registries). Read/write throughput uses IOCTL_DISK_PERFORMANCE on
    // a lightweight metadata handle (zero-allocation, non-elevated), falling back to LogicalDisk
    // PerformanceCounters only if a volume rejects IOCTL_DISK_PERFORMANCE.
    public class DriveMonitor : BaseMonitor
    {
        private const string CATEGORYNAME = "LogicalDisk";

        private const string BYTESREADPERSECOND = "Disk Read Bytes/sec";
        private const string BYTESWRITEPERSECOND = "Disk Write Bytes/sec";

        private const uint FILE_SHARE_READ = 0x00000001u;
        private const uint FILE_SHARE_WRITE = 0x00000002u;
        private const uint OPEN_EXISTING = 3u;
        private const uint IOCTL_DISK_PERFORMANCE = 0x00070020u;
        private static readonly IntPtr INVALID_HANDLE_VALUE = new IntPtr(-1);
        private static readonly long SpacePollIntervalTicks = Stopwatch.Frequency * 5L;

        [StructLayout(LayoutKind.Sequential)]
        private struct DISK_PERFORMANCE
        {
            public long BytesRead;
            public long BytesWritten;
            public long ReadTime;
            public long WriteTime;
            public long IdleTime;
            public uint ReadCount;
            public uint WriteCount;
            public uint QueueDepth;
            public uint SplitCount;
            public long QueryTime;
            public uint StorageDeviceNumber;
            public ulong StorageManagerName0;
            public ulong StorageManagerName1;
        }

        private static readonly uint DiskPerfSize = (uint)Marshal.SizeOf<DISK_PERFORMANCE>();

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateFileW(
            string lpFileName,
            uint dwDesiredAccess,
            uint dwShareMode,
            IntPtr lpSecurityAttributes,
            uint dwCreationDisposition,
            uint dwFlagsAndAttributes,
            IntPtr hTemplateFile);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DeviceIoControl(
            IntPtr hDevice,
            uint dwIoControlCode,
            IntPtr lpInBuffer,
            uint nInBufferSize,
            out DISK_PERFORMANCE lpOutBuffer,
            uint nOutBufferSize,
            out uint lpBytesReturned,
            IntPtr lpOverlapped);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseHandle(IntPtr hObject);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetDiskFreeSpaceExW(
            string lpDirectoryName,
            out ulong lpFreeBytesAvailableToCaller,
            out ulong lpTotalNumberOfBytes,
            out ulong lpTotalNumberOfFreeBytes);

        public DriveMonitor(string id, string name, MetricConfig[] metrics, bool roundAll = false, double usedSpaceAlert = 0) : base(id, name, true)
        {
            _loadEnabled = metrics.IsEnabled(MetricKey.DriveLoad);
            _rootPath = string.IsNullOrEmpty(id) ? null : (id.EndsWith("\\", StringComparison.Ordinal) ? id : id + "\\");

            bool _loadBarEnabled = metrics.IsEnabled(MetricKey.DriveLoadBar);
            bool _usedEnabled = metrics.IsEnabled(MetricKey.DriveUsed);
            bool _freeEnabled = metrics.IsEnabled(MetricKey.DriveFree);
            bool _readEnabled = metrics.IsEnabled(MetricKey.DriveRead);
            bool _writeEnabled = metrics.IsEnabled(MetricKey.DriveWrite);

            if (_loadBarEnabled)
            {
                if (metrics.Count(m => m.Enabled) == 1 && new Regex("^[A-Z]:$").IsMatch(name))
                {
                    Status = State.LoadBarInline;
                }
                else
                {
                    Status = State.LoadBarStacked;
                }
            }
            else
            {
                Status = State.NoLoadBar;
            }

            _spaceEnabled = _loadBarEnabled || _loadEnabled || _usedEnabled || _freeEnabled;

            List<iMetric> _metrics = new List<iMetric>();

            if (_loadBarEnabled || _loadEnabled)
            {
                LoadMetric = new BaseMetric(MetricKey.DriveLoad, DataType.Percent, null, roundAll, usedSpaceAlert);
                _metrics.Add(LoadMetric);
            }

            if (_usedEnabled)
            {
                UsedMetric = new BaseMetric(MetricKey.DriveUsed, DataType.Gigabyte, null, roundAll);
                _metrics.Add(UsedMetric);
            }

            if (_freeEnabled)
            {
                FreeMetric = new BaseMetric(MetricKey.DriveFree, DataType.Gigabyte, null, roundAll);
                _metrics.Add(FreeMetric);
            }

            if (_readEnabled || _writeEnabled)
            {
                if (TryOpenDiskPerformance(id, out IntPtr handle, out DISK_PERFORMANCE initial))
                {
                    _diskHandle = handle;
                    _lastBytesRead = initial.BytesRead;
                    _lastBytesWritten = initial.BytesWritten;
                    _lastIoTimestamp = Stopwatch.GetTimestamp();

                    if (_readEnabled)
                    {
                        _ioReadMetric = new BaseMetric(MetricKey.DriveRead, DataType.kBps, null, roundAll, 0, BytesPerSecondConverter.Instance);
                        _metrics.Add(_ioReadMetric);
                    }

                    if (_writeEnabled)
                    {
                        _ioWriteMetric = new BaseMetric(MetricKey.DriveWrite, DataType.kBps, null, roundAll, 0, BytesPerSecondConverter.Instance);
                        _metrics.Add(_ioWriteMetric);
                    }
                }
                else
                {
                    try
                    {
                        if (_readEnabled)
                        {
                            _metrics.Add(new PCMetric(new PerformanceCounter(CATEGORYNAME, BYTESREADPERSECOND, id), MetricKey.DriveRead, DataType.kBps, null, roundAll, 0, BytesPerSecondConverter.Instance));
                        }

                        if (_writeEnabled)
                        {
                            _metrics.Add(new PCMetric(new PerformanceCounter(CATEGORYNAME, BYTESWRITEPERSECOND, id), MetricKey.DriveWrite, DataType.kBps, null, roundAll, 0, BytesPerSecondConverter.Instance));
                        }
                    }
                    catch (Exception e)
                    {
                        SidebarDiagnostics.Utilities.ErrorLog.Write(e);
                    }
                }
            }

            Metrics = _metrics.ToArray();
            CacheExtraMetrics();
        }

        public DriveMonitor(string id, string name, iMetric loadMetric, iMetric[] extraMetrics = null, State status = State.LoadBarStacked)
            : base(id, name, true)
        {
            Status = status;
            LoadMetric = loadMetric;
            _loadEnabled = loadMetric != null;
            _spaceEnabled = false;

            var list = new List<iMetric>();
            if (loadMetric != null) list.Add(loadMetric);
            if (extraMetrics != null) list.AddRange(extraMetrics);
            Metrics = list.ToArray();
            CacheExtraMetrics();
        }

        private void CacheExtraMetrics()
        {
            iMetric[] metrics = Metrics;
            if (metrics == null || metrics.Length == 0)
            {
                _nonLoadMetrics = Array.Empty<iMetric>();
                return;
            }

            List<iMetric> list = null;
            for (int i = 0; i < metrics.Length; i++)
            {
                if (metrics[i] != null && metrics[i].Key != MetricKey.DriveLoad)
                {
                    if (list == null) list = new List<iMetric>(metrics.Length);
                    list.Add(metrics[i]);
                }
            }

            _nonLoadMetrics = list != null ? list.ToArray() : Array.Empty<iMetric>();
        }

        private static bool TryOpenDiskPerformance(string driveId, out IntPtr handle, out DISK_PERFORMANCE initial)
        {
            handle = IntPtr.Zero;
            initial = default;

            if (string.IsNullOrEmpty(driveId))
            {
                return false;
            }

            IntPtr h = CreateFileW(
                @"\\.\" + driveId,
                0u,
                FILE_SHARE_READ | FILE_SHARE_WRITE,
                IntPtr.Zero,
                OPEN_EXISTING,
                0u,
                IntPtr.Zero);

            if (h == IntPtr.Zero || h == INVALID_HANDLE_VALUE)
            {
                return false;
            }

            if (DeviceIoControl(h, IOCTL_DISK_PERFORMANCE, IntPtr.Zero, 0u, out initial, DiskPerfSize, out _, IntPtr.Zero))
            {
                handle = h;
                return true;
            }

            CloseHandle(h);
            return false;
        }

        public new void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);

            if (!_disposed)
            {
                IntPtr handle = _diskHandle;
                _diskHandle = IntPtr.Zero;
                if (handle != IntPtr.Zero && handle != INVALID_HANDLE_VALUE)
                {
                    CloseHandle(handle);
                }

                if (disposing)
                {
                    _loadMetric = null;
                    _usedMetric = null;
                    _freeMetric = null;
                    _ioReadMetric = null;
                    _ioWriteMetric = null;
                }

                _disposed = true;
            }
        }

        ~DriveMonitor()
        {
            Dispose(false);
        }

        public static IEnumerable<HardwareConfig> GetHardware()
        {
            Regex _regex = new Regex("^[A-Z]:$");

            return DriveInfo.GetDrives()
                .Where(d => (d.DriveType == DriveType.Fixed || d.DriveType == DriveType.Removable) && d.IsReady)
                .Select(d => d.Name.TrimEnd(DIRSEPARATOR))
                .Where(n => _regex.IsMatch(n))
                .OrderBy(n => n[0])
                .Select(n => new HardwareConfig() { ID = n, Name = n, ActualName = n });
        }

        private static readonly char[] DIRSEPARATOR = new char[1] { char.Parse("\\") };

        public static iMonitor[] GetInstances(HardwareConfig[] hardwareConfig, MetricConfig[] metrics, ConfigParam[] parameters)
        {
            bool _roundAll = parameters.GetValue<bool>(ParamKey.RoundAll);
            int _usedSpaceAlert = parameters.GetValue<int>(ParamKey.UsedSpaceAlert);

            return (
                from hw in GetHardware()
                join c in hardwareConfig on hw.ID equals c.ID into merged
                from n in merged.DefaultIfEmpty(hw).Select(n => { n.ActualName = hw.Name; return n; })
                where n.Enabled
                orderby n.Order descending, n.Name ascending
                select new DriveMonitor(n.ID, n.Name ?? n.ActualName, metrics, _roundAll, _usedSpaceAlert)
                ).ToArray();
        }

        public override void Update()
        {
            long nowTicks = Stopwatch.GetTimestamp();

            if (_spaceEnabled && _rootPath != null && (_lastSpacePollTicks == 0 || (nowTicks - _lastSpacePollTicks) >= SpacePollIntervalTicks))
            {
                _lastSpacePollTicks = nowTicks;

                if (GetDiskFreeSpaceExW(_rootPath, out _, out ulong totalBytes, out ulong freeBytes))
                {
                    double _totalGB = totalBytes / 1073741824d;
                    double _freeGB = freeBytes / 1073741824d;
                    double _usedGB = _totalGB - _freeGB;
                    double _usedPercent = _totalGB > 0d ? _usedGB / _totalGB * 100d : 0d;

                    if (LoadMetric != null)
                    {
                        LoadMetric.Update(_usedPercent);
                    }

                    if (UsedMetric != null)
                    {
                        UsedMetric.Update(_usedGB);
                    }

                    if (FreeMetric != null)
                    {
                        FreeMetric.Update(_freeGB);
                    }
                }
            }

            if (_diskHandle != IntPtr.Zero && (_ioReadMetric != null || _ioWriteMetric != null))
            {
                if (DeviceIoControl(_diskHandle, IOCTL_DISK_PERFORMANCE, IntPtr.Zero, 0u, out DISK_PERFORMANCE perf, DiskPerfSize, out _, IntPtr.Zero))
                {
                    if (_lastIoTimestamp > 0)
                    {
                        double seconds = (nowTicks - _lastIoTimestamp) / (double)Stopwatch.Frequency;
                        if (seconds > 0d)
                        {
                            if (_ioReadMetric != null)
                            {
                                double readBytes = Math.Max(0L, perf.BytesRead - _lastBytesRead);
                                _ioReadMetric.Update(readBytes / seconds);
                            }

                            if (_ioWriteMetric != null)
                            {
                                double writeBytes = Math.Max(0L, perf.BytesWritten - _lastBytesWritten);
                                _ioWriteMetric.Update(writeBytes / seconds);
                            }
                        }
                    }

                    _lastBytesRead = perf.BytesRead;
                    _lastBytesWritten = perf.BytesWritten;
                    _lastIoTimestamp = nowTicks;
                }
            }

            base.Update();
        }

        protected override SparklineHistory CreateSparklineHistory()
        {
            _sparkReadMetric = _ioReadMetric;
            _sparkWriteMetric = _ioWriteMetric;

            if (_sparkReadMetric == null && _sparkWriteMetric == null && Metrics != null)
            {
                for (int i = 0; i < Metrics.Length; i++)
                {
                    iMetric m = Metrics[i];
                    if (m == null) continue;
                    if (m.Key == MetricKey.DriveRead && _sparkReadMetric == null) _sparkReadMetric = m;
                    else if (m.Key == MetricKey.DriveWrite && _sparkWriteMetric == null) _sparkWriteMetric = m;
                }
            }

            if (_sparkReadMetric != null || _sparkWriteMetric != null)
            {
                return new SparklineHistory(
                    isDualSeries: false,
                    isPercentScale: false,
                    labelMode: SparklineLabelMode.ThroughputBytesPerSecK,
                    unitSuffix: " KB/s");
            }

            if (LoadMetric != null)
            {
                return new SparklineHistory(
                    isDualSeries: false,
                    isPercentScale: true,
                    labelMode: SparklineLabelMode.Percent,
                    unitSuffix: "%",
                    alertThreshold: LoadMetric.AlertThreshold);
            }

            return base.CreateSparklineHistory();
        }

        protected override void RecordSparklineSample()
        {
            SparklineHistory history = Sparkline;
            if (history == null)
            {
                return;
            }

            if (_sparkReadMetric != null || _sparkWriteMetric != null)
            {
                double readK = _sparkReadMetric != null ? Math.Max(0d, _sparkReadMetric.nValue) : 0d;
                double writeK = _sparkWriteMetric != null ? Math.Max(0d, _sparkWriteMetric.nValue) : 0d;
                bool isAlert = (_sparkReadMetric != null && _sparkReadMetric.IsAlert) ||
                               (_sparkWriteMetric != null && _sparkWriteMetric.IsAlert);
                double total = readK + writeK;
                history.Push(total, total, isAlert);
                return;
            }

            if (LoadMetric != null)
            {
                double pct = LoadMetric.BarPercent;
                history.Push(pct, pct, LoadMetric.IsAlert);
                return;
            }

            base.RecordSparklineSample();
        }

        private State _status { get; set; }

        public State Status
        {
            get
            {
                return _status;
            }
            private set
            {
                _status = value;

                NotifyPropertyChanged("Status");
            }
        }

        private iMetric _loadMetric { get; set; }

        public iMetric LoadMetric
        {
            get
            {
                return _loadMetric;
            }
            private set
            {
                _loadMetric = value;

                NotifyPropertyChanged("LoadMetric");
            }
        }

        private iMetric _usedMetric { get; set; }

        public iMetric UsedMetric
        {
            get
            {
                return _usedMetric;
            }
            private set
            {
                _usedMetric = value;

                NotifyPropertyChanged("UsedMetric");
            }
        }

        private iMetric _freeMetric { get; set; }

        public iMetric FreeMetric
        {
            get
            {
                return _freeMetric;
            }
            private set
            {
                _freeMetric = value;

                NotifyPropertyChanged("FreeMetric");
            }
        }

        public iMetric[] DriveMetrics
        {
            get
            {
                return _loadEnabled ? Metrics : (_nonLoadMetrics ?? Array.Empty<iMetric>());
            }
        }

        public iMetric[] ModernExtraMetrics
        {
            get
            {
                return _nonLoadMetrics ?? Array.Empty<iMetric>();
            }
        }

        public bool HasModernDriveBar => LoadMetric != null;

        private bool _loadEnabled { get; set; }

        private bool _spaceEnabled { get; set; }

        private readonly string _rootPath;

        private long _lastSpacePollTicks;

        private IntPtr _diskHandle;

        private long _lastBytesRead;

        private long _lastBytesWritten;

        private long _lastIoTimestamp;

        private BaseMetric _ioReadMetric;

        private BaseMetric _ioWriteMetric;

        private iMetric _sparkReadMetric;

        private iMetric _sparkWriteMetric;

        private iMetric[] _nonLoadMetrics;

        private bool _disposed { get; set; } = false;

        public enum State : byte
        {
            NoLoadBar,
            LoadBarInline,
            LoadBarStacked
        }
    }
}
