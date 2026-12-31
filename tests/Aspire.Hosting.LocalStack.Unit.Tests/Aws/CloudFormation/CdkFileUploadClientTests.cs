using Amazon.CloudFormation.Model;
using Aspire.Hosting.LocalStack.Aws.CloudFormation;

namespace Aspire.Hosting.LocalStack.Unit.Tests.Aws.CloudFormation;

public sealed class CdkFileUploadClientTests
{
    [Test]
    [Arguments("""{"dockerImages":{"image":{}}}""", "builds a Docker image")]
    [Arguments("""{"files":{"file":{"source":{"executable":["make"]}}}}""", "A command makes a file")]
    public async Task What_The_Package_Cannot_Upload_Stops_The_Stack_With_The_Reason(string list, string reason)
    {
        var folder = Directory.CreateTempSubdirectory("cdk-files-");
        await File.WriteAllTextAsync(Path.Combine(folder.FullName, "stack.assets.json"), list);
        using var client = AwsCloudFormationClientFactory.Create(new Uri("http://127.0.0.1:1"),
            new AwsEmulatorIdentity("eu-central-1", "test", "test", SessionToken: null), Path.Combine(folder.FullName, "stack.template.json"));

        var error = await Assert.That(() => client.CreateChangeSetAsync(new CreateChangeSetRequest())).ThrowsExactly<DistributedApplicationException>();

        await Assert.That(error!.Message).Contains(reason);
        folder.Delete(recursive: true);
    }
}
