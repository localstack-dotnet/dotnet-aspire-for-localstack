package main

import (
	"log"
	"os"

	"apphost/modules/aspire"
)

func main() {
	builder, err := aspire.CreateBuilder()
	if err != nil {
		log.Fatal(aspire.FormatError(err))
	}

	region := aspire.StringPtr("eu-central-1")
	services := []aspire.AwsEmulatorService{aspire.AwsEmulatorServiceSqs}
	// With this proxy, a program that misses its emulator fails instead of calling AWS.
	program := builder.
		AddExecutable("app", "aws", ".", []string{"sqs", "create-queue", "--queue-name", "orders", "--no-cli-pager"}).
		WithEnvironment("HTTPS_PROXY", "http://127.0.0.1:1")
	if os.Getenv("EMULATOR") == "floci" {
		options := aspire.AddFlociForAwsOptionsValue(&aspire.FlociAwsOptions{Region: region})
		program.WithReference(builder.AddFlociForAws("emulator", options).WithEagerServices(services))
	} else {
		options := aspire.AddLocalStackOptionsValue(&aspire.LocalStackOptions{Region: region})
		program.WithReference(builder.AddLocalStack("emulator", options).WithLegacyRuntime().WithEagerServices(services))
	}

	app, err := builder.Build()
	if err != nil {
		log.Fatal(aspire.FormatError(err))
	}
	if err := app.Run(); err != nil {
		log.Fatal(aspire.FormatError(err))
	}
}
