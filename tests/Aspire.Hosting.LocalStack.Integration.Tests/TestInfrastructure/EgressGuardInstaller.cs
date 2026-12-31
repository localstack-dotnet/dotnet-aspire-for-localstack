using System.Runtime.CompilerServices;

namespace Aspire.Hosting.LocalStack.Integration.Tests.TestInfrastructure;

internal static class EgressGuardInstaller
{
    /// <summary>Runs when the test assembly loads, before any fixture, scenario or AppHost can create an SDK client, so no test can opt out.</summary>
    [ModuleInitializer]
    internal static void Install() => EmulatorEgressGuard.Install();
}
