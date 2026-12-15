namespace CefClient.Common
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Text;
    using System.Text.RegularExpressions;

    public enum DeviceSystemType
    {
        Android = 1,
        IOS = 2,
        Windows = 3
    }

    public enum DeviceKind
    {
        Unknown = 0,
        Phone = 1,
        Tablet = 2,
        Desktop = 3
    }

    public sealed class DeviceViewportResult
    {
        public DeviceSystemType SystemType { get; set; }
        public DeviceKind Kind { get; set; }

        public string ProfileName { get; set; }

        // 物理分辨率
        public int ScreenWidth { get; set; }
        public int ScreenHeight { get; set; }

        // Android/iOS CSS screen 尺寸。
        // Windows 当前仍沿用原逻辑，暂不处理。
        public int CssScreenWidth { get; set; }
        public int CssScreenHeight { get; set; }

        // 浏览器真正可用的 viewport CSS 尺寸
        public int ViewportWidth { get; set; }
        public int ViewportHeight { get; set; }

        // Android 浏览器/系统 UI 占用高度（CSS px / dp 语义）
        // 非 Android 默认保持 0。
        public int StatusBarHeight { get; set; }
        public int NavigationBarHeight { get; set; }
        public int BrowserToolbarHeight { get; set; }

        public float DeviceScaleFactor { get; set; }

        public double DprX { get; set; }
        public double DprY { get; set; }

        public bool Mobile { get; set; }

        public bool IsExactModelMatch { get; set; }
        public bool IsExactResolutionMatch { get; set; }
        public bool IsFallback { get; set; }

        public double Score { get; set; }

        public override string ToString()
        {
            return
                "System=" + SystemType +
                ", Kind=" + Kind +
                ", Profile=" + ProfileName +
                ", Screen=" + ScreenWidth + "x" + ScreenHeight +
                ", CssScreen=" + CssScreenWidth + "x" + CssScreenHeight +
                ", Viewport=" + ViewportWidth + "x" + ViewportHeight +
                ", StatusBar=" + StatusBarHeight +
                ", NavigationBar=" + NavigationBarHeight +
                ", BrowserToolbar=" + BrowserToolbarHeight +
                ", DPR=" + DeviceScaleFactor.ToString("F3") +
                ", DprX=" + DprX.ToString("F4") +
                ", DprY=" + DprY.ToString("F4") +
                ", Mobile=" + Mobile +
                ", ExactModel=" + IsExactModelMatch +
                ", ExactResolution=" + IsExactResolutionMatch +
                ", Fallback=" + IsFallback +
                ", Score=" + Score.ToString("F6");
        }
    }

    internal sealed class DeviceProfile
    {
        public DeviceSystemType SystemType;
        public DeviceKind Kind;
        public string Name;

        public int ScreenWidth;
        public int ScreenHeight;

        public int ViewportWidth;
        public int ViewportHeight;

        public float DeviceScaleFactor;

        public DeviceProfile(
            DeviceSystemType systemType,
            DeviceKind kind,
            string name,
            int screenWidth,
            int screenHeight,
            int viewportWidth,
            int viewportHeight,
            float deviceScaleFactor)
        {
            SystemType = systemType;
            Kind = kind;
            Name = name;
            ScreenWidth = screenWidth;
            ScreenHeight = screenHeight;
            ViewportWidth = viewportWidth;
            ViewportHeight = viewportHeight;
            DeviceScaleFactor = deviceScaleFactor;
        }
    }

    public static class DeviceViewportMatcher
    {
        private static readonly List<DeviceProfile> IOSProfiles = new List<DeviceProfile>();
        private static readonly Dictionary<string, DeviceProfile> IOSModelMap =
            new Dictionary<string, DeviceProfile>(StringComparer.OrdinalIgnoreCase);

        private static readonly List<DeviceProfile> AndroidProfiles = new List<DeviceProfile>();
        private static readonly List<DeviceProfile> WindowsProfiles = new List<DeviceProfile>();

        static DeviceViewportMatcher()
        {
            InitIOS();
            InitAndroid();
            InitWindows();
        }

        /// <summary>
        /// 统一入口。
        /// sw/sh 必传。
        /// modelName 可选。
        /// systemType 必传。
        /// </summary>
        public static DeviceViewportResult Match(
            int sw,
            int sh,
            DeviceSystemType systemType,
            string modelName = null,
            string make = null,
            string ua = null)
        {
            if (sw <= 0 || sh <= 0)
                throw new ArgumentOutOfRangeException("sw/sh", "sw 和 sh 必须大于 0");

            if (systemType == DeviceSystemType.IOS)
            {
                if (!string.IsNullOrWhiteSpace(modelName))
                {
                    DeviceViewportResult byName = MatchIOSByName(sw, sh, modelName);
                    if (byName != null)
                        return byName;
                }

                return MatchByResolution(sw, sh, IOSProfiles, systemType);
            }

            if (systemType == DeviceSystemType.Android)
            {
                return MatchAndroid(sw, sh, make, modelName, ua);
            }

            if (systemType == DeviceSystemType.Windows)
            {
                return MatchByResolution(sw, sh, WindowsProfiles, systemType);
            }

            return BuildFallback(sw, sh, systemType);
        }

        public static DeviceViewportResult Match(
            int sw,
            int sh,
            DeviceSystemType systemType)
        {
            return Match(sw, sh, systemType, null);
        }

        private static DeviceViewportResult MatchIOSByName(int sw, int sh, string modelName)
        {
            string key = NormalizeName(modelName);

            DeviceProfile profile;
            if (!IOSModelMap.TryGetValue(key, out profile))
                return null;

            DeviceViewportResult result = BuildResult(profile, sw, sh);
            result.IsExactModelMatch = true;

            int inputW = Math.Min(sw, sh);
            int inputH = Math.Max(sw, sh);

            result.IsExactResolutionMatch =
                profile.ScreenWidth == inputW &&
                profile.ScreenHeight == inputH;

            // iOS 有机型名时，以机型数据为准
            result.ScreenWidth = profile.ScreenWidth;
            result.ScreenHeight = profile.ScreenHeight;
            result.ViewportWidth = profile.ViewportWidth;
            result.ViewportHeight = profile.ViewportHeight;
            result.DeviceScaleFactor = profile.DeviceScaleFactor;
            result.DprX = (double)profile.ScreenWidth / profile.ViewportWidth;
            result.DprY = (double)profile.ScreenHeight / profile.ViewportHeight;

            return result;
        }

        private static DeviceViewportResult MatchByResolution(
            int sw,
            int sh,
            List<DeviceProfile> profiles,
            DeviceSystemType systemType)
        {
            if (profiles == null || profiles.Count == 0)
                return BuildFallback(sw, sh, systemType);

            int inputW;
            int inputH;

            if (systemType == DeviceSystemType.Windows)
            {
                inputW = Math.Max(sw, sh);
                inputH = Math.Min(sw, sh);
            }
            else
            {
                inputW = Math.Min(sw, sh);
                inputH = Math.Max(sw, sh);
            }

            DeviceViewportResult best = null;

            for (int i = 0; i < profiles.Count; i++)
            {
                DeviceProfile p = profiles[i];

                double score = GetResolutionScore(inputW, inputH, p);

                DeviceViewportResult result = BuildResult(p, inputW, inputH);
                result.Score = score;

                result.IsExactResolutionMatch =
                    p.ScreenWidth == inputW &&
                    p.ScreenHeight == inputH;

                if (result.IsExactResolutionMatch)
                {
                    result.Score = 0.0;
                    return result;
                }

                if (best == null || result.Score < best.Score)
                    best = result;
            }

            if (best != null)
                return best;

            return BuildFallback(sw, sh, systemType);
        }

        private static double GetResolutionScore(int inputW, int inputH, DeviceProfile p)
        {
            double widthDiff = Math.Abs((double)inputW - p.ScreenWidth) / p.ScreenWidth;
            double heightDiff = Math.Abs((double)inputH - p.ScreenHeight) / p.ScreenHeight;

            double inputRatio = (double)inputH / inputW;
            double profileRatio = (double)p.ScreenHeight / p.ScreenWidth;
            double ratioDiff = Math.Abs(inputRatio - profileRatio);

            double score = 0.0;
            score += widthDiff * 10.0;
            score += heightDiff * 10.0;
            score += ratioDiff * 5.0;

            return score;
        }

        private static DeviceViewportResult BuildResult(DeviceProfile p, int inputScreenWidth, int inputScreenHeight)
        {
            double dprX = (double)p.ScreenWidth / p.ViewportWidth;
            double dprY = (double)p.ScreenHeight / p.ViewportHeight;

            return new DeviceViewportResult
            {
                SystemType = p.SystemType,
                Kind = p.Kind,
                ProfileName = p.Name,

                ScreenWidth = p.ScreenWidth,
                ScreenHeight = p.ScreenHeight,

                CssScreenWidth = p.ViewportWidth,
                CssScreenHeight = p.ViewportHeight,

                ViewportWidth = p.ViewportWidth,
                ViewportHeight = p.ViewportHeight,

                DeviceScaleFactor = p.DeviceScaleFactor,

                DprX = dprX,
                DprY = dprY,

                Mobile = p.Kind == DeviceKind.Phone || p.Kind == DeviceKind.Tablet,

                IsExactModelMatch = false,
                IsExactResolutionMatch =
                    p.ScreenWidth == inputScreenWidth &&
                    p.ScreenHeight == inputScreenHeight,

                IsFallback = false,
                Score = 0.0
            };
        }

        private static DeviceViewportResult BuildFallback(
            int sw,
            int sh,
            DeviceSystemType systemType)
        {
            int screenW;
            int screenH;

            if (systemType == DeviceSystemType.Windows)
            {
                screenW = Math.Max(sw, sh);
                screenH = Math.Min(sw, sh);
            }
            else
            {
                screenW = Math.Min(sw, sh);
                screenH = Math.Max(sw, sh);
            }

            if (systemType == DeviceSystemType.IOS)
            {
                float dpr = screenW <= 900 ? 2.0f : 3.0f;

                return new DeviceViewportResult
                {
                    SystemType = DeviceSystemType.IOS,
                    Kind = DeviceKind.Phone,
                    ProfileName = "iOS Fallback",

                    ScreenWidth = screenW,
                    ScreenHeight = screenH,

                    CssScreenWidth = (int)Math.Round(screenW / dpr, MidpointRounding.AwayFromZero),
                    CssScreenHeight = (int)Math.Round(screenH / dpr, MidpointRounding.AwayFromZero),

                    ViewportWidth = (int)Math.Round(screenW / dpr, MidpointRounding.AwayFromZero),
                    ViewportHeight = (int)Math.Round(screenH / dpr, MidpointRounding.AwayFromZero),

                    DeviceScaleFactor = dpr,

                    DprX = dpr,
                    DprY = dpr,

                    Mobile = true,

                    IsFallback = true,
                    Score = 9999.0
                };
            }

            if (systemType == DeviceSystemType.Android)
            {
                return MatchAndroidFallback(screenW, screenH, null, null, null);
            }

            // Windows fallback
            float windowsDpr = GuessWindowsDpr(screenW, screenH);
            int cssW = (int)Math.Round(screenW / windowsDpr, MidpointRounding.AwayFromZero);
            int cssH = (int)Math.Round(screenH / windowsDpr, MidpointRounding.AwayFromZero);

            return new DeviceViewportResult
            {
                SystemType = DeviceSystemType.Windows,
                Kind = DeviceKind.Desktop,
                ProfileName = "Windows Fallback",

                ScreenWidth = screenW,
                ScreenHeight = screenH,

                ViewportWidth = cssW,
                ViewportHeight = cssH,

                DeviceScaleFactor = windowsDpr,

                DprX = (double)screenW / cssW,
                DprY = (double)screenH / cssH,

                Mobile = false,

                IsFallback = true,
                Score = 9999.0
            };
        }

        private static readonly int[] AndroidCommonCssWidths =
        {
            320,
            360,
            384,
            390,
            393,
            400,
            411,
            412,
            420,
            427,
            432,
            448,
            450,
            480,
            512,
            540
        };

        // StatusBarHeight 表示当前布局真正需要扣掉的 Android 顶部 inset。
        // 0 代表 edge-to-edge / fullscreen / 当前浏览器环境不单独占用顶部高度。
        private static readonly int[] AndroidStatusBarHeightPool =
        {
            0, 0,
            24, 24, 24,
            28, 28, 28,
            32, 32
        };

        // NavigationBarHeight 表示底部系统导航 inset。
        // 48 主要保留给三键导航；0/24/28/32 用于手势/edge-to-edge 等情况。
        private static readonly int[] AndroidNavigationBarHeightPool =
        {
            0,
            24, 24, 24,
            28, 28, 28,
            32, 32,
            48
        };

        private static readonly int[] AndroidBrowserToolbarHeightPool =
        {
            48, 48,
            52, 52,
            56, 56, 56, 56, 56, 56
        };

        private static DeviceViewportResult MatchAndroid(
            int sw,
            int sh,
            string make,
            string model,
            string ua)
        {
            int screenW = Math.Min(sw, sh);
            int screenH = Math.Max(sw, sh);

            double ratio = (double)screenH / screenW;
            bool likelyTablet = screenW >= 1000 && ratio < 1.80;

            // 平板暂时继续使用原 AndroidProfile 数据，避免把手机 DPR 档位套到平板。
            if (likelyTablet)
            {
                List<DeviceProfile> tabletProfiles = AndroidProfiles
                    .FindAll(p => p.Kind == DeviceKind.Tablet);

                if (tabletProfiles.Count > 0)
                    return MatchByResolution(sw, sh, tabletProfiles, DeviceSystemType.Android);
            }

            float baseDpr = GetAndroidBaseDpr(screenW);
            int stableVariant = GetAndroidStableDprVariant(make, model, screenW, screenH);
            float[] candidates = BuildAndroidDprCandidates(baseDpr, stableVariant);

            DeviceViewportResult best = null;

            for (int i = 0; i < candidates.Length; i++)
            {
                DeviceViewportResult current = BuildAndroidCandidate(
                    screenW,
                    screenH,
                    candidates[i],
                    baseDpr,
                    i,
                    ua);

                if (current == null)
                    continue;

                if (best == null || current.Score < best.Score)
                    best = current;
            }

            if (best != null)
                return best;

            return MatchAndroidFallback(screenW, screenH, make, model, ua);
        }

        private static DeviceViewportResult BuildAndroidCandidate(
            int screenW,
            int screenH,
            float dpr,
            float baseDpr,
            int candidateOrder,
            string ua)
        {
            if (dpr < 1.75f || dpr > 3.75f)
                return null;

            int cssScreenW = (int)Math.Round(
                screenW / (double)dpr,
                MidpointRounding.AwayFromZero);

            int cssScreenH = (int)Math.Round(
                screenH / (double)dpr,
                MidpointRounding.AwayFromZero);

            cssScreenW = SnapAndroidCssWidth(cssScreenW);

            if (cssScreenW < 320 || cssScreenW > 560 ||
                cssScreenH < 600 || cssScreenH > 1350)
            {
                return null;
            }

            double dprX = (double)screenW / cssScreenW;
            double dprY = (double)screenH / cssScreenH;

            AndroidBrowserUiMetrics ui = GetStableAndroidBrowserUiMetrics(
                screenW,
                screenH,
                ua);

            int viewportH = cssScreenH
                            - ui.StatusBarHeight
                            - ui.NavigationBarHeight
                            - ui.BrowserToolbarHeight;

            if (viewportH < 1)
                return null;

            double score = 0.0;

            // X/Y 反推 DPR 尽量一致。
            score += Math.Abs(dprX - dprY) * 35.0;

            // 反推 DPR 与候选 DPR 尽量一致。
            score += Math.Abs(dprX - dpr) * 8.0;
            score += Math.Abs(dprY - dpr) * 8.0;

            // 不轻易跨出当前物理宽度所属的大档位。
            score += Math.Abs(dpr - baseDpr) * 1.5;

            // make+model 的稳定种子只负责同档位内优先级。
            score += candidateOrder * 0.40;

            // 常见 CSS width 只做弱辅助。
            int nearestDiff = AndroidCommonCssWidths.Min(x => Math.Abs(x - cssScreenW));
            score += nearestDiff * 0.002;

            return new DeviceViewportResult
            {
                SystemType = DeviceSystemType.Android,
                Kind = DeviceKind.Phone,
                ProfileName = "Android Dynamic DPR" + dpr.ToString("0.###"),

                ScreenWidth = screenW,
                ScreenHeight = screenH,

                CssScreenWidth = cssScreenW,
                CssScreenHeight = cssScreenH,

                ViewportWidth = cssScreenW,
                ViewportHeight = viewportH,

                StatusBarHeight = ui.StatusBarHeight,
                NavigationBarHeight = ui.NavigationBarHeight,
                BrowserToolbarHeight = ui.BrowserToolbarHeight,

                DeviceScaleFactor = dpr,

                // 注意：DPR 必须由物理 screen / CSS screen 反推，
                // 不能除以已经扣除浏览器 UI 后的 viewport。
                DprX = dprX,
                DprY = dprY,

                Mobile = true,

                IsExactModelMatch = false,
                IsExactResolutionMatch = true,
                IsFallback = false,
                Score = score
            };
        }

        private static float GetAndroidBaseDpr(int screenWidth)
        {
            // 以真机 1080 宽 -> DPR 2.625 为中心，按物理宽度分大档位。
            if (screenWidth < 900)
                return 2.000f;

            if (screenWidth < 1000)
                return 2.250f;

            if (screenWidth < 1150)
                return 2.625f;

            if (screenWidth < 1250)
                return 2.875f;

            if (screenWidth < 1380)
                return 3.125f;

            return 3.500f;
        }

        private static float[] BuildAndroidDprCandidates(float baseDpr, int stableVariant)
        {
            float lower = RoundAndroidDpr(baseDpr - 0.125f);
            float center = RoundAndroidDpr(baseDpr);
            float upper = RoundAndroidDpr(baseDpr + 0.125f);

            if (stableVariant == 1)
                return new[] { lower, center, upper };

            if (stableVariant == 2)
                return new[] { upper, center, lower };

            return new[] { center, lower, upper };
        }

        private static int GetAndroidStableDprVariant(
            string make,
            string model,
            int screenW,
            int screenH)
        {
            string key =
                NormalizeStablePart(make) + "|" +
                NormalizeStablePart(model) + "|" +
                screenW + "x" + screenH;

            uint hash = StableHash32(key);
            int bucket = (int)(hash % 10);

            // 60% 保持 Base DPR；20% -0.125；20% +0.125。
            if (bucket <= 5)
                return 0;

            if (bucket <= 7)
                return 1;

            return 2;
        }

        private static DeviceViewportResult MatchAndroidFallback(
            int screenW,
            int screenH,
            string make,
            string model,
            string ua)
        {
            float dpr = GetAndroidBaseDpr(screenW);
            dpr = Math.Max(1.75f, Math.Min(3.75f, dpr));

            int cssW = (int)Math.Round(screenW / (double)dpr, MidpointRounding.AwayFromZero);
            int cssH = (int)Math.Round(screenH / (double)dpr, MidpointRounding.AwayFromZero);

            AndroidBrowserUiMetrics ui = GetStableAndroidBrowserUiMetrics(screenW, screenH, ua);
            int viewportH = Math.Max(
                1,
                cssH - ui.StatusBarHeight - ui.NavigationBarHeight - ui.BrowserToolbarHeight);

            return new DeviceViewportResult
            {
                SystemType = DeviceSystemType.Android,
                Kind = DeviceKind.Phone,
                ProfileName = "Android Fallback",

                ScreenWidth = screenW,
                ScreenHeight = screenH,

                CssScreenWidth = cssW,
                CssScreenHeight = cssH,

                ViewportWidth = cssW,
                ViewportHeight = viewportH,

                StatusBarHeight = ui.StatusBarHeight,
                NavigationBarHeight = ui.NavigationBarHeight,
                BrowserToolbarHeight = ui.BrowserToolbarHeight,

                DeviceScaleFactor = dpr,
                DprX = (double)screenW / cssW,
                DprY = (double)screenH / cssH,

                Mobile = true,
                IsFallback = true,
                Score = 9999.0
            };
        }

        private sealed class AndroidBrowserUiMetrics
        {
            public int StatusBarHeight;
            public int NavigationBarHeight;
            public int BrowserToolbarHeight;
        }

        private static AndroidBrowserUiMetrics GetStableAndroidBrowserUiMetrics(
            int width,
            int height,
            string ua)
        {
            string normalizedUa = string.IsNullOrWhiteSpace(ua)
                ? "default"
                : ua.Trim().ToLowerInvariant();

            string key = width + "x" + height + "|" + normalizedUa;
            uint hash = StableHash32(key);

            return new AndroidBrowserUiMetrics
            {
                StatusBarHeight = AndroidStatusBarHeightPool[
                    (int)(hash % (uint)AndroidStatusBarHeightPool.Length)],

                NavigationBarHeight = AndroidNavigationBarHeightPool[
                    (int)((hash >> 8) % (uint)AndroidNavigationBarHeightPool.Length)],

                BrowserToolbarHeight = AndroidBrowserToolbarHeightPool[
                    (int)((hash >> 16) % (uint)AndroidBrowserToolbarHeightPool.Length)]
            };
        }

        private static int SnapAndroidCssWidth(int cssWidth)
        {
            int nearest = AndroidCommonCssWidths
                .OrderBy(x => Math.Abs(x - cssWidth))
                .First();

            if (Math.Abs(nearest - cssWidth) <= 2)
                return nearest;

            return cssWidth;
        }

        private static float RoundAndroidDpr(float value)
        {
            return (float)Math.Round(value, 3, MidpointRounding.AwayFromZero);
        }

        private static string NormalizeStablePart(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return string.Empty;

            return value.Trim().ToLowerInvariant();
        }

        // 固定 FNV-1a 32-bit，保证跨进程、跨重启稳定。
        // 不使用 string.GetHashCode()。
        private static uint StableHash32(string value)
        {
            const uint offsetBasis = 2166136261;
            const uint prime = 16777619;

            uint hash = offsetBasis;
            byte[] bytes = Encoding.UTF8.GetBytes(value ?? string.Empty);

            for (int i = 0; i < bytes.Length; i++)
            {
                hash ^= bytes[i];
                hash *= prime;
            }

            return hash;
        }

        private static float GuessWindowsDpr(int screenWidth, int screenHeight)
        {
            if (screenWidth >= 3840)
                return 2.0f;

            if (screenWidth >= 2560)
                return 1.25f;

            return 1.0f;
        }

        private static string NormalizeName(string name)
        {
            if (name == null)
                return string.Empty;

            string value = name.Trim().ToLowerInvariant();
            value = value.Replace("_", "");
            value = value.Replace("-", "");
            value = value.Replace(" ", "");

            value = Regex.Replace(value, @"[^a-z0-9]", "");

            return value;
        }

        private static void AddIOS(
            string name,
            int sw,
            int sh,
            int vw,
            int vh,
            float dpr)
        {
            DeviceProfile p = new DeviceProfile(
                DeviceSystemType.IOS,
                DeviceKind.Phone,
                name,
                Math.Min(sw, sh),
                Math.Max(sw, sh),
                vw,
                vh,
                dpr);

            IOSProfiles.Add(p);

            string key = NormalizeName(name);

            if (!IOSModelMap.ContainsKey(key))
                IOSModelMap.Add(key, p);
            else
                IOSModelMap[key] = p;
        }

        private static void AddAndroid(
            string name,
            int sw,
            int sh,
            int vw,
            int vh,
            float dpr)
        {
            DeviceProfile p = new DeviceProfile(
                DeviceSystemType.Android,
                DeviceKind.Phone,
                name,
                Math.Min(sw, sh),
                Math.Max(sw, sh),
                vw,
                vh,
                dpr);

            AndroidProfiles.Add(p);
        }

        private static void AddAndroidTablet(
            string name,
            int sw,
            int sh,
            int vw,
            int vh,
            float dpr)
        {
            DeviceProfile p = new DeviceProfile(
                DeviceSystemType.Android,
                DeviceKind.Tablet,
                name,
                Math.Min(sw, sh),
                Math.Max(sw, sh),
                vw,
                vh,
                dpr);

            AndroidProfiles.Add(p);
        }

        private static void AddWindows(
            string name,
            int sw,
            int sh,
            int vw,
            int vh,
            float dpr)
        {
            DeviceProfile p = new DeviceProfile(
                DeviceSystemType.Windows,
                DeviceKind.Desktop,
                name,
                Math.Max(sw, sh),
                Math.Min(sw, sh),
                vw,
                vh,
                dpr);

            WindowsProfiles.Add(p);
        }

        private static void InitIOS()
        {
            AddIOS("iPhone 17e", 1170, 2532, 390, 844, 3.0f);
            AddIOS("iPhone 17 Pro Max", 1320, 2868, 440, 956, 3.0f);
            AddIOS("iPhone 17 Pro", 1206, 2622, 402, 874, 3.0f);
            AddIOS("iPhone Air", 1260, 2736, 420, 912, 3.0f);
            AddIOS("iPhone 17", 1206, 2622, 402, 874, 3.0f);

            AddIOS("iPhone 16e", 1170, 2532, 390, 844, 3.0f);
            AddIOS("iPhone 16 Pro Max", 1320, 2868, 440, 956, 3.0f);
            AddIOS("iPhone 16 Pro", 1206, 2622, 402, 874, 3.0f);
            AddIOS("iPhone 16 Plus", 1290, 2796, 430, 932, 3.0f);
            AddIOS("iPhone 16", 1179, 2556, 393, 852, 3.0f);

            AddIOS("iPhone 15", 1179, 2556, 393, 852, 3.0f);
            AddIOS("iPhone 15 Plus", 1290, 2796, 430, 932, 3.0f);
            AddIOS("iPhone 15 Pro", 1179, 2556, 393, 852, 3.0f);
            AddIOS("iPhone 15 Pro Max", 1290, 2796, 430, 932, 3.0f);

            AddIOS("iPhone 14", 1170, 2532, 390, 844, 3.0f);
            AddIOS("iPhone 14 Plus", 1284, 2778, 428, 926, 3.0f);
            AddIOS("iPhone 14 Pro", 1179, 2556, 393, 852, 3.0f);
            AddIOS("iPhone 14 Pro Max", 1290, 2796, 430, 932, 3.0f);

            AddIOS("iPhone 13", 1170, 2532, 390, 844, 3.0f);
            AddIOS("iPhone 13 Pro", 1170, 2532, 390, 844, 3.0f);
            AddIOS("iPhone 13 Pro Max", 1284, 2778, 428, 926, 3.0f);
            AddIOS("iPhone 13 mini", 1080, 2340, 360, 780, 3.0f);

            AddIOS("iPhone 12", 1170, 2532, 390, 844, 3.0f);
            AddIOS("iPhone 12 Pro", 1170, 2532, 390, 844, 3.0f);
            AddIOS("iPhone 12 Pro Max", 1284, 2778, 428, 926, 3.0f);
            AddIOS("iPhone 12 mini", 1080, 2340, 360, 780, 3.0f);

            AddIOS("iPhone 11", 828, 1792, 414, 896, 2.0f);
            AddIOS("iPhone 11 Pro", 1125, 2436, 375, 812, 3.0f);
            AddIOS("iPhone 11 Pro Max", 1242, 2688, 414, 896, 3.0f);
        }

        private static void InitAndroid()
        {
            // Android 手机不再使用固定分辨率 Profile。
            // 手机统一走 MatchAndroid：物理宽度分档 + 稳定 DPR 微调。
            //
            // Android 平板暂时保留原 Profile 逻辑，避免把手机档位套到平板。
            AddAndroidTablet("Android Tablet 1200x1920 DPR2", 1200, 1920, 600, 960, 2.0f);
            AddAndroidTablet("Android Tablet 1600x2560 DPR2", 1600, 2560, 800, 1280, 2.0f);
            AddAndroidTablet("Android Tablet 2000x2800 DPR2.5", 2000, 2800, 800, 1120, 2.5f);
        }

        private static void InitWindows()
        {
            // Windows 100%
            AddWindows("Windows 1366x768 100%", 1366, 768, 1366, 768, 1.0f);
            AddWindows("Windows 1440x900 100%", 1440, 900, 1440, 900, 1.0f);
            AddWindows("Windows 1536x864 100%", 1536, 864, 1536, 864, 1.0f);
            AddWindows("Windows 1600x900 100%", 1600, 900, 1600, 900, 1.0f);
            AddWindows("Windows 1920x1080 100%", 1920, 1080, 1920, 1080, 1.0f);
            AddWindows("Windows 2560x1440 100%", 2560, 1440, 2560, 1440, 1.0f);
            AddWindows("Windows 3840x2160 100%", 3840, 2160, 3840, 2160, 1.0f);

            // Windows 125%
            AddWindows("Windows 1920x1080 125%", 1920, 1080, 1536, 864, 1.25f);
            AddWindows("Windows 2560x1440 125%", 2560, 1440, 2048, 1152, 1.25f);
            AddWindows("Windows 3840x2160 125%", 3840, 2160, 3072, 1728, 1.25f);

            // Windows 150%
            AddWindows("Windows 1920x1080 150%", 1920, 1080, 1280, 720, 1.5f);
            AddWindows("Windows 2560x1440 150%", 2560, 1440, 1707, 960, 1.5f);
            AddWindows("Windows 3840x2160 150%", 3840, 2160, 2560, 1440, 1.5f);

            // Windows 200%
            AddWindows("Windows 3840x2160 200%", 3840, 2160, 1920, 1080, 2.0f);
        }
    }
}