using System.Security.Cryptography;

namespace VirtualPaper.ReleaseBuildData.Test;

[TestClass]
public class RifePayloadTests {
    [TestMethod]
    [TestCategory("ReleaseBuild")]
    public void Rife_IsBundledWithExpectedWeightsAndFullLicense() {
        string model = Path.Combine(ReleaseBuildSanityTests.PluginsDir, "ML", "FrameInterpolation", "ai_models", "rife_v4.25.onnx");
        using var file = File.OpenRead(model);
        Assert.AreEqual(22_719_799L, file.Length);
        Assert.AreEqual("084F56A0C1E49F404D7A0A171B62A5D49078EFDB02FEA14D969069E604C60FE9", Convert.ToHexString(SHA256.HashData(file)));
        string license = File.ReadAllText(Path.Combine(ReleaseBuildSanityTests.PluginsDir, "UI", "Legal", "licenses", "RIFE.MIT.txt"));
        StringAssert.Contains(license, "Copyright (c) 2021 hzwer");
        StringAssert.Contains(license, "MIT License");
    }
}
