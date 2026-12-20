var builder = DistributedApplication.CreateBuilder(args);

// Integration tests add their own resources before Aspire builds the application.
// The testing factory owns the built application and disposes it.
await builder.Build().RunAsync().ConfigureAwait(false);
