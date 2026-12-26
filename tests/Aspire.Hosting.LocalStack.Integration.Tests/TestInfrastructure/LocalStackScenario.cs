namespace Aspire.Hosting.LocalStack.Integration.Tests.TestInfrastructure;

/// <summary>An AppHost that is not built yet, with LocalStack in it.</summary>
internal sealed record LocalStackScenario(IDistributedApplicationTestingBuilder Builder, IResourceBuilder<LocalStackResource> LocalStack);
