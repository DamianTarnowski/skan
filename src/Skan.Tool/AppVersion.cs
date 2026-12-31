using System.Reflection;

namespace Skan.Tool;

internal static class AppVersion
{
    /// <summary>Such as "0.1.0-preview.1", without the commit it was built from.</summary>
    public static string Text { get; } = (typeof(AppVersion).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0").Split('+')[0];
}
