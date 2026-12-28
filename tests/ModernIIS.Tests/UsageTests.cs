using ModernIIS.Karen;
using Xunit;

namespace ModernIIS.Tests;

public class UsageTests
{
    private static Member One(int pid, double seconds, int parent = 1, string name = "app", long start = 1, long memory = 1) => new(pid, start, parent, 100, name, TimeSpan.FromSeconds(seconds), memory);

    [Fact]
    public void The_name_of_a_process_may_contain_anything()
    {
        var member = Usage.Parse(42, "42 (a) b (c) S 7 100 100 0 -1 4194304 1 2 3 4 150 50 20 30 20 0 5 0 9876 1000 500 184", "900 500 200 1 0 300 0\n", 4096)!;
        Assert.Equal(new(42, 9876, 7, 100, "a) b (c", TimeSpan.FromSeconds(2.5), 300 * 4096), member);
        Assert.Null(Usage.Parse(42, "", "", 4096));
    }

    [Fact]
    public async Task Time_of_a_program_that_stopped_counts_once()
    {
        // In parts of one core, because the length of a round differs.
        async Task<double> Round(Member[] first, Member[] second)
        {
            var usage = new Usage(100);
            Assert.Equal(0, usage.Next(first, null, 100).Cpu);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            await Task.Delay(500);
            var cpu = usage.Next(second, null, 100).Cpu;
            return cpu / 100 * Environment.ProcessorCount * clock.Elapsed.TotalSeconds;
        }
        var app = One(100, 10);
        Assert.Equal(0, await Round([app], [app]), 0.05);
        Assert.Equal(0.2, await Round([app], [app with { Spent = TimeSpan.FromSeconds(10.2) }]), 0.05);
        // It worked 3 seconds before and 0.2 after; its parent has all of that now.
        Assert.Equal(0.2, await Round([app, One(101, 3, parent: 100)], [app with { Spent = TimeSpan.FromSeconds(13.2) }]), 0.05);
        // Nobody waited for this one, so its time is lost, but never negative.
        Assert.Equal(0, await Round([app, One(101, 3, parent: 1)], [app]), 0.05);
        // The same number, but another process.
        Assert.Equal(0.1, await Round([app, One(101, 3, parent: 1)], [app, One(101, 0.1, start: 2)]), 0.05);
    }

    [Fact]
    public void Programs_with_the_same_name_are_taken_together()
    {
        var others = new Usage(100).Next([One(100, 1), One(101, 1, name: "ffprobe", memory: 5), One(102, 1, name: "ffprobe", memory: 6), One(103, 1, name: "sh", memory: 20), One(104, 1, name: "stopped", memory: 0)], null, 100).Others;
        Assert.Equal([new("sh", 1, 0, 20), new("ffprobe", 2, 0, 11)], others);
    }
}
