# Feature table

Date: 2026-12-26

**The same AppHost and the same application code run on a local emulator or on real AWS and Azure by changing one setting, and with the emulator on, nothing silently reaches the real cloud.** ([Vision](VISION.md))

This table is the definition of done for 17.0. It says what a developer can do, on which backend it works and what proves it. `check-repository` checks that a named test exists, not that it proves the row. The [roadmap](https://github.com/localstack-dotnet/.github/blob/main/roadmap/aspire-hosting.md) says what happens next.

## Rules

- `Proven`: a test fails when the capability breaks on that backend, and CI runs it. What depends on the emulator needs a test with the real container. A test without a container proves only what the package itself decides, such as a setting or a refusal. When both vendors of a cloud run the same package code, one such test counts for both.
- `Partly [n]`: only a part works, or the capability exists without enough proof. Note `n` below the table says what is missing.
- `Planned`: the 17.0 plan includes it, and nothing has shown it yet.
- `Not offered [n]`: 17.0 does not have it. Note `n` says why. Only the maintainer decides this state; the note says so while a decision is still open.
- The proof names the backend and then its tests as `Class.Method`. `check-export`, `check-apphosts` and `verify-consumer` are commands of `tools/localstack-tool.cs` that CI runs. A proof on a `Partly` or `Not offered` state covers only the part that exists.
- CI runs the tests with containers on Linux only, on both target frameworks. LocalStack AWS runs them on the older image and on the current one.
- A pull request runs the older LocalStack image and Floci. The current LocalStack image, LocalStack Azure and `verify-consumer` run on pushes to the integration branch and on manual runs.
- The change that adds, breaks or proves a capability, or removes its proof, updates its row.

## Start and switch

| # | Capability | LocalStack AWS | Floci AWS | LocalStack Azure | Floci Azure | Proof |
| --- | --- | --- | --- | --- | --- | --- |
| 1 | One line in the AppHost starts the emulator and points its cloud's resources and apps at it | Proven | Proven | Proven | Proven | LocalStack AWS: `AllowedCompositionTests.CloudFormation_Playground_Provisions_And_Routes_Frontend`; Floci AWS: `FlociEndpointContractTests.Host_And_Container_Compare_Endpoints_With_Returned_QueueUrl_And_Round_Trip`; LocalStack Azure: `LocalStackAzureSignInTests.An_Unchanged_App_Uses_Storage_And_A_Vault_On_The_Machine_And_In_A_Container`; Floci Azure: `FlociAzureProvisioningTests.Current_Provisioning_Task_Releases_Both_Workloads` |
| 2 | One setting switches the emulator off; the AppHost is then as if it had never been declared, so resources and app code stay as they are | Proven | Proven | Proven | Proven | LocalStack AWS: `AddLocalStackTests.AddLocalStack_Returns_A_Builder_When_Disabled_And_Adds_No_Resource`, `CloudFormationAutoWireRuleTests.Nothing_Is_AutoWired_When_Disabled`; Floci AWS: `AddFlociForAwsTests.AddFlociForAws_Returns_A_Builder_When_Disabled_And_Adds_No_Resource`; LocalStack Azure, Floci Azure: `AzureBridgeTests.Disabled_And_Publish_Preserve_The_Original_Model` |
| 3 | Changing the vendor means changing only the emulator's declaration | Proven | Proven | Partly [1] | Partly [1] | LocalStack AWS, Floci AWS: `AllowedCompositionTests.CloudFormation_Playground_Provisions_And_Routes_Frontend`; LocalStack Azure, Floci Azure: `AzureBridgeTests.Nested_Configuration_Keys_Bind_Independently_For_Each_Azure_Vendor` |
| 4 | The order of the declarations in the AppHost does not matter | Proven | Proven | Proven | Proven | LocalStack AWS: `AllowedCompositionTests.Lambda_Playground_Stack_And_Tools_Before_Emulator_Route_Both_Sides`; Floci AWS: `AllowedCompositionTests.Cdk_Playground_Stack_Before_Emulator_Provisions`; LocalStack Azure, Floci Azure: `AzureProvisioningTests.Enabled_Backend_Wires_InMemory_State_And_Synthetic_Credential_Regardless_Of_Declaration_Order`, `AzureBridgeTests.Only_Eligible_Resources_Are_Adopted` |
| 5 | An app can refer to the emulator; it then waits for it, and the dashboard shows the link | Proven | Proven | Partly [2] | Proven | LocalStack AWS: `CloudEmulatorReferenceExtensionsTests.Reference_Is_Idempotent`; Floci AWS: `AddFlociForAwsTests.Disabled_Reference_Does_Not_Select_The_Enabled_Sibling`; Floci Azure: `AzureBridgeTests.Enabled_WithReference_Adds_Wait_And_Relationship_Once` |
| 6 | A reference to a switched-off emulator, or a wait for it, neither blocks an app nor sends it to another emulator | Proven | Proven | Proven | Proven | LocalStack AWS: `AwsBridgeTests.Disabled_Emulator_Drops_User_Waits_And_Logs_Once`, `AddFlociForAwsTests.Disabled_Reference_Does_Not_Select_The_Enabled_Sibling`; Floci AWS: `AddFlociForAwsTests.Disabled_Reference_Does_Not_Select_The_Enabled_Sibling`; LocalStack Azure, Floci Azure: `AzureBridgeTests.Disabled_Emulator_Drops_User_Waits_And_Logs_Once_With_Its_Configuration_Key`, `AzureBridgeTests.Disabled_And_Publish_Preserve_The_Original_Model` |

- [1] Each vendor has its own switch, but no test runs the same resources and apps on both vendors.
- [2] The code is shared by both Azure backends, but the named test declares only Floci.

## Emulator container

| # | Capability | LocalStack AWS | Floci AWS | LocalStack Azure | Floci Azure | Proof |
| --- | --- | --- | --- | --- | --- | --- |
| 7 | An app that waits starts only when the emulator reports ready, not when its container runs | Proven | Proven | Partly [3] | Partly [4] | LocalStack AWS: `StartupInitScriptTests.Failed_Ready_Script_Is_Observable`; Floci AWS: `FlociReadinessTests.Disabled_Required_Service_Via_Differing_Config_Switch_Is_Never_Healthy`; Floci Azure: `FlociAzureProvisioningTests.Current_Provisioning_Task_Releases_Both_Workloads` |
| 8 | The emulator gets a free port, so several AppHosts can run side by side | Proven | Proven | Proven | Proven | LocalStack AWS: `LocalStackEndpointContractTests.Host_And_Managed_Container_Client_Requests_Use_Their_Own_Network`; Floci AWS: `FlociEndpointContractTests.Host_And_Container_Compare_Endpoints_With_Returned_QueueUrl_And_Round_Trip`; LocalStack Azure: `LocalStackAzureSignInTests.An_Unchanged_App_Uses_Storage_And_A_Vault_On_The_Machine_And_In_A_Container`; Floci Azure: `FlociAzureProvisioningTests.Current_Provisioning_Task_Releases_Both_Workloads` |
| 9 | The activation token comes from configuration or a secret parameter; without one, no container starts and the message says what to do | Proven | Not offered [5] | Partly [6] | Not offered [5] | LocalStack AWS: `ActivationGuardStartupTests.Blank_Activation_Fails_Before_A_Container_Is_Created`, `LocalStackActivationTests.Caller_Token_Wins_Over_Configuration_And_A_Raw_Environment_Value`; LocalStack Azure: `AzureBridgeTests.LocalStack_Azure_Requires_Activation_Token_For_Pinned_Image_And_Redacts_Errors` |
| 10 | An older image runs without a token | Proven | Not offered [7] | Not offered [7] | Not offered [7] | LocalStack AWS: `PersistentLifetimeTests.Persistent_Explicit_Start_With_A_Late_Legacy_Selection_Reaches_Healthy_Without_A_Token` |
| 11 | Another image, tag or registry can be chosen with Aspire's own methods | Proven | Partly [8] | Partly [8] | Partly [8] | LocalStack AWS: `LocalStackContainerTests.Native_Image_Overrides_Win_Over_The_Legacy_Preset_In_Either_Order` |
| 12 | The container can stay between two runs of the AppHost | Proven | Proven | Partly [9] | Partly [9] | LocalStack AWS, Floci AWS: `PersistentLifetimeTests.Persistent_Emulator_Reuses_The_Cdk_Bootstrap_When_The_Digest_Matches` |
| 13 | Data survives when the container is replaced | Not offered [10] | Proven | Not offered [11] | Not offered [11] | Floci AWS: `FlociEndpointContractTests.Data_Volume_Survives_Container_Replacement` |
| 14 | The emulator's log level is set with the standard `LogLevel` | Partly [12] | Partly [12] | Not offered [13] | Not offered [13] | LocalStack AWS: `LocalStackLogLevelTests.WithLogLevel_Emits_The_Expected_Native_Level_Accepted_By_LocalStack_4_14`; Floci AWS: `FlociContainerTests.Floci_Log_Level_Maps_To_Quarkus` |
| 15 | The emulator gets the Docker socket when the AppHost asks for it, and only then | Partly [14] | Partly [14] | Not offered [15] | Not offered [16] | LocalStack AWS: `LocalStackContainerTests.Docker_Host_Is_Set_Only_With_The_Socket`; Floci AWS: `FlociContainerTests.Docker_Socket_Mounts_Only_The_Socket_Without_Docker_Host_Or_Root` |

- [3] An app waits for its storage on this backend. No test checks that it waits for the emulator itself.
- [4] An app starts when the emulator is healthy. No test shows an app that is held back because the emulator is not.
- [5] Floci needs no token.
- [6] The refusal is tested only in the model, and `WithAuthToken` has no test.
- [7] Only LocalStack for AWS has an image from before the token.
- [8] The methods work on the resource, but no test replaces the image on this backend.
- [9] Aspire's lifetime method works on the resource, but no test starts an AppHost twice on a kept container of this backend.
- [10] LocalStack returned incomplete S3 objects after its container was replaced, so the helper was removed. The maintainer has not confirmed this cut yet.
- [11] The specification asks for this only on the AWS backends.
- [12] The setting is checked in the model. No test checks that the emulator accepts each level.
- [13] There is no helper; an AppHost can pass the vendor's own setting with `WithEnvironment`.
- [14] The mount is checked in the model. No test runs anything in the emulator that needs it.
- [15] There is no helper, although Storage on this emulator needs the socket.
- [16] There is no helper, and no planned scenario needs one.

## AWS apps

| # | Capability | LocalStack AWS | Floci AWS | Proof |
| --- | --- | --- | --- | --- |
| 16 | A .NET app that uses LocalStack.Client reaches the emulator without a change | Proven | Proven | LocalStack AWS, Floci AWS: `ClientStyleStandardSettingsTests.Client_And_Plain_Sdk_Code_In_One_Project_Reach_The_Emulator` |
| 17 | A .NET app that uses only the official AWS SDK reaches the emulator; LocalStack.Client is not needed | Proven | Proven | LocalStack AWS, Floci AWS: `ClientStyleStandardSettingsTests.Client_And_Plain_Sdk_Code_In_One_Project_Reach_The_Emulator` |
| 18 | Any other program that the AppHost starts reaches the emulator through the standard AWS settings | Partly [17] | Partly [17] | LocalStack AWS, Floci AWS: `ConnectionStyleScenarioTests.Unreferenced_Executable_Reaches_The_Emulator`, `OtherLanguageProgramTests.Python_And_The_Aws_Cli_Reach_The_Emulator` |
| 19 | JavaScript, Python and Go apps that are added with Aspire's own methods reach the emulator | Partly [18] | Proven | LocalStack AWS, Floci AWS: `OtherLanguageProgramTests.Python_App_Uses_The_Emulator_Beside_A_Profile_In_The_Shell`; Floci AWS: `OtherLanguageProgramTests.JavaScript_App_Takes_No_Keys_From_A_Profile_In_Its_Env_File`, `OtherLanguageProgramTests.Go_App_Uses_The_Emulator_Beside_A_Profile_In_The_Shell` |
| 93 | Java apps that are added with Aspire's own methods reach the emulator | Partly [19] | Partly [19] | None |
| 20 | A ready-made container that uses a stack, one of its outputs or an AWS configuration reaches the emulator | Proven | Partly [20] | LocalStack AWS: `ConnectionStyleScenarioTests.AwsCli_Container_With_A_Stack_Reference_Lists_Buckets`; Floci AWS: `FlociEndpointContractTests.Host_And_Container_Compare_Endpoints_With_Returned_QueueUrl_And_Round_Trip` |
| 21 | A container that is built from a Dockerfile reaches the emulator without a reference | Proven | Partly [21] | LocalStack AWS: `WorkloadAutoWireTests.Dockerfile_Container_Is_AutoWired_Without_A_Reference` |
| 22 | A container that has nothing to do with AWS is left alone, also when it waits for the emulator | Proven | Proven | LocalStack AWS, Floci AWS: `WorkloadAutoWireTests.Redis_Container_Gets_No_Aws_Or_LocalStack_Keys`, `WorkloadAutoWireTests.Container_That_Only_Waits_For_The_Emulator_Is_Not_AutoWired` |
| 23 | Programs on the machine and containers each get an address that works from where they run | Proven | Proven | LocalStack AWS: `LocalStackEndpointContractTests.Host_And_Managed_Container_Client_Requests_Use_Their_Own_Network`; Floci AWS: `FlociEndpointContractTests.Host_And_Container_Compare_Endpoints_With_Returned_QueueUrl_And_Round_Trip` |
| 24 | The queue URL that SQS returns works from the machine and from a container | Proven | Partly [22] | LocalStack AWS: `LocalStackEndpointContractTests.Host_Executable_Sends_To_The_Returned_QueueUrl_With_A_Pinned_Host_Port`, `LocalStackEndpointContractTests.Container_Sends_To_The_Returned_QueueUrl_From_The_Container_Network`; Floci AWS: `FlociEndpointContractTests.Host_And_Container_Compare_Endpoints_With_Returned_QueueUrl_And_Round_Trip` |
| 25 | The kind of AWS settings can be chosen for one app or for all | Proven | Proven | LocalStack AWS, Floci AWS: `WorkloadAutoWireTests.Workload_Override_Beats_Global_Override_Beats_Type_Default` |
| 26 | Region and local keys can be set, and the region of the AWS configuration is used when none is set | Proven | Proven | LocalStack AWS: `AddLocalStackTests.Explicit_Region_Beats_The_Referenced_AwsSdkConfig`, `AddLocalStackTests.Configure_Can_Enable_A_Disabled_Section_And_Override_Credentials`; Floci AWS: `FlociContainerTests.Default_Region_Follows_Late_AwsSdkConfig_Reference`, `AddFlociForAwsTests.Configure_Runs_After_The_Floci_Section` |
| 27 | AWS services chosen from a typed list must be running before apps start | Proven | Proven | LocalStack AWS: `EagerServicesTests.LocalStack_Should_Eagerly_Load_Multiple_Services_Async`; Floci AWS: `FlociReadinessTests.Shared_Status_Key_Is_Required_Once_And_Unrelated_Services_Stay_Enabled` |
| 28 | A chosen service that the emulator does not have is refused before anything starts | Proven | Proven | LocalStack AWS: `LocalStackContainerTests.Unmapped_Service_Fails_Before_Start_With_Zero_Provisioning`; Floci AWS: `FlociContainerTests.Explicit_Unlisted_Service_Fails_Before_Start`, `FlociContainerTests.Explicit_Hidden_Service_Fails_Before_Start` |
| 29 | Every service of the emulator can be used; the package keeps no list of allowed services | Partly [23] | Partly [24] | LocalStack AWS: `StartupInitScriptTests.Ready_Stage_Script_Runs_Before_Dependents_Start`, `LocalStackLambdaFunctionalTests.UrlShortener_Should_Generate_QrCode_Asynchronously`; Floci AWS: `FlociReadinessTests.Shared_Status_Key_Is_Required_Once_And_Unrelated_Services_Stay_Enabled`, `FlociEndpointContractTests.Data_Volume_Survives_Container_Replacement` |
| 30 | A script in the emulator creates data before the apps start | Proven | Proven | LocalStack AWS: `StartupInitScriptTests.Ready_Stage_Script_Runs_Before_Dependents_Start`; Floci AWS: `StartupSampleTests.Script_And_One_Time_Program_Create_Data_Before_The_Apps_Start` |
| 31 | A one-time app of the developer creates data, and the other apps wait until it has succeeded | Proven | Proven | LocalStack AWS: `StartupSeederTests.Seeder_Completes_Before_Its_Consumers`; Floci AWS: `StartupSampleTests.Script_And_One_Time_Program_Create_Data_Before_The_Apps_Start` |

- [17] The AWS CLI is proven in version 2, here and in row 20; [version 1 calls real AWS](upstream-watch.md#live-aws-cli-version-1-ignores-the-endpoint-for-some-services) for SQS and some other services.
- [18] Tests start a Python app with `AddPythonApp` on both emulators, and a Node app with `AddNodeApp` and a Go app with `AddGoApp` on Floci only. The settings are the same on both.
- [19] No test starts a Java app. It was tried once by hand on Floci, on 2026-12-23, with a profile in the shell: `AddJavaApp` of `Aspire.Hosting.Java` 17.0.0-preview.1, Java 17, and the AWS SDK for Java 2.40.0. The app used the emulator's address, region and keys. That Aspire package has no stable release yet.
- [20] The live container refers to the emulator itself and uses `curl` with fixed keys.
- [21] The code is shared by both AWS backends, but the named test declares only LocalStack.
- [22] Floci returns one address to every caller, and it works only from the machine. A container has to call its configured endpoint instead.
- [23] The code has no such list. The live tests cover S3, SQS, SES, DynamoDB and CloudFormation.
- [24] The code has no such list. The live tests cover S3, SQS, DynamoDB, STS and CloudFormation.

## AWS provisioning

| # | Capability | LocalStack AWS | Floci AWS | Proof |
| --- | --- | --- | --- | --- |
| 32 | A CloudFormation template deploys to the emulator, and apps receive its outputs | Proven | Proven | LocalStack AWS, Floci AWS: `AllowedCompositionTests.CloudFormation_Playground_Provisions_And_Routes_Frontend` |
| 33 | An existing CloudFormation stack in the emulator can be imported; it is only read | Proven | Proven | LocalStack AWS, Floci AWS: `ExplicitReferenceContractTests.Imported_Stack_Is_Read_Only_And_Auto_Wired_By_Presence` |
| 34 | A CDK stack deploys to the emulator, and apps receive its outputs | Proven | Proven | LocalStack AWS, Floci AWS: `AllowedCompositionTests.Cdk_Playground_Provisions_Bootstrap_Before_Stack_And_Routes_Frontend` |
| 35 | The CDK bootstrap is added by itself, and a kept emulator does not deploy it again | Proven | Proven | LocalStack AWS, Floci AWS: `PersistentLifetimeTests.Persistent_Emulator_Reuses_The_Cdk_Bootstrap_When_The_Digest_Matches` |
| 36 | Files and ZIP archives that belong to a CDK stack are uploaded to the emulator by themselves | Partly [25] | Partly [25] | LocalStack AWS, Floci AWS: `CdkAssetUploadRedirectTests.Region_Configured_Client_Redirects_Despite_An_Ambient_Endpoint` |
| 37 | When the bootstrap fails, the CDK stacks that need it stop instead of waiting forever | Proven | Partly [26] | LocalStack AWS: `CdkBootstrapProvisioningTests.Bootstrap_Provisioning_Failure_Faults_Both_Dependents_Before_They_Deploy` |
| 38 | The dashboard does not link a local stack to the real AWS console | Proven | Proven | LocalStack AWS, Floci AWS: `AllowedCompositionTests.Cdk_Playground_Provisions_Bootstrap_Before_Stack_And_Routes_Frontend` |

- [25] `Aspire.Hosting.AWS` never uploads the files, so [a stack that needs them fails](CONFIGURATION.md#a-cdk-stack-with-files-fails-with-the-specified-key-does-not-exist). The [cause](upstream-watch.md#live-aspirehostingaws-does-not-upload-the-files-of-a-cdk-stack) is not in the emulator. The test covers our part, the redirect of that upload, without an emulator.
- [26] The code is shared by both AWS backends, but the named test does not use Floci.

## AWS local tools

| # | Capability | LocalStack AWS | Floci AWS | Proof |
| --- | --- | --- | --- | --- |
| 39 | A Lambda function in AWS's own local Lambda tool uses the emulator's tables and buckets | Proven | Proven | LocalStack AWS: `LocalStackLambdaFunctionalTests.UrlShortener_Should_Generate_QrCode_Asynchronously`; Floci AWS: `FlociLambdaFunctionalTests.UrlShortener_Should_Generate_QrCode_Asynchronously` |
| 40 | AWS's own local API Gateway tool calls functions that use the emulator | Proven | Proven | LocalStack AWS: `LocalStackLambdaFunctionalTests.Redirecting_Url_Should_Send_Analytics_Event_And_Be_Processed`; Floci AWS: `FlociLambdaFunctionalTests.Redirecting_Url_Should_Send_Analytics_Event_And_Be_Processed` |
| 41 | An SQS message in the emulator starts a local Lambda function | Proven | Partly [27] | LocalStack AWS: `LocalStackLambdaFunctionalTests.Redirecting_Url_Should_Send_Analytics_Event_And_Be_Processed`; Floci AWS: `FlociLambdaFunctionalTests.Redirecting_Url_Should_Send_Analytics_Event_And_Be_Processed` |
| 42 | A DynamoDB change in the emulator starts a local Lambda function | Partly [27] | Partly [27] | LocalStack AWS: `LocalStackLambdaFunctionalTests.UrlShortener_Should_Generate_QrCode_Asynchronously`; Floci AWS: `FlociLambdaFunctionalTests.UrlShortener_Should_Generate_QrCode_Asynchronously` |
| 43 | AWS's local tools get a local identity and no emulator address | Proven | Proven | LocalStack AWS, Floci AWS: `AllowedCompositionTests.Emulator_With_Aws_Local_Tools_Routes_Both_Sides` |
| 44 | DynamoDB Local runs next to the emulator | Not offered [28] | Not offered [28] | LocalStack AWS: `ForbiddenCompositionTests.DynamoDb_Local_Fails_Before_Any_Container_Starts` |

- [27] Outside `us-east-1` it works only when the AppHost [asks for Lambda test tool 0.17.0](CONFIGURATION.md#lambda-event-sources-outside-us-east-1), because `Aspire.Hosting.AWS` installs an older one. The tests run in `us-east-1` without that line on .NET 10, and in `us-west-2` with it on .NET 11.
- [28] An app cannot send only its DynamoDB calls elsewhere, and the tables of a stack exist only in the emulator. The AppHost is refused before a container starts.

## Azure apps

| # | Capability | LocalStack Azure | Floci Azure | Proof |
| --- | --- | --- | --- | --- |
| 45 | A .NET app with the unchanged `AddAzureBlobServiceClient` writes and reads blobs, on a Linux machine and in a container | Proven | Proven | LocalStack Azure: `LocalStackAzureSignInTests.An_Unchanged_App_Uses_Storage_And_A_Vault_On_The_Machine_And_In_A_Container`; Floci Azure: `FlociAzureProvisioningTests.Current_Provisioning_Task_Releases_Both_Workloads` |
| 46 | The same app does this when it runs directly on Windows or macOS | Partly [29] | Partly [30] | Floci Azure: `AzureWorkloadAutoWireTests.Floci_Emits_One_Startup_Warning_And_Skips_Ca_Attachment_When_Host_Trust_Is_Unsupported` |
| 47 | An app sends and receives messages in an Azure Storage queue | Proven | Proven | LocalStack Azure: `LocalStackAzureSignInTests.An_Unchanged_App_Uses_Storage_And_A_Vault_On_The_Machine_And_In_A_Container`; Floci Azure: `FlociAzureFunctionsTests.Link_Gets_Its_Qr_Image_And_Its_Analytics_Through_Queues_And_Tables` |
| 48 | An app writes and reads entities in an Azure Storage table | Proven | Proven | LocalStack Azure: `LocalStackAzureSignInTests.An_Unchanged_App_Uses_Storage_And_A_Vault_On_The_Machine_And_In_A_Container`; Floci Azure: `FlociAzureFunctionsTests.Link_Gets_Its_Qr_Image_And_Its_Analytics_Through_Queues_And_Tables` |
| 49 | An app uses at least one Azure service other than Storage: Key Vault on LocalStack, AI Search on Floci | Proven | Proven | LocalStack Azure: `LocalStackAzureSignInTests.An_Unchanged_App_Uses_Storage_And_A_Vault_On_The_Machine_And_In_A_Container`; Floci Azure: `FlociAzureSearchTests.An_Unchanged_App_Writes_And_Reads_A_Search_Document_On_The_Machine_And_In_A_Container` |
| 50 | An app can wait until its Azure Storage is ready | Proven | Partly [31] | LocalStack Azure: `LocalStackAzureSignInTests.An_Unchanged_App_Uses_Storage_And_A_Vault_On_The_Machine_And_In_A_Container`; Floci Azure: `FlociAzureProvisioningTests.Current_Provisioning_Task_Releases_Both_Workloads` |
| 51 | A Storage account that already runs on Azurite stays on Azurite | Partly [32] | Partly [32] | LocalStack Azure, Floci Azure: `AzureBridgeTests.Only_Eligible_Resources_Are_Adopted` |
| 52 | Certificates are checked as usual, and the app trusts the emulator's certificate without a change to the machine | Proven | Proven | LocalStack Azure: `LocalStackAzureSignInTests.An_Unchanged_App_Uses_Storage_And_A_Vault_On_The_Machine_And_In_A_Container`; Floci Azure: `FlociAzureProvisioningTests.Current_Provisioning_Task_Releases_Both_Workloads`, `FlociAzureIdentityAndAddressTests.Floci_Unchanged_Workload_CrossReads_From_Host_And_NonRoot_Isolated_Container_On_Two_Dynamic_Ports` |
| 53 | An access rule that Azure would enforce is enforced locally too | Not offered [33] | Not offered [33] | None |

- [29] It works on Linux. The app was not tried on Windows or macOS.
- [30] It works when the machine trusts Aspire's developer certificate, which Floci then serves. CI tests both certificates on Linux only. On macOS and Windows 11 the `sqs-to-blob` sample ran from start to end once by hand; without the developer certificate the app on the machine stops with `UntrustedRoot`. Both machines already had a trusted certificate, so these runs do not show what a user sees at the very first `aspire run`.
- [31] Only the healthy case is proven. No test stops the emulator and starts it again.
- [32] The model leaves the Azurite account alone. No test stores data in both accounts of one AppHost.
- [33] Access rules are the emulator's job, and the package does not imitate them.

## Azure provisioning

| # | Capability | LocalStack Azure | Floci Azure | Proof |
| --- | --- | --- | --- | --- |
| 54 | A typed Azure Storage resource deploys to the emulator through Aspire's own provisioning, without a second definition | Proven | Proven | LocalStack Azure: `LocalStackAzureSignInTests.An_Unchanged_App_Uses_Storage_And_A_Vault_On_The_Machine_And_In_A_Container`; Floci Azure: `FlociAzureProvisioningTests.Current_Provisioning_Task_Releases_Both_Workloads` |
| 55 | No Azure account, subscription, login or Azure CLI is needed; the Bicep tool is enough | Proven | Proven | LocalStack Azure: `LocalStackAzureSignInTests.An_Unchanged_App_Uses_Storage_And_A_Vault_On_The_Machine_And_In_A_Container`; Floci Azure: `FlociAzureProvisioningTests.Current_Provisioning_Task_Releases_Both_Workloads` |
| 56 | Every type of Azure resource can be tried; the package keeps no list of allowed types | Partly [35] | Partly [36] | Floci Azure: `FlociAzureProvisioningTests.Current_Provisioning_Task_Releases_Both_Workloads` |
| 57 | The app's own Bicep file deploys to the emulator | Partly [34] | Partly [37] | Floci Azure: `FlociAzureProvisioningTests.Rejected_Deployment_Never_Releases_A_Successful_Output_And_Recovers_Fresh_After_Restart` |
| 58 | A deployment that the emulator rejects ends the AppHost with the reason and an error exit code | Partly [38] | Proven | Floci Azure: `FlociAzureProvisioningTests.Rejected_Deployment_Never_Releases_A_Successful_Output_And_Recovers_Fresh_After_Restart` |
| 59 | Every run deploys afresh, and the developer's saved Azure deployment state is neither read nor changed | Partly [39] | Proven | LocalStack Azure: `AzureProvisioningTests.Enabled_Backend_Wires_InMemory_State_And_Synthetic_Credential_Regardless_Of_Declaration_Order`; Floci Azure: `FlociAzureProvisioningTests.Rejected_Deployment_Never_Releases_A_Successful_Output_And_Recovers_Fresh_After_Restart`, `AzureProvisioningTests.LocalDeploymentState_Isolates_Azure_Sections_In_Memory_And_Delegates_Parameters` |
| 60 | A LocalStack plan without Azure is reported before anything is deployed | Partly [41] | Not offered [40] | LocalStack Azure: `AzureBridgeTests.A_Refused_Deployment_Names_The_Reason` |

- [34] No test deploys a Bicep file of its own to this backend.
- [35] The code has no such list, but only Storage and Key Vault were deployed through the package. A service on a port of its own, such as Service Bus, is refused.
- [36] The package can translate only the addresses of Storage and AI Search. A service that returns another public address is refused.
- [37] Only an invalid file has been tried, and it was refused.
- [38] The code is shared by both Azure backends, but the named test runs only with Floci.
- [39] The state is kept in memory on both backends, but only Floci has a test with two runs.
- [40] Floci has no paid plan.
- [41] The test uses the answer that the emulator gave on 2026-12-24, not a container. An AppHost without an Azure resource asks nothing, so it reports nothing.

## Isolation from the real cloud

| # | Capability | LocalStack AWS | Floci AWS | LocalStack Azure | Floci Azure | Proof |
| --- | --- | --- | --- | --- | --- | --- |
| 61 | Nothing in the developer's shell (login, profile, address) sends an app of the emulated cloud to the real cloud | Proven | Proven | Proven | Proven | LocalStack AWS, Floci AWS: `HostProfileOverrideTests.Host_Process_Overrides_Both_Ambient_Profile_Selections`, `OtherLanguageProgramTests.A_Program_That_Names_A_Profile_Of_The_Developer_Stops`, `AwsProfileEnvironmentTests.An_Identity_In_The_Shell_Reaches_No_Host_Process`, `AwsIdentitySentinelTests.Host_Process_Rejects_An_Inherited_Real_Aws_Endpoint`, `AwsConnectionSettingsTests.AwsSdk_Style_Writes_The_Endpoint_For_Each_Consumer_Network_And_Switches_The_Client_Off`, `AwsIgnoredEndpointTests.Inherited_Configuration_Setting_Follows_The_Choice_Of_The_Workload`; LocalStack Azure: `AzureWorkloadAutoWireTests.Azure_Path_Workload_Gets_Inherited_Host_Masks_And_Sentinel_Rejects_EnvironmentCredential`; Floci Azure: `FlociAzureProvisioningTests.Current_Provisioning_Task_Releases_Both_Workloads`, `AzureWorkloadAutoWireTests.AddFlociForAzure_Wires_Host_And_Container_Workloads_Referencing_Adopted_Blobs_And_Preserves_Azurite_And_Unrelated` |
| 62 | An app without any reference to the cloud stays off the real cloud too | Proven | Proven | Partly [42] | Partly [42] | LocalStack AWS, Floci AWS: `ConnectionStyleScenarioTests.Unreferenced_Executable_Reaches_The_Emulator`; LocalStack Azure, Floci Azure: `AzureLoginWithoutReferenceTests.A_Program_Without_A_Reference_Loses_The_Login_Of_The_Machine_And_Nothing_Else`; Floci Azure: `FlociAzureLoginWithoutReferenceTests.A_Program_Without_A_Reference_Does_Not_Start_The_Azure_Command_Line` |
| 63 | A container that is given real cloud keys does not start | Proven | Proven | Partly [43] | Partly [43] | LocalStack AWS: `IdentitySentinelScenarioTests.Container_With_User_Credentials_Never_Starts`; Floci AWS: `AddFlociForAwsTests.Disabled_Reference_Does_Not_Select_The_Enabled_Sibling`; LocalStack Azure, Floci Azure: `AzureIdentityIsolationTests.Sentinel_Rejects_Foreign_Azure_Client_Secret_On_Host_And_Container_Without_Leaking_Secret` |
| 64 | An app whose settings name a real cloud address does not start | Proven | Proven | Partly [44] | Partly [44] | LocalStack AWS, Floci AWS: `AwsIdentitySentinelTests.Real_Aws_Endpoint_On_Any_Workload_Fails`; LocalStack Azure, Floci Azure: `AzureIdentityIsolationTests.Sentinel_Rejects_Public_Azure_Endpoints_Without_Leaking_Values` |
| 65 | An app or resource that is added late, while the AppHost starts, is covered or refused | Partly [45] | Partly [45] | Partly [46] | Proven | LocalStack AWS: `AwsIdentitySentinelTests.Executable_Added_In_A_Later_StartingAsync_Is_Wired_And_Inspected_Before_Dcp`, `AwsBridgeTests.Stack_Added_After_The_Sweep_Stops_Startup_Before_Aws_Can_Provision_It`; Floci Azure: `AzureProvisioningTests.PreOrchestrator_Adopts_Generated_RoleAssignment_Child_While_Still_Rejecting_Standalone_Unadopted_Bicep` |
| 66 | The AppHost's own calls (deployment, health checks) use a local identity and never a real login | Proven | Proven | Proven | Proven | LocalStack AWS, Floci AWS: `AwsProfileCheckTests.With_An_Emulator_Only_A_Client_With_Its_Own_Credentials_Asks_Real_Sts`; LocalStack AWS: `CloudFormationAutoWireRuleTests.CloudFormation_Client_Targets_The_Host_Url_With_The_Identity_Region`, `CloudFormationAutoWireRuleTests.Cdk_Stack_Gets_A_Profileless_Region_Pinned_Config_And_The_Process_Hooks`; LocalStack Azure: `AzureProvisioningTests.Enabled_Backend_Wires_InMemory_State_And_Synthetic_Credential_Regardless_Of_Declaration_Order`, `AzureProvisioningTests.AddLocalStackForAzure_Isolates_Adopted_Storage_Child_HealthCheck_Without_DefaultAzureCredential_Fallback`; Floci Azure: `AzureProvisioningTests.Enabled_Backend_Wires_InMemory_State_And_Synthetic_Credential_Regardless_Of_Declaration_Order`, `FlociAzureProvisioningTests.Current_Provisioning_Task_Releases_Both_Workloads` |
| 67 | Two emulators for one cloud are refused before anything starts, the Community Toolkit's Floci included | Proven | Proven | Proven | Proven | LocalStack AWS: `AwsCompositionGuardTests.Two_Enabled_Emulators_Are_Rejected_Naming_Both`, `AwsCompositionGuardTests.Toolkit_Floci_Aws_With_An_Enabled_Emulator_Is_Rejected_Naming_Both`; Floci AWS: `AwsCompositionGuardTests.Both_Toolkit_Floci_Aws_Resources_Are_Named_In_The_Conflict`; LocalStack Azure, Floci Azure: `AzureCompositionTests.Invalid_Composition_Stops_Before_Provisioning_When_Two_Azure_Backends_Are_Enabled`; Floci Azure: `AzureCompositionTests.Invalid_Composition_Stops_Before_Provisioning_With_CommunityToolkit_Floci_Azure` |
| 68 | Tokens and keys do not appear in messages, and the activation token reaches only the LocalStack container | Proven | Proven | Partly [47] | Partly [48] | LocalStack AWS: `LocalStackActivationTests.Replacing_A_Raw_Token_Writes_One_Warning_Without_The_Value`, `LocalStackActivationTests.Configured_Activation_Stays_Separate_From_The_Aws_Identity_And_Workload`, `AddLocalStackTests.Enabled_With_Blank_Credentials_Throws_Naming_Properties_Not_Values`; Floci AWS: `AddFlociForAwsTests.No_Activation_Token_Is_Read_Or_Bound_When_Configured`, `AddFlociForAwsTests.Enabled_With_Blank_Credentials_Throws_Naming_Floci_And_Properties_Not_Values`; Floci Azure: `AzureBridgeTests.Floci_Azure_Has_No_LocalStack_Activation_Binding`, `AzureWorkloadAutoWireTests.Floci_Msi_Header_Secret_Is_Random_Per_Run_And_Omitted_From_Package_Logs` |
| 69 | Part of a cloud is local and another part of the same cloud is real | Not offered [49] | Not offered [49] | Not offered [49] | Not offered [49] | None |

- [42] A program on the machine loses the real login, but it does not reach the emulator: Azure has no setting for that. The guide [lists what this does not stop](CONFIGURATION-AZURE.md#which-apps-get-settings), such as `az` started as a program.
- [43] Only containers that refer to an Azure resource or to the emulator are checked, and no test starts one.
- [44] Only apps that refer to an Azure resource or to the emulator are checked, and only settings under the usual names. A value that is not known when the app starts is not checked.
- [45] Late apps are covered, and a late CloudFormation or CDK stack stops the start. One case remains: when the emulator is declared before the first AWS resource and another package adds a stack late, the AWS integration may already have started on it.
- [46] The code is shared by both Azure backends, but the named test declares only Floci.
- [47] No test checks the token in messages or in the settings of apps.
- [48] The LocalStack token never reaches Floci. Floci's own secret is watched only in the log of this package.
- [49] A cloud is either local or real, so that it is always clear where a call goes.

## AWS and Azure together

| # | Capability | LocalStack AWS | Floci AWS | LocalStack Azure | Floci Azure | Proof |
| --- | --- | --- | --- | --- | --- | --- |
| 70 | An AWS and an Azure emulator run in one AppHost, and a change to one does not affect the other | Partly [50] | Partly [50] | Partly [51] | Partly [50] | LocalStack AWS, Floci AWS, LocalStack Azure, Floci Azure: `AwsAndAzureEmulatorTests.An_App_Gets_The_Settings_Of_Each_Cloud_As_If_It_Were_Alone`; LocalStack Azure: `LocalStackAzureSignInTests.Sqs_Messages_Become_Azure_Blobs_Beside_Each_Aws_Emulator`; LocalStack AWS, Floci AWS, Floci Azure: `FlociAzureWithAwsTests.Sqs_Messages_Become_Azure_Blobs_On_The_Machine_And_In_A_Container` |
| 71 | One app takes a message from an SQS queue and writes it to an Azure blob, on every pair of vendors, on the machine and in a container | Partly [52] | Partly [52] | Proven | Proven | LocalStack Azure: `LocalStackAzureSignInTests.Sqs_Messages_Become_Azure_Blobs_Beside_Each_Aws_Emulator`; LocalStack AWS, Floci AWS, Floci Azure: `FlociAzureWithAwsTests.Sqs_Messages_Become_Azure_Blobs_On_The_Machine_And_In_A_Container` |
| 72 | One cloud is local while the other one is real, in both directions | Planned | Planned | Planned | Planned | None |

- [50] No test restarts one emulator beside the other. Each side alone has one: `FlociEndpointContractTests.Restart_With_A_Different_Allocated_Port_Updates_Floci_Base_Url_And_Queue_Url` for AWS, and `FlociAzureProvisioningTests.Rejected_Deployment_Never_Releases_A_Successful_Output_And_Recovers_Fresh_After_Restart` for Azure.
- [51] The two run together in the named test. No test restarts one emulator beside the other.
- [52] Tested with Floci Azure, and LocalStack AWS only on the older image.

## Dashboard, commands and agents

| # | Capability | LocalStack AWS | Floci AWS | LocalStack Azure | Floci Azure | Proof |
| --- | --- | --- | --- | --- | --- | --- |
| 73 | The dashboard shows what exists inside the emulator, by service, also when an app created it later | Partly [56] | Proven | Partly [59] | Partly [60] | LocalStack AWS, Floci AWS: `EmulatorInventoryTests.The_Dashboard_Shows_What_An_App_Created_In_The_Region_And_Account_Of_The_Emulator`; Floci Azure: `FlociAzureFunctionsTests.Link_Gets_Its_Qr_Image_And_Its_Analytics_Through_Queues_And_Tables` |
| 74 | The dashboard shows the vendor, version, activation, addresses and required services of the emulator | Proven | Proven | Partly [53] | Proven | LocalStack AWS: `EmulatorDetailsTests.A_Ready_Emulator_Shows_What_It_Is_Even_When_It_Does_Not_Describe_Itself`, `FlociAzureWithAwsTests.Sqs_Messages_Become_Azure_Blobs_On_The_Machine_And_In_A_Container`; Floci AWS, Floci Azure: `FlociAzureWithAwsTests.Sqs_Messages_Become_Azure_Blobs_On_The_Machine_And_In_A_Container` |
| 75 | Commands list resources, look at messages without taking them, and send, upload or invoke | Partly [57] | Partly [57] | Partly [61] | Partly [61] | LocalStack AWS, Floci AWS: `EmulatorInventoryTests.The_Dashboard_Shows_What_An_App_Created_In_The_Region_And_Account_Of_The_Emulator`; LocalStack Azure: `LocalStackAzureSignInTests.The_Commands_Work_With_What_Is_Inside`; Floci Azure: `FlociAzureCommandsTests.The_Commands_Work_With_What_Is_Inside` |
| 76 | Commands that delete data exist only in the dashboard and ask for a confirmation | Partly [58] | Partly [58] | Partly [58] | Partly [58] | LocalStack AWS, Floci AWS: `EmulatorCommandsTests.A_Queue_Is_Emptied_Only_After_A_Person_Has_Said_Yes`, `EmulatorInventoryTests.The_Dashboard_Shows_What_An_App_Created_In_The_Region_And_Account_Of_The_Emulator`; LocalStack Azure: `LocalStackAzureSignInTests.The_Commands_Work_With_What_Is_Inside`; Floci Azure: `FlociAzureCommandsTests.The_Commands_Work_With_What_Is_Inside` |
| 77 | The command line and AI agents use the same commands, also those that write; neither can delete | Partly [57] | Partly [57] | Partly [61] | Partly [61] | LocalStack AWS, Floci AWS: `EmulatorInventoryTests.The_Dashboard_Shows_What_An_App_Created_In_The_Region_And_Account_Of_The_Emulator`; LocalStack Azure: `LocalStackAzureSignInTests.The_Commands_Work_With_What_Is_Inside`; Floci Azure: `FlociAzureCommandsTests.The_Commands_Work_With_What_Is_Inside` |
| 78 | A link opens the vendor's own management page for exactly this emulator | Planned | Partly [54] | Planned | Planned | Floci AWS: `FlociDashboardTests.Floci_Page_Shows_What_The_Shell_Created_And_Agents_Can_Only_Read` |
| 79 | A local shell has the emulator's settings and no real login | Partly [55] | Partly [55] | Planned | Planned | Floci AWS: `FlociDashboardTests.Floci_Page_Shows_What_The_Shell_Created_And_Agents_Can_Only_Read` |

- [53] The code is the same as for Floci Azure, but no test looks at these rows on this image.
- [54] The page is a container that the developer adds with a few lines from the guide. The package has no method for it, and the page does not show the Azure storage account of the AppHost.
- [55] The developer adds the shell with one line from the guide. The named test uses Floci; the settings come from the same code on both.
- [56] DynamoDB, Lambda, Parameter Store, S3, Secrets Manager, SNS and SQS. LocalStack has no list of everything, so other services do not show. A service that has not run since the emulator started does not show either, because a question would start it.
- [57] The commands list resources, look at messages, send, upload and invoke. No test invokes a function in a container; tried by hand on 2026-12-24 with LocalStack 4.14.0 and 2026.11.1 and with Floci 2.5.0.
- [58] One command deletes: it empties a queue. No other command deletes anything.
- [59] Tried by hand on 2026-12-24 with LocalStack Azure 2026.12.0: containers, queues, tables and a key vault. No test holds it. The code is the same as for Floci Azure. The limit of note 60 holds here too.
- [60] The containers, queues and tables of a storage account. Every other Azure resource shows with its name and its type, and nothing of what is inside it. Aspire writes the address of the real Azure portal beside its own rows. The package takes the link away; the address stays [in the log and in the answer of one command](upstream-watch.md#live-aspire-links-a-deployment-on-an-emulator-to-the-real-azure-portal).
- [61] Queues and blob containers of a storage account. Tables and other Azure services have no command. There is none that invokes: Azure Functions run beside the emulator, not in it.

## TypeScript and Go

| # | Capability | LocalStack AWS | Floci AWS | LocalStack Azure | Floci Azure | Proof |
| --- | --- | --- | --- | --- | --- | --- |
| 80 | An AppHost in TypeScript or Go can declare the emulator with the same options and methods as in C# | Proven | Proven | Proven | Proven | LocalStack AWS: `check-export`, `LocalStackAtsExportTests.Options_Dto_Properties_Are_All_Nullable_Init_Only_And_Match_Hosting_Options`, `LocalStackAtsExportTests.TryWithReference_Accepts_WaitCapable_Workload_And_Dispatches_Through_Core_Polyglot_WithReference`; Floci AWS: `check-export`, `LocalStackAtsExportTests.Floci_Options_Override_Only_Supplied_Values_And_Match_The_CSharp_Callback`, `LocalStackAtsExportTests.Floci_Uses_Core_WithReference_Dispatch_Only_When_Enabled`; LocalStack Azure, Floci Azure: `check-export`, `AzureBridgeTests.The_Options_And_The_Reference_Of_TypeScript_And_Go_Follow_The_Switch` |
| 81 | A TypeScript AppHost runs, and its app reaches the emulator like in C# | Proven | Proven | Partly [63] | Proven | LocalStack AWS, Floci AWS, Floci Azure: `check-apphosts` |
| 82 | A Go AppHost runs, and its app reaches the emulator like in C# | Proven | Proven | Partly [63] | Proven | LocalStack AWS, Floci AWS, Floci Azure: `check-apphosts` |
| 83 | An AppHost in TypeScript or Go can declare the cloud's resources, such as a CloudFormation template or Azure Storage, and deploy them to the emulator | Partly [62] | Partly [62] | Planned | Proven | LocalStack AWS, Floci AWS, Floci Azure: `check-apphosts` |

- [62] A CloudFormation template works, with parameters and outputs. A CDK stack does not: the stack of a TypeScript or Go program lives in that program, and Aspire can hand only plain values and Aspire's own resources to the .NET process that deploys. The [guide](CONFIGURATION.md#a-cloudformation-template-in-typescript-or-go) shows the way with `cdk synth` for a stack without files, which was tried once by hand on 2026-12-23, on Floci 2.5.0 and LocalStack 4.14.0.
- [63] No CI test starts an AppHost in TypeScript or Go with this image. Tried once by hand on 2026-12-23, in TypeScript with version 2026.12.0: the token came from a secret parameter, and the app started after the emulator was healthy.

## Publish

| # | Capability | LocalStack AWS | Floci AWS | LocalStack Azure | Floci Azure | Proof |
| --- | --- | --- | --- | --- | --- | --- |
| 84 | Published output contains no emulator, no token and no local settings | Proven | Partly [64] | Proven | Proven | LocalStack AWS: `ManifestActivationTests.Activation_Parameter_Is_Not_In_The_Published_Manifest`, `WorkloadAutoWireTests.Publish_Manifest_Has_No_Emulator_Keys`; LocalStack Azure, Floci Azure: `AzureBridgeTests.Disabled_And_Publish_Preserve_The_Original_Model` |
| 85 | Published output can include the emulator, for example for a CI environment | Not offered [65] | Not offered [65] | Not offered [65] | Not offered [65] | None |

- [64] The container is marked as local only. No test publishes an AppHost that declares Floci for AWS.
- [65] Published output describes the real cloud.

## Packages

| # | Capability | LocalStack AWS | Floci AWS | LocalStack Azure | Floci Azure | Proof |
| --- | --- | --- | --- | --- | --- | --- |
| 86 | A package brings only what its own cloud needs; the AWS package does not bring LocalStack.Client | Proven | Proven | Proven | Proven | LocalStack AWS, Floci AWS: `AssemblyReferenceTests.Package_Does_Not_Reference_LocalStack_Client`, `verify-consumer`; LocalStack Azure, Floci Azure: `AzureAssemblyReferenceTests.Azure_Package_Does_Not_Reference_Aws_Client_Or_Typed_Azure_Service_Packages` |
| 87 | The AppHost can run on .NET 10 and on .NET 11 | Proven | Proven | Proven | Proven | LocalStack AWS: `AllowedCompositionTests.CloudFormation_Playground_Provisions_And_Routes_Frontend`; Floci AWS: `FlociEndpointContractTests.Host_And_Container_Compare_Endpoints_With_Returned_QueueUrl_And_Round_Trip`; LocalStack Azure: `LocalStackAzureSignInTests.An_Unchanged_App_Uses_Storage_And_A_Vault_On_The_Machine_And_In_A_Container`; Floci Azure: `FlociAzureProvisioningTests.Current_Provisioning_Task_Releases_Both_Workloads` |
| 88 | The built package works in a new AppHost that knows nothing of this repository | Proven | Proven | Partly [66] | Proven | LocalStack AWS: `verify-consumer`, `check-apphosts`; Floci AWS, Floci Azure: `check-apphosts`; LocalStack Azure: `verify-consumer` |
| 89 | A preview package of the current state can be installed | Partly [67] | Partly [67] | Partly [67] | Partly [67] | None |
| 90 | The released package is on NuGet.org: stable for AWS, preview for Azure | Planned | Planned | Planned | Planned | None |
| 91 | A guide leads from 13.x to 17.0 with examples that compile | Partly [68] | Partly [68] | Not offered [69] | Not offered [69] | None |
| 92 | An example application in the repository runs on the emulator | Proven | Proven | Proven | Proven | LocalStack AWS: `LocalStackLambdaFunctionalTests.Frontend_Should_Reach_LocalStack_DynamoDB`; Floci AWS: `AllowedCompositionTests.CloudFormation_Playground_Provisions_And_Routes_Frontend`; LocalStack Azure: `LocalStackAzureSignInTests.Sqs_Messages_Become_Azure_Blobs_Beside_Each_Aws_Emulator`; Floci Azure: `FlociAzureWithAwsTests.Sqs_Messages_Become_Azure_Blobs_On_The_Machine_And_In_A_Container` |

- [66] An AppHost outside the repository builds with the package. No CI test starts one with this image.
- [67] Each push to the release branch publishes both packages to GitHub Packages. No test checks its version number.
- [68] `check-repository` compiles the 17.0 examples. The 13.x examples were compiled against 13.6.0 once by hand, on 2026-12-26; no check repeats that.
- [69] The Azure package has no earlier version.
