namespace WebView2Test.Helpers
{
    /// <summary>
    /// 移动端特征伪装脚本。
    /// <para>
    /// 仅改 UA 字符串时，站点如果读 navigator.platform / maxTouchPoints /
    /// userAgentData（UA-CH）仍会判成 PC，这里在文档创建阶段把这些 JS 侧特征补齐。
    /// </para>
    /// <para>
    /// 注意：CSS 媒体查询（pointer / hover / 视口宽度）由浏览器引擎求值，
    /// 脚本无法影响，纯 CSS 响应式站点不在本方案的覆盖范围内。
    /// </para>
    /// </summary>
    internal static class MobileEmulationScript
    {
        private const string Template = """
            (function () {
              try {
                var ua = '__UA__';
                var fullVersion = '__FULL__';
                var majorVersion = '__MAJOR__';

                function define(target, property, value) {
                  try {
                    Object.defineProperty(target, property, {
                      get: function () { return value; },
                      configurable: true
                    });
                  } catch (e) { }
                }

                var brands = [
                  { brand: 'Chromium', version: majorVersion },
                  { brand: 'Google Chrome', version: majorVersion },
                  { brand: 'Not_A Brand', version: '24' }
                ];

                var fullVersionList = [
                  { brand: 'Chromium', version: fullVersion },
                  { brand: 'Google Chrome', version: fullVersion },
                  { brand: 'Not_A Brand', version: '24.0.0.0' }
                ];

                var uaData = {
                  brands: brands,
                  mobile: true,
                  platform: 'Android',
                  getHighEntropyValues: function (hints) {
                    return Promise.resolve({
                      architecture: '',
                      bitness: '',
                      brands: brands,
                      fullVersionList: fullVersionList,
                      mobile: true,
                      model: 'Pixel 8',
                      platform: 'Android',
                      platformVersion: '14.0.0',
                      uaFullVersion: fullVersion,
                      wow64: false
                    });
                  },
                  toJSON: function () {
                    return { brands: brands, mobile: true, platform: 'Android' };
                  }
                };

                define(Navigator.prototype, 'userAgent', ua);
                define(Navigator.prototype, 'appVersion', ua.replace(/^Mozilla\//, ''));
                define(Navigator.prototype, 'platform', 'Linux armv8l');
                define(Navigator.prototype, 'vendor', 'Google Inc.');
                define(Navigator.prototype, 'maxTouchPoints', 5);
                define(Navigator.prototype, 'userAgentData', uaData);
              } catch (e) { }
            })();
            """;

        /// <summary>按移动端 UA 生成注入脚本。</summary>
        public static string Build(string mobileUserAgent)
        {
            var fullVersion = UserAgentHelper.ChromeVersion(mobileUserAgent);
            var majorVersion = fullVersion.Split('.')[0];

            return Template
                .Replace("__UA__", Escape(mobileUserAgent))
                .Replace("__FULL__", fullVersion)
                .Replace("__MAJOR__", majorVersion);
        }

        /// <summary>转义成可安全嵌入单引号字符串的内容。</summary>
        private static string Escape(string value)
        {
            return value.Replace("\\", "\\\\").Replace("'", "\\'");
        }
    }
}
