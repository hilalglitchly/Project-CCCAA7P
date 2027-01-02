using System.Text.Json;
using System.Text.Json.Serialization;
using ClevoCore.Dchu;
using ClevoCore.Safety;

namespace ClevoCore.Models;

public enum PowerProfileId
{
    PowerSaving = 0,
    Quiet = 1,
    Entertainment = 2,
    Performance = 3,
}

public enum KeyboardLightingMode
{
    Static = 0,
    Breathe = 1,
    Rainbow = 2,
    Ambient = 3,
}

public enum KeyboardEffectSpeed
{
    Slow = 0,
    Medium = 1,
    Fast = 2,
}

public enum AppTheme
{
    Dark = 0,
    Light = 1,
    System = 2,
}

public enum BatteryBacklightBehavior
{
    Keep = 0,
    DimToLevel1 = 1,
    TurnOff = 2,
}

public enum CpuBoostMode
{
    Disabled = 0,
    Enabled = 1,
    Aggressive = 2,
    EfficientEnabled = 3,
    EfficientAggressive = 4,
}

public sealed class ProfileSettings
{
    public CpuBoostMode BoostMode { get; set; } = CpuBoostMode.Disabled;
    public int MinCpuPercent { get; set; } = 5;
    public int MaxCpuPercent { get; set; } = 100;
    public int RefreshRateHz { get; set; } = 144;

    public void Normalize()
    {
        if (!Enum.IsDefined(BoostMode))
        {
            BoostMode = CpuBoostMode.Disabled;
        }

        MinCpuPercent = Math.Clamp(MinCpuPercent, 5, 100);
        MaxCpuPercent = Math.Clamp(MaxCpuPercent, MinCpuPercent, 100);
        RefreshRateHz = Math.Clamp(RefreshRateHz, 30, 500);
    }
}

public sealed class AppConfig
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static string DefaultConfigPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "ProjectCCCAA7P",
        "config.json");

    public PowerProfileId LastAcProfile { get; set; } = PowerProfileId.Quiet;
    public PowerProfileId LastDcProfile { get; set; } = PowerProfileId.PowerSaving;
    public bool AutoSwitchAcDc { get; set; } = true;

    public FanMode FanMode { get; set; } = FanMode.Auto;
    public int FanOffsetPercent { get; set; } = 0;
    public FanCurvePoint[] CustomCpuCurve { get; set; } = FanSafetyGuard.DefaultCpuCurve;
    public FanCurvePoint[] CustomGpuCurve { get; set; } = FanSafetyGuard.DefaultGpuCurve;

    // Verified on Aspire A715-59G in Phase 0; toggleable per device capability.
    public bool EnableKeyboardBacklight { get; set; } = true;
    public bool EnableFlexiCharger { get; set; } = true;
    public int FlexiCustomStartPercent { get; set; } = 60;
    public int FlexiCustomStopPercent { get; set; } = 80;
    public int KeyboardSleepSeconds { get; set; } = 0;
    public bool KeyboardBootEnabled { get; set; } = true;
    public KeyboardLightingMode KeyboardMode { get; set; } = KeyboardLightingMode.Static;
    public KeyboardEffectSpeed KeyboardSpeed { get; set; } = KeyboardEffectSpeed.Medium;
    public bool PauseRgbOnBattery { get; set; } = true;
    public BatteryBacklightBehavior BatteryBacklight { get; set; } = BatteryBacklightBehavior.Keep;
    public string[] CustomKeyboardColors { get; set; } = DefaultCustomKeyboardColors();

    public static string[] DefaultCustomKeyboardColors() =>
        ["#FF2E93", "#00F5D4", "#FEE440", "#9B5DE5", "#00BBF9", "#F15BB5"];

    public bool EnableGlobalHotkey { get; set; } = true;
    public bool ShowOsd { get; set; } = true;
    public AppTheme Theme { get; set; } = AppTheme.Dark;
    // Win32 RegisterHotKey modifiers: Alt=1, Ctrl=2, Shift=4. Default: Ctrl+Alt+P (3, 0x50).
    public uint HotkeyModifiers { get; set; } = HotkeyModCtrl | HotkeyModAlt;
    public uint HotkeyVirtualKey { get; set; } = 0x50;

    public const uint HotkeyModAlt = 0x0001;
    public const uint HotkeyModCtrl = 0x0002;
    public const uint HotkeyModShift = 0x0004;

    public Dictionary<PowerProfileId, ProfileSettings> Profiles { get; set; } = CreateDefaultProfiles();

    public static AppConfig CreateDefault() => new();

    public static Dictionary<PowerProfileId, ProfileSettings> CreateDefaultProfiles() => new()
    {
        [PowerProfileId.PowerSaving] = new ProfileSettings
        {
            BoostMode = CpuBoostMode.Disabled,
            MinCpuPercent = 5,
            MaxCpuPercent = 75,
            RefreshRateHz = 60,
        },
        [PowerProfileId.Quiet] = new ProfileSettings
        {
            BoostMode = CpuBoostMode.Disabled,
            MinCpuPercent = 5,
            MaxCpuPercent = 100,
            RefreshRateHz = 144,
        },
        [PowerProfileId.Entertainment] = new ProfileSettings
        {
            BoostMode = CpuBoostMode.EfficientEnabled,
            MinCpuPercent = 5,
            MaxCpuPercent = 100,
            RefreshRateHz = 144,
        },
        [PowerProfileId.Performance] = new ProfileSettings
        {
            BoostMode = CpuBoostMode.Enabled,
            MinCpuPercent = 5,
            MaxCpuPercent = 100,
            RefreshRateHz = 144,
        },
    };

    public ProfileSettings GetProfile(PowerProfileId id)
    {
        if (!Profiles.TryGetValue(id, out ProfileSettings? settings) || settings is null)
        {
            settings = CreateDefaultProfiles()[id];
            Profiles[id] = settings;
        }
        settings.Normalize();
        return settings;
    }

    public PowerProfileId GetProfileForPowerSource(bool isOnAc) =>
        isOnAc ? LastAcProfile : LastDcProfile;

    public void RememberProfileForPowerSource(bool isOnAc, PowerProfileId id)
    {
        if (isOnAc)
        {
            LastAcProfile = id;
        }
        else
        {
            LastDcProfile = id;
        }
    }

    public void Normalize()
    {
        if (!Enum.IsDefined(LastAcProfile)) LastAcProfile = PowerProfileId.Quiet;
        if (!Enum.IsDefined(LastDcProfile)) LastDcProfile = PowerProfileId.PowerSaving;
        if (!Enum.IsDefined(FanMode)) FanMode = FanMode.Auto;
        if (!Enum.IsDefined(KeyboardMode)) KeyboardMode = KeyboardLightingMode.Static;
        if (!Enum.IsDefined(KeyboardSpeed)) KeyboardSpeed = KeyboardEffectSpeed.Medium;
        if (!Enum.IsDefined(BatteryBacklight)) BatteryBacklight = BatteryBacklightBehavior.Keep;
        if (!Enum.IsDefined(Theme)) Theme = AppTheme.Dark;
        FanOffsetPercent = Math.Clamp(FanOffsetPercent, 0, 100);

        CustomCpuCurve = FanSafetyGuard.SanitizeCurve(CustomCpuCurve);
        CustomGpuCurve = FanSafetyGuard.SanitizeCurve(CustomGpuCurve);

        var (flexiStart, flexiStop) = DeviceCommandMap.NormalizeFlexiThresholds(FlexiCustomStartPercent, FlexiCustomStopPercent);
        FlexiCustomStartPercent = flexiStart;
        FlexiCustomStopPercent = flexiStop;
        KeyboardSleepSeconds = KeyboardSleepSeconds <= 0 ? 0 : Math.Clamp(KeyboardSleepSeconds, 5, 3600);
        CustomKeyboardColors = NormalizeCustomColors(CustomKeyboardColors);

        if (!IsValidHotkey(HotkeyModifiers, HotkeyVirtualKey))
        {
            HotkeyModifiers = HotkeyModCtrl | HotkeyModAlt;
            HotkeyVirtualKey = 0x50;
        }

        Profiles ??= CreateDefaultProfiles();
        var defaults = CreateDefaultProfiles();
        foreach (var (id, def) in defaults)
        {
            if (!Profiles.TryGetValue(id, out ProfileSettings? existing) || existing is null)
            {
                Profiles[id] = def;
            }
            else
            {
                existing.Normalize();
            }
        }
    }

    public static AppConfig Load(string? path = null)
    {
        string filePath = path ?? DefaultConfigPath;
        if (!File.Exists(filePath))
        {
            return CreateDefault();
        }

        try
        {
            string json = File.ReadAllText(filePath);
            AppConfig? loaded = JsonSerializer.Deserialize<AppConfig>(json, JsonOptions);
            if (loaded is null)
            {
                return CreateDefault();
            }

            loaded.Normalize();
            return loaded;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return CreateDefault();
        }
    }

    public void Save(string? path = null)
    {
        Normalize();
        string filePath = path ?? DefaultConfigPath;
        string? dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        string tempPath = filePath + ".tmp";
        string json = JsonSerializer.Serialize(this, JsonOptions);
        File.WriteAllText(tempPath, json);
        File.Move(tempPath, filePath, overwrite: true);
    }

    public static bool IsValidHotkey(uint modifiers, uint vk)
    {
        uint allowedMods = modifiers & (HotkeyModAlt | HotkeyModCtrl | HotkeyModShift);
        if (allowedMods == 0) return false; // Always require at least one modifier so normal typing/gaming keys are never hijacked.

        bool isAlphaNum = (vk is >= 0x30 and <= 0x39) || (vk is >= 0x41 and <= 0x5A);
        bool isFunction = vk is >= 0x70 and <= 0x7B; // F1..F12
        return isAlphaNum || isFunction;
    }

    public static string FormatHotkey(uint modifiers, uint vk)
    {
        var parts = new List<string>(4);
        if ((modifiers & HotkeyModCtrl) != 0) parts.Add("Ctrl");
        if ((modifiers & HotkeyModAlt) != 0) parts.Add("Alt");
        if ((modifiers & HotkeyModShift) != 0) parts.Add("Shift");

        string keyName = vk switch
        {
            >= 0x70 and <= 0x7B => $"F{vk - 0x6F}",
            >= 0x30 and <= 0x39 => ((char)vk).ToString(),
            >= 0x41 and <= 0x5A => ((char)vk).ToString(),
            _ => $"0x{vk:X2}",
        };
        parts.Add(keyName);
        return string.Join("+", parts);
    }

    public static PowerProfileId GetNextProfile(PowerProfileId current) => current switch
    {
        PowerProfileId.PowerSaving => PowerProfileId.Quiet,
        PowerProfileId.Quiet => PowerProfileId.Entertainment,
        PowerProfileId.Entertainment => PowerProfileId.Performance,
        PowerProfileId.Performance => PowerProfileId.PowerSaving,
        _ => PowerProfileId.Quiet,
    };

    public static AppTheme ResolveEffectiveTheme(AppTheme configured, bool windowsAppsUseLightTheme) =>
        configured == AppTheme.System
            ? (windowsAppsUseLightTheme ? AppTheme.Light : AppTheme.Dark)
            : configured;

    public static KeyboardLightingMode GetNextKeyboardMode(KeyboardLightingMode current) => current switch
    {
        KeyboardLightingMode.Static => KeyboardLightingMode.Breathe,
        KeyboardLightingMode.Breathe => KeyboardLightingMode.Rainbow,
        KeyboardLightingMode.Rainbow => KeyboardLightingMode.Ambient,
        KeyboardLightingMode.Ambient => KeyboardLightingMode.Static,
        _ => KeyboardLightingMode.Static,
    };

    /// <summary>
    /// Computes the keyboard backlight transition when AC/Battery power state changes.
    /// Returns null when no EC backlight change is needed.
    /// </summary>
    public static (bool Enabled, int Level)? ComputeBatteryBacklightTransition(
        BatteryBacklightBehavior behavior,
        bool isOnAc,
        bool currentEnabled,
        int currentLevel,
        ref int? savedAcLevel)
    {
        if (behavior == BatteryBacklightBehavior.Keep)
        {
            savedAcLevel = null;
            return null;
        }

        int curLvl = currentEnabled ? Math.Clamp(currentLevel, 1, 4) : 0;
        if (!isOnAc)
        {
            if (behavior == BatteryBacklightBehavior.TurnOff && curLvl > 0)
            {
                savedAcLevel ??= curLvl;
                return (false, 0);
            }
            if (behavior == BatteryBacklightBehavior.DimToLevel1 && curLvl > 1)
            {
                savedAcLevel ??= curLvl;
                return (true, 1);
            }
            return null;
        }

        if (savedAcLevel is int restore and >= 1 and <= 4)
        {
            savedAcLevel = null;
            if (curLvl < restore)
            {
                return (true, restore);
            }
        }
        return null;
    }

    public static bool TryParseHexColor(string? text, out byte r, out byte g, out byte b)
    {
        r = g = b = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        string s = text.Trim();
        if (s.StartsWith('#')) s = s[1..];
        if (s.Length != 6) return false;

        return byte.TryParse(s.AsSpan(0, 2), System.Globalization.NumberStyles.HexNumber, null, out r)
            && byte.TryParse(s.AsSpan(2, 2), System.Globalization.NumberStyles.HexNumber, null, out g)
            && byte.TryParse(s.AsSpan(4, 2), System.Globalization.NumberStyles.HexNumber, null, out b);
    }

    public static string FormatHexColor(byte r, byte g, byte b) => $"#{r:X2}{g:X2}{b:X2}";

    public static string[] SaveCustomColor(IEnumerable<string>? existing, string hex, int maxSlots = 6)
    {
        if (!TryParseHexColor(hex, out byte r, out byte g, out byte b))
        {
            return NormalizeCustomColors(existing, maxSlots);
        }

        string normalized = FormatHexColor(r, g, b);
        var list = new List<string>(maxSlots) { normalized };
        foreach (string c in NormalizeCustomColors(existing, maxSlots))
        {
            if (list.Count >= maxSlots) break;
            if (!c.Equals(normalized, StringComparison.OrdinalIgnoreCase))
            {
                list.Add(c);
            }
        }
        return [.. list];
    }

    private static string[] NormalizeCustomColors(IEnumerable<string>? colors, int maxSlots = 6)
    {
        var list = new List<string>(maxSlots);
        if (colors is not null)
        {
            foreach (string raw in colors)
            {
                if (list.Count >= maxSlots) break;
                if (TryParseHexColor(raw, out byte r, out byte g, out byte b))
                {
                    string norm = FormatHexColor(r, g, b);
                    if (!list.Contains(norm, StringComparer.OrdinalIgnoreCase))
                    {
                        list.Add(norm);
                    }
                }
            }
        }

        foreach (string def in DefaultCustomKeyboardColors())
        {
            if (list.Count >= maxSlots) break;
            if (!list.Contains(def, StringComparer.OrdinalIgnoreCase))
            {
                list.Add(def);
            }
        }

        return [.. list];
    }

    public static string GetDisplayName(PowerProfileId id) => id switch
    {
        PowerProfileId.PowerSaving => "Power Saving",
        PowerProfileId.Quiet => "Quiet",
        PowerProfileId.Entertainment => "Entertainment",
        PowerProfileId.Performance => "Performance",
        _ => id.ToString(),
    };

    public static string GetBoostDisplayName(CpuBoostMode mode) => mode switch
    {
        CpuBoostMode.Disabled => "Disabled (0)",
        CpuBoostMode.Enabled => "Enabled (1)",
        CpuBoostMode.Aggressive => "Aggressive (2)",
        CpuBoostMode.EfficientEnabled => "Efficient Enabled (3)",
        CpuBoostMode.EfficientAggressive => "Efficient Aggressive (4)",
        _ => ((int)mode).ToString(),
    };

    /// <summary>
    /// Formats compact non-Auto fan status badge text for popup header & tray tooltip; returns empty when Auto + 0%.
    /// </summary>
    public static string FormatFanStatusBadge(FanMode mode, int offsetPercent)
    {
        int offset = Math.Clamp(offsetPercent, 0, 100);
        if (mode == FanMode.Max)
        {
            return offset > 0 ? $"Max +{offset}%" : "Fan Max";
        }
        if (mode == FanMode.Custom)
        {
            return offset > 0 ? $"Custom +{offset}%" : "Custom";
        }
        return offset > 0 ? $"Fan +{offset}%" : string.Empty;
    }

    /// <summary>
    /// Formats a tray tooltip string guaranteed to stay within Windows NotifyIcon.Text's 63-character limit.
    /// </summary>
    public static string FormatTrayTooltip(
        PowerProfileId activeProfile,
        bool isOnAc,
        int currentHz,
        FanMode fanMode,
        int fanOffsetPercent,
        int? cpuTempC = null)
    {
        string modeName = GetDisplayName(activeProfile);
        string tempPart = cpuTempC is int c and > 0 ? $" {c}°C" : string.Empty;
        string src = isOnAc ? "AC" : "Bat";
        string fanPart = FormatFanStatusBadge(fanMode, fanOffsetPercent);
        string details = string.IsNullOrEmpty(fanPart)
            ? $"{src}, {currentHz}Hz"
            : $"{src}, {currentHz}Hz, {fanPart}";

        string full = $"CCCAA7P • {modeName}{tempPart} ({details})";
        return full.Length <= 63 ? full : full[..63];
    }
}
