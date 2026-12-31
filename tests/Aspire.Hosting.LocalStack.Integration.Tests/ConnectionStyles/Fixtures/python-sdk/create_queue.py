"""Creates a queue with nothing but the settings that the AppHost gives a program, and only with the expected access key."""

import os
import sys
from urllib.parse import urlparse

import boto3

queue_name, expected_access_key = sys.argv[1:]
# Many programs hand the profile of the shell to boto3 themselves.
for session in (boto3.Session(), boto3.Session(profile_name=os.environ.get("AWS_PROFILE"))):
    if session.get_credentials().access_key != expected_access_key:
        sys.exit("The client took other keys than the ones of the emulator.")

client = boto3.client("sqs")
host = urlparse(client.meta.endpoint_url).hostname
if host not in ("localhost", "127.0.0.1"):
    sys.exit(f"The client would call {host}.")

client.create_queue(QueueName=queue_name)
