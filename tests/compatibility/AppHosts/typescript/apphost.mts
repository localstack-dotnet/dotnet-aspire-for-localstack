import { createBuilder, AwsEmulatorService } from './.aspire/modules/aspire.mjs';

const builder = await createBuilder();
const options = { region: 'eu-central-1' };
const emulator =
    process.env.EMULATOR === 'floci'
        ? await builder.addFlociForAws('emulator', options).withEagerServices([AwsEmulatorService.Sqs])
        : await builder.addLocalStack('emulator', options).withLegacyRuntime().withEagerServices([AwsEmulatorService.Sqs]);

// With this proxy, a program that misses its emulator fails instead of calling AWS.
await builder
    .addExecutable('app', 'aws', '.', ['sqs', 'create-queue', '--queue-name', 'orders', '--no-cli-pager'])
    .withEnvironment('HTTPS_PROXY', 'http://127.0.0.1:1')
    .withReference(emulator);

await builder.build().run();
