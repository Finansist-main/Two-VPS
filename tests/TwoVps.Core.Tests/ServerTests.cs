using System.Security.Cryptography;
using System.Text;
using TwoVps.Core.Server;

namespace TwoVps.Core.Tests;

public class ServerTests
{
    [Fact]
    public void Authorized_key_line_matches_the_private_key()
    {
        var pem = SshKeys.NewPrivateKeyPem();
        var line = SshKeys.AuthorizedKeyLine(pem, "twovps");
        var parts = line.Split(' ');
        Assert.Equal("ssh-rsa", parts[0]);
        Assert.Equal("twovps", parts[2]);
        var blob = Convert.FromBase64String(parts[1]);
        using var rsa = RSA.Create(); rsa.ImportFromPem(pem);
        var modulus = rsa.ExportParameters(false).Modulus!;
        // Модуль стоит в конце блока (после ведущего нуля, если старший бит единица).
        Assert.Equal(modulus, blob[^modulus.Length..]);
        Assert.Equal("ssh-rsa", Encoding.ASCII.GetString(blob, 4, 7));
    }

    [Fact]
    public void Embedded_server_script_is_unix_and_pins_sing_box()
    {
        var s = Encoding.UTF8.GetString(ServerWizard.Script());
        Assert.StartsWith("#!/bin/bash", s);
        Assert.DoesNotContain("\r", s);
        Assert.Contains("VERSION=1.14.7", s);
        Assert.Contains("SHA256=f75e976ec0159c7d4734708d66247303a3f5c923614aa37c5764bfd82e57b97a", s);
        Assert.Contains("__PRIVATE_KEY__", s);
    }
}
