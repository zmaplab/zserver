namespace ZServer;

public class ServerOptions
{
    /// <summary>
    /// 配置缓存的时间
    /// </summary>
    public int ConfigurationCacheTtl { get; set; } = 10;

    /// <summary>本地数据文件完整内容校验周期（分钟）；默认 60 分钟，小于等于 0 时使用默认值。</summary>
    public int SourceFileFullVerificationIntervalMinutes { get; set; } = 60;

}
