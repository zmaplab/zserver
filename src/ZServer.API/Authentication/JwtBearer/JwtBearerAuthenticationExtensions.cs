using System;
using System.IO;
using System.Net.Http;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace ZServer.API.Authentication.JwtBearer;

/// <summary>
/// 
/// </summary>
public static class JwtBearerAuthenticationExtensions
{
    /// <summary>
    /// 
    /// </summary>
    /// <param name="builder"></param>
    /// <param name="configuration"></param>
    /// <param name="apiName"></param>
    /// <param name="environment"></param>
    /// <returns></returns>
    /// <exception cref="ArgumentException"></exception>
    /// <exception cref="InvalidOperationException"></exception>
    public static AuthenticationBuilder AddJwtBearerAuthentication(this AuthenticationBuilder builder,
        IConfiguration configuration,
        string apiName,
        IWebHostEnvironment environment)
    {
        var jwtBearerSettings = configuration.GetSection("JwtBearer").Get<JwtBearerSettings>();
        if (jwtBearerSettings == null)
        {
            throw new ArgumentException("JwtBearer options not found in the configuration file.");
        }

        if (string.IsNullOrWhiteSpace(jwtBearerSettings.KeyPath) &&
            string.IsNullOrWhiteSpace(jwtBearerSettings.Authority) &&
            string.IsNullOrWhiteSpace(jwtBearerSettings.MetadataAddress))
        {
            throw new InvalidOperationException(
                "JwtBearer requires KeyPath, Authority or MetadataAddress.");
        }

        var validAudience = string.IsNullOrWhiteSpace(jwtBearerSettings.ValidAudience)
            ? apiName
            : jwtBearerSettings.ValidAudience;

        if (string.IsNullOrWhiteSpace(validAudience))
        {
            throw new InvalidOperationException("JwtBearer:ValidAudience and ApiName cannot both be empty.");
        }

        // 对于本地 RSA 验签，这个要求是合理的。
        // 但是 OIDC 模式可以从发现文档中获取 issuer，框架能够使用该信息进行签发者验证。
        // 因此这里强制要求配置 ValidIssuer 可能造成重复维护。
        var localKey = LoadLocalKey(jwtBearerSettings);
        var useLocalKey = localKey != null;

        if (useLocalKey)
        {
            var signingCredentials = new SigningCredentials(
                localKey,
                SecurityAlgorithms.RsaSha256 // 非对称加密算法
            );
            builder.Services.AddKeyedSingleton("JwtBearerSigningCredentials", signingCredentials);
        }

        if (useLocalKey &&
            jwtBearerSettings.ValidateIssuer &&
            string.IsNullOrWhiteSpace(jwtBearerSettings.ValidIssuer))
        {
            throw new InvalidOperationException(
                "JwtBearer:ValidIssuer is required for local RSA validation.");
        }

        // 生产环境 issuer/audience/lifetime 必填
        if (!environment.IsDevelopment() &&
            (!jwtBearerSettings.ValidateIssuer ||
             !jwtBearerSettings.ValidateAudience ||
             !jwtBearerSettings.ValidateLifetime))
        {
            throw new InvalidOperationException(
                "Production JwtBearer configuration must enable issuer, audience, and lifetime validation.");
        }


        builder.AddJwtBearer("JwtBearer", options =>
        {
            // 自建 JWT（无 OIDC IdP，静态密钥）
            // 不要设置 Authority，MetadataAddress，RequireHttpsMetadata
            if (localKey != null)
            {
                options.Authority = null;
                options.MetadataAddress = null!;
                options.ConfigurationManager = null;
            }
            else
            {
                // 冲突：如果你手动设置了 `ConfigurationManager`，Authority **失效**。
                options.Authority = jwtBearerSettings.Authority?.TrimEnd('/');
                // 仅设置 MetadataAddress，**不设置 Authority → 不会自动填充 ValidIssuer，iss 校验失败**。
                if (jwtBearerSettings.MetadataAddress != null)
                {
                    options.MetadataAddress = jwtBearerSettings.MetadataAddress;
                }

                // 是否强制**发现文档 (metadata) 端点必须为 HTTPS**
                // 仅管控 `.well-known/openid-configuration` 的下载地址协议；**不会管控 jwks_uri**
                options.RequireHttpsMetadata = jwtBearerSettings.RequireHttpsMetadata;
            }

            options.Audience = validAudience;
            // 控制 **JWT payload 字段 → .NET Claim 类型名称 的自动映射转换开关**
            // sub -> ClaimTypes.NameIdentifier: http://schemas.xmlsoap.org/ws/2005/05/identity/claims/nameidentifier
            // 关闭是现在 WebApi / OIDC 项目**最推荐的现代配置**。
            options.MapInboundClaims = false;
            // 关闭后 HttpContext.GetTokenAsync("access_token") 返回 null，但可节省内存
            options.SaveToken = false;
            options.IncludeErrorDetails = environment.IsDevelopment();
            options.TokenValidationParameters = new TokenValidationParameters
            {
                ValidateIssuerSigningKey = jwtBearerSettings.ValidateIssuerSigningKey,
                IssuerSigningKey = localKey,
                ValidateIssuer = jwtBearerSettings.ValidateIssuer,
                // OIDC 模式下，ValidIssuer 可以不配置，框架会从发现文档中获取 issuer 并进行验证。
                // ValidIssuer = jwtBearerSettings.ValidIssuer,
                ValidateAudience = jwtBearerSettings.ValidateAudience,
                ValidAudience = validAudience,
                ValidateLifetime = jwtBearerSettings.ValidateLifetime,
                RequireSignedTokens = true,
                NameClaimType = "sub",
                RoleClaimType = "role"
            };
            if (useLocalKey)
            {
                options.TokenValidationParameters.ValidIssuer = jwtBearerSettings.ValidIssuer;
            }
        });

        return builder;
    }

    private static RsaSecurityKey LoadLocalKey(JwtBearerSettings settings)
    {
        if (string.IsNullOrWhiteSpace(settings.KeyPath))
        {
            return null;
        }

        var path = Path.GetFullPath(settings.KeyPath);
        if (!File.Exists(path))
        {
            throw new InvalidOperationException(
                $"Unable to load RSA JWK from JwtBearer:KeyPath '{path}', file is not exist.");
        }

        try
        {
            var key = RsaSecurityKeyHelper.GetRsaSecurityKey(path, true);
            return key;
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException(
                $"Unable to load RSA JWK from JwtBearer:KeyPath '{path}'.",
                ex);
        }
    }
}