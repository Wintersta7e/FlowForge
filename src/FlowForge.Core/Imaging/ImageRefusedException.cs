namespace FlowForge.Core.Imaging;

/// <summary>A picture the engine will not change; the message is the sentence the user reads after the step's name.</summary>
internal sealed class ImageRefusedException : Exception
{
    public ImageRefusedException()
    {
    }

    public ImageRefusedException(string message)
        : base(message)
    {
    }

    public ImageRefusedException(string message, Exception? innerException)
        : base(message, innerException)
    {
    }
}
