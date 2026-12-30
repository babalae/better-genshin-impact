using Newtonsoft.Json.Linq;
using System;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Schema;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using System.ComponentModel;
using System.Linq;

namespace BetterGenshinImpact.Service.ExternalAccess.Core;

/// <summary>对外接口统一的 JSON 约定：camelCase、枚举为 camelCase 字符串。</summary>
public static class ExternalAccessJson
{
    /// <summary>输出响应和事件的选项。</summary>
    public static JsonSerializerOptions WriteOptions { get; } = CreateOptions();

    /// <summary>读取请求的选项：缺少必填参数、出现未知参数时报错，并接受查询字符串中的数字和布尔值。</summary>
    public static JsonSerializerOptions ReadOptions { get; } = CreateReadOptions();

    /// <summary>生成参数说明的选项，不含只为查询字符串准备的宽松规则。</summary>
    private static readonly JsonSerializerOptions SchemaOptions = new(CreateOptions())
    {
        NumberHandling = JsonNumberHandling.Strict,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true
    };

    /// <summary>为请求类型生成 JSON Schema，属性说明取自 <see cref="DescriptionAttribute"/>。</summary>
    /// <param name="requestType">请求类型；操作没有参数时为 null。</param>
    public static JsonObject CreateSchema(Type? requestType)
    {
        if (requestType is null)
        {
            return new JsonObject { ["type"] = "object", ["properties"] = new JsonObject() };
        }

        var schema = SchemaOptions.GetJsonSchemaAsNode(requestType, new JsonSchemaExporterOptions
        {
            TreatNullObliviousAsNonNullable = true,
            TransformSchemaNode = AddDescription
        }).AsObject();
        // 请求本身总是对象
        schema["type"] = "object";
        return schema;
    }

    /// <summary>为操作生成参数的 JSON Schema，针对账号的操作另有可选的 <c>account</c> 参数。</summary>
    /// <param name="operation">操作。</param>
    /// <param name="defaultAccount">省略账号时使用哪个账号的说明。</param>
    public static JsonObject CreateSchema(ExternalOperation operation, string defaultAccount = "账号列表中的第一个")
    {
        var schema = CreateSchema(operation.RequestType);
        if (operation.TakesAccount)
        {
            schema["properties"]![ExternalOperationDispatcher.AccountArgument] = new JsonObject
            {
                ["type"] = "string",
                ["description"] = $"账号的名称、UID 或 ID，取自 accounts.list；不填则为{defaultAccount}"
            };
        }

        return schema;
    }

    /// <summary>为响应类型生成 JSON Schema；具名的对象和枚举放进 <paramref name="components"/>，在使用的地方引用。</summary>
    /// <param name="type">响应类型。</param>
    /// <param name="components">已生成的具名 Schema，键为类型名。</param>
    public static JsonNode CreateReferencedSchema(Type type, JsonObject components)
        => SchemaOptions.GetJsonSchemaAsNode(type, new JsonSchemaExporterOptions
        {
            TreatNullObliviousAsNonNullable = true,
            TransformSchemaNode = (context, node) => MoveToComponents(context.TypeInfo.Type, node, components)
        });

    /// <summary>把具名类型的 Schema 移到公共部分，返回对它的引用；其他类型原样返回。</summary>
    private static JsonNode MoveToComponents(Type type, JsonNode node, JsonObject components)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        var isNamed = !type.IsArray && (type.IsEnum || type.Namespace?.StartsWith(nameof(BetterGenshinImpact), StringComparison.Ordinal) == true);
        if (!isNamed || node is not JsonObject schema)
        {
            return node;
        }

        // 1. 可以为 null 是使用处的特征，不写进公共部分
        var isNullable = schema["type"] is JsonArray || schema["enum"] is JsonArray values && values.Contains(null);
        if (schema["type"] is JsonArray types)
        {
            schema["type"] = types.First(item => (string?)item != "null")!.DeepClone();
        }

        if (schema["enum"] is JsonArray items)
        {
            schema["enum"] = new JsonArray(items.Where(item => item is not null).Select(item => item!.DeepClone()).ToArray());
        }

        // 2. 类型名去掉只在代码中有意义的前后缀，与接口文档一致
        var name = type.Name;
        name = name.EndsWith("Dto", StringComparison.Ordinal) ? name[..^"Dto".Length] : name;
        name = name.StartsWith("Pulonia", StringComparison.Ordinal) ? name["Pulonia".Length..] : name;
        components.TryAdd(name, schema);
        var reference = new JsonObject { ["$ref"] = $"#/components/schemas/{name}" };
        return isNullable ? new JsonObject { ["anyOf"] = new JsonArray(reference, new JsonObject { ["type"] = "null" }) } : reference;
    }

    /// <summary>把 Newtonsoft.Json 的内容转换成对外 JSON。</summary>
    public static JsonNode? ToNode(JToken? token) => token is null ? null : JsonNode.Parse(token.ToString(Newtonsoft.Json.Formatting.None));

    /// <summary>把请求中的 JSON 对象转换成 Newtonsoft.Json 对象。</summary>
    public static JObject ToJObject(JsonObject? value) => value is null ? new JObject() : JObject.Parse(value.ToJsonString());

    /// <summary>给属性的 Schema 加上说明。</summary>
    private static JsonNode AddDescription(JsonSchemaExporterContext context, JsonNode node)
    {
        var description = context.PropertyInfo?.AttributeProvider?.GetCustomAttributes(typeof(DescriptionAttribute), false)
            .OfType<DescriptionAttribute>().FirstOrDefault()?.Description;
        if (description is not null && node is JsonObject schema)
        {
            schema["description"] = description;
        }

        return node;
    }

    /// <summary>建立读取请求的选项。</summary>
    private static JsonSerializerOptions CreateReadOptions()
    {
        var options = CreateOptions();
        options.UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow;
        options.RespectNullableAnnotations = true;
        options.RespectRequiredConstructorParameters = true;
        options.Converters.Add(new QueryBooleanConverter());
        return options;
    }

    /// <summary>建立公共选项。</summary>
    private static JsonSerializerOptions CreateOptions() => new(JsonSerializerDefaults.Web)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        TypeInfoResolver = new DefaultJsonTypeInfoResolver(),
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false) }
    };

    /// <summary>除 JSON 布尔值外，也接受查询字符串中的 true 和 false。</summary>
    private sealed class QueryBooleanConverter : JsonConverter<bool>
    {
        /// <inheritdoc />
        public override bool Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            => reader.TokenType == JsonTokenType.String
                ? bool.TryParse(reader.GetString(), out var value) ? value : throw new JsonException("布尔参数只能是 true 或 false。")
                : reader.GetBoolean();

        /// <inheritdoc />
        public override void Write(Utf8JsonWriter writer, bool value, JsonSerializerOptions options) => writer.WriteBooleanValue(value);
    }
}
