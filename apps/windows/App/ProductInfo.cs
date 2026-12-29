using System.Reflection;

namespace Automaatkorrektor.App;

internal static class ProductInfo
{
    /// <summary>As in Directory.Build.props, without the commit that the build adds after a plus sign.</summary>
    public static string Version { get; } =
        typeof(ProductInfo)
            .Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!
            .InformationalVersion.Split('+')[0];
}
