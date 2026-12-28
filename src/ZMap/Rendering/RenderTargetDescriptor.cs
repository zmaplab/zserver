using ZMap.Model;

namespace ZMap.Rendering;

/// <summary>创建一次渲染目标所需的后端无关描述。</summary>
public sealed record RenderTargetDescriptor(
    int Width,
    int Height,
    ModelExtent Extent,
    bool Transparent,
    string BackgroundColor)
{
    /// <summary>后端读取本地样式资源时使用的共享文件访问策略。</summary>
    public SourceFilePolicy ResourcePolicy { get; init; }

    /// <summary>固定本次目标所属的运行时快照版本。</summary>
    public long SnapshotVersion { get; init; }
}
