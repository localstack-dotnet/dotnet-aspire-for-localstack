var builder = DistributedApplication.CreateBuilder(args);

// Integration tests add their own resources before Aspire builds the application.
await using var app = builder.Build();
await app.RunAsync().ConfigureAwait(false);
