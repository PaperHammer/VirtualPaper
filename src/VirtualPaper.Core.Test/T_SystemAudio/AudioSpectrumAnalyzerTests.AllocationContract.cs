using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using NAudio.Dsp;
using VirtualPaper.Common.Runtime.Audio;
using VirtualPaper.Cores.SystemAudio;

namespace VirtualPaper.Core.Test.T_SystemAudio;

public partial class AudioSpectrumAnalyzerTests {
    private static Dictionary<string, Array> CaptureBuffers(AudioSpectrumAnalyzer analyzer) {
        var buffers = new Dictionary<string, Array>();
        foreach (var field in typeof(AudioSpectrumAnalyzer).GetFields(BindingFlags.Instance | BindingFlags.NonPublic)) {
            if (field.GetValue(analyzer) is not Array array) continue;
            buffers.Add(field.Name, array);
            if (array is float[][] channels)
                for (int i = 0; i < channels.Length; i++) buffers.Add($"{field.Name}[{i}]", channels[i]);
        }
        return buffers;
    }

    // 检查磁盘上的编译 IL，避免将覆盖率插桩、JIT 或测试运行器的分配算入处理代码
    // 递归检查自身、AudioFeatures 和 FFT 的实际实现；外部只允许已审查的不分配 API
    private static void AssertAllocationFree(MethodBase root) {
        var visited = new HashSet<MethodBase>();
        Visit(root);
        void Visit(MethodBase method) {
            if (!visited.Add(method)) return;
            using var stream = File.Open(method.Module.FullyQualifiedName, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            using var pe = new PEReader(stream);
            var metadata = pe.GetMetadataReader();
            var definition = metadata.GetMethodDefinition((MethodDefinitionHandle)MetadataTokens.Handle(method.MetadataToken));
            Assert.AreNotEqual(0, definition.RelativeVirtualAddress, $"Cannot inspect {method}.");
            byte[] il = pe.GetMethodBody(definition.RelativeVirtualAddress).GetILBytes()!;
            for (int offset = 0; offset < il.Length;) {
                int start = offset;
                ushort value = il[offset++];
                if (value == 0xfe) value = (ushort)(0xfe00 | il[offset++]);
                var opcode = IlOpcodes[value];
                Assert.IsFalse(opcode == OpCodes.Newarr || opcode == OpCodes.Box,
                    $"{method.DeclaringType?.FullName}.{method.Name} IL_{start:X4}: {opcode.Name}");
                Assert.AreNotEqual(OpCodes.Calli, opcode, $"Cannot verify an indirect call in {method.Name}.");
                if (opcode.OperandType == OperandType.InlineMethod) {
                    var target = method.Module.ResolveMethod(BitConverter.ToInt32(il, offset),
                        method.DeclaringType?.GetGenericArguments(), (method as MethodInfo)?.GetGenericArguments())!;
                    Assert.IsFalse(opcode == OpCodes.Newobj && target.DeclaringType?.IsValueType != true,
                        $"{method.Name} IL_{start:X4}: creates {target.DeclaringType}");
                    var assembly = target.Module.Assembly;
                    if (assembly == root.Module.Assembly || assembly == typeof(AudioFeatures).Assembly || assembly == typeof(FastFourierTransform).Assembly)
                        Visit(target);
                    else Assert.IsTrue(target.DeclaringType == typeof(Math) || target.DeclaringType == typeof(MathF)
                        || target.DeclaringType == typeof(Array) && target.Name == nameof(Array.Clear),
                        $"Review allocation behavior before allowing {target.DeclaringType}.{target.Name} in {method.Name}.");
                }
                offset += opcode.OperandType switch {
                    OperandType.InlineNone => 0,
                    OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
                    OperandType.InlineVar => 2,
                    OperandType.InlineI8 or OperandType.InlineR => 8,
                    OperandType.InlineSwitch => 4 + checked(4 * BitConverter.ToInt32(il, offset)),
                    _ => 4
                };
            }
        }
    }

    private static readonly Dictionary<ushort, OpCode> IlOpcodes = typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static)
        .Where(field => field.FieldType == typeof(OpCode)).Select(field => (OpCode)field.GetValue(null)!)
        .ToDictionary(opcode => unchecked((ushort)opcode.Value));

    [TestMethod]
    [DataRow(nameof(AllocationExamples.AllocateArray))]
    [DataRow(nameof(AllocationExamples.AllocateObject))]
    [DataRow(nameof(AllocationExamples.BoxValue))]
    [DataRow(nameof(AllocationExamples.AllocateThroughHelper))]
    [DataRow(nameof(AllocationExamples.AllocateThroughLinq))]
    public void AllocationContract_RejectsAllocatingCode(string name) =>
        Assert.ThrowsExactly<AssertFailedException>(() => AssertAllocationFree(typeof(AllocationExamples).GetMethod(name)!));

    private static class AllocationExamples {
        public static object AllocateArray() => new byte[8];
        public static object AllocateObject() => new object();
        public static object BoxValue(int value) => value;
        public static object AllocateThroughHelper() => AllocateObject();
        public static int[] AllocateThroughLinq() => Enumerable.Range(0, 2).ToArray();
    }
}
