using System;
using ZMap.Model;

namespace ZMap.Source;

/// <summary>
/// 领域模型范围与 NTS 范围之间的转换。
/// </summary>
/// <remarks>
/// 模型层不引用可变 NTS <see cref="Envelope"/>；在 Provider/渲染边界按需转换。
/// </remarks>
public static class ModelExtentExtensions
{
    /// <summary>
    /// 把不可变模型范围转换为 NTS 范围。
    /// </summary>
    /// <param name="extent">模型范围。</param>
    /// <returns>新的 NTS 范围对象。</returns>
    public static Envelope ToEnvelope(this ModelExtent extent)
    {
        return new Envelope(extent.MinX, extent.MaxX, extent.MinY, extent.MaxY);
    }

    /// <summary>
    /// 把 NTS 范围转换为不可变模型范围。
    /// </summary>
    /// <param name="envelope">NTS 范围；不得为 null。</param>
    /// <returns>模型范围。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="envelope"/> 为 null。</exception>
    public static ModelExtent ToModelExtent(this Envelope envelope)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        return new ModelExtent(envelope.MinX, envelope.MinY, envelope.MaxX, envelope.MaxY);
    }
}
