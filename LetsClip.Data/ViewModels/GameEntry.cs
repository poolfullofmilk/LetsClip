namespace LetsClip.Data.ViewModels;

// A Library Game, Or An Exe Added As A Game, Goes Before Apps
public sealed record GameEntry(
    string Key,
    string Name,
    string? Path,
    bool IsRemoved,
    bool IsInstalledGame,
    bool IsGame
);
