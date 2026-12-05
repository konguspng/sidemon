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
    // Network throughput is measured from iphlpapi GetIfEntry2 (zero-allocation, no managed
    // IPInterfaceStatistics wrapper per tick) with automatic fallback to NetworkInterface.GetIPStatistics.
    public class NetworkMonitor : BaseMonitor
    {
        // Blittable projection of Windows MIB_IF_ROW2 (netioapi.h, x64/x86 layout: 1352 bytes).
        [StructLayout(LayoutKind.Explicit, Size = 1352)]
        private struct MIB_IF_ROW2
        {
            [FieldOffset(0)]
            public ulong InterfaceLuid;

            [FieldOffset(8)]
            public uint InterfaceIndex;

            [FieldOffset(1208)]
            public ulong InOctets;

            [FieldOffset(1280)]
            public ulong OutOctets;
        }

        [DllImport("iphlpapi.dll", ExactSpelling = true)]
        private static extern uint GetIfEntry2(ref MIB_IF_ROW2 row);

        public NetworkMonitor(NetworkInterface nic, string name, string extIP, MetricConfig[] metrics, bool showName = true, bool roundAll = false, bool useBytes = false, double bandwidthInAlert = 0, double bandwidthOutAlert = 0) : base(nic.Id, name, showName)
        {
            _nic = nic;
            _useBytes = useBytes;
            _interfaceIndex = ResolveInterfaceIndex(nic);
            LinkSpeedText = FormatLinkSpeed(nic);

            iConverter _converter;

            if (useBytes)
            {
                _converter = BytesPerSecondConverter.Instance;
            }
            else
            {
                _converter = BitsPerSecondConverter.Instance;
            }

            List<iMetric> _metrics = new List<iMetric>();

            if (metrics.IsEnabled(MetricKey.NetworkIP))
            {
                string _ipAddress = GetAdapterIPAddress(nic);

                if (!string.IsNullOrEmpty(_ipAddress))
                {
                    _metrics.Add(new IPMetric(_ipAddress, MetricKey.NetworkIP, DataType.IP));
                }
            }

            if (metrics.IsEnabled(MetricKey.NetworkExtIP) && !string.IsNullOrEmpty(extIP))
            {
                _metrics.Add(new IPMetric(extIP, MetricKey.NetworkExtIP, DataType.IP));
            }

            if (metrics.IsEnabled(MetricKey.NetworkIn))
            {
                InMetric = new BaseMetric(MetricKey.NetworkIn, DataType.kbps, null, roundAll, bandwidthInAlert, _converter);
                _metrics.Add(InMetric);
            }

            if (metrics.IsEnabled(MetricKey.NetworkOut))
            {
                OutMetric = new BaseMetric(MetricKey.NetworkOut, DataType.kbps, null, roundAll, bandwidthOutAlert, _converter);
                _metrics.Add(OutMetric);
            }

            Metrics = _metrics.ToArray();
            _nonThroughputMetrics = BuildNonThroughputMetrics();
        }

        public NetworkMonitor(string id, string name, string linkSpeedText, iMetric inMetric, iMetric outMetric, iMetric[] extraMetrics = null, bool showName = false)
            : base(id, name, showName)
        {
            LinkSpeedText = linkSpeedText;
            InMetric = inMetric;
            OutMetric = outMetric;
            string sampleAppend = inMetric?.nAppend ?? outMetric?.nAppend ?? inMetric?.Append ?? outMetric?.Append;
            _useBytes = !string.IsNullOrEmpty(sampleAppend) && sampleAppend.IndexOf("B/s", StringComparison.Ordinal) >= 0;

            var list = new List<iMetric>();
            if (extraMetrics != null) list.AddRange(extraMetrics);
            if (inMetric != null) list.Add(inMetric);
            if (outMetric != null) list.Add(outMetric);
            Metrics = list.ToArray();
            _nonThroughputMetrics = BuildNonThroughputMetrics();
        }

        private iMetric[] BuildNonThroughputMetrics()
        {
            iMetric[] metrics = Metrics;
            if (metrics == null || metrics.Length == 0)
            {
                return Array.Empty<iMetric>();
            }

            List<iMetric> extras = null;
            for (int i = 0; i < metrics.Length; i++)
            {
                iMetric m = metrics[i];
                if (m != null && !ReferenceEquals(m, InMetric) && !ReferenceEquals(m, OutMetric))
                {
                    if (extras == null) extras = new List<iMetric>();
                    extras.Add(m);
                }
            }

            return extras != null ? extras.ToArray() : Array.Empty<iMetric>();
        }

        private static string FormatLinkSpeed(NetworkInterface nic)
        {
            if (nic == null)
            {
                return null;
            }

            long bps;
            try
            {
                bps = nic.Speed;
            }
            catch
            {
                return null;
            }

            if (bps <= 0 || bps >= 1_000_000_000_000L)
            {
                return null;
            }

            bool isEth = nic.NetworkInterfaceType == NetworkInterfaceType.Ethernet ||
                         nic.NetworkInterfaceType == NetworkInterfaceType.GigabitEthernet ||
                         nic.NetworkInterfaceType == NetworkInterfaceType.FastEthernetT ||
                         nic.NetworkInterfaceType == NetworkInterfaceType.FastEthernetFx;

            if (bps >= 1_000_000_000L)
            {
                double gbps = bps / 1_000_000_000d;
                return isEth
                    ? string.Format("{0:0.#} GbE", gbps)
                    : string.Format("{0:0.#} Gbps", gbps);
            }

            if (bps >= 1_000_000L)
            {
                double mbps = bps / 1_000_000d;
                return string.Format("{0:0} Mb/s", mbps);
            }

            return null;
        }

        ~NetworkMonitor()
        {
            Dispose(false);
        }

        public static IEnumerable<HardwareConfig> GetHardware()
        {
            return GetAdapters()
                .OrderBy(n => n.Name)
                .Select(n => new HardwareConfig() { ID = n.Id, Name = n.Name, ActualName = n.Name, Enabled = false });
        }

        private static IEnumerable<NetworkInterface> GetAdapters()
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .Where(n =>
                    n.NetworkInterfaceType != NetworkInterfaceType.Loopback &&
                    n.NetworkInterfaceType != NetworkInterfaceType.Tunnel &&
                    n.OperationalStatus == OperationalStatus.Up);
        }

        public static NetworkMonitor CreateFromConfig(
            string id,
            string name,
            string linkSpeedText,
            string localIP,
            string extIP,
            HardwareConfig hardwareConfig,
            MetricConfig[] globalMetrics,
            iMetric inMetric = null,
            iMetric outMetric = null,
            bool showName = true)
        {
            MetricConfig[] effective = hardwareConfig != null
                ? hardwareConfig.ResolveMetrics(globalMetrics)
                : (globalMetrics ?? Array.Empty<MetricConfig>());

            List<iMetric> extras = new List<iMetric>();

            if (effective.IsEnabled(MetricKey.NetworkIP) && !string.IsNullOrEmpty(localIP))
            {
                extras.Add(new IPMetric(localIP, MetricKey.NetworkIP, DataType.IP));
            }

            if (effective.IsEnabled(MetricKey.NetworkExtIP) && !string.IsNullOrEmpty(extIP))
            {
                extras.Add(new IPMetric(extIP, MetricKey.NetworkExtIP, DataType.IP));
            }

            iMetric resolvedIn = effective.IsEnabled(MetricKey.NetworkIn) ? inMetric : null;
            iMetric resolvedOut = effective.IsEnabled(MetricKey.NetworkOut) ? outMetric : null;

            return new NetworkMonitor(id, name, linkSpeedText, resolvedIn, resolvedOut, extras.ToArray(), showName);
        }

        public static iMonitor[] GetInstances(HardwareConfig[] hardwareConfig, MetricConfig[] metrics, ConfigParam[] parameters)
        {
            bool _showName = parameters.GetValue<bool>(ParamKey.HardwareNames);
            bool _roundAll = parameters.GetValue<bool>(ParamKey.RoundAll);
            bool _useBytes = parameters.GetValue<bool>(ParamKey.UseBytes);
            int _bandwidthInAlert = parameters.GetValue<int>(ParamKey.BandwidthInAlert);
            int _bandwidthOutAlert = parameters.GetValue<int>(ParamKey.BandwidthOutAlert);

            HardwareConfig[] _saved = hardwareConfig ?? Array.Empty<HardwareConfig>();

            var _selected = (
                from nic in GetAdapters()
                join c in _saved on nic.Id equals c.ID into merged
                from n in merged.DefaultIfEmpty(new HardwareConfig() { ID = nic.Id, Name = nic.Name, ActualName = nic.Name, Enabled = false }).Select(n => { n.ActualName = nic.Name; return n; })
                where n.Enabled && n.HasAnyEffectiveMetric(metrics)
                orderby n.Order descending, n.Name ascending
                select (nic, config: n, effectiveMetrics: n.ResolveMetrics(metrics))
                ).ToList();

            string _extIP = null;

            if (_selected.Any(x => x.effectiveMetrics.IsEnabled(MetricKey.NetworkExtIP)))
            {
                _extIP = GetExternalIPAddress();
            }

            iMonitor[] _result = new iMonitor[_selected.Count];
            for (int i = 0; i < _selected.Count; i++)
            {
                var item = _selected[i];
                _result[i] = new NetworkMonitor(
                    item.nic,
                    item.config.Name ?? item.config.ActualName,
                    _extIP,
                    item.effectiveMetrics,
                    _showName,
                    _roundAll,
                    _useBytes,
                    _bandwidthInAlert,
                    _bandwidthOutAlert);
            }

            return _result;
        }

        private static uint ResolveInterfaceIndex(NetworkInterface nic)
        {
            if (nic == null)
            {
                return 0u;
            }

            try
            {
                IPInterfaceProperties props = nic.GetIPProperties();
                int idx = 0;
                try
                {
                    IPv4InterfaceProperties v4 = props.GetIPv4Properties();
                    if (v4 != null && v4.Index > 0)
                    {
                        idx = v4.Index;
                    }
                }
                catch { }

                if (idx <= 0)
                {
                    try
                    {
                        IPv6InterfaceProperties v6 = props.GetIPv6Properties();
                        if (v6 != null && v6.Index > 0)
                        {
                            idx = v6.Index;
                        }
                    }
                    catch { }
                }

                if (idx > 0)
                {
                    MIB_IF_ROW2 testRow = default;
                    testRow.InterfaceIndex = (uint)idx;
                    if (GetIfEntry2(ref testRow) == 0u)
                    {
                        return (uint)idx;
                    }
                }
            }
            catch { }

            return 0u;
        }

        public override void Update()
        {
            if (_nic == null || (InMetric == null && OutMetric == null))
            {
                base.Update();
                return;
            }

            try
            {
                long bytesReceived;
                long bytesSent;

                if (_interfaceIndex != 0u)
                {
                    _ifRow = default;
                    _ifRow.InterfaceIndex = _interfaceIndex;
                    if (GetIfEntry2(ref _ifRow) == 0u)
                    {
                        bytesReceived = unchecked((long)_ifRow.InOctets);
                        bytesSent = unchecked((long)_ifRow.OutOctets);
                    }
                    else
                    {
                        IPInterfaceStatistics _stats = _nic.GetIPStatistics();
                        bytesReceived = _stats.BytesReceived;
                        bytesSent = _stats.BytesSent;
                    }
                }
                else
                {
                    IPInterfaceStatistics _stats = _nic.GetIPStatistics();
                    bytesReceived = _stats.BytesReceived;
                    bytesSent = _stats.BytesSent;
                }

                long _now = Stopwatch.GetTimestamp();

                if (_lastTimestamp > 0)
                {
                    double _seconds = (_now - _lastTimestamp) / (double)Stopwatch.Frequency;

                    if (_seconds > 0d)
                    {
                        if (InMetric != null)
                        {
                            double _bytesIn = Math.Max(0L, bytesReceived - _lastBytesReceived);
                            InMetric.Update(_bytesIn / _seconds);
                        }

                        if (OutMetric != null)
                        {
                            double _bytesOut = Math.Max(0L, bytesSent - _lastBytesSent);
                            OutMetric.Update(_bytesOut / _seconds);
                        }
                    }
                }

                _lastBytesReceived = bytesReceived;
                _lastBytesSent = bytesSent;
                _lastTimestamp = _now;
            }
            catch (NetworkInformationException)
            {
                return;
            }

            base.Update();
        }

        protected override SparklineHistory CreateSparklineHistory()
        {
            if (InMetric == null && OutMetric == null)
            {
                return base.CreateSparklineHistory();
            }

            return new SparklineHistory(
                isDualSeries: true,
                isPercentScale: false,
                labelMode: _useBytes ? SparklineLabelMode.ThroughputBytesPerSecK : SparklineLabelMode.ThroughputBitsPerSecK,
                unitSuffix: _useBytes ? " KB/s" : " kbps");
        }

        protected override void RecordSparklineSample()
        {
            SparklineHistory history = Sparkline;
            if (history == null)
            {
                return;
            }

            if (history.IsDualSeries)
            {
                double down = InMetric != null ? Math.Max(0d, InMetric.nValue) : 0d;
                double up = OutMetric != null ? Math.Max(0d, OutMetric.nValue) : 0d;
                bool isAlert = (InMetric != null && InMetric.IsAlert) || (OutMetric != null && OutMetric.IsAlert);
                history.PushDual(down, up, isAlert);
                return;
            }

            base.RecordSparklineSample();
        }

        private static string GetAdapterIPAddress(NetworkInterface nic)
        {
            foreach (IPAddressInformation unicast in nic.GetIPProperties().UnicastAddresses)
            {
                if (unicast.Address.AddressFamily == AddressFamily.InterNetwork)
                {
                    return unicast.Address.ToString();
                }
            }

            return null;
        }

        private static string GetExternalIPAddress()
        {
            try
            {
                using (HttpClient _client = new HttpClient() { Timeout = TimeSpan.FromSeconds(5) })
                {
                    return _client.GetStringAsync(Constants.URLs.IPIFY).GetAwaiter().GetResult();
                }
            }
            catch (Exception)
            {
                return "";
            }
        }

        public string LinkSpeedText { get; private set; }

        public bool HasLinkSpeed => !string.IsNullOrEmpty(LinkSpeedText);

        public bool HasThroughputRow => InMetric != null || OutMetric != null;

        public bool HasInMetric => InMetric != null;

        public bool HasOutMetric => OutMetric != null;

        private readonly iMetric[] _nonThroughputMetrics;

        public iMetric[] NonThroughputMetrics => _nonThroughputMetrics ?? Array.Empty<iMetric>();

        public iMetric InMetric { get; private set; }

        public iMetric OutMetric { get; private set; }

        private NetworkInterface _nic { get; set; }

        private readonly bool _useBytes;

        private readonly uint _interfaceIndex;

        private MIB_IF_ROW2 _ifRow;

        private long _lastBytesReceived { get; set; }

        private long _lastBytesSent { get; set; }

        private long _lastTimestamp { get; set; }
    }
}
