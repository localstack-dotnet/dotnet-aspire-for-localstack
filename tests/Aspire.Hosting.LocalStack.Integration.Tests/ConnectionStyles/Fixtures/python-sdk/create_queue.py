"""Creates a queue with nothing but the settings that the AppHost gives a program, and only with the expected access key."""

import sys
from urllib.parse import urlparse

import boto3

queue_name, expected_access_key = sys.argv[1:]
access_key = boto3.Session().get_credentials().access_key
if access_key != expected_access_key:
    sys.exit("The client took other keys than the ones of the emulator.")

client = boto3.client("sqs")
host = urlparse(client.meta.endpoint_url).hostname
if host not in ("localhost", "127.0.0.1"):
    sys.exit(f"The client would call {host}.")

client.create_queue(QueueName=queue_name)
