using System;
using System.IO;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace RhythmHint.Core;

/// <summary>草稿和最近编辑的本地记录。保留像日期的曲名，超界数字只影响对应字段。</summary>
internal static class EditorJson
{
    internal static JObject? Read(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var reader = new JsonTextReader(new StringReader(json)) { DateParseHandling = DateParseHandling.None, MaxDepth = 64 };
            var root = JObject.Load(reader);
            while (reader.Read())
            {
                if (reader.TokenType != JsonToken.Comment) return null;
            }
            return root;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    internal static string? Text(JToken? token) => token?.Type == JTokenType.String ? (string?)token : null;

    // JsonTextReader 读入的整数要么是 long，要么是放不进 long 的 BigInteger。
    internal static int? Integer(JToken? token) =>
        token is JValue { Value: long n } && n is >= int.MinValue and <= int.MaxValue ? (int)n : null;

    internal static DateTimeOffset Time(JToken? token) =>
        token is JValue { Value: long n } && n >= DateTimeOffset.MinValue.ToUnixTimeMilliseconds() && n <= DateTimeOffset.MaxValue.ToUnixTimeMilliseconds()
            ? DateTimeOffset.FromUnixTimeMilliseconds(n)
            : DateTimeOffset.MinValue;
}
