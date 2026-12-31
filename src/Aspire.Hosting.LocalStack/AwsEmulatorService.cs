// Written by "dotnet tools/localstack-tool.cs -- update-catalog". A change by hand fails the check of the catalog.
// Source: localstack-dotnet/aws-service-ledger v1.1.0 (906cd0efe967ac5fe632c6d456e256e88bcede0e)

namespace Aspire.Hosting.LocalStack;

/// <summary>
/// Identifies an AWS service from the pinned AWS Service Ledger for explicit emulator readiness checks.
/// </summary>
public enum AwsEmulatorService
{
    /// <summary>AWS service 'API Gateway'.</summary>
    ApiGateway = 0,
    /// <summary>AWS service 'ApiGatewayV2'.</summary>
    ApiGatewayV2 = 1,
    /// <summary>AWS service 'Kinesis'.</summary>
    Kinesis = 2,
    /// <summary>AWS service 'DynamoDB'.</summary>
    DynamoDb = 3,
    /// <summary>AWS service 'DynamoDB Streams'.</summary>
    DynamoDbStreams = 4,
    /// <summary>AWS service 'Elasticsearch Service'.</summary>
    ElasticSearch = 5,
    /// <summary>AWS service 'OpenSearch'.</summary>
    OpenSearch = 6,
    /// <summary>AWS service 'S3'.</summary>
    S3 = 7,
    /// <summary>AWS service 'Firehose'.</summary>
    Firehose = 8,
    /// <summary>AWS service 'Lambda'.</summary>
    Lambda = 9,
    /// <summary>AWS service 'SNS'.</summary>
    Sns = 10,
    /// <summary>AWS service 'SQS'.</summary>
    Sqs = 11,
    /// <summary>AWS service 'Redshift'.</summary>
    Redshift = 12,
    /// <summary>AWS service 'Redshift Data'.</summary>
    RedshiftData = 13,
    /// <summary>AWS service 'ES'.</summary>
    Es = 14,
    /// <summary>AWS service 'SES'.</summary>
    Ses = 15,
    /// <summary>AWS service 'SESv2'.</summary>
    Sesv2 = 16,
    /// <summary>AWS service 'Route 53'.</summary>
    Route53 = 17,
    /// <summary>AWS service 'Route53Resolver'.</summary>
    Route53Resolver = 18,
    /// <summary>AWS service 'Route 53 Domains'.</summary>
    Route53Domains = 19,
    /// <summary>AWS service 'CloudFormation'.</summary>
    CloudFormation = 20,
    /// <summary>AWS service 'CloudWatch'.</summary>
    CloudWatch = 21,
    /// <summary>AWS service 'SSM'.</summary>
    Ssm = 22,
    /// <summary>AWS service 'Secrets Manager'.</summary>
    SecretsManager = 23,
    /// <summary>AWS service 'SFN'.</summary>
    StepFunctions = 24,
    /// <summary>AWS service 'CloudWatch Logs'.</summary>
    Logs = 25,
    /// <summary>AWS service 'CloudWatch Events'.</summary>
    Events = 26,
    /// <summary>AWS service 'Elastic Load Balancing'.</summary>
    Elb = 27,
    /// <summary>AWS service 'IoT'.</summary>
    Iot = 28,
    /// <summary>AWS service 'IoTAnalytics'.</summary>
    IoTAnalytics = 29,
    /// <summary>AWS service 'IoT Events'.</summary>
    IoTEvents = 30,
    /// <summary>AWS service 'IoT Events Data'.</summary>
    IoTEventsData = 31,
    /// <summary>AWS service 'IoT Wireless'.</summary>
    IoTWireless = 32,
    /// <summary>AWS service 'IoT Data Plane'.</summary>
    IoTDataPlane = 33,
    /// <summary>AWS service 'IoT Jobs Data Plane'.</summary>
    IoTJobsDataPlane = 34,
    /// <summary>AWS service 'Cognito Identity Provider'.</summary>
    CognitoIdp = 35,
    /// <summary>AWS service 'Cognito Identity'.</summary>
    CognitoIdentity = 36,
    /// <summary>AWS service 'STS'.</summary>
    Sts = 37,
    /// <summary>AWS service 'IAM'.</summary>
    Iam = 38,
    /// <summary>AWS service 'RDS'.</summary>
    Rds = 39,
    /// <summary>AWS service 'RDS Data'.</summary>
    RdsData = 40,
    /// <summary>AWS service 'CloudSearch'.</summary>
    CloudSearch = 41,
    /// <summary>AWS service 'SWF'.</summary>
    Swf = 42,
    /// <summary>AWS service 'EC2'.</summary>
    Ec2 = 43,
    /// <summary>AWS service 'ElastiCache'.</summary>
    ElastiCache = 44,
    /// <summary>AWS service 'KMS'.</summary>
    Kms = 45,
    /// <summary>AWS service 'EMR'.</summary>
    Emr = 46,
    /// <summary>AWS service 'ECS'.</summary>
    Ecs = 47,
    /// <summary>AWS service 'EKS'.</summary>
    Eks = 48,
    /// <summary>AWS service 'XRay'.</summary>
    XRay = 49,
    /// <summary>AWS service 'Elastic Beanstalk'.</summary>
    ElasticBeanstalk = 50,
    /// <summary>AWS service 'AppSync'.</summary>
    AppSync = 51,
    /// <summary>AWS service 'CloudFront'.</summary>
    CloudFront = 52,
    /// <summary>AWS service 'Athena'.</summary>
    Athena = 53,
    /// <summary>AWS service 'Glue'.</summary>
    Glue = 54,
    /// <summary>AWS service 'SageMaker'.</summary>
    SageMaker = 55,
    /// <summary>AWS service 'SageMaker Runtime'.</summary>
    SageMakerRuntime = 56,
    /// <summary>AWS service 'ECR'.</summary>
    Ecr = 57,
    /// <summary>AWS service 'QLDB'.</summary>
    Qldb = 58,
    /// <summary>AWS service 'QLDB Session'.</summary>
    QldbSession = 59,
    /// <summary>AWS service 'CloudTrail'.</summary>
    CloudTrail = 60,
    /// <summary>AWS service 'Glacier'.</summary>
    Glacier = 61,
    /// <summary>AWS service 'Batch'.</summary>
    Batch = 62,
    /// <summary>AWS service 'Organizations'.</summary>
    Organizations = 63,
    /// <summary>AWS service 'Auto Scaling'.</summary>
    AutoScaling = 64,
    /// <summary>AWS service 'MediaStore'.</summary>
    MediaStore = 65,
    /// <summary>AWS service 'MediaStore Data'.</summary>
    MediaStoreData = 66,
    /// <summary>AWS service 'Transfer'.</summary>
    Transfer = 67,
    /// <summary>AWS service 'ACM'.</summary>
    Acm = 68,
    /// <summary>AWS service 'CodeCommit'.</summary>
    CodeCommit = 69,
    /// <summary>AWS service 'Kinesis Analytics'.</summary>
    KinesisAnalytics = 70,
    /// <summary>AWS service 'Kinesis Analytics V2'.</summary>
    KinesisAnalyticsV2 = 71,
    /// <summary>AWS service 'Amplify'.</summary>
    Amplify = 72,
    /// <summary>AWS service 'Application Auto Scaling'.</summary>
    ApplicationAutoscaling = 73,
    /// <summary>AWS service 'Kafka'.</summary>
    Kafka = 74,
    /// <summary>AWS service 'ApiGatewayManagementApi'.</summary>
    ApiGatewayManagementApi = 75,
    /// <summary>AWS service 'Timestream Query'.</summary>
    TimeStreamQuery = 76,
    /// <summary>AWS service 'Timestream Write'.</summary>
    TimeStreamWrite = 77,
    /// <summary>AWS service 'S3 Control'.</summary>
    S3Control = 78,
    /// <summary>AWS service 'Elastic Load Balancing v2'.</summary>
    ElbV2 = 79,
    /// <summary>AWS service 'Support'.</summary>
    Support = 80,
    /// <summary>AWS service 'Neptune'.</summary>
    Neptune = 81,
    /// <summary>AWS service 'DocDB'.</summary>
    DocDb = 82,
    /// <summary>AWS service 'ServiceDiscovery'.</summary>
    ServiceDiscovery = 83,
    /// <summary>AWS service 'ServerlessApplicationRepository'.</summary>
    ServerlessApplicationRepository = 84,
    /// <summary>AWS service 'AppConfig'.</summary>
    AppConfig = 85,
    /// <summary>AWS service 'Cost Explorer'.</summary>
    CostExplorer = 86,
    /// <summary>AWS service 'MediaConvert'.</summary>
    MediaConvert = 87,
    /// <summary>AWS service 'Resource Groups Tagging API'.</summary>
    ResourceGroupsTaggingApi = 88,
    /// <summary>AWS service 'Resource Groups'.</summary>
    ResourceGroups = 89,
    /// <summary>AWS service 'EFS'.</summary>
    Efs = 90,
    /// <summary>AWS service 'Backup'.</summary>
    Backup = 91,
    /// <summary>AWS service 'LakeFormation'.</summary>
    LakeFormation = 92,
    /// <summary>AWS service 'WAF'.</summary>
    Waf = 93,
    /// <summary>AWS service 'WAFV2'.</summary>
    WafV2 = 94,
    /// <summary>AWS service 'Config Service'.</summary>
    ConfigService = 95,
    /// <summary>AWS service 'MWAA'.</summary>
    Mwaa = 96,
    /// <summary>AWS service 'EventBridge'.</summary>
    EventBridge = 97,
    /// <summary>AWS service 'fis'.</summary>
    Fis = 98,
    /// <summary>AWS service 'Marketplace Metering'.</summary>
    MarketplaceMetering = 99,
    /// <summary>AWS service 'Transcribe'.</summary>
    Transcribe = 100,
    /// <summary>AWS service 'mq'.</summary>
    Mq = 101,
    /// <summary>AWS service 'EMR Serverless'.</summary>
    EmrServerless = 102,
    /// <summary>AWS service 'Appflow'.</summary>
    Appflow = 103,
    /// <summary>AWS service 'Keyspaces'.</summary>
    Keyspaces = 104,
    /// <summary>AWS service 'Scheduler'.</summary>
    Scheduler = 105,
    /// <summary>AWS service 'RAM'.</summary>
    Ram = 106,
    /// <summary>AWS service 'AppConfigData'.</summary>
    AppConfigData = 107,
    /// <summary>AWS service 'Pinpoint'.</summary>
    Pinpoint = 108,
    /// <summary>AWS service 'Pipes'.</summary>
    Pipes = 109,
    /// <summary>AWS service 'Account'.</summary>
    Account = 110,
    /// <summary>AWS service 'ACM PCA'.</summary>
    ACMPCA = 111,
    /// <summary>AWS service 'Bedrock'.</summary>
    Bedrock = 112,
    /// <summary>AWS service 'CloudControl'.</summary>
    CloudControl = 113,
    /// <summary>AWS service 'CodeBuild'.</summary>
    CodeBuild = 114,
    /// <summary>AWS service 'CodeConnections'.</summary>
    CodeConnections = 115,
    /// <summary>AWS service 'CodeDeploy'.</summary>
    CodeDeploy = 116,
    /// <summary>AWS service 'CodePipeline'.</summary>
    CodePipeline = 117,
    /// <summary>AWS service 'Elastic Transcoder'.</summary>
    ElasticTranscoder = 118,
    /// <summary>AWS service 'MemoryDB'.</summary>
    MemoryDb = 119,
    /// <summary>AWS service 'Shield'.</summary>
    Shield = 120,
    /// <summary>AWS service 'VerifiedPermissions'.</summary>
    VerifiedPermissions = 121,
    /// <summary>AWS service 'DSQL'.</summary>
    Dsql = 122,
    /// <summary>AWS service 'S3Tables'.</summary>
    S3Tables = 123,
    /// <summary>AWS service 'Bedrock Runtime'.</summary>
    BedrockRuntime = 124,
    /// <summary>AWS service 'codeartifact'.</summary>
    CodeArtifact = 125,
    /// <summary>AWS service 'Database Migration Service'.</summary>
    DatabaseMigrationService = 126,
    /// <summary>AWS service 'identitystore'.</summary>
    IdentityStore = 127,
    /// <summary>AWS service 'ManagedBlockchain'.</summary>
    ManagedBlockchain = 128,
    /// <summary>AWS service 'SSO Admin'.</summary>
    SsoAdmin = 129,
    /// <summary>AWS service 'Textract'.</summary>
    Textract = 130,
    /// <summary>AWS service 'Lambda Web'.</summary>
    LambdaWeb = 131,
    /// <summary>AWS service 'S3Files'.</summary>
    S3Files = 132,
    /// <summary>AWS service 'AccessAnalyzer'.</summary>
    AccessAnalyzer = 133,
    /// <summary>AWS service 'amp'.</summary>
    Amp = 134,
    /// <summary>AWS service 'AppIntegrations'.</summary>
    AppIntegrations = 135,
    /// <summary>AWS service 'BCM Data Exports'.</summary>
    BcmDataExports = 136,
    /// <summary>AWS service 'BCM Pricing Calculator'.</summary>
    BcmPricingCalculator = 137,
    /// <summary>AWS service 'Bedrock AgentCore'.</summary>
    BedrockAgentCore = 138,
    /// <summary>AWS service 'Bedrock AgentCore Control'.</summary>
    BedrockAgentCoreControl = 139,
    /// <summary>AWS service 'Budgets'.</summary>
    Budgets = 140,
    /// <summary>AWS service 'CloudFront KeyValueStore'.</summary>
    CloudFrontKeyValueStore = 141,
    /// <summary>AWS service 'CloudHSM V2'.</summary>
    CloudHSMV2 = 142,
    /// <summary>AWS service 'CodeGuru Reviewer'.</summary>
    CodeGuruReviewer = 143,
    /// <summary>AWS service 'CodeStar connections'.</summary>
    CodeStarConnections = 144,
    /// <summary>AWS service 'Comprehend'.</summary>
    Comprehend = 145,
    /// <summary>AWS service 'Connect'.</summary>
    Connect = 146,
    /// <summary>AWS service 'ControlCatalog'.</summary>
    ControlCatalog = 147,
    /// <summary>AWS service 'ControlTower'.</summary>
    ControlTower = 148,
    /// <summary>AWS service 'Cost and Usage Report Service'.</summary>
    CostAndUsageReportService = 149,
    /// <summary>AWS service 'DataSync'.</summary>
    DataSync = 150,
    /// <summary>AWS service 'Detective'.</summary>
    Detective = 151,
    /// <summary>AWS service 'DLM'.</summary>
    Dlm = 152,
    /// <summary>AWS service 'EC2 Instance Connect'.</summary>
    Ec2InstanceConnect = 153,
    /// <summary>AWS service 'EKS Auth'.</summary>
    EksAuth = 154,
    /// <summary>AWS service 'EventBridgeV2'.</summary>
    EventBridgeV2 = 155,
    /// <summary>AWS service 'Global Accelerator'.</summary>
    GlobalAccelerator = 156,
    /// <summary>AWS service 'GuardDuty'.</summary>
    GuardDuty = 157,
    /// <summary>AWS service 'Inspector2'.</summary>
    Inspector2 = 158,
    /// <summary>AWS service 'Lambda Core'.</summary>
    LambdaCore = 159,
    /// <summary>AWS service 'Lambda Microvms'.</summary>
    LambdaMicrovms = 160,
    /// <summary>AWS service 'Lightsail'.</summary>
    Lightsail = 161,
    /// <summary>AWS service 'Macie2'.</summary>
    Macie2 = 162,
    /// <summary>AWS service 'Marketplace Agreement'.</summary>
    MarketplaceAgreement = 163,
    /// <summary>AWS service 'Marketplace Catalog'.</summary>
    MarketplaceCatalog = 164,
    /// <summary>AWS service 'Marketplace Deployment'.</summary>
    MarketplaceDeployment = 165,
    /// <summary>AWS service 'Marketplace Discovery'.</summary>
    MarketplaceDiscovery = 166,
    /// <summary>AWS service 'Marketplace Entitlement Service'.</summary>
    MarketplaceEntitlementService = 167,
    /// <summary>AWS service 'Marketplace Reporting'.</summary>
    MarketplaceReporting = 168,
    /// <summary>AWS service 'Network Firewall'.</summary>
    NetworkFirewall = 169,
    /// <summary>AWS service 'OAM'.</summary>
    Oam = 170,
    /// <summary>AWS service 'Payment Cryptography'.</summary>
    PaymentCryptography = 171,
    /// <summary>AWS service 'Payment Cryptography Data'.</summary>
    PaymentCryptographyData = 172,
    /// <summary>AWS service 'Pricing'.</summary>
    Pricing = 173,
    /// <summary>AWS service 'QuickSight'.</summary>
    QuickSight = 174,
    /// <summary>AWS service 'Redshift Serverless'.</summary>
    RedshiftServerless = 175,
    /// <summary>AWS service 'Rekognition'.</summary>
    Rekognition = 176,
    /// <summary>AWS service 'Resource Explorer 2'.</summary>
    ResourceExplorer2 = 177,
    /// <summary>AWS service 'RUM'.</summary>
    Rum = 178,
    /// <summary>AWS service 'S3Vectors'.</summary>
    S3Vectors = 179,
    /// <summary>AWS service 'SecurityHub'.</summary>
    SecurityHub = 180,
    /// <summary>AWS service 'Service Catalog'.</summary>
    ServiceCatalog = 181,
    /// <summary>AWS service 'Service Quotas'.</summary>
    ServiceQuotas = 182,
    /// <summary>AWS service 'signer'.</summary>
    Signer = 183,
    /// <summary>AWS service 'Signin'.</summary>
    Signin = 184,
    /// <summary>AWS service 'SSO'.</summary>
    Sso = 185,
    /// <summary>AWS service 'SSO OIDC'.</summary>
    SsoOidc = 186,
    /// <summary>AWS service 'Timestream InfluxDB'.</summary>
    TimestreamInfluxDB = 187,
    /// <summary>AWS service 'Translate'.</summary>
    Translate = 188,
}
