using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace SidebarDiagnostics.Devices
{
    public enum DeviceKind : byte
    {
        Other = 0,
        Controller = 1,
        Headset = 2,
        Mouse = 3,
        Keyboard = 4
    }

    public enum DeviceConnection : byte
    {
        Unknown = 0,
        Bluetooth = 1,
        Usb = 2,
        WirelessAdapter = 3
    }

    public enum CoarseBatteryLevel : byte
    {
        Unknown = 0,
        Empty = 1,
        Low = 2,
        Medium = 3,
        Full = 4
    }

    public sealed class DeviceBatteryReading
    {
        public string Id { get; set; }

        public string Name { get; set; }

        public DeviceKind Kind { get; set; } = DeviceKind.Other;

        public DeviceConnection Connection { get; set; } = DeviceConnection.Unknown;

        /// <summary>Exact battery percentage (0-100) when available, otherwise null.</summary>
        public int? Percent { get; set; }

        /// <summary>Coarse battery level when exact percentage is not available.</summary>
        public CoarseBatteryLevel? CoarseLevel { get; set; }

        public bool? IsCharging { get; set; }

        public string SourceName { get; set; }

        public int SourcePriority { get; set; }

        public bool IsConnected { get; set; } = true;

        /// <summary>Hashed or normalized identity keys used solely for cross-source deduplication.</summary>
        public IReadOnlyList<string> MergeKeys { get; set; } = Array.Empty<string>();

        /// <summary>Sources disagree too much to trust any level (device does not know its own charge).</summary>
        public bool LevelUncertain { get; set; }

        public bool HasBattery
        {
            get
            {
                return Percent.HasValue || (CoarseLevel.HasValue && CoarseLevel.Value != CoarseBatteryLevel.Unknown);
            }
        }

        public bool IsCoarse
        {
            get
            {
                return !Percent.HasValue && CoarseLevel.HasValue && CoarseLevel.Value != CoarseBatteryLevel.Unknown;
            }
        }

        public int? EffectivePercent
        {
            get
            {
                if (Percent.HasValue)
                {
                    return Math.Clamp(Percent.Value, 0, 100);
                }

                if (CoarseLevel.HasValue && CoarseLevel.Value != CoarseBatteryLevel.Unknown)
                {
                    return DeviceBatteryIdentity.CoarseToPercent(CoarseLevel.Value);
                }

                return null;
            }
        }

        public int PrecisionTier
        {
            get
            {
                if (Percent.HasValue) return 2;
                if (CoarseLevel.HasValue && CoarseLevel.Value != CoarseBatteryLevel.Unknown) return 1;
                return 0;
            }
        }

        public DeviceBatteryReading Clone()
        {
            return new DeviceBatteryReading
            {
                Id = Id,
                Name = Name,
                Kind = Kind,
                Connection = Connection,
                Percent = Percent,
                CoarseLevel = CoarseLevel,
                IsCharging = IsCharging,
                SourceName = SourceName,
                SourcePriority = SourcePriority,
                IsConnected = IsConnected,
                MergeKeys = MergeKeys != null ? MergeKeys.ToArray() : Array.Empty<string>(),
                LevelUncertain = LevelUncertain
            };
        }
    }

    public static class DeviceBatteryIdentity
    {
        private static readonly Regex MacAddressRegex = new Regex(
            @"(?:[0-9a-fA-F]{2}[:-]){5}[0-9a-fA-F]{2}|\b[0-9a-fA-F]{12}\b",
            RegexOptions.Compiled);

        private static readonly Regex GuidRegex = new Regex(
            @"\{?[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\}?",
            RegexOptions.Compiled);

        private static readonly Regex NonHexRegex = new Regex(@"[^0-9a-fA-F]", RegexOptions.Compiled);

        private static readonly Guid ClassHid = new Guid("745a17a0-74d3-11d0-b6fe-00a0c90f57da");
        private static readonly Guid ClassMouse = new Guid("4d36e96f-e325-11ce-bfc1-08002be10318");
        private static readonly Guid ClassKeyboard = new Guid("4d36e96b-e325-11ce-bfc1-08002be10318");
        private static readonly Guid ClassAudioEndpoint = new Guid("c166523c-fe0c-4a94-a586-f1a80cfbbf3e");
        private static readonly Guid ClassMedia = new Guid("4d36e96c-e325-11ce-bfc1-08002be10318");
        private static readonly Guid ClassXboxComposite = new Guid("05f5cfe2-4733-4950-a6bb-07aad01a3a84");

        public static string Hash16(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return string.Empty;
            }

            byte[] bytes = Encoding.UTF8.GetBytes(raw.Trim().ToLowerInvariant());
            byte[] hash = SHA256.HashData(bytes);
            var sb = new StringBuilder(16);
            for (int i = 0; i < 8; i++)
            {
                sb.Append(hash[i].ToString("x2"));
            }
            return sb.ToString();
        }

        public static string HashBluetoothAddress(string address)
        {
            if (string.IsNullOrWhiteSpace(address))
            {
                return null;
            }

            string hex = NonHexRegex.Replace(address, string.Empty).ToLowerInvariant();
            if (hex.Length < 12)
            {
                return null;
            }

            if (hex.Length > 12)
            {
                hex = hex.Substring(hex.Length - 12);
            }

            if (hex == "000000000000")
            {
                return null;
            }

            return "bt_" + Hash16(hex);
        }

        public static string HashBluetoothAddress(ulong address)
        {
            if (address == 0)
            {
                return null;
            }

            return "bt_" + Hash16(address.ToString("x12"));
        }

        public static string HashContainerId(Guid containerId)
        {
            if (containerId == Guid.Empty)
            {
                return null;
            }

            return "ctr_" + Hash16(containerId.ToString("D"));
        }

        public static string HashGenericId(string prefix, string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return null;
            }

            return prefix + "_" + Hash16(raw);
        }

        public static string SanitizeLogText(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return string.Empty;
            }

            // Scrub GUIDs first so the 12-hex MAC pattern cannot partially consume a GUID tail.
            string cleaned = GuidRegex.Replace(text, "<guid>");
            cleaned = MacAddressRegex.Replace(cleaned, "<addr>");
            return cleaned;
        }

        public static string SanitizeDisplayName(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return null;
            }

            string trimmed = name.Trim();
            // Avoid using a bare Bluetooth MAC address as a device display name.
            if (MacAddressRegex.IsMatch(trimmed) && MacAddressRegex.Replace(trimmed, string.Empty).Trim(' ', '-', '_', '(', ')').Length == 0)
            {
                return null;
            }

            return trimmed;
        }

        // 0 = empty/critical, 1 = low, 2 = medium, 3 = full
        public static int PercentToBand(int percent)
        {
            return percent >= 85 ? 3 : percent >= 55 ? 2 : percent >= 20 ? 1 : 0;
        }

        public static int CoarseToBand(CoarseBatteryLevel level)
        {
            switch (level)
            {
                case CoarseBatteryLevel.Full: return 3;
                case CoarseBatteryLevel.Medium: return 2;
                case CoarseBatteryLevel.Low: return 1;
                default: return 0;
            }
        }

        public static int CoarseToPercent(CoarseBatteryLevel level)
        {
            switch (level)
            {
                case CoarseBatteryLevel.Empty: return 5;
                case CoarseBatteryLevel.Low: return 25;
                case CoarseBatteryLevel.Medium: return 60;
                case CoarseBatteryLevel.Full: return 100;
                default: return 0;
            }
        }

        public static string FormatBatteryText(int? percent, CoarseBatteryLevel? coarse)
        {
            if (percent.HasValue)
            {
                return string.Format("{0}%", Math.Clamp(percent.Value, 0, 100));
            }

            if (coarse.HasValue && coarse.Value != CoarseBatteryLevel.Unknown)
            {
                return string.Format("~{0}%", CoarseToPercent(coarse.Value));
            }

            return null;
        }

        public static string GetGlyphForKind(DeviceKind kind)
        {
            switch (kind)
            {
                case DeviceKind.Controller: return "\uE7FC";
                case DeviceKind.Headset: return "\uE7F6";
                case DeviceKind.Mouse: return "\uE962";
                case DeviceKind.Keyboard: return "\uE765";
                default: return "\uE702";
            }
        }

        public static DeviceKind ClassifyKind(string name, string category = null, Guid? classGuid = null)
        {
            string combined = ((name ?? string.Empty) + " " + (category ?? string.Empty)).ToLowerInvariant();

            if (ContainsAny(combined,
                "controller", "gamepad", "joystick", "xbox", "dualsense", "dualshock",
                "joy-con", "joycon", "pro controller", "8bitdo", "stadia", "switch pro",
                "gaming.controller", "game.controller"))
            {
                return DeviceKind.Controller;
            }

            if (ContainsAny(combined,
                "headphone", "headset", "earbud", "earphone", "airpods", "buds", "pods",
                "audio.headset", "audio.headphone", "wh-1000", "wf-1000", "qc35", "qc45",
                "bose", "jabra", "beats", "arctis", "cloud", "hyperx", "hands-free", "audio"))
            {
                return DeviceKind.Headset;
            }

            if (ContainsAny(combined, "mouse", "trackball", "trackpad", "touchpad", "mx master", "mx anywhere", "deathadder", "viper", "superlight", "basilisk", "g pro", "input.mouse"))
            {
                return DeviceKind.Mouse;
            }

            if (ContainsAny(combined, "keyboard", "keychron", "keypad", "mx keys", "k380", "input.keyboard"))
            {
                return DeviceKind.Keyboard;
            }

            if (classGuid.HasValue)
            {
                if (classGuid.Value == ClassXboxComposite) return DeviceKind.Controller;
                if (classGuid.Value == ClassMouse) return DeviceKind.Mouse;
                if (classGuid.Value == ClassKeyboard) return DeviceKind.Keyboard;
                if (classGuid.Value == ClassAudioEndpoint || classGuid.Value == ClassMedia) return DeviceKind.Headset;
                if (classGuid.Value == ClassHid) return DeviceKind.Other;
            }

            return DeviceKind.Other;
        }

        public static int IdStabilityRank(string id)
        {
            if (string.IsNullOrEmpty(id)) return 0;
            if (id.StartsWith("bt_", StringComparison.Ordinal)) return 5;
            if (id.StartsWith("ctr_", StringComparison.Ordinal)) return 4;
            if (id.StartsWith("hid_", StringComparison.Ordinal)) return 3;
            if (id.StartsWith("wgi_", StringComparison.Ordinal)) return 2;
            if (id.StartsWith("xinput_", StringComparison.Ordinal)) return 1;
            return 1;
        }

        private static bool ContainsAny(string haystack, params string[] needles)
        {
            foreach (string needle in needles)
            {
                if (haystack.IndexOf(needle, StringComparison.Ordinal) >= 0)
                {
                    return true;
                }
            }

            return false;
        }
    }

    public static class DeviceBatteryMerger
    {
        private static readonly HashSet<string> GenericNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "", "device", "unknown", "unknown device", "bluetooth device",
            "hid-compliant game controller", "controller", "gamepad", "wireless controller",
            "xbox controller", "input device", "mouse", "keyboard", "headset", "headphones"
        };

        public static IReadOnlyList<DeviceBatteryReading> Merge(IEnumerable<DeviceBatteryReading> readings)
        {
            if (readings == null)
            {
                return Array.Empty<DeviceBatteryReading>();
            }

            var groups = new List<MergedEntry>();
            var list = readings.Where(r => r != null && !string.IsNullOrWhiteSpace(r.Id)).ToList();

            // models reported more than once by the same source (two identical controllers): never
            // merge those by VID/PID alone
            var ambiguousModels = new HashSet<string>(
                list.SelectMany(r => (r.MergeKeys ?? Array.Empty<string>())
                        .Where(k => k != null && k.StartsWith("vidpid_", StringComparison.OrdinalIgnoreCase))
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .Select(k => (r.SourceName ?? string.Empty) + "|" + k.ToLowerInvariant()))
                    .GroupBy(x => x).Where(g => g.Count() > 1).Select(g => g.Key),
                StringComparer.OrdinalIgnoreCase);

            foreach (DeviceBatteryReading reading in list)
            {
                MergedEntry match = FindMatch(groups, reading, ambiguousModels);
                if (match == null)
                {
                    groups.Add(new MergedEntry(reading));
                }
                else
                {
                    match.Combine(reading);
                }
            }

            return groups
                .Select(g => g.ToReading())
                .OrderByDescending(r => r.HasBattery)
                .ThenBy(r => r.Name ?? string.Empty, StringComparer.CurrentCultureIgnoreCase)
                .ToArray();
        }

        private static bool IsAmbiguousModel(DeviceBatteryReading r, HashSet<string> ambiguousModels)
        {
            if (ambiguousModels == null || ambiguousModels.Count == 0 || r.MergeKeys == null) return false;
            foreach (string k in r.MergeKeys)
            {
                if (k != null && k.StartsWith("vidpid_", StringComparison.OrdinalIgnoreCase) &&
                    ambiguousModels.Contains((r.SourceName ?? string.Empty) + "|" + k.ToLowerInvariant())) return true;
            }
            return false;
        }

        private static MergedEntry FindMatch(List<MergedEntry> groups, DeviceBatteryReading candidate, HashSet<string> ambiguousModels = null)
        {
            // 1. Direct ID match or shared merge key match.
            foreach (MergedEntry entry in groups)
            {
                if (entry.SharesIdentity(candidate))
                {
                    return entry;
                }
            }

            // 1b. Same VID/PID from another source (e.g. a Bluetooth controller seen by Windows PnP and
            //     by Gaming.Input under a generic "HID-compliant game controller" name): merge only when
            //     exactly one device of that model is present, so two identical controllers stay apart.
            MergedEntry modelMatch = null;
            int modelMatches = 0;
            foreach (MergedEntry entry in groups)
            {
                if (entry.SharesModel(candidate))
                {
                    modelMatches++;
                    modelMatch = entry;
                }
            }
            if (modelMatches == 1 && !modelMatch.Sources.Contains(candidate.SourceName ?? string.Empty) &&
                !IsAmbiguousModel(candidate, ambiguousModels))
            {
                return modelMatch;
            }

            // 2. Safe cross-source fallback: exact same non-generic friendly name from a different source
            //    with compatible kind and without conflicting hardware identities.
            string normCandidateName = NormalizeName(candidate.Name);
            bool candidateHasDistinctHw = HasHardwareIdentity(candidate);

            if (!string.IsNullOrEmpty(normCandidateName) && !GenericNames.Contains(normCandidateName))
            {
                foreach (MergedEntry entry in groups)
                {
                    if (entry.Sources.Contains(candidate.SourceName ?? string.Empty))
                    {
                        continue;
                    }

                    if (!KindsCompatible(entry.Kind, candidate.Kind))
                    {
                        continue;
                    }

                    if (candidateHasDistinctHw && entry.HasHardwareIdentity && HasConflictingHardwareIdentity(entry, candidate))
                    {
                        continue;
                    }

                    if (string.Equals(entry.NormalizedName, normCandidateName, StringComparison.OrdinalIgnoreCase))
                    {
                        return entry;
                    }
                }
            }

            // 3. XInput <-> WGI / PnP Xbox controller fallback when an XInput slot has no hardware key.
            if (candidate.Kind == DeviceKind.Controller &&
                (IsXInput(candidate) || groups.Any(g => g.IsXInputOnly)))
            {
                var compatibleControllers = groups.Where(entry =>
                    entry.Kind == DeviceKind.Controller &&
                    !entry.Sources.Contains(candidate.SourceName ?? string.Empty) &&
                    (IsXInput(candidate) ? !entry.IsXInputOnly : entry.IsXInputOnly) &&
                    IsXboxLike(IsXInput(candidate) ? entry.Name : candidate.Name))
                    .ToList();

                if (compatibleControllers.Count == 1)
                {
                    return compatibleControllers[0];
                }
            }

            return null;
        }

        private static bool IsXInput(DeviceBatteryReading r)
        {
            return string.Equals(r.SourceName, "XInput", StringComparison.OrdinalIgnoreCase) ||
                (r.Id != null && r.Id.StartsWith("xinput_", StringComparison.Ordinal));
        }

        private static bool IsXboxLike(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return true;
            string lower = name.ToLowerInvariant();
            if (lower.Contains("dualsense") || lower.Contains("dualshock") || lower.Contains("playstation") || lower.Contains("joy-con"))
            {
                return false;
            }
            return lower.Contains("xbox") || lower.Contains("xinput") || lower.Contains("controller") || lower.Contains("gamepad");
        }

        private static bool KindsCompatible(DeviceKind a, DeviceKind b)
        {
            return a == b || a == DeviceKind.Other || b == DeviceKind.Other;
        }

        private static bool HasHardwareIdentity(DeviceBatteryReading r)
        {
            if (r.Id != null && (r.Id.StartsWith("bt_", StringComparison.Ordinal) || r.Id.StartsWith("ctr_", StringComparison.Ordinal)))
            {
                return true;
            }

            if (r.MergeKeys != null)
            {
                foreach (string k in r.MergeKeys)
                {
                    if (k != null && (k.StartsWith("bt_", StringComparison.Ordinal) || k.StartsWith("ctr_", StringComparison.Ordinal)))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        private static bool HasConflictingHardwareIdentity(MergedEntry entry, DeviceBatteryReading candidate)
        {
            var candidateBt = ExtractPrefixed(candidate, "bt_");
            if (candidateBt.Count > 0 && entry.BtKeys.Count > 0 && !candidateBt.Overlaps(entry.BtKeys))
            {
                return true;
            }

            var candidateCtr = ExtractPrefixed(candidate, "ctr_");
            if (candidateCtr.Count > 0 && entry.CtrKeys.Count > 0 && !candidateCtr.Overlaps(entry.CtrKeys))
            {
                return true;
            }

            return false;
        }

        private static HashSet<string> ExtractPrefixed(DeviceBatteryReading r, string prefix)
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (r.Id != null && r.Id.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                set.Add(r.Id);
            }

            if (r.MergeKeys != null)
            {
                foreach (string k in r.MergeKeys)
                {
                    if (k != null && k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    {
                        set.Add(k);
                    }
                }
            }

            return set;
        }

        private static string NormalizeName(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return string.Empty;
            }

            return Regex.Replace(name.Trim(), @"\s+", " ");
        }

        private sealed class MergedEntry
        {
            public string Id { get; private set; }
            public string Name { get; private set; }
            public string NormalizedName { get; private set; }
            public DeviceKind Kind { get; private set; }
            public DeviceConnection Connection { get; private set; }
            public int? Percent { get; private set; }
            public CoarseBatteryLevel? CoarseLevel { get; private set; }
            public bool? IsCharging { get; private set; }
            public string SourceName { get; private set; }
            public int SourcePriority { get; private set; }
            public bool IsConnected { get; private set; }
            public int PrecisionTier { get; private set; }

            // Every exact percent and coarse level any source reported for this device. An exact value
            // and a coarse level two or more bands apart mean the device does not know its own charge
            // (seen with third-party Xbox battery packs: Windows says 100%, the controller says Critical).
            private int? _exactSeen;
            private CoarseBatteryLevel? _coarseSeen;

            private void NoteLevels(DeviceBatteryReading r)
            {
                if (r.Percent.HasValue && !_exactSeen.HasValue) _exactSeen = r.Percent;
                if (r.CoarseLevel.HasValue && r.CoarseLevel.Value != CoarseBatteryLevel.Unknown && !_coarseSeen.HasValue) _coarseSeen = r.CoarseLevel;
            }

            public bool LevelsConflict
            {
                get
                {
                    if (!_exactSeen.HasValue || !_coarseSeen.HasValue) return false;
                    return Math.Abs(DeviceBatteryIdentity.PercentToBand(_exactSeen.Value) - DeviceBatteryIdentity.CoarseToBand(_coarseSeen.Value)) >= 2;
                }
            }

            public HashSet<string> AllKeys { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            public HashSet<string> BtKeys { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            public HashSet<string> CtrKeys { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            public HashSet<string> Sources { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            public bool HasHardwareIdentity => BtKeys.Count > 0 || CtrKeys.Count > 0;
            public bool IsXInputOnly => Sources.Count == 1 && Sources.Contains("XInput");

            public MergedEntry(DeviceBatteryReading first)
            {
                Id = first.Id;
                Name = first.Name;
                NormalizedName = NormalizeName(first.Name);
                Kind = first.Kind;
                Connection = first.Connection;
                Percent = first.Percent;
                CoarseLevel = first.CoarseLevel;
                IsCharging = first.IsCharging;
                SourceName = first.SourceName;
                SourcePriority = first.SourcePriority;
                IsConnected = first.IsConnected;
                PrecisionTier = first.PrecisionTier;
                NoteLevels(first);

                AddKeys(first);
            }

            private void AddKeys(DeviceBatteryReading r)
            {
                if (!string.IsNullOrWhiteSpace(r.Id))
                {
                    AllKeys.Add(r.Id);
                    if (r.Id.StartsWith("bt_", StringComparison.OrdinalIgnoreCase)) BtKeys.Add(r.Id);
                    if (r.Id.StartsWith("ctr_", StringComparison.OrdinalIgnoreCase)) CtrKeys.Add(r.Id);
                }

                if (r.MergeKeys != null)
                {
                    foreach (string k in r.MergeKeys)
                    {
                        if (!string.IsNullOrWhiteSpace(k))
                        {
                            AllKeys.Add(k);
                            if (k.StartsWith("bt_", StringComparison.OrdinalIgnoreCase)) BtKeys.Add(k);
                            if (k.StartsWith("ctr_", StringComparison.OrdinalIgnoreCase)) CtrKeys.Add(k);
                        }
                    }
                }

                if (!string.IsNullOrWhiteSpace(r.SourceName))
                {
                    Sources.Add(r.SourceName);
                }
            }

            public bool SharesIdentity(DeviceBatteryReading other)
            {
                if (!string.IsNullOrWhiteSpace(other.Id) && AllKeys.Contains(other.Id))
                {
                    return true;
                }

                if (other.MergeKeys != null)
                {
                    foreach (string k in other.MergeKeys)
                    {
                        // a VID/PID names a model, not one device: matched separately (FindMatch)
                        if (!string.IsNullOrWhiteSpace(k) && !k.StartsWith("vidpid_", StringComparison.OrdinalIgnoreCase) && AllKeys.Contains(k))
                        {
                            return true;
                        }
                    }
                }

                return false;
            }

            public bool SharesModel(DeviceBatteryReading other)
            {
                if (other.MergeKeys == null) return false;
                foreach (string k in other.MergeKeys)
                {
                    if (k != null && k.StartsWith("vidpid_", StringComparison.OrdinalIgnoreCase) && AllKeys.Contains(k)) return true;
                }
                return false;
            }

            public void Combine(DeviceBatteryReading other)
            {
                AddKeys(other);

                // Keep the most stable persistent ID (bt_ > ctr_ > hid_ > wgi_ > xinput_).
                if (DeviceBatteryIdentity.IdStabilityRank(other.Id) > DeviceBatteryIdentity.IdStabilityRank(Id))
                {
                    Id = other.Id;
                }

                // Prefer non-generic friendly name.
                string otherNorm = NormalizeName(other.Name);
                bool currentGeneric = GenericNames.Contains(NormalizedName);
                bool otherGeneric = GenericNames.Contains(otherNorm);
                if (!string.IsNullOrWhiteSpace(other.Name) && (string.IsNullOrWhiteSpace(Name) || (currentGeneric && !otherGeneric)))
                {
                    Name = other.Name;
                    NormalizedName = otherNorm;
                }

                // Prefer specific kind over Other.
                if (Kind == DeviceKind.Other && other.Kind != DeviceKind.Other)
                {
                    Kind = other.Kind;
                }

                // Prefer known connection over Unknown.
                if (Connection == DeviceConnection.Unknown && other.Connection != DeviceConnection.Unknown)
                {
                    Connection = other.Connection;
                }

                IsConnected = IsConnected || other.IsConnected;

                // Precision wins: exact Percent (tier 2) > CoarseLevel (tier 1) > none (tier 0).
                // On equal tier, lower SourcePriority (earlier source in the list) wins.
                NoteLevels(other);
                bool otherWinsBattery = other.PrecisionTier > PrecisionTier ||
                    (other.PrecisionTier == PrecisionTier && other.PrecisionTier > 0 && other.SourcePriority < SourcePriority);

                if (otherWinsBattery)
                {
                    Percent = other.Percent;
                    CoarseLevel = other.CoarseLevel;
                    PrecisionTier = other.PrecisionTier;
                    SourceName = other.SourceName;
                    SourcePriority = other.SourcePriority;
                    if (other.IsCharging.HasValue)
                    {
                        IsCharging = other.IsCharging;
                    }
                }
                else if (!IsCharging.HasValue && other.IsCharging.HasValue)
                {
                    IsCharging = other.IsCharging;
                }
            }

            public DeviceBatteryReading ToReading()
            {
                return new DeviceBatteryReading
                {
                    Id = Id,
                    Name = string.IsNullOrWhiteSpace(Name) ? "Device" : Name,
                    Kind = Kind,
                    Connection = Connection,
                    Percent = Percent,
                    CoarseLevel = Percent.HasValue ? null : CoarseLevel,
                    IsCharging = IsCharging,
                    SourceName = SourceName,
                    SourcePriority = SourcePriority,
                    IsConnected = IsConnected,
                    MergeKeys = AllKeys.ToArray(),
                    LevelUncertain = LevelsConflict
                };
            }
        }
    }
}
