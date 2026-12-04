using System;
using Microsoft.Extensions.DependencyInjection;

namespace LiveSniffer;

/// <summary>全局 DI 容器入口：Program 中构建，App/ViewModel 按需解析。</summary>
public static class AppServices
{
    public static IServiceProvider Provider { get; set; } = null!;
    public static T Get<T>() where T : notnull => Provider.GetRequiredService<T>();
}
