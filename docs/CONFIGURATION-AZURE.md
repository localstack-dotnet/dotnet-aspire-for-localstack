# Azure Emulators (Preview)

Date: 2026-12-26

The package `LocalStack.Aspire.Hosting.Azure` runs resources of `Aspire.Hosting.Azure` on an emulator. Your apps keep their code. It does not need the
AWS package.

- `AddFlociForAzure` is the one to start with: it needs no token and starts faster.
- `AddLocalStackForAzure` [needs the Docker socket for Storage](#what-works-on-localstack-azure-today) and an activation token, in one of the
  [same places](CONFIGURATION.md#where-to-put-the-activation-token) as LocalStack for AWS. The LocalStack license behind the token has to include the Azure emulator. Without that, the emulator
  starts, but refuses the first request of a deployment with `The Azure emulator is not part of your LocalStack license.` Nothing is deployed, and the AppHost stops with a message
  that says so.

```csharp
var floci = builder.AddFlociForAzure();
var blobs = builder.AddAzureStorage("storage").AddBlobs("blobs");
builder.AddProject<Projects.Api>("api").WithReference(blobs);
```

**Which services were tried:**

| Service | LocalStack Azure | Floci Azure |
| --- | --- | --- |
| Storage: blobs, queues, tables | Works | Works |
| Key Vault | Works | Does not work with Floci 0.20.0 |
| AI Search | LocalStack does not have it | Works. A full-text search needs the Docker socket, because Floci starts another container for it |

- **Key Vault on Floci 0.20.0** has [two gaps](upstream-watch.md#live-key-vault-does-not-work-on-floci-azure). A deployment fails as soon as the AppHost declares a secret with `AddSecret`. And the Key Vault client refuses Floci's address,
  because Floci says that it is `vault.azure.net`.
- **Floci and the Docker socket:** the package does not mount it. Add `.WithBindMount("/var/run/docker.sock", "/var/run/docker.sock")` to `AddFlociForAzure`. It gives the emulator full
  control over Docker on your machine.
- **Every other service was not tried.** You can declare it, but [its address can stop the deployment](#deployments-run-on-your-machine).

Both are enabled by default and always return a builder. Turn one off in the configuration:

```json
{
  "Aspire": {
    "Hosting": {
      "Floci": { "Azure": { "Enabled": false } },
      "LocalStack": { "Azure": { "Enabled": false } }
    }
  }
}
```

With the emulator off, and when you publish, the package adds nothing and your apps use real Azure.

## What you can combine

- One Azure emulator per AppHost. The Azure emulator of `CommunityToolkit.Aspire.Hosting.Floci` counts too; its AWS and GCP emulators do not.
- A Storage account with `RunAsEmulator()` stays on Azurite, also next to accounts that the emulator serves. Foundry Local (`RunAsFoundryLocal()`) is left alone in the same way.

## Which apps get settings

An app gets the settings of the emulator when it has a reference: to an Azure resource that the emulator serves, as in the example, or to the
emulator itself with `WithReference(floci)`. `WaitFor` alone is not enough. A resource that you use only inside a `WithEnvironment(context => ...)` or
`WithArgs(context => ...)` callback is not seen either; add `WithReference(floci)` then.

**A program on your machine without such a reference loses your real Azure login.** Azure has no setting that moves a program to the emulator, as AWS has. Without
this rule, `DefaultAzureCredential` would sign in as you, without a message. The package does two things:

- It sets `AZURE_TOKEN_CREDENTIALS=EnvironmentCredential`, and it puts an empty value over each `AZURE_*` identity name that the program would inherit from your
  shell. A program that asks for a login then stops with an error of its own. A program that does not use Azure notices nothing.
- It writes one line about this into the log of the program.

What you set on the program in the AppHost stays. **A program that needs real Azure on purpose** gets its login back with one line:

```csharp
builder.AddProject<Projects.Reports>("reports").WithEnvironment("AZURE_TOKEN_CREDENTIALS", "AzureCliCredential");
```

This does not stop:

- `az`, `azd` or Terraform that the AppHost starts as a program;
- code that names a credential itself, such as `new AzureCliCredential()`;
- a key, a password or a connection string in the app's own settings;
- an older Azure library that does not know this value. It is known from `Azure.Identity` 1.15.0 for .NET, `azure-identity` 1.24.0 for Python,
  `@azure/identity` 4.11.0 for JavaScript, `azidentity` 1.11.0 for Go and `azure-identity` 1.17.0 for Java.

A container without a reference is not changed. It does not inherit your shell and does not see your login.

On Floci, `DefaultAzureCredential` signs in with a managed identity of the emulator. The package hides the `AZURE_*` identity of your machine from the app.

## Deployments run on your machine

Aspire deploys your Azure resources to the emulator, with its own provisioning. You need no Azure account and no login.

- **You need the Bicep compiler:** `bicep` on the `PATH`, or an Azure CLI in which Bicep is already installed. The package does not install it.
- **Every start deploys again.** The package keeps the state of the deployment in memory. It neither reads nor changes the Azure deployment state in your
  user secrets.
- **When a deployment fails, the AppHost stops** with exit code 1. The log names the resource and the reason. This also happens when the
  package finds an address in an output and cannot show that it ends at the emulator. On LocalStack, an address passes when it is LocalStack's own name with the port of
  the emulator. On Floci, only the addresses of Storage and AI Search pass, because Floci gives out the public names of Azure and the package has to translate them.
- **An output with a storage connection string needs endpoints.** With only the name and the key of the account, the deployment stops, because the Storage clients would go to public
  Azure. Name the endpoint of every storage service that your app uses, and add an output `name` with the name of the account. A string with the endpoint of only one service passes, and
  [a client for another one goes to public Azure](#what-the-azure-identity-sentinel-can-read).
- **Not every public address is found.** The package checks an output when its name ends in `Endpoint`, `Uri` or `Url`, or when the value looks like a URL or like
  the address of some Azure services. A bare host name in another output can pass, for example `myregistry.azurecr.io` or `myhub.service.signalr.net`, and your app would call it.
- The health checks of `AddBlobs` and `AddQueues` ask the emulator, not Azure.
- **Do not name a health check of your own `<resource>_check`** on a resource that runs on the emulator, for example `tables_check` on `AddTables("tables")`. Aspire uses this name for checks that sign in to Azure, so the
  AppHost stops when it finds one that the package does not know. The message names the check. On blobs, queues and what is in them, the
  package takes such a check for Aspire's and replaces it without a message. Any other name is fine.
- **Some resources of Aspire stop the AppHost too,** because the package does not know their check:
  - a Kusto cluster or database. Its `RunAsEmulator()` runs it in a container, and then the package leaves it alone.
  - the obsolete `AsAzureSqlDatabase()`, `AsAzurePostgresFlexibleServer()` and `AsAzureRedis()`. The ordinary server without this call runs in a container.

## What is inside the Azure emulator

Below the emulator, the dashboard has rows for the blob containers, the queues and the tables of your storage accounts, also when an app created them, and one row for all Azure resources. A
row that would be empty is not there. **List resources** on the emulator shows the same as text, also on the command line and for AI agents:

```sh
aspire resource floci-azure list-resources
```

- **Of every other Azure resource you see only its name and its type,** for example of a key vault or a search service. What is inside it does not show.
- **The name of the storage account stands before each name,** as in `storage1a2b3c/orders`. Aspire makes a new account name at each start.
- **When one account does not answer,** the others still show, and the row says what is missing.

To have no rows, and no question to the emulator every five seconds, set `ShowResources` to `false` as [on AWS](CONFIGURATION.md#what-is-inside-the-emulator); the configuration
is `Aspire:Hosting:Floci:Azure:ShowResources` or `Aspire:Hosting:LocalStack:Azure:ShowResources`. **List resources** and the commands that create stay; the commands on the rows go with the rows.

Aspire links each Azure deployment to the real Azure portal. The package takes this link away, because the resource is not there. Aspire still writes the address into the log of the
resource and into the answer of its command `get-azure-resource`. Do not follow it.

## Work with what is inside the Azure emulator

The commands work as [on AWS](CONFIGURATION.md#work-with-what-is-inside-the-emulator), with the same rules for the command line, for AI agents and for what goes into a log:

| Row | Command | What it does |
| --- | --- | --- |
| The emulator | `create-queue`, `create-container` | Creates a queue or a blob container in a storage account that you choose. Floci accepts names that Azure refuses. |
| Queue Storage | `look-at-messages` | Shows up to 20 messages of a queue. Looking does not take them. A message that is Base64 shows as text, and its line says so. |
| Queue Storage | `send-message` | Sends a text to a queue. |
| Queue Storage | `empty-queue` | Deletes all messages of a queue, after a question. Only in the dashboard: called from anywhere else, it refuses. |
| Blob Storage | `upload` | Stores a file or a text in a container. A blob that has this name already is replaced. |

```sh
aspire resource floci-azure-queues send-message --queue storage1a2b3c/orders --message hello
```

**Encode as Base64** is on when you send a message, because Azure Functions moves a message in another form to the poison queue. Turn it off (`--base64 false`) for an app that reads plain text:

- **Azure Functions:** when `host.json` has `"messageEncoding": "none"` under `extensions` and `queues`. The [`functions` example](../playground/azure/functions/) has it.
- **An app with the queue client of the Azure SDK for .NET:** unless it sets `MessageEncoding` to `Base64`.

## Certificates on Floci Azure

An app has to trust Floci's certificate, or its requests fail. There are two:

- **Aspire's developer certificate,** when your machine trusts it. Then every .NET app on your machine trusts Floci too. `aspire run` creates and trusts this
  certificate at its first start, or you do it once with `dotnet dev-certs https --trust`. Floci needs its private key for this, so Aspire puts the certificate and
  the key into the Floci container.
- **A certificate that Floci makes at each start,** in every other case. This also happens when your developer certificate comes from an old SDK and has no name for a
  container.

The package never changes the certificate stores of your machine or your user. To keep the developer certificate out of the container, call
Aspire's `WithoutHttpsCertificate()` on Floci. Aspire marks that method as experimental.

| Where the app runs | Does it trust Floci? |
| --- | --- |
| A .NET app on Linux | Yes, with both certificates. |
| A .NET app in a container | Yes, with both, also when the image does not run as root. |
| A .NET app on Windows or macOS | With the developer certificate. Without it, no, and a warning in the log of the app says what to do. |
| A Go app on Linux | Yes, with both. |
| A Go app in a container | Yes. Tried with a certificate that Floci made. |
| An app in another language | In a container, `curl` and Python's own `ssl` do. Python's `requests`, which the Azure SDK for Python uses, and Node need one more setting, shown below the table. Java was not tried. On your machine, Aspire's own methods, such as `AddNodeApp`, set what those need. |

**Node and Python's `requests` in a container** have a variable of their own for certificates. Set it with Aspire's `WithCertificateTrustConfiguration`:

```csharp
var uploads = builder.AddAzureStorage("storage").AddBlobs("uploads");

builder.AddContainer("node-app", "my-node-image")
    .WithReference(uploads)
    .WithCertificateTrustConfiguration(trust =>
    {
        trust.EnvironmentVariables["NODE_EXTRA_CA_CERTS"] = trust.CertificateBundlePath;
        return Task.CompletedTask;
    });
```

For `requests` the name is `REQUESTS_CA_BUNDLE`. It replaces the public certificates, so the app can then call Floci and no public HTTPS address.

**The address in a container is `https://<name>.dev.internal:10000`,** where `<name>` is the name of the Floci resource. The package gives it to your apps. If you
write an address yourself, use this one with HTTPS: no certificate contains the short name. HTTP also works with the short name.

**A Go app stops when your shell has `AZURE_CLIENT_ID`,** with `empty managedidentity.UserAssignedClientID`. The package puts an empty value over such a name, so
that the app does not use your login, and Go's Azure library refuses an empty one. Start the AppHost without the variable.

**After a restart of Floci,** its resources are gone, and a certificate of its own is new. Run the **Reprovision** command on the Azure resources in the dashboard, then
restart the apps.

**Start a container twice when it is persistent and has `WithExplicitStart()`.** Aspire creates such a container when the AppHost starts, before Floci has made its certificate, and gives it the
certificate only from the second start on. This does not happen with the developer certificate.

**If your app on Linux or in a container has certificates of its own,** add them with Aspire's `WithCertificateAuthorityCollection` or `WithCertificateTrustConfiguration`.
Aspire replaces a value that you set directly in `SSL_CERT_DIR`. Aspire's `CertificateTrustScope` decides what happens to the rest:

- `Append`, the default, keeps your `SSL_CERT_FILE` and adds Floci to the folders of the system.
- `Override` and `System` replace `SSL_CERT_DIR` and `SSL_CERT_FILE`. Floci is included.
- With `None`, the app does not trust Floci, and a warning says so.

## What works on LocalStack Azure today

These statements are for `localstack/localstack-azure:2026.12.2`. The one about startup scripts was tried on 2026.12.0.

- **Deployments reach the emulator.** It answers deployment requests only for the host and port it advertises. The package
  sets `LOCALSTACK_HOST` to `localhost.localstack.cloud:<host port>`. To use another value, call
  `WithEnvironment("LOCALSTACK_HOST", ...)` on the builder that `AddLocalStackForAzure` returns.
- **Storage accounts need the Docker socket.** The emulator starts one more container for each Storage account. Without
  the socket the deployment fails and the AppHost stops. The package does not mount the socket for you, because it
  gives the emulator full control over Docker on your machine:

  ```csharp
  builder.AddLocalStackForAzure()
      .WithBindMount("/var/run/docker.sock", "/var/run/docker.sock");
  ```

- **An app signs in without a change,** on your machine and in a container, as on Floci. The emulator gives out managed identity tokens only to requests that are
  addressed to `169.254.169.254`, the fixed address of an Azure machine. The package puts a small script into the emulator's container that passes the request of your app
  on, and points the app at it. The token comes from LocalStack. The app needs a library that knows `AZURE_TOKEN_CREDENTIALS`; the versions are under
  [Which apps get settings](#which-apps-get-settings).
- **A container finds the storage through host entries.** The storage names of the emulator, such as `<account>.blob.core.azure.localhost.localstack.cloud`, point to
  the machine itself. A container that refers to an Azure resource gets an entry (`--add-host`) for each name that the deployment gave out, with the address of the
  emulator's container. When the emulator restarts, restart the container too. This was tried with Docker, not with Podman.
- **Mount startup scripts of your own on `/etc/localstack/init/ready.d`.** The package puts its script into `start.d` beside it. With a read-only folder on
  `/etc/localstack/init` or on `start.d`, the emulator does not start. With a writable one, the script lands in your folder and belongs to root.
- **Behind a company proxy,** add `.localhost.localstack.cloud` to `NO_PROXY`. The storage addresses are names under it, and your app would send its requests to the
  proxy. An app in a container that has a proxy also needs `.dev.internal` there, on LocalStack and on Floci: the emulator has a name under it for containers. The
  package's own requests to the storage names do not use a proxy.
- **`WaitFor` on a Storage child works.** It takes longer than on Floci, because the emulator starts a container for each Storage account.

If your workload has its own local identity endpoint, set `AZURE_TOKEN_CREDENTIALS=ManagedIdentityCredential` together with
`IDENTITY_ENDPOINT` and `IDENTITY_HEADER`. With only one of the last two, the client would ask the machine for its real
identity, so the workload is rejected. It is also rejected when you set `AZURE_TOKEN_CREDENTIALS` to
`EnvironmentCredential` yourself, and when your shell has it with a value that leads to a real login, such as `dev`, `prod` or
`AzureCliCredential`. Unset it in the shell then.

Code that creates one specific credential itself, such as `new AzureCliCredential()`, is not covered.

## What the Azure identity sentinel can read

Before an app with settings from the package starts, the package looks for public Azure addresses in `ConnectionStrings__*`, `Aspire__Azure__*` and
`IDENTITY_ENDPOINT`, and stops the app when it finds one. It knows every address under `windows.net`, for example of Storage, Service Bus and Azure SQL, and the addresses of Key
Vault, App Configuration, Cosmos DB, Azure Resource Manager and the Microsoft sign-in, and the address that gives an Azure machine its identity. A Storage connection string with an account name and no address
counts too, because the client then uses the public one.

**It does not find:**

- an address under another name, of another service such as Azure OpenAI or Azure Database for PostgreSQL, or in a national cloud;
- a value that is known only later, such as a deployment output, an endpoint or a parameter that you still have to enter. Deployment outputs have
  [a check of their own](#deployments-run-on-your-machine);
- a connection string that names the address of one Storage service, for example queues, when the app then uses another one.

A credential setting is stricter. `AZURE_TOKEN_CREDENTIALS` must be a plain string. A parameter or an expression in
`AZURE_CLIENT_SECRET` or another `AZURE_*` identity key is rejected like a plain value. On Floci Azure the package
replaces or removes these settings itself.
