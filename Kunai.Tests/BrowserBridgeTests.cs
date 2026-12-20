using System.Text;
using System.Text.Json;
using Kunai.Infrastructure;
using Kunai.Models;
using Kunai.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Kunai.Tests;

public sealed class BrowserBridgeTests
{
    [Fact]
    public void Browser_origin_survives_restart_to_keep_custom_credentials_isolated()
    {
        var mission = new DownloadMission
        {
            Id = "test",
            SourceUri = "https://example.org/test.zip",
            FileName = "test.zip",
            FromBrowser = true,
        };
        var context = MissionJsonContext.Default.ListMissionRecord;
        var json = JsonSerializer.Serialize(new List<MissionRecord> { MissionStore.ToRecord(mission) }, context);
        var record = Assert.Single(JsonSerializer.Deserialize(json, context)!);
        var store = new MissionStore(NullLogger<MissionStore>.Instance);
        Assert.True(store.ToMission(record)!.FromBrowser);
    }

    [Theory]
    [InlineData("https://example.org/a.zip?token=a%2Fb&x=1", true)]
    [InlineData("http://localhost:8899/range.bin", true)]
    [InlineData("https://user:pass@example.org/file", false)]
    [InlineData("https://example.org/file https://example.org/second", false)]
    [InlineData("file:///C:/Windows/test.txt", false)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("blob:https://example.org/test", false)]
    [InlineData("", false)]
    public async Task Only_direct_links_are_submitted(string url, bool expected)
    {
        string? received = null;
        using var stream = Request(url);
        await BrowserBridge.HandleAsync(stream, link =>
        {
            received = link;
            return Task.FromResult(true);
        }, default);
        Assert.Equal(expected ? url : null, received);
        Assert.Equal(expected ? 1 : 0, stream.ToArray()[^1]);
    }

    [Fact]
    public async Task A_declined_task_keeps_the_browser_download()
    {
        using var stream = Request("https://example.org/a");
        await BrowserBridge.HandleAsync(stream, _ => Task.FromResult(false), default);
        Assert.Equal(0, stream.ToArray()[^1]);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(BrowserBridge.MaxMessageBytes + 1)]
    public async Task Invalid_frame_sizes_are_declined_before_reading_the_body(int size)
    {
        using var stream = new MemoryStream();
        stream.Write(BitConverter.GetBytes(size));
        stream.Position = 0;
        await BrowserBridge.HandleAsync(stream, _ => throw new InvalidOperationException(), default);
        Assert.Equal(0, stream.ToArray()[^1]);
    }

    private static MemoryStream Request(string url)
    {
        var stream = new MemoryStream();
        var payload = Encoding.UTF8.GetBytes($$"""{"url":"{{url}}"}""");
        stream.Write(BitConverter.GetBytes(payload.Length));
        stream.Write(payload);
        stream.Position = 0;
        return stream;
    }
}
