using System.IO.Compression;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using DRN.Framework.Hosting.Utils.Vite;
using Microsoft.AspNetCore.Hosting;

namespace DRN.Test.Integration.Tests.Framework.Hosting;

public class CompressionCachingTests
{
    [Theory]
    [DataInline]
    public async Task Every_Browser_Asset_Should_Match_The_Manifest_After_Decoding(DrnTestContext context)
    {
        using var client = await context.ApplicationContext.CreateClientAsync<SampleProgram>(https: true);
        var items = context.GetRequiredService<IViteManifest>().GetAllManifestItems();
        items.Should().Contain(item => item.BrotliOnly);
        items.Should().Contain(item => item.File.EndsWith(".woff2", StringComparison.Ordinal));

        foreach (var item in items)
        {
            using var response = await client.GetAsync(item.BrowserPath);
            response.StatusCode.Should().Be(HttpStatusCode.OK, "the manifest references {0}", item.BrowserPath);
            response.Headers.CacheControl!.Public.Should().BeTrue();
            response.Headers.CacheControl.MaxAge.Should().Be(TimeSpan.FromDays(365));

            var compressed = item.BrowserPath != item.Path;
            if (compressed)
                response.Content.Headers.ContentEncoding.Should().Equal("br");
            else
                response.Content.Headers.ContentEncoding.Should().BeEmpty();

            await using var body = await response.Content.ReadAsStreamAsync();
            await using var decoded = compressed ? new BrotliStream(body, CompressionMode.Decompress, leaveOpen: true) : null;
            var digest = await SHA256.HashDataAsync(decoded ?? body);
            Convert.ToBase64String(digest).Should().Be(item.Hash, "SRI must match {0}", item.BrowserPath);
        }
    }

    [Theory]
    [DataInline(false)]
    [DataInline(true)]
    public async Task Home_And_Original_Assets_Should_Be_Served_Without_Runtime_Compression(DrnTestContext context, bool https)
    {
        using var client = await context.ApplicationContext.CreateClientAsync<SampleProgram>(https: https);
        client.DefaultRequestHeaders.AcceptEncoding.ParseAdd("br, gzip");
        using var home = await client.GetAsync("/Home");
        home.StatusCode.Should().Be(HttpStatusCode.OK);
        home.Content.Headers.ContentEncoding.Should().BeEmpty();

        const string assetDirectory = "lib/onmount";
        var webRoot = context.GetRequiredService<IWebHostEnvironment>().WebRootPath;
        var assetPath = Assert.Single(Directory.GetFiles(Path.Combine(webRoot, assetDirectory), "onmount.*.js"));
        var assetName = Path.GetFileName(assetPath);
        Assert.Matches(@"\Aonmount\.(?:[A-Za-z0-9_-]{8}|[A-Za-z0-9_-]{16})\.js\z", assetName);
        using var original = await client.GetAsync($"/{assetDirectory}/{assetName}");
        original.StatusCode.Should().Be(HttpStatusCode.OK);
        original.Content.Headers.ContentEncoding.Should().BeEmpty();
        var expected = await File.ReadAllBytesAsync(assetPath);
        (await original.Content.ReadAsByteArrayAsync()).Should().Equal(expected);
    }

    [Theory]
    [DataInline]
    public async Task First_Get_Should_Serve_Exact_Brotli_File_Only_On_An_Allowed_Host(DrnTestContext context)
    {
        context.AddToConfiguration("AllowedHosts", "assets.example");
        using var client = await context.ApplicationContext.CreateClientAsync<SampleProgram>(
            clientOptions: new() { BaseAddress = new Uri("https://assets.example"), AllowAutoRedirect = false });

        var manifest = context.GetRequiredService<IViteManifest>();
        var item = manifest.GetManifestItem("buildwww/app/ts/appPreload.ts");
        Assert.NotNull(item);
        var sidecarUrl = item.BrowserPath;
        sidecarUrl.Should().EndWith(".br");
        var expected = await File.ReadAllBytesAsync(Path.Combine(manifest.ManifestRootPath, sidecarUrl.TrimStart('/')));

        using var allowed = await client.GetAsync(sidecarUrl);
        allowed.StatusCode.Should().Be(HttpStatusCode.OK);
        allowed.Headers.Age.Should().BeNull();
        allowed.Content.Headers.ContentEncoding.Should().ContainSingle().Which.Should().Be("br");
        allowed.Content.Headers.ContentType!.MediaType.Should().BeOneOf("application/javascript", "text/javascript");
        (await allowed.Content.ReadAsByteArrayAsync()).Should().Equal(expected);

        using var cached = await client.GetAsync(sidecarUrl);
        cached.Headers.Age.Should().NotBeNull();
        cached.Content.Headers.ContentEncoding.Should().Equal("br");
        (await cached.Content.ReadAsByteArrayAsync()).Should().Equal(expected);

        using var conditional = new HttpRequestMessage(HttpMethod.Get, sidecarUrl);
        conditional.Headers.IfNoneMatch.Add(allowed.Headers.ETag!);
        using var unchanged = await client.SendAsync(conditional);
        unchanged.StatusCode.Should().Be(HttpStatusCode.NotModified);
        (await unchanged.Content.ReadAsByteArrayAsync()).Should().BeEmpty();

        using var request = new HttpRequestMessage(HttpMethod.Get, sidecarUrl);
        request.Headers.Host = "unlisted.example";
        request.Headers.AcceptEncoding.Add(new StringWithQualityHeaderValue("br"));
        using var denied = await client.SendAsync(request);
        denied.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }
}
