using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

using FluentAssertions;

namespace Apache.Calcite.Cosmos.Adapter.Tests.Coverage
{

    /// <summary>A snapshot file the tests carry: a header line, then one line a row, written and read as UTF-8 with no mark and <c>\n</c> line ends.</summary>
    internal static class Snapshot
    {

        /// <summary>Reads an embedded snapshot's rows, past its header, which must be the one given.</summary>
        /// <param name="name">Its logical name, such as <c>Coverage/operator-decisions.tsv</c>.</param>
        /// <param name="header">Its header.</param>
        public static IReadOnlyList<string> Read(string name, string header)
        {
            using var stream = typeof(Snapshot).Assembly.GetManifestResourceStream(name) ?? throw new InvalidOperationException($"The tests carry no {name}.");
            using var reader = new StreamReader(stream, new UTF8Encoding(false));
            reader.ReadLine().Should().Be(header, "{0} is the snapshot of its table", name);

            var lines = new List<string>();
            for (var line = reader.ReadLine(); line is not null; line = reader.ReadLine())
                if (line.Length > 0)
                    lines.Add(line);

            return lines;
        }

        /// <summary>Writes a snapshot: its header, then each row.</summary>
        public static void Write(string path, string header, IEnumerable<string> lines)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            File.WriteAllText(path, string.Join("\n", lines.Prepend(header)) + "\n", new UTF8Encoding(false));
        }

    }

}
