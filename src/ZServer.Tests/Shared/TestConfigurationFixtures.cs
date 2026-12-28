using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Newtonsoft.Json.Linq;
using ZServer.Store;

namespace ZServer.Tests.Shared;

internal static class TestWmtsCapabilities
{
    internal const string Xml = """
                                           <?xml version="1.0" encoding="UTF-8"?>
                                           <Capabilities
                                               xsi:schemaLocation="http://www.opengis.net/wmts/1.0 http://schemas.opengis.net/wmts/1.0.0/wmtsGetCapabilities_response.xsd"
                                               version="1.0.0" xmlns="http://www.opengis.net/wmts/1.0"
                                               xmlns:ows="http://www.opengis.net/ows/1.1" xmlns:gml="http://www.opengis.net/gml"
                                               xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance" xmlns:xlink="http://www.w3.org/1999/xlink">
                                               <ows:ServiceIdentification>
                                                   <ows:Title>
                                                       在线地图服务
                                                   </ows:Title>
                                                   <ows:Abstract>
                                                       基于OGC标准的地图服务
                                                   </ows:Abstract>
                                                   <ows:Keywords>
                                                       <ows:Keyword>
                                                           OGC
                                                       </ows:Keyword>
                                                   </ows:Keywords>
                                                   <ows:ServiceType codeSpace="wmts" />
                                                   <ows:ServiceTypeVersion>
                                                       1.0.0
                                                   </ows:ServiceTypeVersion>
                                                   <ows:Fees>
                                                       none
                                                   </ows:Fees>
                                                   <ows:AccessConstraints>
                                                       none
                                                   </ows:AccessConstraints>
                                               </ows:ServiceIdentification>
                                               <ows:ServiceProvider>
                                                   <ows:ProviderName>
                                                       国家基础地理信息中心
                                                   </ows:ProviderName>
                                                   <ows:ProviderSite>
                                                       http://www.tianditu.gov.cn
                                                   </ows:ProviderSite>
                                                   <ows:ServiceContact>
                                                       <ows:IndividualName>
                                                           Mr Wang
                                                       </ows:IndividualName>
                                                       <ows:PositionName>
                                                           Software Engineer
                                                       </ows:PositionName>
                                                       <ows:ContactInfo>
                                                           <ows:Phone>
                                                               <ows:Voice>
                                                                   010-63881203
                                                               </ows:Voice>
                                                               <ows:Facsimile>
                                                                   010-63881203
                                                               </ows:Facsimile>
                                                           </ows:Phone>
                                                           <ows:Address>
                                                               <ows:DeliveryPoint>
                                                                   北京市海淀区莲花池西路28号
                                                               </ows:DeliveryPoint>
                                                               <ows:City>
                                                                   北京市
                                                               </ows:City>
                                                               <ows:AdministrativeArea>
                                                                   北京市
                                                               </ows:AdministrativeArea>
                                                               <ows:Country>
                                                                   中国
                                                               </ows:Country>
                                                               <ows:PostalCode>
                                                                   100830
                                                               </ows:PostalCode>
                                                               <ows:ElectronicMailAddress>
                                                                   tdt@ngcc.cn
                                                               </ows:ElectronicMailAddress>
                                                           </ows:Address>
                                                           <ows:OnlineResource xlink:type="simple" xlink:href="http://www.tianditu.gov.cn" />
                                                       </ows:ContactInfo>
                                                   </ows:ServiceContact>
                                               </ows:ServiceProvider>
                                               <ows:OperationsMetadata>
                                                   <ows:Operation name="GetCapabilities">
                                                       <ows:DCP>
                                                           <ows:HTTP>
                                                               <ows:Get xlink:href="http://t0.tianditu.gov.cn/vec_w/wmts?">
                                                                   <ows:Constraint name="GetEncoding">
                                                                       <ows:AllowedValues>
                                                                           <ows:Value>
                                                                               KVP
                                                                           </ows:Value>
                                                                       </ows:AllowedValues>
                                                                   </ows:Constraint>
                                                               </ows:Get>
                                                           </ows:HTTP>
                                                       </ows:DCP>
                                                   </ows:Operation>
                                                   <ows:Operation name="GetTile">
                                                       <ows:DCP>
                                                           <ows:HTTP>
                                                               <ows:Get xlink:href="http://t0.tianditu.gov.cn/vec_w/wmts?">
                                                                   <ows:Constraint name="GetEncoding">
                                                                       <ows:AllowedValues>
                                                                           <ows:Value>
                                                                               KVP
                                                                           </ows:Value>
                                                                       </ows:AllowedValues>
                                                                   </ows:Constraint>
                                                               </ows:Get>
                                                           </ows:HTTP>
                                                       </ows:DCP>
                                                   </ows:Operation>
                                               </ows:OperationsMetadata>
                                               <Contents>
                                                   <Layer>
                                                       <ows:Title>
                                                           vec
                                                       </ows:Title>
                                                       <ows:Abstract>
                                                           vec
                                                       </ows:Abstract>
                                                       <ows:Identifier>
                                                           vec
                                                       </ows:Identifier>
                                                       <ows:WGS84BoundingBox>
                                                           <ows:LowerCorner>
                                                               -20037508.3427892 -20037508.3427892
                                                           </ows:LowerCorner>
                                                           <ows:UpperCorner>
                                                               20037508.3427892 20037508.3427892
                                                           </ows:UpperCorner>
                                                       </ows:WGS84BoundingBox>
                                                       <ows:BoundingBox>
                                                           <ows:LowerCorner>
                                                               -20037508.3427892 -20037508.3427892
                                                           </ows:LowerCorner>
                                                           <ows:UpperCorner>
                                                               20037508.3427892 20037508.3427892
                                                           </ows:UpperCorner>
                                                       </ows:BoundingBox>
                                                       <Style>
                                                           <ows:Identifier>
                                                               default
                                                           </ows:Identifier>
                                                       </Style>
                                                       <Format>
                                                           tiles
                                                       </Format>
                                                       <TileMatrixSetLink>
                                                           <TileMatrixSet>
                                                               w
                                                           </TileMatrixSet>
                                                       </TileMatrixSetLink>
                                                   </Layer>
                                                   <TileMatrixSet>
                                                       <ows:Identifier>
                                                           w
                                                       </ows:Identifier>
                                                       <ows:SupportedCRS>
                                                           urn:ogc:def:crs:EPSG::900913
                                                       </ows:SupportedCRS>
                                                       <TileMatrix>
                                                           <ows:Identifier>
                                                               1
                                                           </ows:Identifier>
                                                           <ScaleDenominator>
                                                               2.958293554545656E8
                                                           </ScaleDenominator>
                                                           <TopLeftCorner>
                                                               20037508.3427892 -20037508.3427892
                                                           </TopLeftCorner>
                                                           <TileWidth>
                                                               256
                                                           </TileWidth>
                                                           <TileHeight>
                                                               256
                                                           </TileHeight>
                                                           <MatrixWidth>
                                                               2
                                                           </MatrixWidth>
                                                           <MatrixHeight>
                                                               2
                                                           </MatrixHeight>
                                                       </TileMatrix>
                                                       <TileMatrix>
                                                           <ows:Identifier>
                                                               2
                                                           </ows:Identifier>
                                                           <ScaleDenominator>
                                                               1.479146777272828E8
                                                           </ScaleDenominator>
                                                           <TopLeftCorner>
                                                               20037508.3427892 -20037508.3427892
                                                           </TopLeftCorner>
                                                           <TileWidth>
                                                               256
                                                           </TileWidth>
                                                           <TileHeight>
                                                               256
                                                           </TileHeight>
                                                           <MatrixWidth>
                                                               4
                                                           </MatrixWidth>
                                                           <MatrixHeight>
                                                               4
                                                           </MatrixHeight>
                                                       </TileMatrix>        
                                                   </TileMatrixSet>
                                               </Contents>
                                           </Capabilities>
                                           """;
}

internal sealed class TestConfigurationProvider(IJsonStoreProvider inner) : IJsonStoreProvider
{
    public void Check() => inner.Check();

    public async Task<List<JObject>> GetConfigurationAsync()
    {
        var configurations = await inner.GetConfigurationAsync();
        if (configurations == null) return null;
        foreach (var configuration in configurations)
        {
            configuration["sourceSecurity"] = new JObject
            {
                ["allowedFileRoots"] = new JArray(AppContext.BaseDirectory),
                ["allowedRemoteEndpoints"] = new JArray("http://127.0.0.1:1/")
            };
            if (configuration["connectionProfiles"] is JObject profiles)
            {
                foreach (var profile in profiles.Properties())
                {
                    if (profile.Value is not JObject definition) continue;
                    definition["host"] = "127.0.0.1";
                    definition["database"] = "fixture";
                    definition["username"] = "fixture";
                    definition.Remove("passwordSecretRef");
                }
            }
            if (configuration["sources"] is not JObject sources) continue;
            foreach (var source in sources.Properties())
            {
                if (source.Value is JObject database &&
                    database.Value<string>("provider")?.Contains("PostgreSource", StringComparison.Ordinal) == true &&
                    database["connectionString"] != null)
                {
                    var shapePath = Path.Combine(AppContext.BaseDirectory, "shapes", "osmbuildings.shp");
                    database["provider"] = "ZMap.Source.ShapeFile.ShapeFileSource, ZMap.Source.ShapeFile";
                    database["file"] = shapePath;
                    database["uri"] = shapePath;
                    database["format"] = "shapefile";
                    foreach (var key in new[] { "connectionString", "profile", "connectionProfileId", "table",
                                               "tableOrView", "schema", "geometry", "geometryColumn", "id", "idColumn",
                                               "properties", "sourceSrid", "srid" })
                        database.Remove(key);
                }
                if (source.Value is JObject remote &&
                    remote.Value<string>("provider")?.Contains("RemoteWmtsSource", StringComparison.Ordinal) == true)
                {
                    remote.Remove("endpointProfileId");
                    remote.Remove("profile");
                    remote.Remove("connectionProfileId");
                    remote["protocol"] = "wmts";
                    remote["layer"] = "vec";
                    remote["style"] = "default";
                    remote["matrixSet"] = "w";
                    remote["format"] = "tiles";
                    remote["url"] =
                        "http://127.0.0.1:1/wmts?service=GetTile&TILEMATRIXSET=w&LAYER=vec&STYLE=default&FORMAT=tiles&TileMatrix={0}&TileRow={1}&TileCol={2}";
                }
                if (source.Value is not JObject definition)
                    continue;
                var fileToken = definition["file"] ?? definition["uri"];
                if (fileToken?.Type != JTokenType.String) continue;
                var extension = Path.GetExtension(fileToken.Value<string>());
                if (extension.Equals(".shp", StringComparison.OrdinalIgnoreCase))
                {
                    var path = Path.Combine(AppContext.BaseDirectory, "shapes", "osmbuildings.shp");
                    definition["file"] = path;
                    definition["uri"] = path;
                }
                else if (extension.Equals(".tif", StringComparison.OrdinalIgnoreCase) ||
                         extension.Equals(".tiff", StringComparison.OrdinalIgnoreCase))
                {
                    var path = Path.Combine(AppContext.BaseDirectory, "fixtures", "tiny-cog.tif");
                    definition["file"] = path;
                    definition["uri"] = path;
                    definition["provider"] = "ZMap.Source.CloudOptimizedGeoTIFF.COGGeoTiffSource, ZMap.Source.CloudOptimizedGeoTIFF";
                }
            }
            if (configuration["layers"] is JObject layers)
            {
                foreach (var layer in layers.Properties())
                {
                    if (layer.Value is not JObject definition) continue;
                    if (definition["extent"] is JToken extent &&
                        (extent is not JArray array || array.Count != 4 ||
                         array.Any(value => value.Type is not (JTokenType.Integer or JTokenType.Float))))
                        definition.Remove("extent");
                    var sourceName = definition.Value<string>("source");
                    if (sourceName != null &&
                        sources[sourceName]?["provider"]?.Value<string>()?.Contains("ShapeFileSource", StringComparison.Ordinal) == true)
                    {
                        foreach (var key in new[] { "sourceTable", "sourceGeometry", "sourceId", "sourceWhere",
                                                   "sourceSRID", "sourceProperties" })
                            definition.Remove(key);
                    }
                }
            }
        }
        return configurations;
    }
}

internal sealed class FixtureHttpClientFactory : IHttpClientFactory
{
    public HttpClient CreateClient(string name) => new(new FixtureHttpHandler());

    private sealed class FixtureHttpHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var xml = XDocument.Parse(TestWmtsCapabilities.Xml);
            foreach (var element in xml.Descendants().Where(element => !element.HasElements))
                element.Value = element.Value.Trim();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(xml.ToString(SaveOptions.DisableFormatting))
            });
        }
    }
}
