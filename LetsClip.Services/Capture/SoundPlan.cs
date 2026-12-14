using System.Diagnostics;
using LetsClip.Services.Games;

namespace LetsClip.Services.Capture;

public static class SoundPlan
{
    // A WebView2 App's Browser, Silent Itself, Its Children Play
    private const string PageHost = "msedgewebview2";

    // Deeper Than Any Real App, A Loop Ends Here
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
        // Each Hears Its Children Too, Heard Twice Nearly Cancels
        List<(int ProcessId, bool IsVoice)> plan = [(game, false)];
        List<int> voices = [.. voiceApps.Where(voice => voice != game)];

        // A Voice App Beside The Game Waits For Its Sound
        plan.AddRange(
            voices
                .Where(voice => tree.ParentOf(voice) != game && tree.ParentOf(game) != voice)
                .Select(voice => (voice, true))
        );

        // Page Hosts Are Heard Ahead, No First Sound Is Lost
        foreach (
            var host in tree.Nodes.Where(node =>
                IsPageHost(node.Name)
                && !IsPageHost(tree.NameOf(tree.ParentOf(node.Id)))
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

        // Anything Deeper Once It Plays, The Highest First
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

            // Ponytail: A Parent Of The Game Playing Itself Is Skipped
            if (!isHeard && !voices.Append(game).Any(root => tree.ParentOf(root) == process))
            {
                plan.Add((process, found.Owner != game));
            }
        }

        return plan;

        (int Owner, int Level) OwnerOf(int process)
        {
            // The Nearest Of The Game And The Voice Apps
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
        // The Game Is 10, A Voice App 50, Others Outside
        const int game = 10;
        const int voice = 50;
        return
            // Only The Game, Its Own Sound And A Child's
            Plans([(game, 1), (11, game)], [game, 11], [game])
            // LetsPlay: The Browser Ahead, Its Sound Process Covered
            && Plans([(game, 1), (-11, game), (-12, 11)], [], [game, 11])
            && Plans([(game, 1), (-11, game), (-12, 11)], [12], [game, 11])
            // A Browser Playing Itself Is The Game's, Its Child Alone
            && Plans([(game, 1), (-11, game), (-12, 11)], [11, 12], [game, 12])
            // Four Levels Deep, Every Process Heard Once
            && Plans(
                [(game, 1), (11, game), (12, 11), (13, 12), (14, 13)],
                [14, 13, 12, 11],
                [game, 12, 14]
            )
            && Plans([(game, 1), (11, game), (12, 11), (13, 12)], [13], [game, 13])
            // Voice Chat Beside The Game, A Stranger Left Out
            && Plans([(game, 1), (voice, 2), (51, voice), (90, 3)], [51, 90], [game, -voice])
            // A Voice App Started The Game, Only Its Player Counts
            && Plans([(voice, 1), (game, voice), (51, voice)], [51, game], [game, -51])
            && Plans([(voice, 1), (game, voice)], [voice], [game])
            // The Game Started The Voice App, Its Player Stays Voice
            && Plans([(game, 1), (voice, game), (51, voice)], [51], [game, -51])
            // A Parent's Reused Number Never Adopts An Older Process
            && Plans([(game, 1), (9, game), (8, 9)], [8], [game], olderThanParent: 9);

        bool Plans(
            (int Id, int Parent)[] processes,
            int[] sounding,
            int[] expected,
            int olderThanParent = 0
        )
        {
            // A Minus Marks A Page Host, Or An Expected Voice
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
