using System;
using System.Globalization;

namespace SidebarDiagnostics.Monitoring
{
    // Fixed-size ring buffer of doubles allocated once when enabled and freed when turned off.
    // Push, GetAt, GetLatest, and GetMax perform zero heap allocations.
    public sealed class SparklineRingBuffer
    {
        public const int DefaultCapacity = 60;

        private readonly int _capacity;
        private double[] _samples;
        private int _head;
        private int _count;

        public SparklineRingBuffer(int capacity = DefaultCapacity)
        {
            if (capacity <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(capacity));
            }

            _capacity = capacity;
            _samples = new double[capacity];
        }

        public int Capacity => _capacity;

        public int Count => _count;

        public bool IsAllocated => _samples != null;

        public void Push(double value)
        {
            if (double.IsNaN(value) || double.IsInfinity(value))
            {
                value = 0d;
            }

            double[] samples = _samples;
            if (samples == null)
            {
                samples = new double[_capacity];
                _samples = samples;
            }

            samples[_head] = value;
            _head++;
            if (_head >= _capacity)
            {
                _head = 0;
            }

            if (_count < _capacity)
            {
                _count++;
            }
        }

        public double GetAt(int chronologicalIndex)
        {
            double[] samples = _samples;
            if (samples == null || (uint)chronologicalIndex >= (uint)_count)
            {
                return 0d;
            }

            int idx = _count < _capacity
                ? chronologicalIndex
                : (_head + chronologicalIndex) % _capacity;
            return samples[idx];
        }

        public double GetLatest()
        {
            return _count > 0 ? GetAt(_count - 1) : 0d;
        }

        public double GetMax()
        {
            double[] samples = _samples;
            int count = _count;
            if (samples == null || count <= 0)
            {
                return 0d;
            }

            double max = samples[0];
            int limit = count < _capacity ? count : _capacity;
            for (int i = 1; i < limit; i++)
            {
                double v = samples[i];
                if (v > max)
                {
                    max = v;
                }
            }

            return max;
        }

        public int CopyChronologicalTo(double[] destination)
        {
            double[] samples = _samples;
            int count = _count;
            if (samples == null || count <= 0 || destination == null)
            {
                return 0;
            }

            int toCopy = count <= destination.Length ? count : destination.Length;
            int startOffset = count - toCopy;

            if (count < _capacity)
            {
                Array.Copy(samples, startOffset, destination, 0, toCopy);
                return toCopy;
            }

            int firstIdx = (_head + startOffset) % _capacity;
            int firstChunk = _capacity - firstIdx;
            if (firstChunk >= toCopy)
            {
                Array.Copy(samples, firstIdx, destination, 0, toCopy);
            }
            else
            {
                Array.Copy(samples, firstIdx, destination, 0, firstChunk);
                Array.Copy(samples, 0, destination, firstChunk, toCopy - firstChunk);
            }

            return toCopy;
        }

        public void Free()
        {
            _samples = null;
            _head = 0;
            _count = 0;
        }
    }

    public enum SparklineLabelMode : byte
    {
        Percent,
        UnitSuffix,
        ThroughputBitsPerSecK,
        ThroughputBytesPerSecK
    }

    // Holds 1 or 2 fixed-size ring buffers for a single monitor/hardware item.
    // Only instantiated when MonitorConfig.ShowGraph is true; freed via Free() when disabled.
    public sealed class SparklineHistory
    {
        private readonly object _sync = new object();
        private readonly Action _cachedNotifyAction;
        private readonly SparklineLabelMode _labelMode;
        private SparklineRingBuffer _primary;
        private SparklineRingBuffer _secondary;

        private double _currentValue;
        private bool _currentIsAlert;
        private double _alertThreshold;
        private double _peakValue;
        private string _maxLabel = string.Empty;
        private int _sampleVersion;

        // Cached formatting state so steady-state ticks allocate zero strings
        private bool _hasFormattedMax;
        private long _lastFormattedKey;
        private string _lastUnitSuffix;

        public SparklineHistory(
            bool isDualSeries = false,
            bool isPercentScale = true,
            SparklineLabelMode labelMode = SparklineLabelMode.Percent,
            string unitSuffix = "%",
            double alertThreshold = 0d,
            int capacity = SparklineRingBuffer.DefaultCapacity)
        {
            IsDualSeries = isDualSeries;
            IsPercentScale = isPercentScale;
            _labelMode = labelMode;
            _lastUnitSuffix = unitSuffix ?? string.Empty;
            _alertThreshold = alertThreshold;

            _primary = new SparklineRingBuffer(capacity);
            if (isDualSeries)
            {
                _secondary = new SparklineRingBuffer(capacity);
            }

            _cachedNotifyAction = RaiseUpdatedOnUiThread;
        }

        public event Action Updated;

        public int Capacity => _primary?.Capacity ?? SparklineRingBuffer.DefaultCapacity;

        public bool IsDualSeries { get; }

        public bool IsPercentScale { get; }

        public bool IsAllocated => _primary != null && _primary.IsAllocated;

        public SparklineRingBuffer Primary => _primary;

        public SparklineRingBuffer Secondary => _secondary;

        public double AlertThreshold
        {
            get { lock (_sync) { return _alertThreshold; } }
            set { lock (_sync) { _alertThreshold = value; } }
        }

        public double CurrentValue
        {
            get { lock (_sync) { return _currentValue; } }
        }

        public bool CurrentIsAlert
        {
            get { lock (_sync) { return _currentIsAlert; } }
        }

        public string MaxLabel
        {
            get { lock (_sync) { return _maxLabel; } }
        }

        public int SampleVersion
        {
            get { lock (_sync) { return _sampleVersion; } }
        }

        public void Push(double value, double thresholdValue, bool isAlert, string unitSuffix = null)
        {
            bool shouldNotify;

            lock (_sync)
            {
                if (_primary == null)
                {
                    return;
                }

                double clean = double.IsNaN(value) || double.IsInfinity(value) ? 0d : value;
                if (clean < 0d) clean = 0d;

                _primary.Push(clean);
                _currentValue = double.IsNaN(thresholdValue) || double.IsInfinity(thresholdValue) ? 0d : thresholdValue;
                _currentIsAlert = isAlert;

                double peak = _primary.GetMax();
                _peakValue = peak;
                UpdateMaxLabelLocked(peak, unitSuffix ?? _lastUnitSuffix);
                _sampleVersion++;
                shouldNotify = Updated != null && Sparkline.RenderingEnabled;
            }

            if (shouldNotify)
            {
                UiNotify.Post(this, "Sparkline", _cachedNotifyAction);
            }
        }

        public void PushDual(double primaryValue, double secondaryValue, bool isAlert)
        {
            bool shouldNotify;

            lock (_sync)
            {
                if (_primary == null || _secondary == null)
                {
                    return;
                }

                double p = double.IsNaN(primaryValue) || double.IsInfinity(primaryValue) || primaryValue < 0d ? 0d : primaryValue;
                double s = double.IsNaN(secondaryValue) || double.IsInfinity(secondaryValue) || secondaryValue < 0d ? 0d : secondaryValue;

                _primary.Push(p);
                _secondary.Push(s);
                _currentValue = p;
                _currentIsAlert = isAlert;

                double peak = Math.Max(_primary.GetMax(), _secondary.GetMax());
                _peakValue = peak;
                UpdateMaxLabelLocked(peak, _lastUnitSuffix);
                _sampleVersion++;
                shouldNotify = Updated != null && Sparkline.RenderingEnabled;
            }

            if (shouldNotify)
            {
                UiNotify.Post(this, "Sparkline", _cachedNotifyAction);
            }
        }

        public void CopySnapshot(
            double[] primaryDest,
            double[] secondaryDest,
            out int count,
            out int capacity,
            out double peakValue,
            out double currentValue,
            out double alertThreshold,
            out bool currentIsAlert,
            out string maxLabel,
            out int version)
        {
            lock (_sync)
            {
                if (_primary == null || !_primary.IsAllocated)
                {
                    count = 0;
                    capacity = SparklineRingBuffer.DefaultCapacity;
                    peakValue = 0d;
                    currentValue = 0d;
                    alertThreshold = _alertThreshold;
                    currentIsAlert = false;
                    maxLabel = string.Empty;
                    version = _sampleVersion;
                    return;
                }

                capacity = _primary.Capacity;
                count = _primary.CopyChronologicalTo(primaryDest);
                if (IsDualSeries && _secondary != null && secondaryDest != null)
                {
                    _secondary.CopyChronologicalTo(secondaryDest);
                }

                peakValue = _peakValue;
                currentValue = _currentValue;
                alertThreshold = _alertThreshold;
                currentIsAlert = _currentIsAlert;
                maxLabel = _maxLabel ?? string.Empty;
                version = _sampleVersion;
            }
        }

        public void Free()
        {
            lock (_sync)
            {
                _primary?.Free();
                _secondary?.Free();
                _primary = null;
                _secondary = null;
                _maxLabel = string.Empty;
                _hasFormattedMax = false;
                _peakValue = 0d;
                _currentValue = 0d;
                _currentIsAlert = false;
                Updated = null;
            }
        }

        private void UpdateMaxLabelLocked(double peak, string unitSuffix)
        {
            switch (_labelMode)
            {
                case SparklineLabelMode.Percent:
                {
                    long rounded = (long)Math.Round(peak);
                    if (_hasFormattedMax && _lastFormattedKey == rounded)
                    {
                        return;
                    }

                    _hasFormattedMax = true;
                    _lastFormattedKey = rounded;
                    _maxLabel = string.Concat("max ", rounded.ToString(CultureInfo.InvariantCulture), "%");
                    return;
                }

                case SparklineLabelMode.ThroughputBitsPerSecK:
                case SparklineLabelMode.ThroughputBytesPerSecK:
                {
                    bool useBytes = _labelMode == SparklineLabelMode.ThroughputBytesPerSecK;
                    double display;
                    int tier;
                    string unit;
                    if (peak < 1024d)
                    {
                        display = peak;
                        tier = 0;
                        unit = useBytes ? " KB/s" : " kbps";
                    }
                    else if (peak < 1048576d)
                    {
                        display = peak / 1024d;
                        tier = 1;
                        unit = useBytes ? " MB/s" : " Mbps";
                    }
                    else
                    {
                        display = peak / 1048576d;
                        tier = 2;
                        unit = useBytes ? " GB/s" : " Gbps";
                    }

                    long tenths = (long)Math.Round(display * 10d);
                    long key = (tenths << 2) | (long)tier;
                    if (_hasFormattedMax && _lastFormattedKey == key)
                    {
                        return;
                    }

                    _hasFormattedMax = true;
                    _lastFormattedKey = key;
                    string num = display >= 100d
                        ? Math.Round(display).ToString(CultureInfo.InvariantCulture)
                        : (tenths / 10d).ToString("0.#", CultureInfo.InvariantCulture);
                    _maxLabel = string.Concat("max ", num, unit);
                    return;
                }

                default:
                {
                    string suffix = unitSuffix ?? string.Empty;
                    if (suffix.Length > 1 && suffix[0] == ' ' && (suffix[1] == '\u00B0' || suffix[1] == '%'))
                    {
                        suffix = suffix.Substring(1);
                    }
                    long rounded = (long)Math.Round(peak);
                    if (_hasFormattedMax && _lastFormattedKey == rounded && string.Equals(_lastUnitSuffix, suffix, StringComparison.Ordinal))
                    {
                        return;
                    }

                    _hasFormattedMax = true;
                    _lastFormattedKey = rounded;
                    _lastUnitSuffix = suffix;
                    _maxLabel = string.Concat("max ", rounded.ToString(CultureInfo.InvariantCulture), suffix);
                    return;
                }
            }
        }

        private void RaiseUpdatedOnUiThread()
        {
            Updated?.Invoke();
        }
    }
}
