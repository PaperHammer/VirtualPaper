using System.Text.Json;
using System.Text.Json.Nodes;
using System.Globalization;

namespace VirtualPaper.Common.Utils.Storage {
    public class JsonNodeUtil {
        #region system.text.json
        // JSON 解析后的数字和内存中创建的 int/double 节点都按数值读取
        public static double GetDouble(JsonNode node) {
            if (node is not JsonValue value || value.GetValueKind() != JsonValueKind.Number)
                throw new InvalidOperationException("A JSON number is required.");
            if (!value.TryGetValue<double>(out double number)) {
                if (value.TryGetValue<int>(out int integer)) number = integer;
                // float 的 NaN/Infinity 也直接进入有限值检查，不先序列化
                else if (value.TryGetValue<float>(out float single)) number = single;
                else number = double.Parse(value.ToJsonString(), CultureInfo.InvariantCulture);
            }
            if (!double.IsFinite(number)) throw new InvalidOperationException("A finite JSON number is required.");
            return number;
        }

        public static void Write(string filePath, JsonNode jsonNode) {
            using FileStream fs = new(filePath, FileMode.Create, FileAccess.Write);
            using Utf8JsonWriter writer = new(fs);
            jsonNode.WriteTo(writer);
        }
        
        public static void Write(string filePath, JsonElement jsonElement) {
            using FileStream fs = new(filePath, FileMode.Create, FileAccess.Write);
            using Utf8JsonWriter writer = new(fs);
            jsonElement.WriteTo(writer);
        }

        public static JsonNode GetWritableJson(string filePath) {
            var json = File.ReadAllText(filePath);

            return JsonNode.Parse(json)!;
        }

        public static JsonElement GetReadonlyJson(string filePath) {
            var json = File.ReadAllText(filePath);

            return JsonDocument.Parse(json).RootElement;
        }
        #endregion
    }
}
