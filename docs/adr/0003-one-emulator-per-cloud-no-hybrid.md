---
status: accepted (17.0)
---

# One cloud emulator per cloud and no real-cloud hybrid

Date: 2026-12-24

An AppHost can enable at most one cloud emulator per cloud. Clouds coexist, and their vendors may differ (for example LocalStack for AWS and Floci for Azure). One workload can use both. A real-cloud hybrid within a cloud is not supported. One program can still use a real account when the AppHost says so on that program: with the developer's own AWS files on the `Contained` style, or with `AZURE_TOKEN_CREDENTIALS`. That is visible in the AppHost and never the default. The composition guard rejects conflicting declarations before any container or provisioner starts.

Count enabled cloud emulators, including third-party resources for the same cloud. A disabled declaration does not count. Referencing a package alone does not declare an emulator. The AWS Lambda Test Tool and API Gateway emulator are [local tools](../../GLOSSARY.md#clouds-and-emulators), so a function can still process events from the selected AWS backend. An Azure account already configured to use Azurite keeps that configuration; the Azure bridge adopts only the other eligible resources.

Each cloud makes that choice independently. Emulated AWS with real Azure is valid, as is real AWS with emulated Azure. An enabled emulator must not override the other cloud's ordinary configuration. A failed emulator never changes the choice. Verify the ordinary path with recording controls, without calling a real cloud.

These rules keep one answer per cloud to "where does this call go?" for every workload, and they keep process-wide state in the AWS SDK and the CDK asset uploader unambiguous until upstream offers a scoped seam.

**Rejected combinations:**
- two enabled cloud emulators for one cloud, including another package's emulator resource for that cloud;
- an AWS cloud emulator together with DynamoDB Local. The LocalStack.Client connection style cannot send one service to a different endpoint, and tables declared in a CloudFormation or CDK stack are created in the cloud emulator while a workload that references DynamoDB Local talks to DynamoDB Local. Azure has no equivalent split: each Azure resource is either run as a per-service emulator or adopted, and its workload receives that resource's own connection information;
- a resource explicitly bound to the cloud emulator of another cloud.

**Consequences:** the DynamoDB Local rule can be revisited only for tables declared in DynamoDB Local itself, after the LocalStack.Client package honors service-specific endpoints.
