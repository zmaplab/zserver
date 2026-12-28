using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.IdentityModel.Tokens;

namespace ZServer.API.Authentication;

/// <summary>
/// 
/// </summary>
public static class RsaSecurityKeyHelper
{
    /// <summary>
    /// 
    /// </summary>
    /// <param name="keyPath"></param>
    /// <param name="loadPrivateKeyFromJwk"></param>
    /// <returns></returns>
    public static RsaSecurityKey GetRsaSecurityKey(string keyPath, bool loadPrivateKeyFromJwk = false)
    {
        if (string.IsNullOrEmpty(keyPath))
        {
            return null;
        }

        var json = System.IO.File.ReadAllText(keyPath);
        var document = JsonSerializer.Deserialize<JsonDocument>(json, new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = false,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        });
        if (document == null)
        {
            return null;
        }

        // 只读取 n、e，忽略所有私钥字段，更安全
        var n = document.RootElement.GetString("n");
        var e = document.RootElement.GetString("e");

        var parameters = new RSAParameters
        {
            Modulus = Base64UrlEncoder.DecodeBytes(n),
            Exponent = Base64UrlEncoder.DecodeBytes(e),
        };

        if (loadPrivateKeyFromJwk)
        {
            var d = document.RootElement.GetString("d");
            var p = document.RootElement.GetString("p");
            var q = document.RootElement.GetString("q");
            var dp = document.RootElement.GetString("dp");
            var dq = document.RootElement.GetString("dq");
            var inverseQ = document.RootElement.GetString("qi");
            parameters.D = string.IsNullOrEmpty(d)
                ? null
                : Base64UrlEncoder.DecodeBytes(d);
            parameters.P = string.IsNullOrEmpty(p)
                ? null
                : Base64UrlEncoder.DecodeBytes(p);
            parameters.Q = string.IsNullOrEmpty(q)
                ? null
                : Base64UrlEncoder.DecodeBytes(q);
            parameters.DP = string.IsNullOrEmpty(dp)
                ? null
                : Base64UrlEncoder.DecodeBytes(dp);
            parameters.DQ = string.IsNullOrEmpty(dq)
                ? null
                : Base64UrlEncoder.DecodeBytes(dq);
            parameters.InverseQ = string.IsNullOrEmpty(inverseQ)
                ? null
                : Base64UrlEncoder.DecodeBytes(inverseQ);
        }

        // 校验是否合法
        using var rsa = RSA.Create();
        rsa.ImportParameters(parameters);
        return new RsaSecurityKey(parameters);
    }
}