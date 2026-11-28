---
status: accepted (17.0, implementation pending)
---

# One cloud emulator per cloud and no real-cloud hybrid

An AppHost declares at most one cloud emulator per cloud. Clouds coexist, and their vendors may differ (for example LocalStack for AWS and Floci for Azure). AWS local tools and Azure per-service emulators run alongside a cloud emulator. A real-cloud hybrid is not supported. The composition guard rejects every unsupported combination before any container or provisioner starts.

These rules keep one answer to "where does this call go?" for every workload, and they keep process-wide state in the AWS SDK and the CDK asset uploader unambiguous until upstream offers a scoped seam.

**Rejected combinations:**
- two cloud emulators for one cloud, including another package's emulator resource for that cloud;
- an AWS cloud emulator together with DynamoDB Local. The LocalStack.Client connection style cannot send one service to a different endpoint, and tables declared in a CloudFormation or CDK stack are created in the cloud emulator while a workload that references DynamoDB Local talks to DynamoDB Local. Azure has no equivalent split: each Azure resource is either run as a per-service emulator or adopted, and its workload receives that resource's own connection information;
- a resource explicitly bound to the cloud emulator of another cloud.

**Consequences:** the DynamoDB Local rule can be revisited only for tables declared in DynamoDB Local itself, after the LocalStack.Client package honors service-specific endpoints.
