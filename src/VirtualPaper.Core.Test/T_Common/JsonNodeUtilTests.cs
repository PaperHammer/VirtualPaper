using System.Globalization;
using System.Text.Json.Nodes;
using VirtualPaper.Common.Utils.Storage;

namespace VirtualPaper.Core.Test.T_Common;

[TestClass]
public class JsonNodeUtilTests {
    [TestMethod]
    public void GetDouble_ReadsTypedAndParsedNumbersWithoutChangingNodes() {
        JsonNode[] nodes = [JsonValue.Create((byte)30)!, JsonValue.Create((sbyte)30)!,
            JsonValue.Create((short)30)!, JsonValue.Create((ushort)30)!, JsonValue.Create(30u)!, JsonValue.Create(30UL)!,
            JsonValue.Create(30)!, JsonValue.Create(30L)!, JsonValue.Create(30d)!,
            JsonValue.Create(30f)!, JsonValue.Create(30m)!, JsonNode.Parse("30")!, JsonNode.Parse("30.0")!];
        foreach (var node in nodes) {
            string before = node.ToJsonString();
            Assert.AreEqual(30d, JsonNodeUtil.GetDouble(node));
            Assert.AreEqual(before, node.ToJsonString());
        }
    }

    [TestMethod]
    public void GetDouble_ReadsFractionalValuesIndependentlyOfCurrentCulture() {
        var previous = CultureInfo.CurrentCulture;
        try {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            foreach (var node in new[] { JsonValue.Create(0.25f)!, JsonValue.Create(0.25m)!, JsonNode.Parse("0.25")! })
                Assert.AreEqual(0.25, JsonNodeUtil.GetDouble(node));
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }

    [TestMethod]
    [DataRow("\"30\"")]
    [DataRow("true")]
    [DataRow("{}")]
    [DataRow("[]")]
    [DataRow("null")]
    public void GetDouble_RejectsNonNumericValues(string json) =>
        Assert.ThrowsExactly<InvalidOperationException>(() => JsonNodeUtil.GetDouble(JsonNode.Parse(json)!));

    [TestMethod]
    [DataRow(double.NaN)]
    [DataRow(double.PositiveInfinity)]
    [DataRow(double.NegativeInfinity)]
    public void GetDouble_RejectsNonFiniteDoubleAndFloatValues(double number) {
        Assert.ThrowsExactly<InvalidOperationException>(() => JsonNodeUtil.GetDouble(JsonValue.Create(number)!));
        Assert.ThrowsExactly<InvalidOperationException>(() => JsonNodeUtil.GetDouble(JsonValue.Create((float)number)!));
    }

    [TestMethod]
    [DataRow("1e400")]
    [DataRow("-1e400")]
    public void GetDouble_RejectsParsedNumbersThatOverflowDouble(string json) =>
        Assert.ThrowsExactly<InvalidOperationException>(() => JsonNodeUtil.GetDouble(JsonNode.Parse(json)!));

    [TestMethod]
    [DataRow("0", 0d)]
    [DataRow("-12.5", -12.5)]
    [DataRow("1e-400", 0d)]
    [DataRow("1.7976931348623157e308", double.MaxValue)]
    [DataRow("-1.7976931348623157e308", double.MinValue)]
    public void GetDouble_AcceptsFiniteValuesAtDoubleBoundaries(string json, double expected) =>
        Assert.AreEqual(expected, JsonNodeUtil.GetDouble(JsonNode.Parse(json)!));

    [TestMethod]
    public void GetDouble_AcceptsLargeIntegersAndDecimalWithNormalDoubleRounding() {
        Assert.AreEqual((double)long.MinValue, JsonNodeUtil.GetDouble(JsonValue.Create(long.MinValue)!));
        Assert.AreEqual((double)long.MaxValue, JsonNodeUtil.GetDouble(JsonValue.Create(long.MaxValue)!));
        Assert.AreEqual((double)ulong.MaxValue, JsonNodeUtil.GetDouble(JsonValue.Create(ulong.MaxValue)!));
        Assert.AreEqual((double)decimal.MaxValue, JsonNodeUtil.GetDouble(JsonValue.Create(decimal.MaxValue)!));
    }
}
