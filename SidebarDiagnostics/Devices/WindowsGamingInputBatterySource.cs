using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using global::Windows.Devices.Power;
using global::Windows.Gaming.Input;
using global::Windows.System.Power;

namespace SidebarDiagnostics.Devices
{
    public sealed class WindowsGamingInputBatterySource : IDeviceBatterySource
    {
        public string Name => "Windows.Gaming.Input";

        public int Priority => 3;

        public Task<IReadOnlyList<DeviceBatteryReading>> PollAsync(DeviceBatteryPollContext context, CancellationToken cancellationToken)
        {
            var results = new List<DeviceBatteryReading>();
            var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // 1. RawGameController covers Xbox, PlayStation, generic HID controllers, flight sticks, etc.
            IReadOnlyList<RawGameController> rawControllers = RawGameController.RawGameControllers;
            if (rawControllers != null)
            {
                for (int i = 0; i < rawControllers.Count; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    RawGameController controller = rawControllers[i];
                    if (controller == null)
                    {
                        continue;
                    }

                    string rawId = controller.NonRoamableId;
                    string id = DeviceBatteryIdentity.HashGenericId("wgi", !string.IsNullOrWhiteSpace(rawId)
                        ? rawId
                        : string.Format("{0:x4}:{1:x4}:{2}", controller.HardwareVendorId, controller.HardwareProductId, i));

                    if (!seenIds.Add(id))
                    {
                        continue;
                    }

                    BatteryReport report = null;
                    try { report = controller.TryGetBatteryReport(); } catch { }

                    ExtractBattery(report, out int? percent, out bool? isCharging, out CoarseBatteryLevel? coarse);

                    string displayName = DeviceBatteryIdentity.SanitizeDisplayName(controller.DisplayName) ?? "Game Controller";
                    var mergeKeys = new List<string> { id };
                    if (controller.HardwareVendorId != 0 || controller.HardwareProductId != 0)
                    {
                        mergeKeys.Add(string.Format("vidpid_{0:x4}_{1:x4}", controller.HardwareVendorId, controller.HardwareProductId));
                    }

                    results.Add(new DeviceBatteryReading
                    {
                        Id = id,
                        Name = displayName,
                        Kind = DeviceKind.Controller,
                        Connection = controller.IsWireless ? DeviceConnection.WirelessAdapter : DeviceConnection.Usb,
                        Percent = percent,
                        CoarseLevel = coarse,
                        IsCharging = isCharging,
                        SourceName = Name,
                        SourcePriority = Priority,
                        IsConnected = true,
                        MergeKeys = mergeKeys
                    });
                }
            }

            // 2. Gamepad collection as backup in case a gamepad is exposed there without a RawGameController entry.
            IReadOnlyList<Gamepad> gamepads = Gamepad.Gamepads;
            if (gamepads != null)
            {
                for (int i = 0; i < gamepads.Count; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    Gamepad gp = gamepads[i];
                    if (gp == null)
                    {
                        continue;
                    }

                    RawGameController matchingRaw = null;
                    try { matchingRaw = RawGameController.FromGameController(gp); } catch { }

                    string rawId = matchingRaw?.NonRoamableId;
                    string id = DeviceBatteryIdentity.HashGenericId("wgi", !string.IsNullOrWhiteSpace(rawId)
                        ? rawId
                        : "gamepad_" + i);

                    if (!seenIds.Add(id))
                    {
                        continue;
                    }

                    BatteryReport report = null;
                    try { report = gp.TryGetBatteryReport(); } catch { }

                    ExtractBattery(report, out int? percent, out bool? isCharging, out CoarseBatteryLevel? coarse);

                    string displayName = DeviceBatteryIdentity.SanitizeDisplayName(matchingRaw?.DisplayName) ?? "Game Controller";
                    var mergeKeys = new List<string> { id };
                    if (matchingRaw != null && (matchingRaw.HardwareVendorId != 0 || matchingRaw.HardwareProductId != 0))
                    {
                        mergeKeys.Add(string.Format("vidpid_{0:x4}_{1:x4}", matchingRaw.HardwareVendorId, matchingRaw.HardwareProductId));
                    }

                    results.Add(new DeviceBatteryReading
                    {
                        Id = id,
                        Name = displayName,
                        Kind = DeviceKind.Controller,
                        Connection = gp.IsWireless ? DeviceConnection.WirelessAdapter : DeviceConnection.Usb,
                        Percent = percent,
                        CoarseLevel = coarse,
                        IsCharging = isCharging,
                        SourceName = Name,
                        SourcePriority = Priority,
                        IsConnected = true,
                        MergeKeys = mergeKeys
                    });
                }
            }

            return Task.FromResult<IReadOnlyList<DeviceBatteryReading>>(results);
        }

        // Most controllers (every Xbox controller) only have a low-cost gauge: Windows then reports
        // exactly 100/70/40/10 % for Full/Medium/Low/Critical with no charge rate or design capacity
        // (Microsoft "Input practices for games"). Those are levels, not percentages.
        private static void ExtractBattery(BatteryReport report, out int? percent, out bool? isCharging, out CoarseBatteryLevel? coarse)
        {
            ExtractBattery(report, out percent, out isCharging);
            coarse = null;
            if (percent.HasValue && report != null && report.ChargeRateInMilliwatts == null && report.DesignCapacityInMilliwattHours == null)
            {
                switch (percent.Value)
                {
                    case 100: coarse = CoarseBatteryLevel.Full; break;
                    case 70: coarse = CoarseBatteryLevel.Medium; break;
                    case 40: coarse = CoarseBatteryLevel.Low; break;
                    case 10: coarse = CoarseBatteryLevel.Empty; break;
                }
                if (coarse.HasValue) percent = null;
            }
        }

        private static void ExtractBattery(BatteryReport report, out int? percent, out bool? isCharging)
        {
            percent = null;
            isCharging = null;

            if (report == null)
            {
                return;
            }

            if (report.Status == BatteryStatus.NotPresent)
            {
                return;
            }

            if (report.Status == BatteryStatus.Charging)
            {
                isCharging = true;
            }
            else if (report.Status == BatteryStatus.Discharging || report.Status == BatteryStatus.Idle)
            {
                isCharging = false;
            }

            int? remaining = report.RemainingCapacityInMilliwattHours;
            int? full = report.FullChargeCapacityInMilliwattHours;

            if (remaining.HasValue && full.HasValue && full.Value > 0)
            {
                double pct = (remaining.Value * 100.0) / full.Value;
                percent = Math.Clamp((int)Math.Round(pct), 0, 100);
            }
        }
    }
}
