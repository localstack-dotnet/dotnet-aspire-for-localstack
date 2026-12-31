import { createBuilder, AwsEmulatorService } from './.aspire/modules/aspire.mjs';

const builder = await createBuilder();
const options = { region: 'eu-central-1' };
const { CloudFormation, Iam, Kms, Lambda, S3, Sqs, Ssm } = AwsEmulatorService;
const services = [CloudFormation, Iam, Kms, Lambda, S3, Sqs, Ssm];
const emulator =
    process.env.EMULATOR === 'floci'
        ? await builder.addFlociForAws('emulator', options).withEagerServices(services)
        : await builder.addLocalStack('emulator', options).withLegacyRuntime().withEagerServices(services);

// What `cdk synth` writes: the template, and beside it the list of files that have to be in the emulator first.
const stack = await builder.addCloudFormationTemplate('stack', 'stack/queue.template.json').withTemplateParameter('QueueName', 'orders');

// The app fails unless the stack is on the emulator and its outputs arrive. With this proxy, a program that misses its emulator
// fails instead of calling AWS.
await builder
    .addExecutable('app', 'sh', '.', ['-c', 'test "$AWS__Resources__QueueName" = orders && aws sqs get-queue-url --queue-name "$QUEUE" --no-cli-pager'])
    .withEnvironment('HTTPS_PROXY', 'http://127.0.0.1:1')
    .withReference(emulator)
    .withStackOutputs(stack)
    .withStackOutput('QUEUE', stack, 'QueueName');

if (process.env.EMULATOR === 'floci') {
    const azure = await builder.addFlociForAzure('azure');
    const blobs = await builder.addAzureStorage('storage').addBlobs('blobs');
    await builder
        .addExecutable('blob-app', 'dotnet', '.', [process.env.BLOB_APP!, '--container', 'box', '--write-blob', 'from-typescript'])
        .withReference(blobs)
        .withReference(azure);
}

await builder.build().run();
