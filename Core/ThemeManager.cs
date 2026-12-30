using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace TailscaleRouteManager.Core;

public sealed class ThemePreset
{
    public ThemePreset(string name, string hex)
    {
        Name = name;
        Hex = hex;
    }

    public string Name { get; }
    public string Hex { get; }
}

/// <summary>界面深浅模式。</summary>
public enum ThemeMode
{
    Light,
    Dark,
}

/// <summary>保存的主题配置：深浅模式 + 强调色。</summary>
public sealed class ThemeSettings
{
    public ThemeSettings(string mode, string accent)
    {
        Mode = mode;
        Accent = accent;
    }

    /// <summary>system / light / dark</summary>
    public string Mode { get; }

    /// <summary>system / #RRGGBB</summary>
    public string Accent { get; }
}

/// <summary>
/// 整体主题管理：浅色 / 深色 / 跟随系统 三种主色调（底色、卡片、文字、控件表面、状态色）
/// 以及强调色。所有配色都写进资源字典，界面统一用 DynamicResource 引用，运行期即可整套换肤。
/// </summary>
public static class ThemeManager
{
    public const string FollowSystem = "system";
    public const string ModeLight = "light";
    public const string ModeDark = "dark";

    public static readonly Color DefaultAccent = Color.FromRgb(0x25, 0x63, 0xEB);

    public static readonly IList<ThemePreset> Presets = new List<ThemePreset>
    {
        new ThemePreset("蓝", "#2563EB"),
        new ThemePreset("靛蓝", "#4F46E5"),
        new ThemePreset("紫", "#7E22CE"),
        new ThemePreset("粉", "#DB2777"),
        new ThemePreset("红", "#DC2626"),
        new ThemePreset("橙", "#EA580C"),
        new ThemePreset("琥珀", "#B45309"),
        new ThemePreset("绿（Windows 默认）", "#107C10"),
        new ThemePreset("青绿", "#0E9F6E"),
        new ThemePreset("青", "#0891B2"),
        new ThemePreset("石板灰", "#475569"),
    };

    private static readonly string SettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "TailscaleRouteManager", "settings.ini");

    /// <summary>配置文件路径（%APPDATA%\TailscaleRouteManager\settings.ini）。</summary>
    public static string SettingsFilePath => SettingsPath;

    /// <summary>当前模式设置：system / light / dark</summary>
    public static string CurrentModeSetting { get; private set; } = FollowSystem;

    /// <summary>当前实际生效的深浅模式</summary>
    public static ThemeMode CurrentMode { get; private set; } = ThemeMode.Light;

    /// <summary>当前强调色设置：system 或 #RRGGBB</summary>
    public static string CurrentSetting { get; private set; } = FollowSystem;

    /// <summary>实际使用的强调色</summary>
    public static Color CurrentColor { get; private set; } = DefaultAccent;

    public static bool IsFollowingSystem => string.Equals(CurrentSetting, FollowSystem, StringComparison.OrdinalIgnoreCase);

    public static bool IsSystemMode => string.Equals(CurrentModeSetting, FollowSystem, StringComparison.OrdinalIgnoreCase);

    /// <summary>“浅色” / “深色”</summary>
    public static string ModeText => CurrentMode == ThemeMode.Dark ? "深色" : "浅色";

    public static event EventHandler Changed;

    /// <summary>读取保存的配置（mode= / accent=，缺项回落到跟随系统）。</summary>
    public static ThemeSettings LoadSettings()
    {
        var mode = FollowSystem;
        var accent = FollowSystem;
        try
        {
            if (File.Exists(SettingsPath))
            {
                foreach (var line in File.ReadAllLines(SettingsPath))
                {
                    var text = line.Trim();
                    if (text.Length == 0) continue;
                    if (text.StartsWith(";", StringComparison.Ordinal)) continue;
                    if (text.StartsWith("#", StringComparison.Ordinal) && text.IndexOf('=') < 0) continue;
                    var idx = text.IndexOf('=');
                    if (idx <= 0) continue;
                    var key = text.Substring(0, idx).Trim();
                    var value = text.Substring(idx + 1).Trim();
                    if (string.Equals(key, "mode", StringComparison.OrdinalIgnoreCase))
                    {
                        if (!string.IsNullOrWhiteSpace(value)) mode = value;
                    }
                    else if (string.Equals(key, "accent", StringComparison.OrdinalIgnoreCase))
                    {
                        if (!string.IsNullOrWhiteSpace(value)) accent = value;
                    }
                }
            }
        }
        catch
        {
            // 读配置失败就用默认
        }
        return new ThemeSettings(mode, accent);
    }

    /// <summary>应用整套主题：mode（system/light/dark）+ accent（system/#RRGGBB）。</summary>
    public static void Apply(string modeSetting, string accentSetting, bool persist = true)
    {
        var mode = ResolveMode(modeSetting);
        var modeSettingNormalized = NormalizeMode(modeSetting);

        if (mode == ThemeMode.Dark)
        {
            WriteBrush("AppBackgroundBrush", "#0E1524");
            WriteBrush("CardBrush", "#162032");
            WriteBrush("CardBorderBrush", "#26344A");
            WriteBrush("RowBrush", "#1B2739");
            WriteBrush("RowBorderBrush", "#2A3A52");
            WriteBrush("StatusBarBrush", "#0B1220");

            WriteBrush("TextPrimaryBrush", "#E7EEF9");
            WriteBrush("TextSecondaryBrush", "#A7B6CD");
            WriteBrush("TextMutedBrush", "#7F8FA8");

            WriteBrush("ControlBrush", "#1E2A3D");
            WriteBrush("ControlHoverBrush", "#24344A");
            WriteBrush("ControlPressedBrush", "#2C3E58");
            WriteBrush("SwitchTrackBrush", "#3A4A63");
            WriteBrush("SwitchThumbBrush", "#E7EEF9");
            WriteBrush("ScrollThumbBrush", "#46587A");

            WriteBrush("LogSurfaceBrush", "#111A28");
            WriteBrush("LogTextBrush", "#C3D1E4");

            WriteBrush("SuccessBrush", "#3DDC97");
            WriteBrush("WarnBrush", "#F5B36B");
            WriteBrush("DangerBrush", "#FF7B72");

            WriteBrush("BadgeOkBackgroundBrush", "#12352A");
            WriteBrush("BadgeOkTextBrush", "#6FE0AC");
            WriteBrush("BadgeWaitBackgroundBrush", "#3A2C12");
            WriteBrush("BadgeWaitTextBrush", "#F2C078");
            WriteBrush("BadgeOffBackgroundBrush", "#232F42");
            WriteBrush("BadgeOffTextBrush", "#9FAEC4");

            WriteBrush("NoticeBackgroundBrush", "#2A2113");
            WriteBrush("NoticeBorderBrush", "#4A3A20");
            WriteBrush("NoticeTextBrush", "#F0C078");
        }
        else
        {
            WriteBrush("AppBackgroundBrush", "#F4F6F9");
            WriteBrush("CardBrush", "#FFFFFF");
            WriteBrush("CardBorderBrush", "#E3E8EF");
            WriteBrush("RowBrush", "#F8FAFC");
            WriteBrush("RowBorderBrush", "#EDF0F4");
            WriteBrush("StatusBarBrush", "#EAEEF4");

            WriteBrush("TextPrimaryBrush", "#101828");
            WriteBrush("TextSecondaryBrush", "#667085");
            WriteBrush("TextMutedBrush", "#98A2B3");

            WriteBrush("ControlBrush", "#FFFFFF");
            WriteBrush("ControlHoverBrush", "#F2F4F7");
            WriteBrush("ControlPressedBrush", "#E4E7EC");
            WriteBrush("SwitchTrackBrush", "#D0D5DD");
            WriteBrush("SwitchThumbBrush", "#FFFFFF");
            WriteBrush("ScrollThumbBrush", "#C6CEDB");

            WriteBrush("LogSurfaceBrush", "#FAFBFC");
            WriteBrush("LogTextBrush", "#344054");

            WriteBrush("SuccessBrush", "#079455");
            WriteBrush("WarnBrush", "#B54708");
            WriteBrush("DangerBrush", "#D92D20");

            WriteBrush("BadgeOkBackgroundBrush", "#E7F6EE");
            WriteBrush("BadgeOkTextBrush", "#0B7A45");
            WriteBrush("BadgeWaitBackgroundBrush", "#FDF3DA");
            WriteBrush("BadgeWaitTextBrush", "#9A6400");
            WriteBrush("BadgeOffBackgroundBrush", "#F1F3F7");
            WriteBrush("BadgeOffTextBrush", "#5C6470");

            WriteBrush("NoticeBackgroundBrush", "#FFF6E5");
            WriteBrush("NoticeBorderBrush", "#F5D9A8");
            WriteBrush("NoticeTextBrush", "#8A5A00");
        }

        CurrentMode = mode;
        CurrentModeSetting = modeSettingNormalized;

        var normalized = string.IsNullOrWhiteSpace(accentSetting) ? FollowSystem : accentSetting.Trim();
        Color color;
        if (string.Equals(normalized, FollowSystem, StringComparison.OrdinalIgnoreCase))
        {
            color = ReadSystemAccent() ?? DefaultAccent;
            CurrentSetting = FollowSystem;
        }
        else
        {
            Color parsed;
            if (!TryParseHex(normalized, out parsed))
            {
                color = ReadSystemAccent() ?? DefaultAccent;
                CurrentSetting = FollowSystem;
            }
            else
            {
                color = parsed;
                CurrentSetting = normalized;
            }
        }

        CurrentColor = color;
        WriteAccentBrushes(color, mode);

        if (persist) Save(CurrentModeSetting, CurrentSetting);

        var handler = Changed;
        if (handler != null) handler(null, EventArgs.Empty);
    }

    /// <summary>只换强调色（保持当前深浅模式）。</summary>
    public static void ApplyAccent(string setting, bool persist = true)
        => Apply(CurrentModeSetting, setting, persist);

    /// <summary>只换深浅模式（保持当前强调色）。</summary>
    public static void ApplyMode(string modeSetting, bool persist = true)
        => Apply(modeSetting, CurrentSetting, persist);

    public static string NormalizeMode(string modeSetting)
    {
        var text = string.IsNullOrWhiteSpace(modeSetting) ? FollowSystem : modeSetting.Trim();
        if (string.Equals(text, FollowSystem, StringComparison.OrdinalIgnoreCase)) return FollowSystem;
        if (string.Equals(text, ModeLight, StringComparison.OrdinalIgnoreCase)) return ModeLight;
        if (string.Equals(text, ModeDark, StringComparison.OrdinalIgnoreCase)) return ModeDark;
        if (string.Equals(text, "浅色", StringComparison.Ordinal)) return ModeLight;
        if (string.Equals(text, "深色", StringComparison.Ordinal)) return ModeDark;
        return FollowSystem;
    }

    /// <summary>把模式设置解析成实际深浅；system 时读 Windows“应用模式”。</summary>
    public static ThemeMode ResolveMode(string modeSetting)
    {
        var normalized = NormalizeMode(modeSetting);
        if (string.Equals(normalized, ModeLight, StringComparison.OrdinalIgnoreCase)) return ThemeMode.Light;
        if (string.Equals(normalized, ModeDark, StringComparison.OrdinalIgnoreCase)) return ThemeMode.Dark;
        return SystemUsesDarkAppTheme() ? ThemeMode.Dark : ThemeMode.Light;
    }

    /// <summary>读取 Windows 应用主题（HKCU\...\Themes\Personalize\AppsUseLightTheme，0=深色）。</summary>
    public static bool SystemUsesDarkAppTheme()
    {
        try
        {
            using (var key = Registry.CurrentUser.OpenSubKey(
                       @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", false))
            {
                if (key == null) return false;
                var raw = key.GetValue("AppsUseLightTheme");
                if (raw == null) return false;
                var value = Convert.ToInt32(raw, CultureInfo.InvariantCulture);
                return value == 0;
            }
        }
        catch
        {
            return false;
        }
    }

    public static string ToHex(Color color)
        => string.Format(CultureInfo.InvariantCulture, "#{0:X2}{1:X2}{2:X2}", color.R, color.G, color.B);

    public static bool TryParseHex(string text, out Color color)
    {
        color = DefaultAccent;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var hex = text.Trim().TrimStart('#');
        if (hex.Length != 6 && hex.Length != 8) return false;
        int value;
        if (!int.TryParse(hex.Length == 8 ? hex.Substring(2) : hex, NumberStyles.HexNumber,
                CultureInfo.InvariantCulture, out value)) return false;

        var r = (byte)((value >> 16) & 0xFF);
        var g = (byte)((value >> 8) & 0xFF);
        var b = (byte)(value & 0xFF);
        color = Color.FromRgb(r, g, b);
        return true;
    }

    /// <summary>读取 Windows 强调色（HKCU\Software\Microsoft\Windows\DWM\AccentColor 等）。</summary>
    public static Color? ReadSystemAccent()
    {
        try
        {
            using (var dwm = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\DWM", false))
            {
                var color = ReadColorValue(dwm, "AccentColor");
                if (color.HasValue) return color;

                color = ReadColorValue(dwm, "ColorizationColor");
                if (color.HasValue) return color;
            }

            using (var accent = Registry.CurrentUser.OpenSubKey(
                       @"Software\Microsoft\Windows\CurrentVersion\Explorer\Accent", false))
            {
                var color = ReadColorValue(accent, "AccentColorMenu");
                if (color.HasValue) return color;
            }
        }
        catch
        {
            // 读不到就用默认蓝
        }
        return null;
    }

    private static Color? ReadColorValue(RegistryKey key, string name)
    {
        if (key == null) return null;
        var raw = key.GetValue(name);
        if (raw == null) return null;

        uint value;
        try
        {
            value = unchecked((uint)Convert.ToInt32(raw, CultureInfo.InvariantCulture));
        }
        catch
        {
            return null;
        }

        if (value == 0) return null;

        var r = (byte)((value >> 16) & 0xFF);
        var g = (byte)((value >> 8) & 0xFF);
        var b = (byte)(value & 0xFF);
        if (r == g && g == b) return null;   // 纯灰视为无效（系统未设强调色）
        return Color.FromRgb(r, g, b);
    }

    private static void WriteAccentBrushes(Color accent, ThemeMode mode)
    {
        SetBrush("AccentBrush", accent);
        SetBrush("AccentHoverBrush", mode == ThemeMode.Dark ? Tint(accent, 0.16) : Shade(accent, 0.88));
        SetBrush("AccentInkBrush", mode == ThemeMode.Dark ? EnsureReadableOnDark(accent) : EnsureReadable(accent));
        SetBrush("AccentOnBrush", Luminance(accent) > 0.62 ? Color.FromRgb(0x10, 0x18, 0x28) : Colors.White);
        SetBrush("AccentSoftBrush", Color.FromArgb(0x22, accent.R, accent.G, accent.B));
    }

    private static void WriteBrush(string key, string hex)
    {
        Color color;
        if (TryParseHex(hex, out color)) SetBrush(key, color);
    }

    private static void SetBrush(string key, Color color)
    {
        var app = Application.Current;
        if (app == null) return;

        var existing = app.Resources[key] as SolidColorBrush;
        if (existing != null && !existing.IsFrozen)
        {
            existing.Color = color;
            return;
        }
        app.Resources[key] = new SolidColorBrush(color);
    }

    private static void Save(string mode, string accent)
    {
        try
        {
            var dir = Path.GetDirectoryName(SettingsPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(SettingsPath,
                "mode=" + mode + Environment.NewLine + "accent=" + accent + Environment.NewLine);
        }
        catch
        {
            // 保存失败不影响使用
        }
    }

    private static double Luminance(Color color)
        => (0.2126 * color.R + 0.7152 * color.G + 0.0722 * color.B) / 255.0;

    private static Color Shade(Color color, double factor)
        => Color.FromRgb(
            (byte)Math.Round(color.R * factor),
            (byte)Math.Round(color.G * factor),
            (byte)Math.Round(color.B * factor));

    /// <summary>往白色方向提亮（深色主题下强调色文字需要更亮）。</summary>
    private static Color Tint(Color color, double factor)
        => Color.FromRgb(
            (byte)Math.Round(color.R + (255 - color.R) * factor),
            (byte)Math.Round(color.G + (255 - color.G) * factor),
            (byte)Math.Round(color.B + (255 - color.B) * factor));

    /// <summary>浅色主题：色值太浅时逐步加深，保证作为文字色可读。</summary>
    private static Color EnsureReadable(Color color)
    {
        var result = color;
        var guard = 0;
        while (Luminance(result) > 0.42 && guard++ < 8) result = Shade(result, 0.86);
        return result;
    }

    /// <summary>深色主题：色值太深时逐步提亮，保证作为文字色可读。</summary>
    private static Color EnsureReadableOnDark(Color color)
    {
        var result = color;
        var guard = 0;
        while (Luminance(result) < 0.55 && guard++ < 8) result = Tint(result, 0.18);
        return result;
    }
}
