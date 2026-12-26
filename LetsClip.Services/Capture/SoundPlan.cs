using System.Diagnostics;
using LetsClip.Services.Games;

namespace LetsClip.Services.Capture;

public static class SoundPlan
{
    private const string PageHost = "msedgewebview2";

    private const int DeepestLevel = 32;

    static SoundPlan()
    {
        Debug.Assert(SelfTestPasses());
    }

    public static IReadOnlyList<(int ProcessId, bool IsVoice)> PlanFor(
        ProcessTree tree,
        int game,
        IReadOnlyCollection<int> voiceApps,
        IReadOnlyCollection<int> sounding
    )
    {
        List<(int ProcessId, bool IsVoice)> plan = [(game, false)];
        List<int> voices = [.. voiceApps.Where(voice => voice != game)];

        plan.AddRange(
            voices
                .Where(voice => tree.ParentOf(voice) != game && tree.ParentOf(game) != voice)
                .Select(voice => (voice, true))
        );

        foreach (
            var host in tree.Nodes.Where(node =>
                IsPageHost(node.Name)
                && !IsPageHost(tree.NameOf(node.ParentId))
                && !sounding.Contains(node.Id)
                && plan.All(planned => planned.ProcessId != node.Id)
            )
        )
        {
            if (OwnerOf(host.Id) is { Owner: not 0 } found)
            {
                plan.Add((host.Id, found.Owner != game));
            }
        }

        foreach (
            var (process, found) in sounding
                .Select(process => (Process: process, Found: OwnerOf(process)))
                .Where(candidate => candidate.Found.Owner != 0)
                .OrderBy(candidate => candidate.Found.Level)
        )
        {
            var parent = tree.ParentOf(process);
            var isHeard = plan.Any(planned =>
                planned.ProcessId == process || planned.ProcessId == parent
            );

            if (!isHeard && !voices.Append(game).Any(root => tree.ParentOf(root) == process))
            {
                plan.Add((process, found.Owner != game));
            }
        }

        return plan;

        (int Owner, int Level) OwnerOf(int process)
        {
            for (var level = 0; process != 0 && level < DeepestLevel; level++)
            {
                if (process == game || voices.Contains(process))
                {
                    return (process, level);
                }

                process = tree.ParentOf(process);
            }

            return (0, 0);
        }
    }

    private static bool IsPageHost(string? name)
    {
        return string.Equals(name, PageHost, StringComparison.OrdinalIgnoreCase);
    }

    private static bool SelfTestPasses()
    {
        const int Game = 10;
        const int Voice = 50;
        return Plans([(Game, 1), (11, Game)], [Game, 11], [Game])
            && Plans([(Game, 1), (-11, Game), (-12, 11)], [], [Game, 11])
            && Plans([(Game, 1), (-11, Game), (-12, 11)], [12], [Game, 11])
            && Plans([(Game, 1), (-11, Game), (-12, 11)], [11, 12], [Game, 12])
            && Plans(
                [(Game, 1), (11, Game), (12, 11), (13, 12), (14, 13)],
                [14, 13, 12, 11],
                [Game, 12, 14]
            )
            && Plans([(Game, 1), (11, Game), (12, 11), (13, 12)], [13], [Game, 13])
            && Plans([(Game, 1), (Voice, 2), (51, Voice), (90, 3)], [51, 90], [Game, -Voice])
            && Plans([(Voice, 1), (Game, Voice), (51, Voice)], [51, Game], [Game, -51])
            && Plans([(Voice, 1), (Game, Voice)], [Voice], [Game])
            && Plans([(Game, 1), (Voice, Game), (51, Voice)], [51], [Game, -51])
            && Plans([(Game, 1), (9, Game), (8, 9)], [8], [Game], olderThanParent: 9);

        bool Plans(
            (int Id, int Parent)[] processes,
            int[] sounding,
            int[] expected,
            int olderThanParent = 0
        )
        {
            var tree = new ProcessTree(
                processes.Select(process => new ProcessNode(
                    Math.Abs(process.Id),
                    process.Parent,
                    process.Id < 0 ? PageHost : "app"
                )),
                id => DateTime.UnixEpoch.AddDays(id == olderThanParent ? 0 : 1)
            );
            return PlanFor(tree, Game, tree.Contains(Voice) ? [Voice] : [], sounding)
                .Select(planned => planned.IsVoice ? -planned.ProcessId : planned.ProcessId)
                .Order()
                .SequenceEqual(expected.Order());
        }
    }
}
