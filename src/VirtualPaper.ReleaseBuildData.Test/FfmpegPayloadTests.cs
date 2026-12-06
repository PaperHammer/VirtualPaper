using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;

namespace VirtualPaper.ReleaseBuildData.Test;

[TestClass]
public class FfmpegPayloadTests {
    [TestMethod]
    [TestCategory("ReleaseBuild")]
    public async Task UiPayload_HasTheVerifiedVideoEncodersAndTheirLicenses() {
        string root = Path.Combine(ReleaseBuildSanityTests.ReleaseDir, "Plugins", "UI", "Tools", "FFmpeg");
        string executable = Path.Combine(root, "ffmpeg.exe");
        ReleaseBuildSanityTests.AssertFileExists(executable);
        ReleaseBuildSanityTests.AssertFileExists(Path.Combine(root, "COPYING.LGPLv2.1"));
        ReleaseBuildSanityTests.AssertFileExists(Path.Combine(root, "COPYING.GPLv3"));
        ReleaseBuildSanityTests.AssertFileExists(Path.Combine(root, "X264-LICENSE.txt"));
        ReleaseBuildSanityTests.AssertFileExists(Path.Combine(root, "X265-LICENSE.txt"));
        ReleaseBuildSanityTests.AssertFileExists(Path.Combine(root, "NV-CODEC-LICENSE.txt"));
        using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "build.json")));
        using var recipeStream = typeof(FfmpegPayloadTests).Assembly.GetManifestResourceStream("VirtualPaper.FfmpegRecipe.json")!;
        using var recipe = JsonDocument.Parse(recipeStream);
        using var buildStream = typeof(FfmpegPayloadTests).Assembly.GetManifestResourceStream("VirtualPaper.FfmpegBuild.json")!;
        using var build = JsonDocument.Parse(buildStream);
        var actual = manifest.RootElement; var expected = recipe.RootElement;
        Assert.AreEqual(expected.GetProperty("version").GetString(), actual.GetProperty("version").GetString());
        Assert.AreEqual(expected.GetProperty("sourceSha256").GetString(), actual.GetProperty("sourceSha256").GetString());
        Assert.AreEqual(build.RootElement.GetProperty("sha256").GetString(), actual.GetProperty("sha256").GetString());
        string probe = Path.Combine(root, "ffprobe.exe");
        ReleaseBuildSanityTests.AssertFileExists(probe);
        Assert.AreEqual(build.RootElement.GetProperty("ffprobeSha256").GetString(), actual.GetProperty("ffprobeSha256").GetString());
        using (var probeFile = File.OpenRead(probe))
            Assert.AreEqual(actual.GetProperty("ffprobeSha256").GetString()!.ToUpperInvariant(), Convert.ToHexString(SHA256.HashData(probeFile)));
        foreach (string dependency in new[] { "x264", "x265", "nasm" }) {
            Assert.AreEqual(expected.GetProperty(dependency).GetProperty("sourceSha256").GetString(),
                actual.GetProperty(dependency).GetProperty("sourceSha256").GetString());
        }
        CollectionAssert.AreEqual(expected.GetProperty("configure").EnumerateArray().Select(item => item.GetString()).ToArray(),
            actual.GetProperty("configure").EnumerateArray().Select(item => item.GetString()).ToArray());
        using var file = File.OpenRead(executable);
        Assert.AreEqual(actual.GetProperty("sha256").GetString()!.ToUpperInvariant(), Convert.ToHexString(SHA256.HashData(file)));
        using var process = Process.Start(new ProcessStartInfo(executable, "-version") {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true
        })!;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try {
            string output = await process.StandardOutput.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            Assert.AreEqual(0, process.ExitCode);
            StringAssert.Contains(output, "ffmpeg version " + expected.GetProperty("version").GetString());
            StringAssert.Contains(output, "--disable-everything");
            StringAssert.Contains(output, "--disable-network");
            StringAssert.Contains(output, "--enable-gpl");
            StringAssert.Contains(output, "--enable-libx264");
            StringAssert.Contains(output, "--enable-libx265");
        }
        finally { if (!process.HasExited) { process.Kill(entireProcessTree: true); await process.WaitForExitAsync(); } }
    }
}
