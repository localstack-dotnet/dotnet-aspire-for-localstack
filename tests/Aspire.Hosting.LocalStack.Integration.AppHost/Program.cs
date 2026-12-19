var builder = DistributedApplication.CreateBuilder(args);

// Integration tests add their own resources before Aspire builds the application.
// The testing factory owns the built application and disposes it. Disposing it here as well would
// dispose the host on this thread when startup fails, while the test is still using the application.
await builder.Build().RunAsync().ConfigureAwait(false);
