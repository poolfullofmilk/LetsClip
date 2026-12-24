namespace LetsShared.Desktop.Updates;

public sealed record ReleaseInfo(Version Version)
{
    public string Tag => "v" + Version;
}
