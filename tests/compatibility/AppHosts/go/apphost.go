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
	services := []aspire.AwsEmulatorService{aspire.AwsEmulatorServiceCloudFormation, aspire.AwsEmulatorServiceIam, aspire.AwsEmulatorServiceKms,
		aspire.AwsEmulatorServiceLambda, aspire.AwsEmulatorServiceS3, aspire.AwsEmulatorServiceSqs, aspire.AwsEmulatorServiceSsm}
	// What `cdk synth` writes: the template, and beside it the list of files that have to be in the emulator first.
	stack := builder.AddCloudFormationTemplate("stack", "stack/queue.template.json").WithTemplateParameter("QueueName", "orders")

	// The app fails unless the stack is on the emulator and its outputs arrive. With this proxy, a program that misses its emulator
	// fails instead of calling AWS.
	program := builder.
		AddExecutable("app", "sh", ".", []string{"-c", `test "$AWS__Resources__QueueName" = orders && aws sqs get-queue-url --queue-name "$QUEUE" --no-cli-pager`}).
		WithEnvironment("HTTPS_PROXY", "http://127.0.0.1:1").
		WithStackOutputs(stack).
		WithStackOutput("QUEUE", stack, "QueueName")
	if os.Getenv("EMULATOR") == "floci" {
		options := aspire.AddFlociForAwsOptionsValue(&aspire.FlociAwsOptions{Region: region})
		program.WithReference(builder.AddFlociForAws("emulator", options).WithEagerServices(services))

		azure := builder.AddFlociForAzure("azure")
		blobs := builder.AddAzureStorage("storage").AddBlobs("blobs")
		builder.AddExecutable("blob-app", "dotnet", ".", []string{os.Getenv("BLOB_APP"), "--container", "box", "--write-blob", "from-go"}).
			WithReference(blobs).
			WithReference(azure)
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
