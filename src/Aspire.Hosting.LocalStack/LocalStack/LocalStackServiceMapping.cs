using System.Collections.Immutable;

namespace Aspire.Hosting.LocalStack.LocalStack;

internal readonly record struct LocalStackServiceMapping(
    ImmutableArray<string> EagerLoadingNames,
    ImmutableArray<string> StatusKeys);
