using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using ZMap.Infrastructure;
using ZMap.Rendering;

namespace ZMap.Engine.Rendering;

/// <summary>渲染请求级资源上下文，负责目标和 Reader 会话的确定性释放。</summary>
public sealed class RenderContext : IAsyncDisposable
{
    private readonly List<IAsyncDisposable> _resources = [];
    private int _disposed;

    /// <summary>创建请求上下文。</summary>
    public RenderContext(RenderRequest request, IRenderTarget target)
    {
        Request = request ?? throw new ArgumentNullException(nameof(request));
        Target = target ?? throw new ArgumentNullException(nameof(target));
    }

    /// <summary>原始渲染请求。</summary>
    public RenderRequest Request { get; }

    /// <summary>请求独占的绘制目标。</summary>
    public IRenderTarget Target { get; }

    /// <summary>请求取消信号。</summary>
    public CancellationToken CancellationToken => Request.CancellationToken;

    /// <summary>登记请求期间打开的 Reader。</summary>
    /// <param name="resource">需要在上下文结束时释放的资源。</param>
    public void Track(IAsyncDisposable resource)
    {
        ArgumentNullException.ThrowIfNull(resource);
        if (Volatile.Read(ref _disposed) != 0)
        {
            throw new ObjectDisposedException(nameof(RenderContext));
        }

        _resources.Add(resource);
    }

    /// <summary>逆序释放 Reader 和渲染目标。</summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        for (var i = _resources.Count - 1; i >= 0; i--)
        {
            await ResourceDisposal.DisposeSafelyAsync(_resources[i]);
        }

        ResourceDisposal.DisposeSafely(Target);
    }
}
