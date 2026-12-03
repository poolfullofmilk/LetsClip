using System.Text.Json.Serialization;

namespace LetsClip.Data.ViewModels;

public sealed record GameCapture(
    string Key,
    int? FrameRate = null,
    int? Resolution = null,
    int? Seconds = null
)
{
    [JsonIgnore]
    public bool IsDefault => FrameRate is null && Resolution is null && Seconds is null;
}
