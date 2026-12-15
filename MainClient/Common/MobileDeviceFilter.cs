using Newtonsoft.Json.Linq;
using System;
using System.Globalization;
using System.Text.RegularExpressions;

namespace MainClient.Common;

internal static partial class MobileDeviceFilter
{
    // 匹配连写的 iPad、MatePad、ZFold 等名称，避免将 Coolpad 品牌本身识别为平板。
    [GeneratedRegex(@"(?<!cool)pad|tablet|\b(?:galaxy\s*)?tab(?:\b|\d)|平板|fold|flip|pocket|折叠|摺疊|折疊|翻盖|翻蓋|\bSM-(?:F[79]|[TXP]\d)\d{2}|\bMate\s*X[st]?\d*\b|\bFind\s*N\d",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ExcludedDevice();

    private static bool Matches(JToken value) =>
        value?.Type == JTokenType.String && ExcludedDevice().IsMatch((string)value);

    private static bool Enabled(JToken value) => value?.ToString() is string text &&
        (text == "1" || text.Equals("true", StringComparison.OrdinalIgnoreCase));

    internal static string RejectionReason(OSType os, JObject device)
    {
        if (os is not (OSType.ANDROID or OSType.IOS)) return null;
        if (Matches(device["name"]) || Matches(device["model"]) || Matches(device["deviceType"]) ||
            Matches(device["formFactor"]) || Matches(device["ua"]) || Enabled(device["isTablet"]) ||
            Enabled(device["isFoldable"]) || Enabled(device["is_tablet"]) || Enabled(device["is_foldable"]))
            return "平板或折叠屏";
        if (int.TryParse(device["sw"]?.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var width) &&
            int.TryParse(device["sh"]?.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var height) &&
            height > 0 && width > height)
            return "屏幕宽度大于高度";
        return null;
    }
}
