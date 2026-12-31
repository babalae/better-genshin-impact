using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using BetterGenshinImpact.Service.ExternalAccess.Core;
using BetterGenshinImpact.Service.ExternalAccess.Http;
using Microsoft.Extensions.Logging.Abstractions;

namespace BetterGenshinImpact.UnitTest.ServiceTests.ExternalAccess;

/// <summary>用程序中的全部操作生成接口描述，检查内容完整、引用有效。</summary>
public class ExternalOpenApiTests
{
    /// <summary>接口描述。操作类只用于读取声明，不会执行，因此不需要依赖的服务。</summary>
    private static readonly JsonObject Document = ExternalOpenApi.Create(CreateRegistry().Available);

    /// <summary>建立包含全部操作的注册表。</summary>
    private static ExternalOperationRegistry CreateRegistry() => new(typeof(IExternalOperations).Assembly.GetTypes()
        .Where(type => type.IsClass && type.IsAssignableTo(typeof(IExternalOperations)))
        .Select(type => (IExternalOperations)RuntimeHelpers.GetUninitializedObject(type)), NullLogger<ExternalOperationRegistry>.Instance);

    /// <summary>取得一个接口。</summary>
    private static JsonObject GetOperation(string path, string method) => Document["paths"]![path]![method]!.AsObject();

    /// <summary>每条路由都有描述。</summary>
    [Fact]
    public void Paths_ShouldCoverRoutes()
    {
        Assert.Equal(ExternalHttpRoutes.All.Count, Document["paths"]!.AsObject().Sum(path => path.Value!.AsObject().Count));
    }

    /// <summary>参数按所在位置分开，响应按返回类型和是否在后台执行选择状态码。</summary>
    [Fact]
    public void Operations_ShouldDescribeParametersAndResponses()
    {
        var update = GetOperation("/triggers/{id}", "patch");
        var parameter = Assert.Single(update["parameters"]!.AsArray())!;
        Assert.Equal(("id", "path"), ((string?)parameter["name"], (string?)parameter["in"]));
        var body = update["requestBody"]!["content"]!["application/json"]!["schema"]!;
        Assert.Equal(["enabled", "account"], body["properties"]!.AsObject().Select(property => property.Key));
        Assert.Equal(("control", "public"), ((string?)update["x-permission"], (string?)update["x-exposure"]));
        Assert.Equal("firstParty", (string?)GetOperation("/plans", "post")["x-exposure"]);
        Assert.Equal("#/components/schemas/Trigger",
            (string?)update["responses"]!["200"]!["content"]!["application/json"]!["schema"]!["$ref"]);

        Assert.Contains(GetOperation("/runs", "get")["parameters"]!.AsArray(), item => (string?)item!["name"] == "limit" && (string?)item["in"] == "query");
        Assert.NotNull(GetOperation("/runs", "post")["responses"]!["202"]);
        Assert.NotNull(GetOperation("/plans/{planId}", "delete")["responses"]!["204"]);
        Assert.NotNull(GetOperation("/runtime/screenshot", "get")["responses"]!["200"]!["content"]!["image/jpeg"]);
    }

    /// <summary>地址不能表示数组，DELETE 的数组参数也写在请求体中。</summary>
    [Fact]
    public void ArrayParameters_ShouldBeInBody()
    {
        var clear = GetOperation("/accounts/{account}/route-completions", "delete");
        Assert.Equal("account", (string?)Assert.Single(clear["parameters"]!.AsArray())!["name"]);
        var body = clear["requestBody"]!["content"]!["application/json"]!["schema"]!;
        Assert.Equal(["routes"], body["properties"]!.AsObject().Select(property => property.Key));
    }

    /// <summary>所有引用都指向公共部分中存在的内容；公共部分不含可以为 null 的写法。</summary>
    [Fact]
    public void References_ShouldBeResolvable()
    {
        var schemas = Document["components"]!["schemas"]!.AsObject();
        var references = FindReferences(Document).Distinct().ToArray();
        Assert.Contains("#/components/schemas/Run", references);
        Assert.All(references, reference => Assert.True(schemas.ContainsKey(reference["#/components/schemas/".Length..]), reference));
        Assert.All(schemas, schema => Assert.False(schema.Value!["type"] is JsonArray, schema.Key));
        Assert.Equal(["closed", "opening", "needsLogin", "ready", "busy", "lost"], schemas["GameState"]!["enum"]!.AsArray().Select(value => (string)value!));
    }

    /// <summary>找出全部引用。</summary>
    private static IEnumerable<string> FindReferences(JsonNode? node) => node switch
    {
        JsonObject value => value.SelectMany(property => property.Key == "$ref" ? [(string)property.Value!] : FindReferences(property.Value)),
        JsonArray items => items.SelectMany(FindReferences),
        _ => []
    };
}
