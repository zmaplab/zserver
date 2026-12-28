using System.Collections.Generic;

namespace ZMap.Source;

/// <summary>数据源 Provider 的身份和能力描述。</summary>
public interface ISourceProviderDescriptor
{
    /// <summary>Provider 稳定标识，例如 postgis、shapefile、cog、gdal、wmts。</summary>
    string ProviderId { get; }

    /// <summary>Provider 提供的数据读取形态。</summary>
    SourceDataKind DataKind { get; }

    /// <summary>配置中可识别的可选 Provider 别名。</summary>
    IReadOnlyCollection<string> Aliases => [];

    /// <summary>文件数据源未显式配置 format 时使用的默认格式标识。</summary>
    string DefaultFileFormat => ProviderId;

    /// <summary>
    /// 配置存储类型；未显式覆盖时按读取形态推导。
    /// </summary>
    SourceStorageKind StorageKind => DataKind switch
    {
        SourceDataKind.Vector => SourceStorageKind.Database,
        SourceDataKind.Raster => SourceStorageKind.File,
        SourceDataKind.Tile => SourceStorageKind.Remote,
        _ => SourceStorageKind.Database
    };
}
