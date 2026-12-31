// Creates a queue with nothing but the settings that the AppHost gives a program, and only with the expected access key.
package main

import (
	"context"
	"log"
	"net/url"
	"os"

	"github.com/aws/aws-sdk-go-v2/aws"
	"github.com/aws/aws-sdk-go-v2/config"
	"github.com/aws/aws-sdk-go-v2/service/sqs"
)

func main() {
	ctx := context.Background()
	queueName, expectedAccessKeyID := os.Args[1], os.Args[2]
	settings, err := config.LoadDefaultConfig(ctx)
	if err != nil {
		log.Fatal(err)
	}

	credentials, err := settings.Credentials.Retrieve(ctx)
	if err != nil {
		log.Fatal(err)
	}
	if credentials.AccessKeyID != expectedAccessKeyID {
		log.Fatal("The client took other keys than the ones of the emulator.")
	}

	// The emulator takes its own default for a request without a region, so a missing one would not show there.
	if settings.Region == "" {
		log.Fatal("The settings have no region.")
	}

	// Without an address in the settings, the client would call real AWS.
	endpoint, err := url.Parse(aws.ToString(settings.BaseEndpoint))
	if err != nil || (endpoint.Hostname() != "localhost" && endpoint.Hostname() != "127.0.0.1") {
		log.Fatalf("The client would call %q.", endpoint)
	}

	if _, err := sqs.NewFromConfig(settings).CreateQueue(ctx, &sqs.CreateQueueInput{QueueName: &queueName}); err != nil {
		log.Fatal(err)
	}
}
