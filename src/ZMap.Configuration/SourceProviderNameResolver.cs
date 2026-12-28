using System;
using System.Collections.Generic;
using System.Linq;
using ZMap.Configuration.Migration;
using ZMap.Source;

namespace ZMap.Configuration;

/// <summary>在显式注册的 Provider 集合中解析配置名称，不反射加载任意类型。</summary>
public static class SourceProviderNameResolver
{
    /// <summary>解析配置中的 Provider 名称、已注册 Provider 类型名或旧格式名称。</summary>
    /// <param name="providers">已注册 Provider 实例；不得为 null。</param>
    /// <param name="providerText">配置声明的 Provider 标识、类型名或旧别名。</param>
    /// <returns>匹配的 Provider；未注册时返回 null。</returns>
    public static ISourceProvider Resolve(IEnumerable<ISourceProvider> providers, string providerText)
    {
        ArgumentNullException.ThrowIfNull(providers);
        if (string.IsNullOrWhiteSpace(providerText))
        {
            return null;
        }

        var list = providers as IReadOnlyList<ISourceProvider> ?? providers.ToList();
        var text = providerText.Trim();
        var exact = list.FirstOrDefault(provider => provider != null &&
            string.Equals(provider.ProviderId, text, StringComparison.OrdinalIgnoreCase));
        if (exact != null)
        {
            return exact;
        }

        var byAlias = list.FirstOrDefault(provider => provider?.Aliases != null &&
            provider.Aliases.Any(alias => string.Equals(alias, text, StringComparison.OrdinalIgnoreCase)));
        if (byAlias != null)
        {
            return byAlias;
        }

        // 允许显式注册的新 Provider 使用自身类型名配置，但仍只匹配已注册实例。
        var typeName = text.Split(',')[0].Trim();
        var byType = list.FirstOrDefault(provider => provider != null &&
            (string.Equals(provider.GetType().FullName, typeName, StringComparison.OrdinalIgnoreCase) ||
             string.Equals(provider.GetType().Name, typeName, StringComparison.OrdinalIgnoreCase)));
        if (byType != null)
        {
            return byType;
        }

        var normalized = LegacyProviderNameNormalizer.Normalize(text);
        return string.IsNullOrWhiteSpace(normalized)
            ? null
            : list.FirstOrDefault(provider => provider != null &&
                (string.Equals(provider.ProviderId, normalized, StringComparison.OrdinalIgnoreCase) ||
                 provider.Aliases != null && provider.Aliases.Any(alias =>
                     string.Equals(alias, normalized, StringComparison.OrdinalIgnoreCase))));
    }
}
