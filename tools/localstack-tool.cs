// A file-based app prepares for native AOT by default, which switches off the reflection that JsonSerializer needs for the catalog.
#:property PublishAot=false
#:project ./LocalStack.Tools/LocalStack.Tools.csproj

using LocalStack.Tools;

return await ToolApp.RunAsync(args).ConfigureAwait(false);
