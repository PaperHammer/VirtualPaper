using System.Security.Cryptography;

namespace VirtualPaper.ReleaseBuildData.Test;

[TestClass]
public class FastSuperResolutionPayloadTests {
    [TestMethod]
    [TestCategory("ReleaseBuild")]
    public void FastVideoModel_IsBundledWithExpectedWeightsAndLicense() {
        string model = Path.Combine(ReleaseBuildSanityTests.PluginsDir, "ML", "SuperResolution", "ai_models", "realesr-general-x4v3.onnx");
        using var file = File.OpenRead(model);
        Assert.AreEqual(4_866_446L, file.Length);
        Assert.AreEqual("2186519CEDA666E35FD96DFC574C369BE482618C35090A9023E528A658571352", Convert.ToHexString(SHA256.HashData(file)));
        string license = File.ReadAllText(Path.Combine(ReleaseBuildSanityTests.PluginsDir, "UI", "Legal", "licenses", "Real-ESRGAN.LICENSE.txt"));
        StringAssert.Contains(license, "BSD 3-Clause License");
        StringAssert.Contains(license, "Copyright (c) 2021, Xintao Wang");
    }
}
