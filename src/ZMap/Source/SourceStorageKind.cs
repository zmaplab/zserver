namespace ZMap.Source;

/// <summary>数据源配置与存储类型。</summary>
public enum SourceStorageKind
{
    /// <summary>关系数据库连接配置。</summary>
    Database = 0,

    /// <summary>本地或允许根目录内的文件。</summary>
    File = 1,

    /// <summary>通过远端端点访问的服务。</summary>
    Remote = 2
}
