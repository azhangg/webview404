namespace WebView2Test.Settings
{
    public class WebViewSettings
    {
        public WebViewSettings()
        {
        }


        /// <summary>
        /// 开发模式：启用开发工具和调试功能，适用于开发阶段；生产模式则禁用这些功能以提升安全性和性能。
        /// </summary>
        public bool DevelopmentMode { get; set; }

        /// <summary>
        /// 域名配置，用于指定WebView加载的默认域名。
        /// </summary>
        public string Domain { get; set; } = "http://127.0.0.1";

        /// <summary>
        /// 客户端形态：PC（默认，沿用 WebView2 桌面 UA）或 Mobile（移动端 UA + 移动端特征伪装）。
        /// 部署到不同设备时改这一项即可，无需改代码。
        /// </summary>
        public string Platform { get; set; } = "PC";

        /// <summary>
        /// 完整 UA 覆盖。非空时优先生效，仅替换 UA 字符串，不附带移动端特征伪装。
        /// </summary>
        public string UserAgent { get; set; } = string.Empty;
    }
}
