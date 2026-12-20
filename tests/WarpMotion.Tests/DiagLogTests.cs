using System.Text.Json;
using SE2SubspaceDrive.Game;
using Xunit;

namespace SE2SubspaceDrive.Tests;

// DiagLog is process-wide static state, so these run in one sequential class against one temp folder.
[Collection("DiagLog")]
public class DiagLogTests : IDisposable
{
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "diaglog-test-" + Environment.ProcessId);

    public DiagLogTests() => DiagLog.Root = Root;

    public void Dispose() { }

    [Fact]
    public void Events_are_bounded_per_kind_and_flushed_as_valid_json_lines()
    {
        DiagLog.Tick = 42;
        for (int i = 0; i < 5000; i++)
            DiagLog.Event("test.flood", "quote \" and \\ and unicode ž", "DEntity(1)", i);
        DiagLog.Event("test.other", "kept");
        DiagLog.Flush();
        var lines = File.ReadAllLines(Path.Combine(DiagLog.Dir, "events.jsonl"));
        Assert.Equal(4000, lines.Count(l => l.Contains("\"k\":\"test.flood\"")));   // capped, the rest dropped
        Assert.Contains(lines, l => l.Contains("\"k\":\"test.other\""));              // another kind is unaffected
        foreach (var line in lines.Take(10).Append(lines[^1]))
        {
            using var doc = JsonDocument.Parse(line);
            Assert.Equal(42, doc.RootElement.GetProperty("t").GetInt64());
            Assert.True(doc.RootElement.GetProperty("e").GetString() is "DEntity(1)" or "");
        }
    }

    [Fact]
    public void Only_the_first_violation_of_a_reason_is_captured_with_the_recent_ring()
    {
        DiagLog.Tick = 7;
        for (int i = 0; i < DiagLog.RingSize + 50; i++)
            DiagLog.Event("test.ring", "", "", i);
        DiagLog.Violation("unit-test", "first");
        DiagLog.Violation("unit-test", "second");
        string file = Path.Combine(DiagLog.Dir, "violation_unit-test.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(file));
        Assert.Equal("first", doc.RootElement.GetProperty("detail").GetString());
        Assert.Equal(7, doc.RootElement.GetProperty("tick").GetInt64());
        var ring = doc.RootElement.GetProperty("ring");
        Assert.True(ring.GetArrayLength() <= DiagLog.RingSize);
        Assert.Equal(DiagLog.RingSize, ring.GetArrayLength());
    }
}

[CollectionDefinition("DiagLog", DisableParallelization = true)]
public class DiagLogCollection { }
