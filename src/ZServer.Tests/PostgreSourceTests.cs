using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using NetTopologySuite.Geometries;
using Xunit;
using ZMap.Source.Postgre;

namespace ZServer.Tests;

public class PostgreSourceTests
{
    [Fact]
    public void FreeSqlFilter()
    {
        var source =
            new PostgreSource(
                "User ID=postgres;Password=;Host=192.168.100.254;Port=5432;Database=zserver_dev;Pooling=true;");
        source.Table = "osmbuildings";
        source.Geometry = "geom";
        source.Srid = 4326;
        source.Where = "id > 0";
        source.Name = "osmbuildings";
        var sql = source.CombineFilter("select * from table ",
            """
            {
              "Logic": "And",
              "Filters": [
                {
                  "Field": "risk_level",
                  "Operator": "Any",
                  "Value": "1,2"
                }
              ]
            }
            """
        );
    }

    [Fact]
    public async Task GetFeaturesInExtentAsync()
    {
        Environment.SetEnvironmentVariable("EnableSensitiveDataLogging", "true");

        var source =
            new PostgreSource(
                "User ID=postgres;Password=;Host=192.168.100.254;Port=5432;Database=zserver_dev;Pooling=true;");
        source.Table = "osmbuildings";
        source.Geometry = "geom";
        source.Srid = 4326;
        source.Where = "id > 0";
        source.Name = "osmbuildings";
        var filter = """
                     {
                       "Logic": "And",
                       "Filters": [
                         {
                           "Field": "height",
                           "Operator": "GreaterThanOrEqual",
                           "Value": 10
                         }
                       ]
                     }
                     """;
        source.Key = "XXX";

        var list = new List<ZMap.Feature>();
        await foreach (var feature in source.GetFeaturesAsync(
                           new Envelope(52.31301, 52.41318, 13.12318, 13.22347),
                           filter))
        {
            list.Add(feature);
        }
    }
}
