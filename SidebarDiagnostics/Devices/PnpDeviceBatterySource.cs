using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using global::Windows.Devices.Enumeration;

namespace SidebarDiagnostics.Devices
{
    public sealed class PnpDeviceBatterySource : IDeviceBatterySource
    {
        private const uint DIGCF_PRESENT = 0x00000002;
        private const uint DIGCF_ALLCLASSES = 0x00000004;

        private const uint DEVPROP_TYPE_BYTE = 0x00000003;
        private const uint DEVPROP_TYPE_UINT32 = 0x00000007;
        private const uint DEVPROP_TYPE_GUID = 0x0000000D;
        private const uint DEVPROP_TYPE_BOOLEAN = 0x00000011;
        private const uint DEVPROP_TYPE_STRING = 0x00000012;
        private const uint DEVPROP_TYPE_STRING_LIST = 0x00002012;

        private static readonly IntPtr InvalidHandleValue = new IntPtr(-1);

        // Local PC base container and ACPI battery class (internal laptop battery is monitored separately).
        private static readonly Guid BaseMachineContainerId = new Guid("00000000-0000-0000-ffff-ffffffffffff");
        private static readonly Guid SystemBatteryClassGuid = new Guid("72631e54-78a4-11d0-bcf7-00aa00b7b32a");

        // Windows PnP device battery percentage property key: {104EA319-6EE2-4701-BD47-8DDBF425BBE5}, 2
        private static readonly DEVPROPKEY DEVPKEY_Device_BatteryLevel = new DEVPROPKEY(new Guid("104EA319-6EE2-4701-BD47-8DDBF425BBE5"), 2);
        private static readonly DEVPROPKEY DEVPKEY_Device_ContainerId = new DEVPROPKEY(new Guid("8C7ED206-3F8A-4827-B3AB-AE9E1FAEFC6C"), 2);
        private static readonly DEVPROPKEY DEVPKEY_NAME = new DEVPROPKEY(new Guid("B725F130-47EF-101A-A5F1-02608C9EEBAC"), 10);
        private static readonly DEVPROPKEY DEVPKEY_Device_DeviceDesc = new DEVPROPKEY(new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), 2);
        private static readonly DEVPROPKEY DEVPKEY_Device_HardwareIds = new DEVPROPKEY(new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), 3);
        private static readonly DEVPROPKEY DEVPKEY_Device_ClassGuid = new DEVPROPKEY(new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), 10);
        private static readonly DEVPROPKEY DEVPKEY_Device_FriendlyName = new DEVPROPKEY(new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), 14);
        private static readonly DEVPROPKEY DEVPKEY_Device_EnumeratorName = new DEVPROPKEY(new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), 24);
        private static readonly DEVPROPKEY DEVPKEY_Bluetooth_DeviceAddress = new DEVPROPKEY(new Guid("2BD67D8B-8BEB-48D5-87E0-6CDA3428040A"), 1);
        // Paired BLE/Bluetooth devnodes remain DIGCF_PRESENT with cached battery % even when powered off;
        // DEVPKEY_Device_IsConnected distinguishes live connected devices from powered-off paired ones.
        private static readonly DEVPROPKEY DEVPKEY_Device_IsConnected = new DEVPROPKEY(new Guid("83DA6326-97A6-4088-9453-A1923F573B29"), 15);

        private const string BatteryPropString = "{104EA319-6EE2-4701-BD47-8DDBF425BBE5} 2";
        // Always include IsPaired:=True so Windows queries paired/connected endpoints from local cache
        // instead of initiating a slow active Bluetooth radio discovery scan.
        private const string AepBluetoothClassicAqs = "System.Devices.Aep.ProtocolId:=\"{e0cbf06c-cd8b-4647-bb8a-263b43f0f974}\" AND System.Devices.Aep.IsPaired:=System.StructuredQueryType.Boolean#True AND System.Devices.Aep.IsConnected:=System.StructuredQueryType.Boolean#True";
        private const string AepBluetoothLeAqs = "System.Devices.Aep.ProtocolId:=\"{bb7bb05e-5972-42b5-94fc-76eaa7084d49}\" AND System.Devices.Aep.IsPaired:=System.StructuredQueryType.Boolean#True AND System.Devices.Aep.IsConnected:=System.StructuredQueryType.Boolean#True";
        private static readonly TimeSpan AepQueryTimeout = TimeSpan.FromSeconds(5);

        private static readonly string[] AepAdditionalProperties = new[]
        {
            "System.Devices.ContainerId",
            "System.Devices.Aep.IsConnected",
            "System.Devices.Aep.DeviceAddress",
            "System.Devices.Aep.Category",
            "System.ItemNameDisplay",
            BatteryPropString
        };

        private static readonly string[] ContainerAdditionalProperties = new[]
        {
            "System.ItemNameDisplay",
            "System.Devices.Category",
            BatteryPropString
        };

        private static readonly Regex VidPidRegex = new Regex(@"VID(?:_|&(?:0[0-2](?=[0-9A-Fa-f]{4}[_&]PID))?)([0-9A-Fa-f]{4})[_&]PID[_&]([0-9A-Fa-f]{4})", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        [StructLayout(LayoutKind.Sequential)]
        private struct DEVPROPKEY
        {
            public Guid fmtid;
            public uint pid;

            public DEVPROPKEY(Guid fmtid, uint pid)
            {
                this.fmtid = fmtid;
                this.pid = pid;
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SP_DEVINFO_DATA
        {
            public uint cbSize;
            public Guid ClassGuid;
            public uint DevInst;
            public IntPtr Reserved;
        }

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr SetupDiGetClassDevsW(
            IntPtr ClassGuid,
            string Enumerator,
            IntPtr hwndParent,
            uint Flags);

        [DllImport("setupapi.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetupDiEnumDeviceInfo(
            IntPtr DeviceInfoSet,
            uint MemberIndex,
            ref SP_DEVINFO_DATA DeviceInfoData);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetupDiGetDevicePropertyW(
            IntPtr DeviceInfoSet,
            ref SP_DEVINFO_DATA DeviceInfoData,
            ref DEVPROPKEY PropertyKey,
            out uint PropertyType,
            byte[] PropertyBuffer,
            uint PropertyBufferSize,
            out uint RequiredSize,
            uint Flags);

        [DllImport("setupapi.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetupDiDestroyDeviceInfoList(IntPtr DeviceInfoSet);

        public string Name => "Windows PnP";

        public int Priority => 1;

        public async Task<IReadOnlyList<DeviceBatteryReading>> PollAsync(DeviceBatteryPollContext context, CancellationToken cancellationToken)
        {
            var containers = new Dictionary<Guid, ContainerGroup>();

            // 1. Query connected Bluetooth Classic & Bluetooth LE Association Endpoints (AEPs).
            //    This discovers connected BT/BLE devices (including those that don't expose battery,
            //    so they can still appear in Settings as "No battery info") and reads AEP battery %.
            await QueryAepDevicesAsync(AepBluetoothClassicAqs, DeviceConnection.Bluetooth, containers, cancellationToken).ConfigureAwait(false);
            await QueryAepDevicesAsync(AepBluetoothLeAqs, DeviceConnection.Bluetooth, containers, cancellationToken).ConfigureAwait(false);

            // 2. Enumerate present PnP devnodes via SetupAPI and read {104EA319-6EE2-4701-BD47-8DDBF425BBE5},2.
            ScanSetupApiDevnodes(containers, cancellationToken);

            // 3. Resolve container friendly names and container-level battery/category properties.
            await EnrichContainerMetadataAsync(containers, cancellationToken).ConfigureAwait(false);

            var results = new List<DeviceBatteryReading>();

            foreach (ContainerGroup group in containers.Values)
            {
                cancellationToken.ThrowIfCancellationRequested();

                // Skip internal laptop/system ACPI batteries or empty noise containers.
                if (group.IsSystemBattery)
                {
                    continue;
                }

                // Emit every device that either has a battery reading OR is a connected BT/BLE device.
                if (!group.BatteryPercent.HasValue && !group.IsBluetoothAepConnected)
                {
                    continue;
                }

                string btKey = group.HashedBtAddress;
                string ctrKey = DeviceBatteryIdentity.HashContainerId(group.ContainerId);
                string stableId = !string.IsNullOrEmpty(btKey) ? btKey : ctrKey;
                if (string.IsNullOrEmpty(stableId))
                {
                    continue;
                }

                var mergeKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { stableId };
                if (!string.IsNullOrEmpty(btKey)) mergeKeys.Add(btKey);
                if (!string.IsNullOrEmpty(ctrKey)) mergeKeys.Add(ctrKey);
                foreach (string extra in group.ExtraMergeKeys)
                {
                    mergeKeys.Add(extra);
                }

                string displayName = DeviceBatteryIdentity.SanitizeDisplayName(group.ContainerName)
                    ?? DeviceBatteryIdentity.SanitizeDisplayName(group.AepName)
                    ?? DeviceBatteryIdentity.SanitizeDisplayName(group.BestDevnodeName)
                    ?? "Bluetooth Device";

                DeviceKind kind = DeviceBatteryIdentity.ClassifyKind(displayName, group.CategoryHint, group.BestClassGuid);

                bool isConnected = group.IsBluetoothAepConnected ||
                                   group.SawConnectedDevnode ||
                                   !group.SawDisconnectedDevnode;

                var reading = new DeviceBatteryReading
                {
                    Id = stableId,
                    Name = displayName,
                    Kind = kind,
                    Connection = group.Connection,
                    Percent = group.BatteryPercent,
                    CoarseLevel = null,
                    IsCharging = null,
                    SourceName = Name,
                    SourcePriority = Priority,
                    IsConnected = isConnected,
                    MergeKeys = mergeKeys.ToArray()
                };

                if (reading.IsConnected && reading.Percent.HasValue)
                {
                    context?.MarkCovered(reading);
                }

                results.Add(reading);
            }

            return results;
        }

        private static async Task QueryAepDevicesAsync(
            string aqs,
            DeviceConnection connection,
            Dictionary<Guid, ContainerGroup> containers,
            CancellationToken cancellationToken)
        {
            DeviceInformationCollection devices;
            using (var queryCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                queryCts.CancelAfter(AepQueryTimeout);
                try
                {
                    devices = await DeviceInformation.FindAllAsync(aqs, AepAdditionalProperties, DeviceInformationKind.AssociationEndpoint)
                        .AsTask(queryCts.Token)
                        .ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch
                {
                    return;
                }
            }

            if (devices == null)
            {
                return;
            }

            foreach (DeviceInformation dev in devices)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (dev == null)
                {
                    continue;
                }

                Guid containerId = TryGetGuidProperty(dev.Properties, "System.Devices.ContainerId");
                if (containerId == Guid.Empty || containerId == BaseMachineContainerId)
                {
                    continue;
                }

                if (!containers.TryGetValue(containerId, out ContainerGroup group))
                {
                    group = new ContainerGroup(containerId);
                    containers[containerId] = group;
                }

                group.IsBluetoothAepConnected = true;
                if (group.Connection == DeviceConnection.Unknown)
                {
                    group.Connection = connection;
                }

                string aepName = TryGetStringProperty(dev.Properties, "System.ItemNameDisplay") ?? dev.Name;
                if (!string.IsNullOrWhiteSpace(aepName) && string.IsNullOrWhiteSpace(group.AepName))
                {
                    group.AepName = aepName.Trim();
                }

                string rawAddr = TryGetStringProperty(dev.Properties, "System.Devices.Aep.DeviceAddress");
                string hashedBt = DeviceBatteryIdentity.HashBluetoothAddress(rawAddr);
                if (!string.IsNullOrEmpty(hashedBt))
                {
                    group.HashedBtAddress ??= hashedBt;
                }

                string category = TryGetCategoryProperty(dev.Properties, "System.Devices.Aep.Category");
                if (!string.IsNullOrWhiteSpace(category))
                {
                    group.AppendCategory(category);
                }

                int? pct = TryGetBatteryPercentProperty(dev.Properties, BatteryPropString);
                if (pct.HasValue)
                {
                    group.BatteryPercent = pct.Value;
                }
            }
        }

        private static void ScanSetupApiDevnodes(Dictionary<Guid, ContainerGroup> containers, CancellationToken cancellationToken)
        {
            IntPtr devInfoSet = SetupDiGetClassDevsW(IntPtr.Zero, null, IntPtr.Zero, DIGCF_PRESENT | DIGCF_ALLCLASSES);
            if (devInfoSet == IntPtr.Zero || devInfoSet == InvalidHandleValue)
            {
                return;
            }

            try
            {
                byte[] buffer = new byte[4096];
                var pendingVidPids = new Dictionary<Guid, HashSet<string>>();
                var devInfoData = new SP_DEVINFO_DATA
                {
                    cbSize = (uint)Marshal.SizeOf<SP_DEVINFO_DATA>()
                };

                for (uint index = 0; SetupDiEnumDeviceInfo(devInfoSet, index, ref devInfoData); index++)
                {
                    if ((index & 31) == 0)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                    }

                    Guid? containerIdOpt = ReadGuidProperty(devInfoSet, ref devInfoData, DEVPKEY_Device_ContainerId, buffer);
                    if (!containerIdOpt.HasValue || containerIdOpt.Value == Guid.Empty || containerIdOpt.Value == BaseMachineContainerId)
                    {
                        continue;
                    }

                    Guid containerId = containerIdOpt.Value;
                    int? batteryPct = ReadBatteryPercentProperty(devInfoSet, ref devInfoData, buffer);

                    bool alreadyTracked = containers.TryGetValue(containerId, out ContainerGroup group);
                    if (!alreadyTracked && !batteryPct.HasValue)
                    {
                        // remember this devnode's VID/PID: its container may only become tracked by a
                        // later devnode (the HID child of a BLE controller enumerates before the battery one)
                        string earlyIds = ReadMultiStringProperty(devInfoSet, ref devInfoData, DEVPKEY_Device_HardwareIds, buffer);
                        Match em = string.IsNullOrEmpty(earlyIds) ? Match.Empty : VidPidRegex.Match(earlyIds);
                        if (em.Success)
                        {
                            if (!pendingVidPids.TryGetValue(containerId, out var pend))
                            {
                                pendingVidPids[containerId] = pend = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                            }
                            pend.Add(string.Format("vidpid_{0}_{1}", em.Groups[1].Value.ToLowerInvariant(), em.Groups[2].Value.ToLowerInvariant()));
                        }
                        continue;
                    }

                    if (!alreadyTracked)
                    {
                        group = new ContainerGroup(containerId);
                        containers[containerId] = group;
                    }

                    if (batteryPct.HasValue)
                    {
                        group.BatteryPercent = batteryPct.Value;
                    }

                    bool? devConnected = ReadBoolProperty(devInfoSet, ref devInfoData, DEVPKEY_Device_IsConnected, buffer);
                    if (devConnected == true)
                    {
                        group.SawConnectedDevnode = true;
                    }
                    else if (devConnected == false)
                    {
                        group.SawDisconnectedDevnode = true;
                    }

                    Guid? classGuid = ReadGuidProperty(devInfoSet, ref devInfoData, DEVPKEY_Device_ClassGuid, buffer);
                    if (classGuid.HasValue)
                    {
                        if (classGuid.Value == SystemBatteryClassGuid)
                        {
                            group.IsSystemBattery = true;
                        }
                        else if (!group.BestClassGuid.HasValue)
                        {
                            group.BestClassGuid = classGuid.Value;
                        }
                    }

                    string enumerator = ReadStringProperty(devInfoSet, ref devInfoData, DEVPKEY_Device_EnumeratorName, buffer);
                    if (!string.IsNullOrEmpty(enumerator))
                    {
                        if (enumerator.StartsWith("BTH", StringComparison.OrdinalIgnoreCase))
                        {
                            group.Connection = DeviceConnection.Bluetooth;
                        }
                        else if (group.Connection == DeviceConnection.Unknown)
                        {
                            if (enumerator.Equals("USB", StringComparison.OrdinalIgnoreCase))
                            {
                                group.Connection = DeviceConnection.Usb;
                            }
                            else if (enumerator.Equals("HID", StringComparison.OrdinalIgnoreCase))
                            {
                                group.Connection = DeviceConnection.WirelessAdapter;
                            }
                        }
                    }

                    if (string.IsNullOrEmpty(group.HashedBtAddress))
                    {
                        string btAddr = ReadStringProperty(devInfoSet, ref devInfoData, DEVPKEY_Bluetooth_DeviceAddress, buffer);
                        string hashedBt = DeviceBatteryIdentity.HashBluetoothAddress(btAddr);
                        if (!string.IsNullOrEmpty(hashedBt))
                        {
                            group.HashedBtAddress = hashedBt;
                        }
                    }

                    string friendly = ReadStringProperty(devInfoSet, ref devInfoData, DEVPKEY_Device_FriendlyName, buffer)
                        ?? ReadStringProperty(devInfoSet, ref devInfoData, DEVPKEY_NAME, buffer)
                        ?? ReadStringProperty(devInfoSet, ref devInfoData, DEVPKEY_Device_DeviceDesc, buffer);

                    if (!string.IsNullOrWhiteSpace(friendly))
                    {
                        group.ConsiderDevnodeName(friendly);
                    }

                    string hwIds = ReadMultiStringProperty(devInfoSet, ref devInfoData, DEVPKEY_Device_HardwareIds, buffer);
                    if (!string.IsNullOrEmpty(hwIds))
                    {
                        Match m = VidPidRegex.Match(hwIds);
                        if (m.Success)
                        {
                            string vidPid = string.Format("vidpid_{0}_{1}", m.Groups[1].Value.ToLowerInvariant(), m.Groups[2].Value.ToLowerInvariant());
                            group.ExtraMergeKeys.Add(vidPid);
                        }
                    }
                }

                foreach (var kv in pendingVidPids)
                {
                    if (containers.TryGetValue(kv.Key, out ContainerGroup tracked))
                    {
                        foreach (string k in kv.Value) tracked.ExtraMergeKeys.Add(k);
                    }
                }
            }
            finally
            {
                SetupDiDestroyDeviceInfoList(devInfoSet);
            }
        }

        private static async Task EnrichContainerMetadataAsync(Dictionary<Guid, ContainerGroup> containers, CancellationToken cancellationToken)
        {
            foreach (ContainerGroup group in containers.Values)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (group.IsSystemBattery)
                {
                    continue;
                }

                try
                {
                    string idString = group.ContainerId.ToString("B");
                    DeviceInformation containerInfo = await DeviceInformation.CreateFromIdAsync(
                        idString,
                        ContainerAdditionalProperties,
                        DeviceInformationKind.DeviceContainer)
                        .AsTask(cancellationToken)
                        .ConfigureAwait(false);

                    if (containerInfo == null)
                    {
                        continue;
                    }

                    string containerName = TryGetStringProperty(containerInfo.Properties, "System.ItemNameDisplay") ?? containerInfo.Name;
                    if (!string.IsNullOrWhiteSpace(containerName))
                    {
                        group.ContainerName = containerName.Trim();
                    }

                    string category = TryGetCategoryProperty(containerInfo.Properties, "System.Devices.Category");
                    if (!string.IsNullOrWhiteSpace(category))
                    {
                        group.AppendCategory(category);
                    }

                    if (!group.BatteryPercent.HasValue)
                    {
                        int? pct = TryGetBatteryPercentProperty(containerInfo.Properties, BatteryPropString);
                        if (pct.HasValue)
                        {
                            group.BatteryPercent = pct.Value;
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch
                {
                    // Container metadata lookup is best-effort.
                }
            }
        }

        private static int? ReadBatteryPercentProperty(IntPtr devInfoSet, ref SP_DEVINFO_DATA devInfoData, byte[] buffer)
        {
            DEVPROPKEY key = DEVPKEY_Device_BatteryLevel;
            if (!SetupDiGetDevicePropertyW(devInfoSet, ref devInfoData, ref key, out uint propType, buffer, (uint)buffer.Length, out uint required, 0))
            {
                return null;
            }

            if (propType == DEVPROP_TYPE_BYTE && required >= 1)
            {
                int val = buffer[0];
                if (val <= 100)
                {
                    return val;
                }
            }
            else if (propType == DEVPROP_TYPE_UINT32 && required >= 4)
            {
                uint val = BitConverter.ToUInt32(buffer, 0);
                if (val <= 100)
                {
                    return (int)val;
                }
            }

            return null;
        }

        private static bool? ReadBoolProperty(IntPtr devInfoSet, ref SP_DEVINFO_DATA devInfoData, DEVPROPKEY key, byte[] buffer)
        {
            if (!SetupDiGetDevicePropertyW(devInfoSet, ref devInfoData, ref key, out uint propType, buffer, (uint)buffer.Length, out uint required, 0))
            {
                return null;
            }

            if ((propType == DEVPROP_TYPE_BOOLEAN || propType == DEVPROP_TYPE_BYTE) && required >= 1)
            {
                return buffer[0] != 0;
            }

            return null;
        }

        private static Guid? ReadGuidProperty(IntPtr devInfoSet, ref SP_DEVINFO_DATA devInfoData, DEVPROPKEY key, byte[] buffer)
        {
            if (!SetupDiGetDevicePropertyW(devInfoSet, ref devInfoData, ref key, out uint propType, buffer, (uint)buffer.Length, out uint required, 0))
            {
                return null;
            }

            if (propType == DEVPROP_TYPE_GUID && required >= 16)
            {
                byte[] guidBytes = new byte[16];
                Buffer.BlockCopy(buffer, 0, guidBytes, 0, 16);
                return new Guid(guidBytes);
            }

            return null;
        }

        private static string ReadStringProperty(IntPtr devInfoSet, ref SP_DEVINFO_DATA devInfoData, DEVPROPKEY key, byte[] buffer)
        {
            if (!SetupDiGetDevicePropertyW(devInfoSet, ref devInfoData, ref key, out uint propType, buffer, (uint)buffer.Length, out uint required, 0))
            {
                return null;
            }

            if (propType != DEVPROP_TYPE_STRING || required < 2)
            {
                return null;
            }

            int byteLen = (int)Math.Min(required, (uint)buffer.Length);
            string text = Encoding.Unicode.GetString(buffer, 0, byteLen).TrimEnd('\0');
            return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        }

        private static string ReadMultiStringProperty(IntPtr devInfoSet, ref SP_DEVINFO_DATA devInfoData, DEVPROPKEY key, byte[] buffer)
        {
            if (!SetupDiGetDevicePropertyW(devInfoSet, ref devInfoData, ref key, out uint propType, buffer, (uint)buffer.Length, out uint required, 0))
            {
                return null;
            }

            if ((propType != DEVPROP_TYPE_STRING_LIST && propType != DEVPROP_TYPE_STRING) || required < 2)
            {
                return null;
            }

            int byteLen = (int)Math.Min(required, (uint)buffer.Length);
            string text = Encoding.Unicode.GetString(buffer, 0, byteLen).Replace('\0', ' ');
            return string.IsNullOrWhiteSpace(text) ? null : text;
        }

        private static Guid TryGetGuidProperty(IReadOnlyDictionary<string, object> props, string key)
        {
            if (props != null && props.TryGetValue(key, out object val))
            {
                if (val is Guid g) return g;
                if (val is string s && Guid.TryParse(s, out Guid parsed)) return parsed;
            }

            return Guid.Empty;
        }

        private static string TryGetStringProperty(IReadOnlyDictionary<string, object> props, string key)
        {
            if (props != null && props.TryGetValue(key, out object val) && val is string s && !string.IsNullOrWhiteSpace(s))
            {
                return s.Trim();
            }

            return null;
        }

        private static string TryGetCategoryProperty(IReadOnlyDictionary<string, object> props, string key)
        {
            if (props == null || !props.TryGetValue(key, out object val) || val == null)
            {
                return null;
            }

            if (val is string s) return s;
            if (val is IEnumerable<string> seq) return string.Join(" ", seq);
            return null;
        }

        private static int? TryGetBatteryPercentProperty(IReadOnlyDictionary<string, object> props, string key)
        {
            if (props == null || !props.TryGetValue(key, out object val) || val == null)
            {
                return null;
            }

            try
            {
                int n = Convert.ToInt32(val);
                if (n >= 0 && n <= 100)
                {
                    return n;
                }
            }
            catch { }

            return null;
        }

        private sealed class ContainerGroup
        {
            public Guid ContainerId { get; }
            public string ContainerName { get; set; }
            public string AepName { get; set; }
            public string BestDevnodeName { get; private set; }
            public string HashedBtAddress { get; set; }
            public int? BatteryPercent { get; set; }
            public bool IsBluetoothAepConnected { get; set; }
            public bool SawConnectedDevnode { get; set; }
            public bool SawDisconnectedDevnode { get; set; }
            public bool IsSystemBattery { get; set; }
            public DeviceConnection Connection { get; set; } = DeviceConnection.Unknown;
            public Guid? BestClassGuid { get; set; }
            public string CategoryHint { get; private set; } = string.Empty;
            public HashSet<string> ExtraMergeKeys { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            public ContainerGroup(Guid containerId)
            {
                ContainerId = containerId;
            }

            public void AppendCategory(string category)
            {
                if (string.IsNullOrWhiteSpace(category)) return;
                CategoryHint = string.IsNullOrEmpty(CategoryHint) ? category : (CategoryHint + " " + category);
            }

            public void ConsiderDevnodeName(string name)
            {
                if (string.IsNullOrWhiteSpace(name)) return;
                string trimmed = name.Trim();

                // Avoid replacing a specific name with generic Windows child devnode names.
                bool isGenericChild =
                    trimmed.StartsWith("HID-", StringComparison.OrdinalIgnoreCase) ||
                    trimmed.StartsWith("USB ", StringComparison.OrdinalIgnoreCase) ||
                    trimmed.StartsWith("Bluetooth ", StringComparison.OrdinalIgnoreCase) ||
                    trimmed.IndexOf("Hands-Free", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    trimmed.IndexOf("Avrcp", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    trimmed.IndexOf("GATT", StringComparison.OrdinalIgnoreCase) >= 0;

                if (string.IsNullOrEmpty(BestDevnodeName) || (!isGenericChild && BestDevnodeName.StartsWith("HID-", StringComparison.OrdinalIgnoreCase)))
                {
                    BestDevnodeName = trimmed;
                }
            }
        }
    }
}
