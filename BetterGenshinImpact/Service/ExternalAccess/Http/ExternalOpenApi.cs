using BetterGenshinImpact.Service.ExternalAccess.Core;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace BetterGenshinImpact.Service.ExternalAccess.Http;

/// <summary>由操作注册表和路由表生成 OpenAPI 3.1 描述，供网页的接口调试和代码生成使用。</summary>
internal static partial class ExternalOpenApi
{
    /// <summary>媒体类型。</summary>
    private const string JsonContentType = "application/json";

    /// <summary>生成全部接口的描述。</summary>
    /// <param name="available">全部操作。</param>
    public static JsonObject Create(IEnumerable<ExternalOperation> available)
    {
        var components = new JsonObject();
        var errorSchema = ExternalAccessJson.CreateReferencedSchema(typeof(ExternalErrorDto), components);
        var operations = available.ToDictionary(operation => operation.Id);
        var paths = new JsonObject();
        foreach (var route in ExternalHttpRoutes.All)
        {
            if (!operations.TryGetValue(route.OperationId, out var operation))
            {
                continue;
            }

            if (paths[route.Pattern] is not JsonObject path)
            {
                paths[route.Pattern] = path = new JsonObject();
            }

            path[route.Method.ToLowerInvariant()] = CreateOperation(route, operation, components, errorSchema);
        }

        return new JsonObject
        {
            ["openapi"] = "3.1.0",
            ["info"] = new JsonObject { ["title"] = "BetterGI", ["version"] = "v1" },
            // 相对本文件的地址
            ["servers"] = new JsonArray(new JsonObject { ["url"] = "." }),
            ["security"] = new JsonArray(new JsonObject { ["token"] = new JsonArray() }),
            ["paths"] = paths,
            ["components"] = new JsonObject
            {
                ["schemas"] = components,
                ["securitySchemes"] = new JsonObject { ["token"] = new JsonObject { ["type"] = "http", ["scheme"] = "bearer" } }
            }
        };
    }

    /// <summary>生成一个接口的描述。</summary>
    private static JsonObject CreateOperation(ExternalHttpRoute route, ExternalOperation operation, JsonObject components, JsonNode errorSchema)
    {
        var request = ExternalAccessJson.CreateSchema(operation);
        var properties = request["properties"]!.AsObject();
        var required = request["required"]?.AsArray().Select(name => (string)name!).ToHashSet() ?? [];
        var routeParameters = RouteParameterRegex().Matches(route.Pattern).Select(match => match.Groups[1].Value).ToHashSet();
        // GET 和 DELETE 的参数写在地址中，其余写在请求体中；地址不能表示数组，数组始终写在请求体中
        var usesBody = route.Method is not ("GET" or "DELETE");

        // 1. 地址中的参数
        var parameters = new JsonArray();
        foreach (var (name, schema) in properties.ToArray())
        {
            var isRouteParameter = routeParameters.Contains(name);
            if (!isRouteParameter && (usesBody || IsArray(schema)))
            {
                continue;
            }

            properties.Remove(name);
            parameters.Add(new JsonObject
            {
                ["name"] = name,
                ["in"] = isRouteParameter ? "path" : "query",
                ["required"] = isRouteParameter || required.Contains(name),
                ["description"] = schema?["description"]?.DeepClone(),
                ["schema"] = schema
            });
        }

        var result = new JsonObject
        {
            ["operationId"] = operation.Id,
            ["summary"] = operation.Info.Description,
            ["tags"] = new JsonArray(operation.Id[..operation.Id.IndexOf('.')]),
            ["x-permission"] = JsonSerializer.SerializeToNode(operation.Info.Permission, ExternalAccessJson.WriteOptions),
            ["x-exposure"] = JsonSerializer.SerializeToNode(operation.Info.Exposure, ExternalAccessJson.WriteOptions),
            ["parameters"] = parameters
        };

        // 2. 请求体
        if (properties.Count > 0)
        {
            var bodyRequired = required.Where(properties.ContainsKey).ToArray();
            request["required"] = new JsonArray(bodyRequired.Select(name => (JsonNode)name).ToArray());
            result["requestBody"] = new JsonObject { ["required"] = bodyRequired.Length > 0, ["content"] = CreateContent(JsonContentType, request) };
        }

        // 3. 响应
        result["responses"] = new JsonObject
        {
            [operation.Info.StartsBackgroundWork ? "202" : operation.ResultType is null ? "204" : "200"] = CreateResponse(operation, components),
            ["default"] = new JsonObject { ["description"] = "失败", ["content"] = CreateContent(JsonContentType, errorSchema.DeepClone()) }
        };
        return result;
    }

    /// <summary>参数是否为数组；可以为空的数组，类型写成 <c>["array", "null"]</c>。</summary>
    private static bool IsArray(JsonNode? schema) => schema?["type"] switch
    {
        JsonArray types => types.Any(type => (string?)type == "array"),
        JsonValue type => (string?)type == "array",
        _ => false
    };

    /// <summary>生成成功响应的描述。</summary>
    private static JsonObject CreateResponse(ExternalOperation operation, JsonObject components)
    {
        var response = new JsonObject { ["description"] = operation.Info.StartsBackgroundWork ? "已开始" : "成功" };
        if (operation.ResultType == typeof(ExternalImage))
        {
            response["content"] = CreateContent("image/jpeg", new JsonObject());
        }
        else if (operation.ResultType is { } type)
        {
            response["content"] = CreateContent(JsonContentType, ExternalAccessJson.CreateReferencedSchema(type, components));
        }

        return response;
    }

    /// <summary>生成一种媒体类型的内容描述。</summary>
    private static JsonObject CreateContent(string contentType, JsonNode schema)
        => new() { [contentType] = new JsonObject { ["schema"] = schema } };

    /// <summary>地址中的参数。</summary>
    [GeneratedRegex(@"\{(\w+)\}")]
    private static partial Regex RouteParameterRegex();
}
