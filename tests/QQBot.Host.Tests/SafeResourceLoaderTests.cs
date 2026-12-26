using QQBot.Host.Configuration;
using QQBot.Host.Resources;

namespace QQBot.Host.Tests;

public sealed class SafeResourceLoaderTests
{
    [Theory]
    [InlineData("base64://")]
    [InlineData("base64:")]
    [InlineData("data:application/octet-stream;base64,")]
    public async Task Base64_prefixes_load_within_the_decoded_byte_limit(string prefix)
    {
        using var temporary = new TestTemporaryDirectory();
        await using var loader = new SafeResourceLoader(new ResourceConfiguration { MaxBytes = 3 });

        var resource = await loader.LoadAsync(prefix + "AQID");

        Assert.Equal(new byte[] { 1, 2, 3 }, resource.Bytes);
        Assert.Equal("base64", resource.Source);
    }

    [Fact]
    public async Task Base64_larger_than_the_decoded_byte_limit_is_rejected()
    {
        await using var loader = new SafeResourceLoader(new ResourceConfiguration { MaxBytes = 3 });

        await Assert.ThrowsAsync<ResourceSecurityException>(() => loader.LoadAsync("base64://AQIDBA=="));
    }

    [Fact]
    public async Task Base64_can_be_disabled()
    {
        await using var loader = new SafeResourceLoader(new ResourceConfiguration { AllowBase64 = false });

        await Assert.ThrowsAsync<ResourceSecurityException>(() => loader.LoadAsync("base64://AQID"));
    }

    [Fact]
    public async Task Local_file_is_loaded_only_from_an_allowed_root()
    {
        using var temporary = new TestTemporaryDirectory();
        var allowed = Directory.CreateDirectory(System.IO.Path.Combine(temporary.Path, "allowed")).FullName;
        var outside = Directory.CreateDirectory(System.IO.Path.Combine(temporary.Path, "outside")).FullName;
        var allowedFile = System.IO.Path.Combine(allowed, "image.png");
        var outsideFile = System.IO.Path.Combine(outside, "secret.txt");
        await File.WriteAllBytesAsync(allowedFile, [1, 2, 3]);
        await File.WriteAllTextAsync(outsideFile, "secret");
        await using var loader = new SafeResourceLoader(new ResourceConfiguration { AllowedRoots = [allowed] });

        var resource = await loader.LoadAsync(allowedFile);

        Assert.Equal(new byte[] { 1, 2, 3 }, resource.Bytes);
        Assert.Equal("image/png", resource.ContentType);
        await Assert.ThrowsAsync<ResourceSecurityException>(() => loader.LoadAsync(outsideFile));
    }

    [Fact]
    public async Task Local_file_larger_than_the_limit_is_rejected()
    {
        using var temporary = new TestTemporaryDirectory();
        var file = System.IO.Path.Combine(temporary.Path, "large.bin");
        await File.WriteAllBytesAsync(file, new byte[9]);
        await using var loader = new SafeResourceLoader(new ResourceConfiguration
        {
            AllowedRoots = [temporary.Path],
            MaxBytes = 8
        });

        await Assert.ThrowsAsync<ResourceSecurityException>(() => loader.LoadAsync(file));
    }

    [Fact]
    public async Task Symbolic_link_escape_from_an_allowed_root_is_rejected()
    {
        if (OperatingSystem.IsWindows()) return;
        using var temporary = new TestTemporaryDirectory();
        var allowed = Directory.CreateDirectory(System.IO.Path.Combine(temporary.Path, "allowed")).FullName;
        var outside = Directory.CreateDirectory(System.IO.Path.Combine(temporary.Path, "outside")).FullName;
        var secret = System.IO.Path.Combine(outside, "secret.txt");
        var link = System.IO.Path.Combine(allowed, "escape.txt");
        await File.WriteAllTextAsync(secret, "outside secret");
        File.CreateSymbolicLink(link, secret);
        await using var loader = new SafeResourceLoader(new ResourceConfiguration { AllowedRoots = [allowed] });

        await Assert.ThrowsAsync<ResourceSecurityException>(() => loader.LoadAsync(link));
    }

    [Fact]
    public async Task Symbolic_link_directory_escape_from_an_allowed_root_is_rejected()
    {
        if (OperatingSystem.IsWindows()) return;
        using var temporary = new TestTemporaryDirectory();
        var allowed = Directory.CreateDirectory(System.IO.Path.Combine(temporary.Path, "allowed")).FullName;
        var outside = Directory.CreateDirectory(System.IO.Path.Combine(temporary.Path, "outside")).FullName;
        var secret = System.IO.Path.Combine(outside, "secret.txt");
        var linkedDirectory = System.IO.Path.Combine(allowed, "linked");
        await File.WriteAllTextAsync(secret, "outside secret");
        Directory.CreateSymbolicLink(linkedDirectory, outside);
        await using var loader = new SafeResourceLoader(new ResourceConfiguration { AllowedRoots = [allowed] });

        await Assert.ThrowsAsync<ResourceSecurityException>(() => loader.LoadAsync(System.IO.Path.Combine(linkedDirectory, "secret.txt")));
    }

    [Theory]
    [InlineData("https://localhost/resource")]
    [InlineData("https://127.0.0.1/resource")]
    [InlineData("https://10.0.0.1/resource")]
    [InlineData("https://169.254.169.254/latest/meta-data")]
    [InlineData("https://[::1]/resource")]
    [InlineData("https://[fd00::1]/resource")]
    public async Task Loopback_and_private_https_urls_are_rejected_without_connecting(string url)
    {
        // Literal IP addresses exercise DNS parsing locally; no DNS server or remote host is contacted.
        await using var loader = new SafeResourceLoader(new ResourceConfiguration());

        await Assert.ThrowsAsync<ResourceSecurityException>(() => loader.LoadAsync(url));
    }

    [Theory]
    [InlineData("https://user:password@example.com/resource")]
    [InlineData("https://example.com:444/resource")]
    public async Task Urls_with_credentials_or_non_default_ports_are_rejected_before_dns(string url)
    {
        await using var loader = new SafeResourceLoader(new ResourceConfiguration());

        await Assert.ThrowsAsync<ResourceSecurityException>(() => loader.LoadAsync(url));
    }

    [Fact]
    public async Task Https_resources_can_be_disabled_without_network_access()
    {
        await using var loader = new SafeResourceLoader(new ResourceConfiguration { AllowHttpsUrls = false });

        await Assert.ThrowsAsync<ResourceSecurityException>(() => loader.LoadAsync("https://127.0.0.1/resource"));
    }
}
