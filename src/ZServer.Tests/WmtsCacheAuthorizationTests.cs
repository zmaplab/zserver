#if !DEBUG
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using NetTopologySuite.Geometries;
using Xunit;
using ZMap;
using ZMap.Infrastructure;
using ZMap.Ogc;
using ZMap.Ogc.Wmts;
using ZMap.Permission;
using ZMap.Source.Postgre;
using ZServer.Store;

namespace ZServer.Tests;

public class WmtsCacheAuthorizationTests
{
    [Fact]
    public async Task CachedTileRequiresAuthorizationForEveryCaller()
    {
        var name = "cacheauth" + Guid.NewGuid().ToString("N");
        var version = Guid.NewGuid().ToString("N");
        var path = Utility.GetWmtsPath(name, null, "image/png", "EPSG:4326", "0", 0, 0, false, "", version);
        Directory.CreateDirectory(Path.GetDirectoryName(path.FullPath)!);
        try
        {
            await File.WriteAllTextAsync(path.FullPath, "cached");
            var grids = new GridSetStore();
            await grids.RefreshAsync([]);
            var permission = new Permission();
            var service = new WmtsService(null, new Query(), permission, null, grids);
            var arguments = new Dictionary<string, object> { ["ConfigurationVersion"] = version };
            permission.Allowed = true;
            using var allowed = await service.GetTileAsync(name, "", "image/png", "EPSG:4326", "0", 0, 0, null, arguments);
            Assert.Null(allowed.Code);
            using var reader = new StreamReader(allowed.Stream, leaveOpen: true);
            Assert.Equal("cached", await reader.ReadToEndAsync());
            permission.Allowed = false;
            using var denied = await service.GetTileAsync(name, "", "image/png", "EPSG:4326", "0", 0, 0, null, arguments);
            Assert.Equal("403", denied.Code);
        }
        finally
        {
            File.Delete(path.FullPath);
        }
    }

    [Fact]
    public async Task AuthorizedRequestsCannotReadAnotherResourceCache()
    {
        var version = Guid.NewGuid().ToString("N");
        const string grouped = "a:roads";
        const string underscored = "a_roads";
        var first = Utility.GetWmtsPath(grouped, null, "image/png", "EPSG:4326", "0", 0, 0, false, "", version);
        var second = Utility.GetWmtsPath(underscored, null, "image/png", "EPSG:4326", "0", 0, 0, false, "", version);
        Assert.NotEqual(first.FullPath, second.FullPath);
        Directory.CreateDirectory(Path.GetDirectoryName(first.FullPath)!);
        Directory.CreateDirectory(Path.GetDirectoryName(second.FullPath)!);
        try
        {
            await File.WriteAllTextAsync(first.FullPath, "grouped");
            await File.WriteAllTextAsync(second.FullPath, "underscored");
            var grids = new GridSetStore();
            await grids.RefreshAsync([]);
            var service = new WmtsService(null, new Query(), new Permission { Allowed = true }, null, grids);
            var arguments = new Dictionary<string, object> { ["ConfigurationVersion"] = version };
            using var result = await service.GetTileAsync(underscored, "", "image/png", "EPSG:4326", "0", 0, 0, null, arguments);
            Assert.Null(result.Code);
            using var reader = new StreamReader(result.Stream, leaveOpen: true);
            Assert.Equal("underscored", await reader.ReadToEndAsync());
        }
        finally
        {
            File.Delete(first.FullPath);
            File.Delete(second.FullPath);
        }
    }

    private sealed class Permission : IPermissionService
    {
        public bool Allowed { get; set; }
        public ValueTask<bool> EnforceAsync(string action, string resource, PolicyEffect policyEffect)
            => ValueTask.FromResult(Allowed);
    }

    private sealed class Query : ILayerQueryService
    {
        public Task<LayerQueryResult> GetLayersAsync(List<LayerQuery> queries, string traceIdentifier)
        {
            var layer = new Layer(null, [], queries[0].Layer, new PostgreSource("Host=localhost"),
                [], new Envelope(-180, 180, -90, 90));
            return Task.FromResult(new LayerQueryResult([layer], 1, [0]));
        }
    }
}
#endif
