namespace ZMap;

/// <summary>
/// 图片后端不支持请求所要求的效果，或动态样式值超出了后端可表达的范围。
/// 协议层只把这个异常映射为稳定的客户端错误码，其它 <see cref="NotSupportedException"/>
/// （数据源类型、资源 scheme、BCL 限制等）仍按内部错误处理。
/// </summary>
/// <remarks>
/// 静态样式在发布期已经按渲染器规则校验；本异常用于运行时才能确定的动态值，
/// 例如按要素求值得到的线型、位移或透明度。抛出后不得返回残缺的成功图像。
/// </remarks>
public sealed class UnsupportedRenderingEffectException : Exception
{
    /// <summary>创建一个渲染效果拒绝异常。</summary>
    /// <param name="message">说明哪个效果或多个值不被支持，用于诊断。</param>
    public UnsupportedRenderingEffectException(string message) : base(message)
    {
    }

    /// <summary>创建一个带内部原因的渲染效果拒绝异常。</summary>
    /// <param name="message">说明哪个效果或多个值不被支持，用于诊断。</param>
    /// <param name="innerException">触发拒绝的原始异常。</param>
    public UnsupportedRenderingEffectException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
