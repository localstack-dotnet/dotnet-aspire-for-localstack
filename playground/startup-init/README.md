# Startup Initialization Playground

Demonstrates both native Aspire routes for creating emulator-only AWS resources (SES v1 email identities) at startup without a package seed API:

1. **Ready-stage init script:** `LocalStack.StartupInit.AppHost` copies `init/ready.d/01-verify-email.sh` into `/etc/localstack/init/ready.d` with `WithContainerFiles` and executable `UnixFileMode` permissions.
2. **Guarded one-shot seeder:** `ses-seeder` runs `LocalStack.StartupInit.Seeder` after `localstack` becomes healthy using auto-wired `AWS_ENDPOINT_URL`, `AWS_REGION`, and credential variables. `ses-consumer` waits with `WaitForCompletion(seeder)` before verifying the identity exists. Both are guarded by `if (localstack.Resource.IsEnabled && builder.ExecutionContext.IsRunMode)` so they stay out of the model when emulation is off and out of published manifests.

## Run

With the token-free legacy image:

```sh
Playground__LocalStack__UseLegacy=true dotnet run --project playground/startup-init/LocalStack.StartupInit.AppHost/LocalStack.StartupInit.AppHost.csproj
```

With the default current image, configure `LOCALSTACK_AUTH_TOKEN` through secure AppHost configuration or environment before running:

```sh
dotnet run --project playground/startup-init/LocalStack.StartupInit.AppHost/LocalStack.StartupInit.AppHost.csproj
```

`WaitFor(localstack)` waits for the ready stage to complete successfully. A failed script keeps the resource unhealthy, and the dashboard names it. See [Startup Initialization](../../docs/CONFIGURATION.md#startup-initialization) for the `/_localstack/init/ready` evidence and [Startup initialization callbacks](../../docs/UPGRADING.md#startup-initialization-callbacks) for migrating from 13.x `OnResourceReady` callbacks.
