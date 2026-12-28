using System.Collections.Generic;
using ZMap.Source;
using ZMap.Source.CloudOptimizedGeoTIFF;
using ZMap.Source.Postgre;
using ZMap.Source.ShapeFile;
using ZMap.Source.Wmts;

namespace ZServer.Hosting;

/// <summary>
/// 注册当前 ZServer 支持的数据源 Provider。
/// </summary>
public sealed class SourceProviderFactory : ISourceProviderFactory
{
    /// <inheritdoc />
    public IReadOnlyList<ISourceProvider> Create()
    {
        return
        [
            new PostgreSourceProvider(),
            new ShapeFileSourceProvider(),
            new CogSourceProvider(),
            new WmtsSourceProvider()
        ];
    }
}
