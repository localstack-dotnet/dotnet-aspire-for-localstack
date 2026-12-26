namespace Aspire.Hosting.LocalStack.Integration.Tests.Playground.Lambda;

/// <summary>The functional tests of the Lambda playground on LocalStack.</summary>
[InheritsTests]
[NotInParallel(TestLocks.Emulators)]
[ClassDataSource<LocalStackLambdaFixture>(Shared = SharedType.PerTestSession)]
public sealed class LocalStackLambdaFunctionalTests(LocalStackLambdaFixture fixture) : LambdaFunctionalTests(fixture);
