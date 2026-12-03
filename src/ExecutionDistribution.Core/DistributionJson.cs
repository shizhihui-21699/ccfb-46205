using System.Text.Json;
using System.Text.Json.Serialization;

namespace ExecutionDistribution.Core;

/// <summary>
/// 统一的 JSON 序列化选项：camelCase、枚举输出为字符串、中文不转义，
/// 供 API 与测试/对接方复用，保证方案报文可读、可直接入库或对接执行局系统。
/// </summary>
public static class DistributionJson
{
    /// <summary>共享选项实例（只读使用）。</summary>
    public static readonly JsonSerializerOptions Options = Create();

    /// <summary>创建一套序列化选项。</summary>
    public static JsonSerializerOptions Create()
    {
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            DefaultIgnoreCondition = JsonIgnoreCondition.Never
        };
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        return options;
    }

    /// <summary>序列化为 JSON 字符串。</summary>
    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);

    /// <summary>从 JSON 反序列化。</summary>
    public static T? Deserialize<T>(string json) => JsonSerializer.Deserialize<T>(json, Options);
}
