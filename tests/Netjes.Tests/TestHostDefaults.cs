using System.Runtime.CompilerServices;

namespace Netjes.Tests;

/// <summary>
/// A test host has no use for a watcher on its settings files, and every watcher holds an inotify instance. The suite's hosts live side by side,
/// and a hosted Linux runner allows 128 instances per user, so a suite that grows past that fails at random.
/// </summary>
internal static class TestHostDefaults
{
    [ModuleInitializer]
    internal static void Initialize() => Environment.SetEnvironmentVariable("DOTNET_hostBuilder__reloadConfigOnChange", "false");
}
