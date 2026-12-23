using System.Text.Json;
using System.Xml;

namespace LetsClip.Services.Integration;

public static class NetworkTrouble
{
    public const string UnfinishedSignIn = "Connecting did not finish this time";

    public static bool IsPassing(Exception exception, CancellationToken cancel)
    {
        return exception
                is HttpRequestException
                    or IOException
                    or TimeoutException
                    or JsonException
                    or XmlException
                    or InvalidDataException
            || (exception is OperationCanceledException && !cancel.IsCancellationRequested);
    }
}
