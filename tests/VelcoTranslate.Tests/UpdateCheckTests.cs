using System;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using VelcoTranslate.Core.Diagnostics;
using Xunit;

namespace VelcoTranslate.Tests;

public class UpdateCheckTests
{
    private sealed class MockHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(responder(request));
    }

    [Fact]
    public void IsNewerVersion_ComparesSemverCorrectly()
    {
        Assert.True(UpdateCheckService.IsNewerVersion("v1.1.0", "1.0.0"));
        Assert.True(UpdateCheckService.IsNewerVersion("v2.0.0-rc1", "1.9.9"));
        Assert.False(UpdateCheckService.IsNewerVersion("v1.0.0", "1.0.0"));
        Assert.False(UpdateCheckService.IsNewerVersion("v0.9.9", "1.0.0"));
        Assert.False(UpdateCheckService.IsNewerVersion("invalid", "1.0.0"));
    }

    [Fact]
    public async Task CheckForUpdatesAsync_HandlesNewReleaseUpToDateAndOfflineErrors()
    {
        var newerHandler = new MockHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(
                """{"tag_name":"v1.2.0","html_url":"https://github.com/mdoganpekcan/VelcoTranslate/releases/tag/v1.2.0","body":"Release notes"}""",
                Encoding.UTF8,
                "application/json")
        });
        using var newerClient = new HttpClient(newerHandler);
        var newerSvc = new UpdateCheckService(newerClient, "1.0.0");
        var newerRes = await newerSvc.CheckForUpdatesAsync();
        Assert.True(newerRes.IsUpdateAvailable);
        Assert.Equal("v1.2.0", newerRes.LatestVersion);
        Assert.Contains("releases/tag/v1.2.0", newerRes.ReleaseUrl);

        var sameSvc = new UpdateCheckService(newerClient, "1.2.0");
        var sameRes = await sameSvc.CheckForUpdatesAsync();
        Assert.False(sameRes.IsUpdateAvailable);

        var offlineHandler = new MockHandler(_ => throw new HttpRequestException("Offline"));
        using var offlineClient = new HttpClient(offlineHandler);
        var offlineSvc = new UpdateCheckService(offlineClient, "1.0.0");
        var offlineRes = await offlineSvc.CheckForUpdatesAsync();
        Assert.False(offlineRes.IsUpdateAvailable);
        Assert.Equal("Offline", offlineRes.ErrorMessage);
    }
}
