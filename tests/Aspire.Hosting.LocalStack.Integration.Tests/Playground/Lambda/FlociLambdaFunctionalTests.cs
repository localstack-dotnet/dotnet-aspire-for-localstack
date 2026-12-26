namespace Aspire.Hosting.LocalStack.Integration.Tests.Playground.Lambda;

/// <summary>The functional tests of the Lambda playground on Floci.</summary>
[InheritsTests]
[NotInParallel("IntegrationTests")]
[ClassDataSource<FlociLambdaFixture>(Shared = SharedType.PerTestSession)]
public sealed class FlociLambdaFunctionalTests(FlociLambdaFixture fixture) : LambdaFunctionalTests(fixture);
