using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TeleVault.Worker.Browser;

namespace TeleVault.Worker.Tests;

[TestClass]
public sealed class BrowserShellTests
{
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task DirectViewerAndConfigurationPathsReturnTheSameVersionedSignInShell(bool installable)
    {
        const string versionTag = "<meta name=\"televault-viewer-version\" content=\"__TELEVAULT_VIEWER_VERSION__\">";
        const string manifestTag = "<link rel=\"manifest\" href=\"/manifest.webmanifest\">";
        const string shell = "<!doctype html><title>Synthetic TeleVault shell</title>" + versionTag + manifestTag;
        var assets = Directory.CreateTempSubdirectory("TeleVault-shell-");
        try
        {
            await File.WriteAllTextAsync(Path.Combine(assets.FullName, "index.html"), shell);
            foreach (string asset in new[] { "app.js", "app.css", "media-worker.js", "manifest.webmanifest", "signin-archive-cutout.png" })
                await File.WriteAllTextAsync(Path.Combine(assets.FullName, asset), "synthetic " + asset);
            await using var app = WebApplication.CreateSlimBuilder().Build();
            app.UseRouting();
            app.MapBrowserShell(assets.FullName, installable);
            app.UseEndpoints(_ => { });
            var request = ((IApplicationBuilder)app).Build();

            var (versionStatus, version) = await ReadAsync("/viewer-version");
            Assert.AreEqual(StatusCodes.Status200OK, versionStatus);
            Assert.MatchesRegex("^[0-9a-f]{64}$", version);
            string expected = shell.Replace("__TELEVAULT_VIEWER_VERSION__", version, StringComparison.Ordinal);
            if (!installable)
                expected = expected.Replace(manifestTag, "", StringComparison.Ordinal);
            foreach (string path in new[] { "/", "/2", "/2/91", "/2/91/messages/17", "/2/91/topics/17",
                "/configuration/telegram-accounts", "/configuration/local-readers", "/message-links/492f36ea98114e70ad08db185da69df0" })
            {
                var (status, body) = await ReadAsync(path);
                Assert.AreEqual(StatusCodes.Status200OK, status, path);
                Assert.AreEqual(expected, body, path);
            }

            foreach (string path in new[] { "/2/0", "/2/91/messages/0", "/api/v1/unknown", "/configuration/unknown" })
            {
                var (status, _) = await ReadAsync(path);
                Assert.AreEqual(StatusCodes.Status404NotFound, status, path);
            }
            var (artStatus, art) = await ReadAsync("/signin-archive-cutout.png");
            Assert.AreEqual(StatusCodes.Status200OK, artStatus);
            Assert.AreEqual("synthetic signin-archive-cutout.png", art);
            var (manifestStatus, manifest) = await ReadAsync("/manifest.webmanifest");
            Assert.AreEqual(installable ? StatusCodes.Status200OK : StatusCodes.Status404NotFound, manifestStatus);
            if (installable)
                Assert.AreEqual("synthetic manifest.webmanifest", manifest);
            Assert.AreEqual(version, (await ReadAsync("/viewer-version")).Body);

            async Task<(int Status, string Body)> ReadAsync(string path)
            {
                using var scope = app.Services.CreateScope();
                using var response = new MemoryStream();
                var context = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
                context.Request.Method = HttpMethods.Get;
                context.Request.Path = path;
                context.Response.Body = response;
                await request(context);
                response.Position = 0;
                using var reader = new StreamReader(response);
                return (context.Response.StatusCode, await reader.ReadToEndAsync());
            }
        }
        finally { assets.Delete(recursive: true); }
    }
}
