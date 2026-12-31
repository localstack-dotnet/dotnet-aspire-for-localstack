// Creates a queue with nothing but the settings that the AppHost gives a program, and only with the expected access key.
import assert from "node:assert/strict";
import { existsSync } from "node:fs";
import { CreateQueueCommand, SQSClient } from "@aws-sdk/client-sqs";

// What dotenv, Next.js and "node --env-file" do too: a variable that exists wins over the file.
if (existsSync(".env")) {
  process.loadEnvFile(".env");
}

const [queueName, expectedAccessKeyId] = process.argv.slice(2);
const client = new SQSClient({});
client.middlewareStack.add(
  (next) => async (args) => {
    assert.ok(["localhost", "127.0.0.1"].includes(args.request.hostname), `The client would call ${args.request.hostname}.`);
    return next(args);
  },
  { step: "finalizeRequest", name: "stayLocal" },
);

const { accessKeyId } = await client.config.credentials();
assert.equal(accessKeyId, expectedAccessKeyId, "The client took other keys than the ones of the emulator.");
await client.send(new CreateQueueCommand({ QueueName: queueName }));
