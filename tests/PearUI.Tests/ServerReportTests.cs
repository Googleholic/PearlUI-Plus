using PearUI.Widgets;
using Xunit;

namespace PearUI.Tests;

public class ServerReportTests
{
    private static string Text(string disks = "/dev/sda2 1000 460 540 46% /", string failed = "", string unhealthy = "", long free = 600) =>
        "Welcome!\n#cpu\ncpu  100 0 100 700 100 0 0 0 50 0\ncpu  150 0 120 820 110 0 0 0 90 0\n#cores\n12\n#memory\nMemTotal: 1000 kB\nMemAvailable: " + free +
        " kB\n#disks\nFilesystem 1024-blocks Used Available Capacity Mounted on\n" + disks + "\n#uptime\n90061.50 5.0\n#failed\n" + failed + "\n#unhealthy\n" + unhealthy + "\n#end\n";

    [Fact]
    public void Reads_the_numbers()
    {
        var r = ServerReport.Parse(Text());
        Assert.Equal((35, 12, 40, 46), (r.Cpu, r.Cores, r.Memory, r.Disk));   // 70 busy of 200 ticks; waiting for the disk is idle
        Assert.Equal((1, 1, 1), (r.Uptime.Days, r.Uptime.Hours, r.Uptime.Minutes));
        Assert.Equal(ServerHealth.Good, r.Health);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("#cpu\ncpu 1 2 3\n#memory\nMemTotal: 5 kB")]   // cut off
    [InlineData("#memory\n#end")]
    public void Half_a_report_is_no_report(string text) => Assert.Null(ServerReport.Parse(text));

    [Fact]
    public void The_fullest_real_disk_counts()
    {
        var r = ServerReport.Parse(Text("/dev/loop3 10 10 0 100% /snap/core\n/dev/sda1 10 9 1 95% /boot/efi\ntmpfs 10 10 0 99% /run\n/dev/sda2 100 46 54 46% /\n/dev/sdb1 100 91 9 91% /data"));
        Assert.Equal(("/data", 91), (r.DiskName, r.Disk));
        Assert.Equal(ServerHealth.Bad, r.Health);
        Assert.Equal(50, ServerReport.Parse(Text("rpool/root 100 50 50 50% /")).Disk);   // a root that is not a /dev device
    }

    [Fact]
    public void Stopped_services_and_unwell_containers_ask_for_a_look()
    {
        var r = ServerReport.Parse(Text(failed: "mail.service loaded failed failed Mail\nx.path loaded failed failed X", unhealthy: "shop-db"));
        Assert.Equal(new[] { "mail", "shop-db" }, r.Stopped);
        Assert.Equal(ServerHealth.Warning, r.Health);
    }

    [Theory]
    [InlineData(210, ServerHealth.Good)]
    [InlineData(200, ServerHealth.Warning)]
    [InlineData(100, ServerHealth.Bad)]
    public void Memory_filling_up(long free, ServerHealth health) => Assert.Equal(health, ServerReport.Parse(Text(free: free)).Health);

    [Theory]
    [InlineData("web", "web", 0)]
    [InlineData(" me@10.0.0.5:2222 ", "me@10.0.0.5", 2222)]
    [InlineData("me@fe80::1", "me@fe80::1", 0)]
    [InlineData("web:99999", "web:99999", 0)]
    public void A_port_can_follow_the_address(string typed, string name, int port) => Assert.Equal((name, port), ServerReport.Address(typed));

    [Fact]
    public void The_first_plain_name_in_the_ssh_configuration() =>
        Assert.Equal("web", ServerReport.FirstHost(new[] { "# Host old", "Host *", "Host github.com gitlab-work", "  User me", "Host !bad web backup", "Host other" }));
}
