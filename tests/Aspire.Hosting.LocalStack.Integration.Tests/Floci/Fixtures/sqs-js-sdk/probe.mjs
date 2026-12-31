import assert from "node:assert/strict";

assert.deepEqual(Object.keys(process.env).sort(), ["FLOCI_ENDPOINT", "PATH", "PROBE_MARKER"],
  "The probe must receive only its explicit environment keys.");

const { SQSClient, CreateQueueCommand, SendMessageCommand, ReceiveMessageCommand } = await import("@aws-sdk/client-sqs");

const endpoint = process.env.FLOCI_ENDPOINT;
const marker = process.env.PROBE_MARKER;
if (!endpoint || !marker) {
  throw new Error("FLOCI_ENDPOINT and PROBE_MARKER are required.");
}

const parsed = new URL(endpoint);
assert.equal(parsed.protocol, "http:");
assert.ok(["localhost", "127.0.0.1", "[::1]"].includes(parsed.hostname), "Floci must be on loopback.");
const expectedAuthority = parsed.host;
const authorities = [];

function createClient(useQueueUrlAsEndpoint) {
  const client = new SQSClient({
    region: "us-east-1",
    endpoint,
    credentials: { accessKeyId: "test", secretAccessKey: "test" },
    maxAttempts: 1,
    ...(useQueueUrlAsEndpoint === undefined ? {} : { useQueueUrlAsEndpoint }),
  });
  client.middlewareStack.add(
    (next) => async (args) => {
      const req = args.request;
      const authority = `${req.hostname}:${req.port}`;
      assert.equal(req.protocol, parsed.protocol);
      assert.equal(authority, expectedAuthority, "SQS request must use the configured Floci endpoint.");
      authorities.push(authority);
      return next(args);
    },
    { step: "finalizeRequest", name: "captureAuthority" },
  );
  return client;
}

const defaultClient = createClient(undefined);
const created = await defaultClient.send(new CreateQueueCommand({ QueueName: `floci-js-${marker}` }));
if (!created.QueueUrl) {
  throw new Error("CreateQueue returned no QueueUrl.");
}

const queueUrl = new URL(created.QueueUrl);
assert.equal(queueUrl.host, expectedAuthority);
queueUrl.host = "127.0.0.1:1";
assert.notEqual(queueUrl.host, expectedAuthority);
const mismatchedQueueUrl = queueUrl.href;

await defaultClient.send(new SendMessageCommand({ QueueUrl: mismatchedQueueUrl, MessageBody: `default-${marker}` }));
const defaultReceived = await defaultClient.send(
  new ReceiveMessageCommand({ QueueUrl: mismatchedQueueUrl, WaitTimeSeconds: 2 }),
);
if (defaultReceived.Messages?.[0]?.Body !== `default-${marker}`) {
  throw new Error("Default JS SDK client did not round-trip the expected message body.");
}

const disabledFlagClient = createClient(false);
await disabledFlagClient.send(new SendMessageCommand({ QueueUrl: mismatchedQueueUrl, MessageBody: `disabled-${marker}` }));
const disabledReceived = await disabledFlagClient.send(
  new ReceiveMessageCommand({ QueueUrl: mismatchedQueueUrl, WaitTimeSeconds: 2 }),
);
if (disabledReceived.Messages?.[0]?.Body !== `disabled-${marker}`) {
  throw new Error("Explicit useQueueUrlAsEndpoint=false JS SDK client did not round-trip the expected message body.");
}

console.log(`floci-js-sdk-ok:${expectedAuthority}:${authorities.length}`);
