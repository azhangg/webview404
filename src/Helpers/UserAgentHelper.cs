using WebView2Test.Settings;

namespace WebView2Test.Helpers
{
    /// <summary>
    /// 客户端形态（PC / 移动端）到 UA 的映射。
    /// <para>
    /// PC 模式不改动 WebView2 默认桌面 UA；移动模式换成 Android Chrome UA，
    /// 让站点走移动端版式，同时保留与运行时一致的 Chrome 内核版本。
    /// </para>
    /// </summary>
    internal static class UserAgentHelper
    {
        public const string Pc = "PC";
        public const string Mobile = "Mobile";

        private const string DefaultChromeVersion = "131.0.0.0";

        private const string MobileTemplate =
            "Mozilla/5.0 (Linux; Android 14; Pixel 8) AppleWebKit/537.36 (KHTML, like Gecko) " +
            "Chrome/{0} Mobile Safari/537.36";

        /// <summary>是否为移动端配置（大小写、前后空格容错）。</summary>
        public static bool IsMobile(string? platform)
        {
            return string.Equals(platform?.Trim(), Mobile, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>把任意配置值归一化为 PC / Mobile，无法识别时按 PC 处理。</summary>
        public static string NormalizePlatform(string? platform)
        {
            return IsMobile(platform) ? Mobile : Pc;
        }

        /// <summary>
        /// 解析配置最终要设置的 UA。
        /// 返回 null 表示不修改，沿用 WebView2 默认桌面 UA。
        /// </summary>
        public static string? Resolve(WebViewSettings settings, string defaultUserAgent)
        {
            var custom = settings.UserAgent?.Trim();
            if (!string.IsNullOrEmpty(custom))
            {
                return custom;
            }

            return IsMobile(settings.Platform) ? BuildMobile(defaultUserAgent) : null;
        }

        /// <summary>
        /// 基于运行时默认 UA 构造移动端 UA，Chrome 版本与真实内核保持一致，
        /// 避免版本号异常被站点判定为可疑客户端。
        /// </summary>
        public static string BuildMobile(string defaultUserAgent)
        {
            return string.Format(MobileTemplate, ChromeVersion(defaultUserAgent));
        }

        /// <summary>从默认 UA 中提取 Chrome 完整版本号，取不到时返回兜底版本。</summary>
        public static string ChromeVersion(string defaultUserAgent)
        {
            const string token = "Chrome/";

            if (string.IsNullOrEmpty(defaultUserAgent))
            {
                return DefaultChromeVersion;
            }

            var index = defaultUserAgent.IndexOf(token, StringComparison.OrdinalIgnoreCase);
            if (index < 0)
            {
                return DefaultChromeVersion;
            }

            var start = index + token.Length;
            var end = start;
            while (end < defaultUserAgent.Length
                && (char.IsDigit(defaultUserAgent[end]) || defaultUserAgent[end] == '.'))
            {
                end++;
            }

            return end > start ? defaultUserAgent[start..end] : DefaultChromeVersion;
        }
    }
}
