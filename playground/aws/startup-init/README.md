# Data before the apps start

Two ways to create something in the emulator before the apps need it, here a verified email address in SES:

1. **A script in the emulator.** The AppHost copies `init/ready.d/01-verify-email.sh` into the folder from which the emulator runs scripts at its start.
2. **A program of your own that runs once.** `ses-seeder` starts when the emulator is healthy, creates the address and ends. `ses-consumer` waits for that and checks the address.

The program would write to your real AWS account with the emulator off, so the AppHost adds it only when the emulator is on, and never when you publish.

## Run it

You need Docker. With Floci, you need no token and no cloud account:

```sh
Playground__Emulator=floci dotnet run --project playground/aws/startup-init/LocalStack.StartupInit.AppHost
```

The AppHost takes Floci's `-compat` image, because the script calls the AWS CLI and the normal image does not have it.

| Setting | The emulator is |
| --- | --- |
| `Playground__Emulator=floci` | Floci |
| none | LocalStack, with your [activation token](../../../docs/CONFIGURATION.md#where-to-put-the-activation-token) |
| `Playground__LocalStack__UseLegacy=true` | The older LocalStack image, without a token |

The guide says [how both ways work and what happens when a script fails](../../../docs/CONFIGURATION.md#startup-initialization).
