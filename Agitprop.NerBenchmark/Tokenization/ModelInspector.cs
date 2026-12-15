using System.Text.Json;

using Microsoft.ML.OnnxRuntime;

namespace Agitprop.NerBenchmark.Tokenization;

public static class ModelInspector
{
    /// <summary>
    /// Reports the tensor shapes the ONNX graph declares. A fixed sequence length means the window is
    /// a hard model limit; a symbolic one means the 512 (or any other) window is a choice.
    /// </summary>
    public static string Describe(string modelPath)
    {
        using var session = new InferenceSession(modelPath);
        var report = new
        {
            Inputs = session.InputMetadata.Select(entry => new
            {
                entry.Key,
                ElementType = entry.Value.ElementType.ToString(),
                Dimensions = entry.Value.Dimensions
            }),
            Outputs = session.OutputMetadata.Select(entry => new
            {
                entry.Key,
                ElementType = entry.Value.ElementType.ToString(),
                Dimensions = entry.Value.Dimensions
            })
        };

        return JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true });
    }
}
