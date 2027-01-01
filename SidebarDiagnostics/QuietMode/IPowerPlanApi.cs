using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

namespace SidebarDiagnostics.QuietMode
{
    public static class PowerPlanGuids
    {
        public static readonly Guid BalancedScheme = new Guid("381b4222-f694-41f0-9685-ff5bb260df2e");
        public static readonly Guid ProcessorSettingsSubgroup = new Guid("54533251-82be-4824-96c1-47b60b740d00");
        public static readonly Guid ProcThrottleMax = new Guid("bc5038f7-23e0-4960-96da-33abaf5935ec");
        public static readonly Guid PerfBoostMode = new Guid("be337238-0d82-4146-a960-4f3749d470c7");
    }

    public interface IPowerPlanApi
    {
        Guid GetActiveScheme();
        string GetFriendlyName(Guid schemeGuid);
        IReadOnlyList<Guid> EnumerateSchemes();
        bool SchemeExists(Guid schemeGuid);
        Guid DuplicateScheme(Guid sourceSchemeGuid);
        void WriteFriendlyName(Guid schemeGuid, string friendlyName);
        void WriteAcValueIndex(Guid schemeGuid, Guid subgroupGuid, Guid settingGuid, uint value);
        void WriteDcValueIndex(Guid schemeGuid, Guid subgroupGuid, Guid settingGuid, uint value);
        uint? ReadAcValueIndex(Guid schemeGuid, Guid subgroupGuid, Guid settingGuid);
        uint? ReadDcValueIndex(Guid schemeGuid, Guid subgroupGuid, Guid settingGuid);
        void SetActiveScheme(Guid schemeGuid);
        bool DeleteScheme(Guid schemeGuid);

        // Windows 10/11 "Power mode" (Best performance / Balanced / Best efficiency) overlay.
        // Null = not supported on this Windows build.
        Guid? GetActiveOverlay() => null;
        void SetActiveOverlay(Guid overlayGuid) { }
    }

    public sealed class PowrprofPowerPlanApi : IPowerPlanApi
    {
        private const uint ERROR_SUCCESS = 0;
        private const uint ERROR_MORE_DATA = 234;
        private const uint ERROR_NO_MORE_ITEMS = 259;
        private const uint ACCESS_SCHEME = 16;

        [DllImport("powrprof.dll", EntryPoint = "PowerGetActualOverlayScheme")]
        private static extern uint PowerGetActualOverlayScheme(out Guid overlay);

        [DllImport("powrprof.dll", EntryPoint = "PowerSetActiveOverlayScheme")]
        private static extern uint PowerSetActiveOverlayScheme(Guid overlay);

        public Guid? GetActiveOverlay()
        {
            try { return PowerGetActualOverlayScheme(out Guid g) == ERROR_SUCCESS ? g : (Guid?)null; }
            catch (EntryPointNotFoundException) { return null; }
        }

        public void SetActiveOverlay(Guid overlayGuid)
        {
            try { PowerSetActiveOverlayScheme(overlayGuid); }
            catch (EntryPointNotFoundException) { }
        }

        [DllImport("powrprof.dll", SetLastError = true)]
        private static extern uint PowerGetActiveScheme(IntPtr UserRootPowerKey, out IntPtr ActivePolicyGuid);

        [DllImport("powrprof.dll", SetLastError = true)]
        private static extern uint PowerDuplicateScheme(IntPtr RootPowerKey, ref Guid SourceSchemeGuid, ref IntPtr DestinationSchemeGuid);

        [DllImport("powrprof.dll", SetLastError = true)]
        private static extern uint PowerWriteFriendlyName(
            IntPtr RootPowerKey,
            ref Guid SchemeGuid,
            IntPtr SubGroupOfPowerSettingsGuid,
            IntPtr PowerSettingGuid,
            byte[] Buffer,
            uint BufferSize);

        [DllImport("powrprof.dll", SetLastError = true)]
        private static extern uint PowerReadFriendlyName(
            IntPtr RootPowerKey,
            ref Guid SchemeGuid,
            IntPtr SubGroupOfPowerSettingsGuid,
            IntPtr PowerSettingGuid,
            byte[] Buffer,
            ref uint BufferSize);

        [DllImport("powrprof.dll", SetLastError = true)]
        private static extern uint PowerWriteACValueIndex(
            IntPtr RootPowerKey,
            ref Guid SchemeGuid,
            ref Guid SubGroupOfPowerSettingsGuid,
            ref Guid PowerSettingGuid,
            uint AcValueIndex);

        [DllImport("powrprof.dll", SetLastError = true)]
        private static extern uint PowerWriteDCValueIndex(
            IntPtr RootPowerKey,
            ref Guid SchemeGuid,
            ref Guid SubGroupOfPowerSettingsGuid,
            ref Guid PowerSettingGuid,
            uint DcValueIndex);

        [DllImport("powrprof.dll", SetLastError = true)]
        private static extern uint PowerReadACValueIndex(
            IntPtr RootPowerKey,
            ref Guid SchemeGuid,
            ref Guid SubGroupOfPowerSettingsGuid,
            ref Guid PowerSettingGuid,
            out uint AcValueIndex);

        [DllImport("powrprof.dll", SetLastError = true)]
        private static extern uint PowerReadDCValueIndex(
            IntPtr RootPowerKey,
            ref Guid SchemeGuid,
            ref Guid SubGroupOfPowerSettingsGuid,
            ref Guid PowerSettingGuid,
            out uint DcValueIndex);

        [DllImport("powrprof.dll", SetLastError = true)]
        private static extern uint PowerSetActiveScheme(IntPtr UserRootPowerKey, ref Guid SchemeGuid);

        [DllImport("powrprof.dll", SetLastError = true)]
        private static extern uint PowerDeleteScheme(IntPtr RootPowerKey, ref Guid SchemeGuid);

        [DllImport("powrprof.dll", SetLastError = true)]
        private static extern uint PowerEnumerate(
            IntPtr RootPowerKey,
            IntPtr SchemeGuid,
            IntPtr SubGroupOfPowerSettingsGuid,
            uint AccessFlags,
            uint Index,
            byte[] Buffer,
            ref uint BufferSize);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr LocalFree(IntPtr hMem);

        public Guid GetActiveScheme()
        {
            IntPtr ptr = IntPtr.Zero;
            uint res = PowerGetActiveScheme(IntPtr.Zero, out ptr);
            if (res != ERROR_SUCCESS || ptr == IntPtr.Zero)
            {
                throw new InvalidOperationException($"PowerGetActiveScheme failed with error {res}.");
            }

            try
            {
                return Marshal.PtrToStructure<Guid>(ptr);
            }
            finally
            {
                LocalFree(ptr);
            }
        }

        public string GetFriendlyName(Guid schemeGuid)
        {
            uint size = 0;
            uint res = PowerReadFriendlyName(IntPtr.Zero, ref schemeGuid, IntPtr.Zero, IntPtr.Zero, null, ref size);
            if ((res != ERROR_SUCCESS && res != ERROR_MORE_DATA) || size == 0)
            {
                return string.Empty;
            }

            byte[] buffer = new byte[size];
            res = PowerReadFriendlyName(IntPtr.Zero, ref schemeGuid, IntPtr.Zero, IntPtr.Zero, buffer, ref size);
            if (res != ERROR_SUCCESS)
            {
                return string.Empty;
            }

            return Encoding.Unicode.GetString(buffer, 0, (int)size).TrimEnd('\0');
        }

        public IReadOnlyList<Guid> EnumerateSchemes()
        {
            var schemes = new List<Guid>();
            byte[] buffer = new byte[16];

            for (uint index = 0; ; index++)
            {
                uint size = (uint)buffer.Length;
                uint res = PowerEnumerate(IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, ACCESS_SCHEME, index, buffer, ref size);
                if (res == ERROR_NO_MORE_ITEMS)
                {
                    break;
                }

                if (res == ERROR_SUCCESS && size >= 16)
                {
                    schemes.Add(new Guid(buffer));
                }
                else
                {
                    break;
                }
            }

            return schemes;
        }

        public bool SchemeExists(Guid schemeGuid)
        {
            if (schemeGuid == Guid.Empty)
            {
                return false;
            }

            IReadOnlyList<Guid> schemes = EnumerateSchemes();
            for (int i = 0; i < schemes.Count; i++)
            {
                if (schemes[i] == schemeGuid)
                {
                    return true;
                }
            }

            return false;
        }

        public Guid DuplicateScheme(Guid sourceSchemeGuid)
        {
            IntPtr destPtr = IntPtr.Zero;
            uint res = PowerDuplicateScheme(IntPtr.Zero, ref sourceSchemeGuid, ref destPtr);
            if (res != ERROR_SUCCESS || destPtr == IntPtr.Zero)
            {
                throw new InvalidOperationException($"PowerDuplicateScheme failed with error {res}.");
            }

            try
            {
                return Marshal.PtrToStructure<Guid>(destPtr);
            }
            finally
            {
                LocalFree(destPtr);
            }
        }

        public void WriteFriendlyName(Guid schemeGuid, string friendlyName)
        {
            byte[] bytes = Encoding.Unicode.GetBytes((friendlyName ?? string.Empty) + "\0");
            uint res = PowerWriteFriendlyName(IntPtr.Zero, ref schemeGuid, IntPtr.Zero, IntPtr.Zero, bytes, (uint)bytes.Length);
            if (res != ERROR_SUCCESS)
            {
                throw new InvalidOperationException($"PowerWriteFriendlyName failed with error {res}.");
            }
        }

        public void WriteAcValueIndex(Guid schemeGuid, Guid subgroupGuid, Guid settingGuid, uint value)
        {
            uint res = PowerWriteACValueIndex(IntPtr.Zero, ref schemeGuid, ref subgroupGuid, ref settingGuid, value);
            if (res != ERROR_SUCCESS)
            {
                throw new InvalidOperationException($"PowerWriteACValueIndex failed with error {res}.");
            }
        }

        public void WriteDcValueIndex(Guid schemeGuid, Guid subgroupGuid, Guid settingGuid, uint value)
        {
            uint res = PowerWriteDCValueIndex(IntPtr.Zero, ref schemeGuid, ref subgroupGuid, ref settingGuid, value);
            if (res != ERROR_SUCCESS)
            {
                throw new InvalidOperationException($"PowerWriteDCValueIndex failed with error {res}.");
            }
        }

        public uint? ReadAcValueIndex(Guid schemeGuid, Guid subgroupGuid, Guid settingGuid)
        {
            uint res = PowerReadACValueIndex(IntPtr.Zero, ref schemeGuid, ref subgroupGuid, ref settingGuid, out uint value);
            return res == ERROR_SUCCESS ? value : (uint?)null;
        }

        public uint? ReadDcValueIndex(Guid schemeGuid, Guid subgroupGuid, Guid settingGuid)
        {
            uint res = PowerReadDCValueIndex(IntPtr.Zero, ref schemeGuid, ref subgroupGuid, ref settingGuid, out uint value);
            return res == ERROR_SUCCESS ? value : (uint?)null;
        }

        public void SetActiveScheme(Guid schemeGuid)
        {
            uint res = PowerSetActiveScheme(IntPtr.Zero, ref schemeGuid);
            if (res != ERROR_SUCCESS)
            {
                throw new InvalidOperationException($"PowerSetActiveScheme failed with error {res}.");
            }
        }

        public bool DeleteScheme(Guid schemeGuid)
        {
            if (schemeGuid == Guid.Empty)
            {
                return false;
            }

            uint res = PowerDeleteScheme(IntPtr.Zero, ref schemeGuid);
            return res == ERROR_SUCCESS;
        }
    }
}
