namespace LetsClip.Data.ViewModels;

// Added As A Game, It Ranks And Lists Like A Library Game
public sealed record AddedGame(string Key, string Name, string? Path = null, bool IsGame = false);
