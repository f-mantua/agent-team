using System.Reflection;

namespace AgentTeam.Contracts;

/// <summary>The product version (`team --version`, health endpoint): the informational version without the commit suffix.</summary>
public static class BuildInfo
{
    public static string Version { get; } =
        typeof(BuildInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
        ?? typeof(BuildInfo).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";
}
