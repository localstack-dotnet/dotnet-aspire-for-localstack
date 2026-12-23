#!/bin/sh
set -eu
awslocal --region us-west-2 ses verify-email-identity --email-address init-script@example.com
