using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace GrayMoon.Impact.Core.Indexing;

/// <summary>Versioned, checksummed binary dictionary index. Uses only BCL APIs (no reflection or database).</summary>
internal static class CompactIndexCodec
{
    private static ReadOnlySpan<byte> Magic => "GMI6"u8;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private const int HeaderSize = 4 + 32;
    private const int MaxItems = 1_000_000;
    private const int MaxStringBytes = 64 * 1024;
    private const long MaxBudget = 256L * 1024 * 1024;

    internal static void Write(string path, DependencyIndex index)
    {
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        file.Write(Magic);
        file.Write(new byte[32]);
        using (var compressed = new BrotliStream(file, CompressionLevel.Optimal, leaveOpen: true))
        using (var writer = new BinaryWriter(compressed, Utf8, leaveOpen: true))
        {
            writer.Write7BitEncodedInt(index.Version);
            writer.Write(index.Root);
            writer.Write(index.Commit);
            writer.Write(index.Configuration);
            writer.Write7BitEncodedInt(index.Projects.Length);
            // Project paths and dependency paths are global dictionaries on disk.
            var projects = index.Projects.Select((name, id) => (name, id))
                .ToDictionary(p => p.name, p => p.id, RepoPath.Comparer);
            foreach (var project in index.Projects) writer.Write(project);
            var paths = index.Recordings.SelectMany(p => p.Dependencies.Keys.Concat(p.Sources))
                .Distinct(RepoPath.Comparer).Order(RepoPath.Comparer).ToArray();
            var pathIds = paths.Select((name, id) => (name, id))
                .ToDictionary(p => p.name, p => p.id, RepoPath.Comparer);
            writer.Write7BitEncodedInt(paths.Length);
            foreach (var name in paths) writer.Write(name);

            writer.Write7BitEncodedInt(index.Recordings.Length);
            foreach (var project in index.Recordings.OrderBy(p => projects[p.Project]))
            {
                writer.Write7BitEncodedInt(projects[project.Project]);
                writer.Write7BitEncodedInt(project.TestCount);
                for (var id = 0; id < project.TestCount; id++)
                {
                    writer.Write(project.Names[id]);
                    writer.Write7BitEncodedInt(project.Counts[id]);
                }
                WritePosting(writer, project.Uncertain);
                WritePosting(writer, project.Theories);
                WritePosting(writer, project.ResourceUncertain);
                writer.Write7BitEncodedInt(project.Sources.Count);
                foreach (var source in project.Sources.OrderBy(name => pathIds[name])) writer.Write7BitEncodedInt(pathIds[source]);
                writer.Write7BitEncodedInt(project.DependencyCount);
                foreach (var (name, posting) in project.Dependencies.OrderBy(p => pathIds[p.Key]))
                {
                    writer.Write7BitEncodedInt(pathIds[name]);
                    WritePosting(writer, posting);
                }
            }
        }
        file.Position = HeaderSize;
        var hash = SHA256.HashData(file);
        file.Position = Magic.Length;
        file.Write(hash);
        file.Flush(flushToDisk: true);
    }

    internal static DependencyIndex Read(string path)
    {
        using var file = File.OpenRead(path);
        if (file.Length <= HeaderSize || file.Length > MaxBudget)
            throw new InvalidDataException("Compact index file size is outside supported bounds.");
        Span<byte> header = stackalloc byte[HeaderSize];
        file.ReadExactly(header);
        if (!header[..4].SequenceEqual(Magic))
            throw new InvalidDataException("Unsupported compact index signature.");
        if (!CryptographicOperations.FixedTimeEquals(header[4..], SHA256.HashData(file)))
            throw new InvalidDataException("Compact index checksum mismatch.");
        file.Position = HeaderSize;
        using var compressed = new BrotliStream(file, CompressionMode.Decompress);
        using var reader = new BinaryReader(compressed, Utf8);
        var budget = MaxBudget;
        void Charge(long bytes)
        {
            budget -= bytes;
            if (budget < 0) throw new InvalidDataException("Compact index decoded allocation budget exceeded.");
        }
        int Number(int maximum)
        {
            var n = reader.Read7BitEncodedInt();
            if (n < 0 || n > maximum) throw new InvalidDataException("Compact index integer exceeds supported bounds.");
            return n;
        }
        byte[] Bytes(int length)
        {
            Charge(length);
            var bytes = reader.ReadBytes(length);
            if (bytes.Length != length) throw new EndOfStreamException("Truncated compact index.");
            return bytes;
        }
        string Text()
        {
            var length = Number(MaxStringBytes);
            Charge(2L * length + 32);
            return Utf8.GetString(Bytes(length));
        }
        string[] Dictionary(int count, StringComparer comparer)
        {
            Charge(64L * count);
            var names = new string[count];
            var seen = new HashSet<string>(comparer);
            for (var i = 0; i < count; i++)
            {
                var name = Text();
                if (name.Length == 0 || !seen.Add(name)) throw new InvalidDataException("Duplicate or empty index dictionary key.");
                names[i] = name;
            }
            return names;
        }
        PostingSet Posting(int universe)
        {
            Charge(40);
            var kind = reader.ReadByte();
            var length = Number((universe + 7) / 8);
            return PostingSet.Decode(kind, Bytes(length), universe);
        }
        var version = Number(int.MaxValue);
        if (version != IndexStore.Version) throw new InvalidDataException("Unsupported compact index version.");
        var root = Text();
        var commit = Text();
        var configuration = Text();
        if (root.Length == 0 || configuration.Length == 0 || commit.Length is not (40 or 64) || !commit.All(char.IsAsciiHexDigit))
            throw new InvalidDataException("Invalid compact index metadata.");
        var projects = Dictionary(Number(10_000), RepoPath.Comparer);
        var paths = Dictionary(Number(MaxItems), RepoPath.Comparer);
        var recordings = new RecordedProject[Number(projects.Length)];
        var projectIds = new HashSet<int>();
        for (var p = 0; p < recordings.Length; p++)
        {
            if (projects.Length == 0) throw new InvalidDataException("Missing project dictionary.");
            var projectId = Number(projects.Length - 1);
            if (!projectIds.Add(projectId)) throw new InvalidDataException("Duplicate project recording.");
            var count = Number(MaxItems);
            if (count == 0) throw new InvalidDataException("Empty test dictionary.");
            Charge(16L * count);
            var names = new string[count];
            var counts = new int[count];
            for (var id = 0; id < count; id++)
            {
                var name = Text();
                if (!IndexStore.ValidName(name) || (id > 0 && StringComparer.Ordinal.Compare(names[id - 1], name) >= 0))
                    throw new InvalidDataException("Invalid or unsorted test name.");
                names[id] = name;
                counts[id] = Number(int.MaxValue);
                if (counts[id] == 0) throw new InvalidDataException("Invalid test result count.");
            }
            var uncertain = Posting(count);
            var theories = Posting(count);
            var resourceUncertain = Posting(count);
            var sourceCount = Number(paths.Length);
            Charge(64L * sourceCount);
            var sources = new string[sourceCount];
            var lastSource = -1;
            for (var i = 0; i < sourceCount; i++)
            {
                var source = Number(paths.Length - 1);
                if (source <= lastSource) throw new InvalidDataException("Unsorted source ownership.");
                lastSource = source;
                sources[i] = paths[source];
            }
            var dependenciesCount = Number(paths.Length);
            Charge(64L * dependenciesCount);
            var dependencies = new Dictionary<string, PostingSet>(dependenciesCount, RepoPath.Comparer);
            var last = -1;
            for (var i = 0; i < dependenciesCount; i++)
            {
                var id = Number(paths.Length - 1);
                if (id <= last) throw new InvalidDataException("Unsorted dependency dictionary.");
                last = id;
                var posting = Posting(count);
                if (posting.Count == 0) throw new InvalidDataException("Empty dependency posting.");
                dependencies.Add(paths[id], posting);
            }
            recordings[p] = new RecordedProject(projects[projectId], names, counts, dependencies, uncertain, theories, resourceUncertain, sources);
        }
        if (reader.BaseStream.ReadByte() != -1) throw new InvalidDataException("Trailing compact index content.");
        return new(version, root, commit, configuration, projects, recordings);
    }

    private static void WritePosting(BinaryWriter writer, PostingSet posting)
    {
        writer.Write(posting.Kind);
        writer.Write7BitEncodedInt(posting.Data.Length);
        writer.Write(posting.Data);
    }
}
