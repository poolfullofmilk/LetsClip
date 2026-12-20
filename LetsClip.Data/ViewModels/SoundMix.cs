using LetsClip.Data.Helpers;

namespace LetsClip.Data.ViewModels;

public sealed record SoundMix(
    bool Game = true,
    bool Microphone = true,
    bool Voice = true,
    double GameVolume = 1,
    double MicrophoneVolume = 1,
    double VoiceVolume = 1
)
{
    public static double Level(double level, double most = 1, double fallback = 1)
    {
        return double.IsFinite(level) ? Math.Clamp(Math.Round(level, 1), 0.1, most) : fallback;
    }

    public bool Keeps(string stem)
    {
        return stem switch
        {
            AudioTracks.Game => Game,
            AudioTracks.Microphone => Microphone,
            AudioTracks.Voice => Voice,
            _ => false,
        };
    }

    public double LevelOf(string stem)
    {
        return stem switch
        {
            AudioTracks.Game => GameVolume,
            AudioTracks.Microphone => MicrophoneVolume,
            AudioTracks.Voice => VoiceVolume,
            _ => 1,
        };
    }
}
