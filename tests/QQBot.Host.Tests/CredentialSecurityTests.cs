using QQBot.Host.Configuration;
using QQBot.Host.Management;
using QQBot.Host.Storage;

namespace QQBot.Host.Tests;

public sealed class CredentialSecurityTests
{
    [Fact]
    public void Management_token_is_created_with_owner_only_permissions_on_unix()
    {
        if (OperatingSystem.IsWindows()) return;
        using var temporary = new TestTemporaryDirectory();
        var path = System.IO.Path.Combine(temporary.Path, "management.token");

        var provider = new ManagementTokenProvider(path);
        var token = File.ReadAllText(path).Trim();

        Assert.Equal(64, token.Length);
        Assert.True(provider.Matches(token));
        Assert.False(provider.Matches(token + "0"));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
        Assert.Empty(Directory.EnumerateFiles(temporary.Path, "*.tmp"));
    }

    [Fact]
    public void Existing_management_token_with_broad_permissions_is_rejected_on_unix()
    {
        if (OperatingSystem.IsWindows()) return;
        using var temporary = new TestTemporaryDirectory();
        var path = System.IO.Path.Combine(temporary.Path, "management.token");
        File.WriteAllText(path, new string('a', 64));
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.GroupRead);

        Assert.Throws<InvalidOperationException>(() => new ManagementTokenProvider(path));
    }

    [Fact]
    public async Task Linux_key_file_and_encrypted_credentials_use_owner_only_permissions()
    {
        if (OperatingSystem.IsWindows()) return;
        using var temporary = new TestTemporaryDirectory();
        var store = new PlatformCredentialStore(temporary.Path, new SecurityConfiguration
        {
            CredentialStore = "linux-keyfile",
            AllowHeadlessKeyFile = true
        });
        var secret = "test-only-session-secret"u8.ToArray();

        await store.SetBytesAsync("account-a", "session", secret);
        var encryptedFile = Directory.EnumerateFiles(temporary.Path, "*.bin", SearchOption.AllDirectories).Single();

        Assert.Equal(secret, await store.GetBytesAsync("account-a", "session"));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute,
            File.GetUnixFileMode(temporary.Path));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite,
            File.GetUnixFileMode(System.IO.Path.Combine(temporary.Path, "credential.key")));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(encryptedFile));
        Assert.DoesNotContain("test-only-session-secret", File.ReadAllText(encryptedFile));
    }

    [Fact]
    public async Task Existing_linux_encryption_key_with_broad_permissions_is_rejected()
    {
        if (OperatingSystem.IsWindows()) return;
        using var temporary = new TestTemporaryDirectory();
        var security = new SecurityConfiguration { CredentialStore = "linux-keyfile", AllowHeadlessKeyFile = true };
        var creator = new PlatformCredentialStore(temporary.Path, security);
        await creator.SetBytesAsync("account-a", "session", "secret"u8.ToArray());
        var keyPath = System.IO.Path.Combine(temporary.Path, "credential.key");
        File.SetUnixFileMode(keyPath, UnixFileMode.UserRead | UnixFileMode.GroupRead);
        var reader = new PlatformCredentialStore(temporary.Path, security);

        await Assert.ThrowsAsync<SecureCredentialStoreException>(() => reader.GetBytesAsync("account-a", "session"));
    }

    [Fact]
    public async Task Existing_encrypted_credential_with_broad_permissions_is_rejected_on_read()
    {
        if (OperatingSystem.IsWindows()) return;
        using var temporary = new TestTemporaryDirectory();
        var store = new PlatformCredentialStore(temporary.Path, new SecurityConfiguration
        {
            CredentialStore = "linux-keyfile",
            AllowHeadlessKeyFile = true
        });
        await store.SetBytesAsync("account-a", "session", "secret"u8.ToArray());
        var encryptedFile = Directory.EnumerateFiles(temporary.Path, "*.bin", SearchOption.AllDirectories).Single();
        File.SetUnixFileMode(encryptedFile, UnixFileMode.UserRead | UnixFileMode.GroupRead);

        await Assert.ThrowsAsync<SecureCredentialStoreException>(() => store.GetBytesAsync("account-a", "session"));
    }

    [Fact]
    public async Task Linux_key_file_requires_explicit_headless_opt_in()
    {
        if (OperatingSystem.IsWindows()) return;
        using var temporary = new TestTemporaryDirectory();
        var store = new PlatformCredentialStore(temporary.Path, new SecurityConfiguration
        {
            CredentialStore = "linux-keyfile",
            AllowHeadlessKeyFile = false
        });

        await Assert.ThrowsAsync<SecureCredentialStoreException>(() =>
            store.SetBytesAsync("account-a", "session", "secret"u8.ToArray()));
    }
}
