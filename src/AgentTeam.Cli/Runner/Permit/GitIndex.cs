using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace AgentTeam.Cli.Runner.Permit;

/// <summary>
/// The files git already has, with the hash of their content, from `.git/index` (T-81): `git add` takes nothing of one that did
/// not change. Only a whole index of version 2 or 3 with SHA-1 is read; of any other nobody knows here which files git has.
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
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            Missing = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidDataException)
        {
            Known = false;
            _files.Clear();
        }
    }

    /// <summary>False when there is an index that cannot be read here: git may have any file.</summary>
    public bool Known { get; private set; } = true;

    /// <summary>There is no index: nothing was added yet, or it is gone and only the last commit says what git has.</summary>
    public bool Missing { get; private set; }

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
#pragma warning disable CA5350 // the hash git puts at the end
        if (bytes.Length < 32 || !bytes.StartsWith("DIRC"u8) || BinaryPrimitives.ReadUInt32BigEndian(bytes[4..]) is not (2 or 3)
            || !SHA1.HashData(bytes[..^20]).AsSpan().SequenceEqual(bytes[^20..]))
#pragma warning restore CA5350
        {
            throw new InvalidDataException("an index of another kind, or a damaged one");
        }
        bytes = bytes[..^20];
        var count = BinaryPrimitives.ReadUInt32BigEndian(bytes[8..]);
        var rest = bytes[12..];
        for (var i = 0u; i < count; i++)
        {
            var flags = BinaryPrimitives.ReadUInt16BigEndian(rest[FlagsAt..]);
            var start = FixedPart + ((flags & 0x4000) != 0 ? 2 : 0);
            var length = rest[start..].IndexOf((byte)0);
            ArgumentOutOfRangeException.ThrowIfNegative(length);
            // One side of a conflict is never the same as the file.
            _files[Encoding.UTF8.GetString(rest.Slice(start, length))] = (flags & 0x3000) == 0 ? rest.Slice(HashAt, 20).ToArray() : [];
            rest = rest[((start + length + 8) & ~7)..];
        }
        while (rest.Length >= 8)
        {
            // An extension in small letters changes what the entries mean: `link` of a split index, `sdir` of a sparse one.
            if (rest[0] is < (byte)'A' or > (byte)'Z')
            {
                throw new InvalidDataException("an extension that must be understood");
            }
            rest = rest[(8 + (int)Math.Min(BinaryPrimitives.ReadUInt32BigEndian(rest[4..]), int.MaxValue - 8))..];
        }
    }
}
