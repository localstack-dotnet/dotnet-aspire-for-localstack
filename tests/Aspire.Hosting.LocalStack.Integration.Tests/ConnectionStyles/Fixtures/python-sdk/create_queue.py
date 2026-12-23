"""Creates a queue with nothing but the settings that the AppHost gives a program."""

import sys
from urllib.parse import urlparse

import boto3

client = boto3.client("sqs")
host = urlparse(client.meta.endpoint_url).hostname
if host not in ("localhost", "127.0.0.1"):
    sys.exit(f"The client would call {host}.")

client.create_queue(QueueName=sys.argv[1])
