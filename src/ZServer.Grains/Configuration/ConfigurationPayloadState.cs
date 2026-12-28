using System;
using Orleans;
using ZServer.Interfaces.Configuration;

namespace ZServer.Grains.Configuration;

/// <summary>
/// ConfigurationGrain 的配置内容持久化状态。
/// </summary>
/// <remarks>
/// 保留当前版本与上一版本内容：新版本先写内容再提交元数据指针，
/// 元数据写入失败或 Grain 在两次写入间重建时仍可按旧元数据版本读取旧内容。
/// </remarks>
[GenerateSerializer]
public sealed class ConfigurationPayloadState
{
    /// <summary>当前已写入的配置内容版本；0 表示尚无内容。</summary>
    [Id(0)]
    public long Version { get; set; }

    /// <summary>当前版本的配置文档 JSON 数组。</summary>
    [Id(1)]
    public string ConfigurationJson { get; set; }

    /// <summary>当前版本的 SLD 文件内容。</summary>
    [Id(2)]
    public ClusterConfigurationFile[] SldFiles { get; set; } = Array.Empty<ClusterConfigurationFile>();

    /// <summary>上一版本号；没有可回退内容时为 0。</summary>
    [Id(3)]
    public long PreviousVersion { get; set; }

    /// <summary>上一版本的配置文档 JSON 数组。</summary>
    [Id(4)]
    public string PreviousConfigurationJson { get; set; }

    /// <summary>上一版本的 SLD 文件内容。</summary>
    [Id(5)]
    public ClusterConfigurationFile[] PreviousSldFiles { get; set; } = Array.Empty<ClusterConfigurationFile>();
}
