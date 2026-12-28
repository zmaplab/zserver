using System;
using System.Collections.Immutable;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using NetTopologySuite.Geometries;
using Xunit;
using ZMap;
using ZMap.Configuration;
using ZMap.Engine.Rendering;
using ZMap.Engine.Runtime;
using ZMap.Model;
using ZMap.Rendering;
using ZMap.Source;
using ZMap.Style;
using ZServer.API.Execution;
using ZServer.API.Handlers;
using ZServer.Runtime;
using ZServer.Tests;

namespace ZServer.Host.Tests;

/// <summary>验证 WMS HTTP 写回路径兼容不可定位的流式编码输出。</summary>
public class WmsStreamingTests
{
    /// <summary>WMS GetMap 不访问不可定位流的 Length，并按分块响应写出完整内容。</summary>
    [Fact]
    public async Task GetMapWritesNonSeekableRenderOutput()
    {
        var provider = new StreamingRasterProvider();
        var binding = new LayerDataBinding { SourceId = "roads" };
        var sheet = new StyleSheet(
            [new StyleRule { Id = "roads", Name = "roads", Symbolizers = [new RasterSymbolizer()] }], "roads");
        var definition = new LayerDefinition
        {
            Id = "roads", Name = "roads", DataBinding = binding,
            AvailableStyles = ["roads"], DefaultStyleSheetId = "roads", Enabled = true
        };
        var info = new SourceInfo
        {
            Srid = 4326, Format = "synthetic", Extent = new ModelExtent(0, 0, 1, 1)
        };
        var catalog = new SourceCatalog(
            ImmutableDictionary<string, ConnectionProfileDefinition>.Empty,
            ImmutableDictionary<string, SourceDefinition>.Empty.Add("roads",
                new FileSourceDefinition { Id = "roads", Name = "roads", Uri = "synthetic" }),
            ImmutableDictionary<string, SourceInfo>.Empty.Add("roads", info),
            ImmutableDictionary<string, ResolvedConnectionProfile>.Empty,
            ImmutableDictionary<string, RemoteEndpointProfileDefinition>.Empty,
            ImmutableDictionary<string, ISourceProvider>.Empty.Add("roads", provider),
            [provider], null, [], null);
        var model = new ConfigurationModel(
            ImmutableDictionary<string, ResourceGroupDefinition>.Empty,
            catalog,
            ImmutableDictionary<string, StyleSheet>.Empty.Add("roads", sheet),
            ImmutableDictionary<string, LayerDefinition>.Empty.Add("roads", definition),
            ImmutableDictionary<string, LayerGroupDefinition>.Empty);
        using var snapshots = new RuntimeSnapshots();
        Assert.True(snapshots.Publish(new RuntimeSnapshotBuilder().Build(model, snapshots.NextVersion())));

        var permission = new AllowAllPermissionService();
        var runtimeWms = new RuntimeWmsRenderService(snapshots,
            new RenderService(new StreamingBackend()), permission);
        var executor = new LocalMapRequestExecutor(runtimeWms,
            new RuntimeWmsFeatureInfoService(snapshots, permission));
        var handler = new WmsRequestHandler(executor, NullLogger<WmsRequestHandler>.Instance);
        var httpContext = new DefaultHttpContext();
        await using var body = new MemoryStream();
        httpContext.Response.Body = body;

        await handler.HandleAsync(httpContext, new WmsHttpRequest
        {
            Request = "GetMap",
            Layers = "roads",
            Styles = "",
            Srs = "EPSG:4326",
            BoundingBox = "0,0,1,1",
            Width = 16,
            Height = 16,
            Format = "image/png",
            Transparent = true,
            BackgroundColor = "#000000",
            Version = "1.1.1"
        }, CancellationToken.None);

        Assert.Equal("image/png", httpContext.Response.ContentType);
        Assert.Null(httpContext.Response.ContentLength);
        Assert.Equal("streamed", Encoding.UTF8.GetString(body.ToArray()));
    }

    private sealed class StreamingRasterProvider : ISourceProvider
    {
        public string ProviderId => "synthetic";
        public SourceDataKind DataKind => SourceDataKind.Raster;

        public Task<SourceInfo> DiscoverAsync(SourceDefinition definition, SourceOpenContext context,
            CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<ISourceReader> OpenAsync(SourceDefinition definition, SourceInfo info,
            SourceOpenContext context, CancellationToken cancellationToken) =>
            Task.FromResult<ISourceReader>(new Reader(info));

        private sealed class Reader(SourceInfo info) : IRasterReader
        {
            public SourceInfo Info => info;

            public Task<ImageData> ReadAsync(RasterReadRequest request, CancellationToken cancellationToken)
            {
                var pixels = new byte[4];
                pixels[3] = 255;
                return Task.FromResult(new ImageData(pixels, ImageDataType.Pixels, 1, 1));
            }

            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

    private sealed class StreamingBackend : IImageRenderBackend
    {
        public string Id => "streaming";
        public ImageBackendCapabilities Capabilities => ImageBackendCapabilities.Unrestricted;
        public bool CanEncode(string format, bool transparent) => true;
        public IRenderTarget CreateTarget(RenderTargetDescriptor descriptor) => new Target();
    }

    private sealed class Target : IRenderTarget
    {
        public void Draw(Geometry geometry, EvaluatedSymbolizer symbolizer,
            CancellationToken cancellationToken)
        {
        }

        public void DrawRaster(Envelope extent, Envelope geometry, ImageData image,
            EvaluatedRasterSymbolizer symbolizer, CancellationToken cancellationToken)
        {
        }

        public void DrawProjectedRaster(Envelope sourceExtent,
            ProjNet.CoordinateSystems.CoordinateSystem sourceCrs,
            ProjNet.CoordinateSystems.CoordinateSystem targetCrs, ImageData image,
            EvaluatedRasterSymbolizer symbolizer, CancellationToken cancellationToken)
        {
        }

        public Stream Encode(string format, bool bordered, CancellationToken cancellationToken) =>
            new NonSeekableStream(Encoding.UTF8.GetBytes("streamed"));

        public void Dispose()
        {
        }
    }

    private sealed class NonSeekableStream : Stream
    {
        private readonly MemoryStream _inner;

        public NonSeekableStream(byte[] bytes) => _inner = new MemoryStream(bytes);

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, count);

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            _inner.ReadAsync(buffer, cancellationToken);

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing) _inner.Dispose();
            base.Dispose(disposing);
        }
    }
}
