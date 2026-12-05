using System;
using System.Runtime.InteropServices;

namespace SidebarDiagnostics.Monitoring
{
    // Cheap, cached Win32 hardware summary helpers for Modern section headers and subtitles.
    // Pure kernel32 P/Invoke (no WMI, < 1 ms, never throws).
    public static class ModernSystemInfo
    {
        private static readonly object _lock = new object();
        private static bool _cpuCached;
        private static string _cpuCoreThreadSummary;
        private static bool _ramCached;
        private static string _ramHeadline;
        private static double _totalRamGB;
        private static int _ramSpeedMTs;
        private static int _ramVoltageMv;

        public static string GetCpuCoreThreadSummary()
        {
            lock (_lock)
            {
                if (_cpuCached)
                {
                    return _cpuCoreThreadSummary;
                }

                _cpuCached = true;
                try
                {
                    int threads = Environment.ProcessorCount;
                    int cores = GetPhysicalCoreCount();
                    if (cores > 0 && threads > 0)
                    {
                        _cpuCoreThreadSummary = string.Format("{0}C/{1}T", cores, threads);
                    }
                    else if (threads > 0)
                    {
                        _cpuCoreThreadSummary = string.Format("{0}T", threads);
                    }
                }
                catch
                {
                    _cpuCoreThreadSummary = null;
                }

                return _cpuCoreThreadSummary;
            }
        }

        public static string GetMemoryHeadline()
        {
            EnsureRamInfo();
            return _ramHeadline;
        }

        // SMBIOS configured memory speed (MT/s) and voltage (mV); 0 when unknown.
        public static int GetRamSpeedMTs()
        {
            EnsureRamInfo();
            return _ramSpeedMTs;
        }

        public static int GetRamVoltageMv()
        {
            EnsureRamInfo();
            return _ramVoltageMv;
        }

        public static double GetTotalRamGB()
        {
            EnsureRamInfo();
            return _totalRamGB;
        }

        private static void EnsureRamInfo()
        {
            lock (_lock)
            {
                if (_ramCached)
                {
                    return;
                }

                _ramCached = true;

                double osTotalGB = GetGlobalMemoryGB();
                int smbiosTotalMB = 0;
                string ddrType = null;
                int speedMTs = 0;

                try
                {
                    ReadSmbiosMemory(out smbiosTotalMB, out ddrType, out speedMTs);
                }
                catch { }

                _ramSpeedMTs = speedMTs;

                double displayGB = smbiosTotalMB >= 1024
                    ? Math.Round(smbiosTotalMB / 1024d)
                    : (osTotalGB > 0d ? Math.Round(osTotalGB) : 0d);

                _totalRamGB = displayGB > 0d ? displayGB : osTotalGB;

                if (displayGB > 0d)
                {
                    if (!string.IsNullOrEmpty(ddrType) && speedMTs > 0)
                    {
                        _ramHeadline = string.Format("{0:0} GB {1}-{2}", displayGB, ddrType, speedMTs);
                    }
                    else if (!string.IsNullOrEmpty(ddrType))
                    {
                        _ramHeadline = string.Format("{0:0} GB {1}", displayGB, ddrType);
                    }
                    else
                    {
                        _ramHeadline = string.Format("{0:0} GB", displayGB);
                    }
                }
            }
        }

        private static double GetGlobalMemoryGB()
        {
            try
            {
                var status = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX)) };
                if (GlobalMemoryStatusEx(ref status) && status.ullTotalPhys > 0)
                {
                    return status.ullTotalPhys / 1073741824d;
                }
            }
            catch { }

            return 0d;
        }

        private static int GetPhysicalCoreCount()
        {
            uint len = 0;
            GetLogicalProcessorInformationEx(0 /* RelationProcessorCore */, IntPtr.Zero, ref len);
            if (len == 0)
            {
                return 0;
            }

            IntPtr buf = Marshal.AllocHGlobal((int)len);
            try
            {
                if (!GetLogicalProcessorInformationEx(0, buf, ref len))
                {
                    return 0;
                }

                int count = 0;
                int offset = 0;
                while (offset + 8 <= (int)len)
                {
                    int relationship = Marshal.ReadInt32(buf, offset);
                    int size = Marshal.ReadInt32(buf, offset + 4);
                    if (size <= 0)
                    {
                        break;
                    }

                    if (relationship == 0)
                    {
                        count++;
                    }

                    offset += size;
                }

                return count;
            }
            finally
            {
                Marshal.FreeHGlobal(buf);
            }
        }

        private static void ReadSmbiosMemory(out int totalMB, out string ddrType, out int speedMTs)
        {
            totalMB = 0;
            ddrType = null;
            speedMTs = 0;

            const uint RSMB = 0x52534D42;
            uint size = GetSystemFirmwareTable(RSMB, 0, IntPtr.Zero, 0);
            if (size <= 8 || size > 1024 * 1024)
            {
                return;
            }

            IntPtr ptr = Marshal.AllocHGlobal((int)size);
            try
            {
                if (GetSystemFirmwareTable(RSMB, 0, ptr, size) == 0)
                {
                    return;
                }

                byte[] data = new byte[size];
                Marshal.Copy(ptr, data, 0, (int)size);

                // RawSMBIOSData header is 8 bytes; table bytes follow
                int i = 8;
                while (i + 4 <= data.Length)
                {
                    byte type = data[i];
                    byte length = data[i + 1];
                    if (length < 4 || i + length > data.Length)
                    {
                        break;
                    }

                    if (type == 17 && length >= 0x17) // Type 17: Memory Device
                    {
                        ushort rawSize = BitConverter.ToUInt16(data, i + 0x0C);
                        int stickMB = 0;
                        if (rawSize > 0 && rawSize != 0xFFFF)
                        {
                            if (rawSize == 0x7FFF && length >= 0x20)
                            {
                                uint extSize = BitConverter.ToUInt32(data, i + 0x1C) & 0x7FFFFFFFu;
                                stickMB = (int)Math.Min(int.MaxValue, extSize);
                            }
                            else if ((rawSize & 0x8000) != 0)
                            {
                                stickMB = (rawSize & 0x7FFF) / 1024;
                            }
                            else
                            {
                                stickMB = rawSize;
                            }
                        }

                        if (stickMB > 0)
                        {
                            totalMB += stickMB;

                            if (ddrType == null)
                            {
                                byte memType = data[i + 0x12];
                                ddrType = MapSmbiosMemoryType(memType);
                            }

                            int stickSpeed = 0;
                            if (length >= 0x22)
                            {
                                ushort cfgSpeed = BitConverter.ToUInt16(data, i + 0x20);
                                if (cfgSpeed > 0 && cfgSpeed != 0xFFFF)
                                {
                                    stickSpeed = cfgSpeed;
                                }
                            }
                            if (stickSpeed == 0)
                            {
                                ushort ratedSpeed = BitConverter.ToUInt16(data, i + 0x15);
                                if (ratedSpeed > 0 && ratedSpeed != 0xFFFF)
                                {
                                    stickSpeed = ratedSpeed;
                                }
                            }
                            if (stickSpeed > speedMTs)
                            {
                                speedMTs = stickSpeed;
                            }

                            // SMBIOS 2.8+: configured voltage in millivolts at offset 0x26
                            if (length >= 0x28)
                            {
                                ushort cfgMv = BitConverter.ToUInt16(data, i + 0x26);
                                if (cfgMv >= 500 && cfgMv <= 3000 && cfgMv > _ramVoltageMv)
                                {
                                    _ramVoltageMv = cfgMv;
                                }
                            }
                        }
                    }

                    // Advance past formatted area + double-null string section
                    int next = i + length;
                    while (next + 1 < data.Length && !(data[next] == 0 && data[next + 1] == 0))
                    {
                        next++;
                    }
                    i = next + 2;
                    if (type == 127)
                    {
                        break;
                    }
                }
            }
            finally
            {
                Marshal.FreeHGlobal(ptr);
            }
        }

        private static string MapSmbiosMemoryType(byte code)
        {
            switch (code)
            {
                case 0x13: return "DDR2";
                case 0x18: return "DDR3";
                case 0x1A: return "DDR4";
                case 0x1B: return "LPDDR";
                case 0x1C: return "LPDDR2";
                case 0x1D: return "LPDDR3";
                case 0x1E: return "LPDDR4";
                case 0x22: return "DDR5";
                case 0x23: return "LPDDR5";
                default: return null;
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MEMORYSTATUSEX
        {
            public uint dwLength;
            public uint dwMemoryLoad;
            public ulong ullTotalPhys;
            public ulong ullAvailPhys;
            public ulong ullTotalPageFile;
            public ulong ullAvailPageFile;
            public ulong ullTotalVirtual;
            public ulong ullAvailVirtual;
            public ulong ullAvailExtendedVirtual;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetLogicalProcessorInformationEx(int relationshipType, IntPtr buffer, ref uint returnedLength);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint GetSystemFirmwareTable(uint firmwareTableProviderSignature, uint firmwareTableID, IntPtr pFirmwareTableBuffer, uint bufferSize);
    }
}
