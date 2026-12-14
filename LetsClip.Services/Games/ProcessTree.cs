using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace LetsClip.Services.Games;

public sealed record ProcessNode(int Id, int ParentId, string Name);

public sealed partial class ProcessTree(
    IEnumerable<ProcessNode> nodes,
    Func<int, DateTime?> startTimeOf
)
{
    private readonly Dictionary<int, ProcessNode> _nodes = nodes
        .DistinctBy(node => node.Id)
        .ToDictionary(node => node.Id);

    // Each Link Is Checked Once A Snapshot
    private readonly Dictionary<int, int> _parents = [];

    public IReadOnlyCollection<ProcessNode> Nodes => _nodes.Values;

    public static ProcessTree Read()
    {
        // From A Snapshot, Protected Games Refuse Their Handle
        var snapshot = CreateToolhelp32Snapshot(SnapshotProcesses, 0);
        if (snapshot == -1)
        {
            return new ProcessTree([], StartTimeOf);
        }

        try
        {
            List<ProcessNode> found = [];
            var entry = new ProcessEntry { Size = ProcessEntrySize };
            for (
                var more = Process32FirstW(snapshot, ref entry);
                more;
                more = Process32NextW(snapshot, ref entry)
            )
            {
                found.Add(
                    new ProcessNode(
                        (int)entry.ProcessId,
                        (int)entry.ParentProcessId,
                        Path.GetFileNameWithoutExtension(entry.FileName)
                    )
                );
            }

            return new ProcessTree(found, StartTimeOf);
        }
        finally
        {
            _ = CloseHandle(snapshot);
        }
    }

    public bool Contains(int processId)
    {
        return _nodes.ContainsKey(processId);
    }

    public string? NameOf(int processId)
    {
        return _nodes.GetValueOrDefault(processId)?.Name;
    }

    public int ParentOf(int processId)
    {
        if (_parents.TryGetValue(processId, out var known))
        {
            return known;
        }

        // Zero Without One, Windows Reuses A Closed Parent's Number
        var parent = _nodes.GetValueOrDefault(processId)?.ParentId ?? 0;
        var isReal =
            parent != 0
            && parent != processId
            && _nodes.ContainsKey(parent)
            && !(startTimeOf(parent) > startTimeOf(processId));
        return _parents[processId] = isReal ? parent : 0;
    }

    private static DateTime? StartTimeOf(int processId)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            return process.StartTime;
        }
        catch (Exception exception)
            when (exception is ArgumentException or InvalidOperationException or Win32Exception)
        {
            // Gone Or Hidden, Its Link Is Trusted
            return null;
        }
    }

    // PROCESSENTRY32W On 64 Bit, Only The Fields Read
    private const uint SnapshotProcesses = 0x2;
    private const int ProcessEntrySize = 568;

    [StructLayout(LayoutKind.Explicit, Size = ProcessEntrySize)]
    private unsafe struct ProcessEntry
    {
        [FieldOffset(0)]
        public int Size;

        [FieldOffset(8)]
        public uint ProcessId;

        [FieldOffset(32)]
        public uint ParentProcessId;

        [FieldOffset(44)]
        private fixed char _fileName[260];

        public string FileName
        {
            get
            {
                fixed (char* name = _fileName)
                {
                    return new string(name);
                }
            }
        }
    }

    [LibraryImport("kernel32.dll")]
    private static partial nint CreateToolhelp32Snapshot(uint flags, uint processId);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool Process32FirstW(nint snapshot, ref ProcessEntry entry);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool Process32NextW(nint snapshot, ref ProcessEntry entry);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);
}
