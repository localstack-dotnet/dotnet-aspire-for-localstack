using Aspire.Hosting;

var builder = DistributedApplication.CreateBuilder(args);
var floci = builder.AddFlociForAzure();
var token = builder.AddParameter("token", secret: true);
var localStack = builder.AddLocalStackForAzure(configure: options => options.WithEnabled(false)).WithAuthToken(token);
var blobs = builder.AddAzureStorage("storage").AddBlobs("blobs");
builder.AddContainer("app", "app").WithReference(blobs).WithReference(floci).WithReference(localStack);
builder.Build().Run();
