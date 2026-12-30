using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace AgentTeam.Cli.Runner.Permit;

/// <summary>
/// The files git already has, with the hash of their content, from `.git/index` (T-81): `git add` takes nothing of one that did
/// not change. Only versions 2 and 3 with SHA-1; of any other index no file counts as known, which only makes a question more.
/// </summary>
public sealed class GitIndex
{
    const int MaxFile = 1 << 20, FixedPart = 62, HashAt = 40, FlagsAt = 60;

    readonly string _root;
    readonly Dictionary<string, byte[]> _files = new(StringComparer.Ordinal);

    public GitIndex(string repository)
    {
        _root = repository;
        try
        {
            Read(File.ReadAllBytes(Path.Combine(Folder(repository), "index")));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            _files.Clear();
        }
    }

    /// <summary>The whole paths of the files git has.</summary>
    public IEnumerable<string> Files => _files.Keys.Select(f => Path.Combine(_root, f));

    /// <summary>Whether git has <paramref name="path"/> with the content it has now.</summary>
    public bool Unchanged(string path)
    {
        if (!_files.TryGetValue(Path.GetRelativePath(_root, path).Replace('\\', '/'), out var hash))
        {
            return false;
        }
        try
        {
            if (new FileInfo(path) is not { Exists: true, LinkTarget: null, Length: <= MaxFile })
            {
                return false;
            }
            var content = File.ReadAllBytes(path);
#pragma warning disable CA5350 // the hash git uses for its objects
            return SHA1.HashData([.. Encoding.ASCII.GetBytes($"blob {content.Length}\0"), .. content]).AsSpan().SequenceEqual(hash);
#pragma warning restore CA5350
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>`.git`, or the folder that a `.git` file of a worktree names.</summary>
    static string Folder(string repository)
    {
        var git = Path.Combine(repository, ".git");
        return File.Exists(git) && File.ReadAllText(git).Trim() is var text && text.StartsWith("gitdir:", StringComparison.Ordinal)
            ? Path.Combine(repository, text[7..].Trim()) : git;
    }

    /// <summary>Entries of a fixed part, a name and one to eight zeros up to a multiple of eight (gitformat-index).</summary>
    void Read(ReadOnlySpan<byte> bytes)
    {
        if (!bytes.StartsWith("DIRC"u8) || BinaryPrimitives.ReadUInt32BigEndian(bytes[4..]) is not (2 or 3))
        {
            return;
        }
        var count = BinaryPrimitives.ReadUInt32BigEndian(bytes[8..]);
        var rest = bytes[12..];
        for (var i = 0u; i < count; i++)
        {
            var flags = BinaryPrimitives.ReadUInt16BigEndian(rest[FlagsAt..]);
            var start = FixedPart + ((flags & 0x4000) != 0 ? 2 : 0);
            var length = rest[start..].IndexOf((byte)0);
            ArgumentOutOfRangeException.ThrowIfNegative(length);
            if ((flags & 0x3000) == 0) // else one side of a conflict
            {
                _files[Encoding.UTF8.GetString(rest.Slice(start, length))] = rest.Slice(HashAt, 20).ToArray();
            }
            rest = rest[((start + length + 8) & ~7)..];
        }
    }
}
