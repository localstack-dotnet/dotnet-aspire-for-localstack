#:project ./LocalStack.Tools/LocalStack.Tools.csproj

using LocalStack.Tools;

return await ToolApp.RunAsync(args).ConfigureAwait(false);
