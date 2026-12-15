using System.Globalization;
using Avalonia.Data.Converters;
using Avalonia.Media;
using CubeLauncher.App.Services;
using CubeLauncher.Core;

namespace CubeLauncher.App.Views;

public sealed class StringInitialConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is string { Length: > 0 } s ? s[..1].ToUpperInvariant() : "?";

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class InstanceLoaderConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is GameInstance i
            ? i.Loader is "无" or "" ? "原版" : $"{i.Loader} {i.LoaderVersion}"
            : "";

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class InstanceLastLaunchConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is GameInstance { LastLaunchedAt: { } t }
            ? "最后启动 " + t.LocalDateTime.ToString("yyyy-MM-dd HH:mm")
            : "从未启动";

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class DownloadCountConverter : IValueConverter
{
    private static string Format(long n) => n switch
    {
        >= 100_000_000 => $"{n / 100_000_000.0:F2} 亿",
        >= 10_000 => $"{n / 10_000.0:F1} 万",
        _ => n.ToString("N0"),
    };

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value switch
        {
            long n => Format(n),
            int n => Format(n),
            _ => "0",
        };

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class ShortDateConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is DateTimeOffset d && d != default ? d.LocalDateTime.ToString("yyyy-MM-dd") : "";

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class BoolNegationConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is not true;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is not true;
}

/// <summary>true → 错误红；false → 次要灰。</summary>
public sealed class ErrorBrushConverter : IValueConverter
{
    private static readonly IBrush Error = new SolidColorBrush(Color.Parse("#E81123"));
    private static readonly IBrush Normal = new SolidColorBrush(Color.Parse("#CC888888"));

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is true ? Error : Normal;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>int 索引与字符串参数比较，供侧栏 Classes.selected 使用。</summary>
public sealed class IndexEqualsConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is int i && int.TryParse(parameter as string, out var p) && i == p;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>名称 → 稳定的占位底色，图标加载失败/未加载时区分不同条目。</summary>
public sealed class NameBrushConverter : IValueConverter
{
    private static readonly IBrush[] Palette =
        new[] { "#6F7BA8", "#5F6B8F", "#8A82B0", "#B0808C", "#6E8F8C", "#7A8798", "#A38F7E", "#7F93B5" }
            .Select(c => (IBrush)new SolidColorBrush(Color.Parse(c))).ToArray();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var s = value as string ?? "";
        var h = 17;
        foreach (var c in s) h = unchecked(h * 31 + c);
        return Palette[(h & int.MaxValue) % Palette.Length];
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>["1.16.5",…,"1.21.11"] → "1.16.5~1.21.11"；很多版本时只显示首尾。</summary>
public sealed class GameVersionRangeConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not IReadOnlyList<string> { Count: > 0 } v) return "全版本";
        return v.Count switch
        {
            1 => v[0],
            <= 3 => string.Join(", ", v),
            _ => $"{v[0]}~{v[^1]}",
        };
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>时间 → “39 天前 / 11 个月前 / 2 年前”。</summary>
public sealed class RelativeTimeConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not DateTimeOffset d || d == default) return "";
        var span = DateTimeOffset.UtcNow - d;
        if (span.TotalMinutes < 1) return "刚刚";
        if (span.TotalHours < 1) return $"{(int)span.TotalMinutes} 分钟前";
        if (span.TotalDays < 1) return $"{(int)span.TotalHours} 小时前";
        if (span.TotalDays < 60) return $"{(int)span.TotalDays} 天前";
        if (span.TotalDays < 365) return $"{(int)(span.TotalDays / 30)} 个月前";
        return $"{(int)(span.TotalDays / 365)} 年前";
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>"Fabric" → "Fabric"，"neoforge" → "NeoForge"：加载器标签的显示名。</summary>
public sealed class LoaderDisplayConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        (value as string)?.ToLowerInvariant() switch
        {
            "fabric" => "Fabric",
            "quilt" => "Quilt",
            "forge" => "Forge",
            "neoforge" => "NeoForge",
            var other => other ?? "",
        };

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>数量 → 是否非 0；ConverterParameter=invert 时取反（空状态用）。</summary>
public sealed class CountToBoolConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var any = value is int n && n > 0;
        return parameter as string == "invert" ? !any : any;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>Mojang 清单里的 type → 中文标签。</summary>
public sealed class ManifestTypeConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        (value as string) switch
        {
            "release" => "正式版",
            "snapshot" => "快照",
            "old_beta" => "远古 Beta",
            "old_alpha" => "远古 Alpha",
            var other => other ?? "",
        };

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>ISO 时间字符串 → yyyy-MM-dd。</summary>
public sealed class IsoDateConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is string s && DateTimeOffset.TryParse(s, out var d) ? d.LocalDateTime.ToString("yyyy-MM-dd") : "";

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>true → 启用中；false → 已停用（实例内容列表的状态标签）。</summary>
public sealed class EnabledTextConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is true ? "启用中" : "已停用";

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
