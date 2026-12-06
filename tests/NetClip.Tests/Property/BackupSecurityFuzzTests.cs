using System.IO.Compression;
using System.Text;
using System.Text.Json;
using AwesomeAssertions;
using CsCheck;
using NetClip.TestKit.Harness;
using NetClip.TestKit.Traits;
using Xunit;

namespace NetClip.Tests.Property;

[Trait(TestCategories.Key, TestCategories.Property)]
[Trait(TestCategories.Key, TestCategories.Security)]
public sealed class BackupSecurityFuzzTests
{
    [Fact]
    public async Task ImportBackupZip_BlocksPathTraversalHashesAndNeverWritesOutsideImagesDir()
    {
        await using var ws = await NetClipWorkspaceFixture.CreateAsync("BackupFuzz");
        var escapeSentinel = Path.Combine(ws.TempDirectory, "escaped.png");

        var maliciousHashes = new[]
        {
            "../escaped",
            @"..\..\escaped",
            "/etc/passwd",
            @"C:\Windows\Temp\evil",
            "abc/../../escaped",
            "not-hex-64-chars!!",
            ""
        };

        var idx = 0;
        foreach (var badHash in maliciousHashes)
        {
            var zipPath = Path.Combine(ws.TempDirectory, $"evil_{idx++}.ncbak");
            using (var fs = File.Create(zipPath))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                var manifest = new
                {
                    FormatVersion = 2,
                    ExportedAtUtc = DateTimeOffset.UtcNow,
                    Entries = new[]
                    {
                        new
                        {
                            ContentType = 1, // Image
                            SemanticKind = 5,
                            ContentHash = badHash,
                            PreviewText = "[evil]",
                            ImageFileName = badHash + ".png",
                            ImageWidth = 10,
                            ImageHeight = 10,
                            ByteSize = 16L,
                            CreatedAtUtc = DateTimeOffset.UtcNow,
                            LastUsedAtUtc = DateTimeOffset.UtcNow
                        }
                    }
                };

                var manifestEntry = zip.CreateEntry("manifest.json");
                using (var sw = new StreamWriter(manifestEntry.Open(), Encoding.UTF8))
                {
                    sw.Write(JsonSerializer.Serialize(manifest));
                }

                var imgEntry = zip.CreateEntry($"images/{badHash}.png");
                using var bw = imgEntry.Open();
                bw.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
            }

            // Must either reject gracefully or sanitize/rehash safely, and NEVER write outside images/
            try
            {
                await ws.DataTransferService.ImportAsync(zipPath);
            }
            catch (Exception ex) when (ex is InvalidDataException or JsonException or IOException or ArgumentException)
            {
                // Expected safe rejection
            }

            File.Exists(escapeSentinel).Should().BeFalse();
        }
    }

    [Fact]
    public async Task ImportSettingsJson_NeverThrowsUnhandledCorruptionOnRandomGarbage()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"NetClip_JsonFuzz_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            await using var ws = await NetClipWorkspaceFixture.CreateAsync("JsonFuzz");
            var idx = 0;
            Gen.String[0, 512].Sample(payload =>
            {
                var path = Path.Combine(tempDir, $"cfg_{idx++}.json");
                File.WriteAllText(path, payload);
                try
                {
                    _ = ws.DataTransferService.ImportSettingsJsonAsync(path).GetAwaiter().GetResult();
                }
                catch (Exception ex) when (ex is JsonException or InvalidDataException or FormatException)
                {
                    // Expected controlled rejection of invalid JSON
                }
            }, iter: 40);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }
}
