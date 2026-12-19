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
                .Select(process => (process, OwnerOf(process)))
                .Where(candidate => candidate.Item2.Owner != 0)
                .OrderBy(candidate => candidate.Item2.Level)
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
        const int game = 10;
        const int voice = 50;
        return Plans([(game, 1), (11, game)], [game, 11], [game])
            && Plans([(game, 1), (-11, game), (-12, 11)], [], [game, 11])
            && Plans([(game, 1), (-11, game), (-12, 11)], [12], [game, 11])
            && Plans([(game, 1), (-11, game), (-12, 11)], [11, 12], [game, 12])
            && Plans(
                [(game, 1), (11, game), (12, 11), (13, 12), (14, 13)],
                [14, 13, 12, 11],
                [game, 12, 14]
            )
            && Plans([(game, 1), (11, game), (12, 11), (13, 12)], [13], [game, 13])
            && Plans([(game, 1), (voice, 2), (51, voice), (90, 3)], [51, 90], [game, -voice])
            && Plans([(voice, 1), (game, voice), (51, voice)], [51, game], [game, -51])
            && Plans([(voice, 1), (game, voice)], [voice], [game])
            && Plans([(game, 1), (voice, game), (51, voice)], [51], [game, -51])
            && Plans([(game, 1), (9, game), (8, 9)], [8], [game], olderThanParent: 9);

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
            return PlanFor(tree, game, tree.Contains(voice) ? [voice] : [], sounding)
                .Select(planned => planned.IsVoice ? -planned.ProcessId : planned.ProcessId)
                .Order()
                .SequenceEqual(expected.Order());
        }
    }
}
