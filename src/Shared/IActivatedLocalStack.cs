using Aspire.Hosting.ApplicationModel;

namespace Aspire.Hosting.LocalStack.Shared;

/// <summary>A LocalStack emulator, whose current image needs an activation token.</summary>
internal interface IActivatedLocalStack : IResource
{
    public LocalStackActivation Activation { get; }
}
