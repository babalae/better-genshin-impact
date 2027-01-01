using System.Numerics;
using System.Reflection;
using System.Text.RegularExpressions;
using BetterGenshinImpact.Service.ExternalAccess.Core;
using BetterGenshinImpact.Service.ExternalAccess.Http;
using BetterGenshinImpact.Service.ExternalAccess.Mcp;
using ModelContextProtocol.Protocol;

namespace BetterGenshinImpact.UnitTest.ServiceTests.ExternalAccess;

/// <summary>检查全部对外操作的声明，以及它们与 HTTP 路由、MCP 工具的对应关系。</summary>
public class ExternalOperationCatalogTests
{
    /// <summary>程序中声明的全部操作。</summary>
    private static readonly (ExternalOperationAttribute Info, MethodInfo Method)[] Operations =
        typeof(IExternalOperations).Assembly.GetTypes()
            .Where(type => type.IsClass && type.IsAssignableTo(typeof(IExternalOperations)))
            .SelectMany(type => type.GetMethods())
            .Select(method => (Info: method.GetCustomAttribute<ExternalOperationAttribute>()!, Method: method))
            .Where(item => item.Info is not null).ToArray();

    /// <summary>操作的请求类型；没有参数时为 null。</summary>
    private static Type? GetRequestType(MethodInfo method)
        => method.GetParameters().Select(parameter => parameter.ParameterType).SingleOrDefault(type => type != typeof(CancellationToken) && type != typeof(ExternalAccount));

    /// <summary>每个对外的操作恰好对应一条路由；只在内部使用的没有路由，忘记写明权限时也会在这里发现。</summary>
    [Fact]
    public void Routes_ShouldMatchExposedOperationsOneToOne()
        => Assert.Equal(Operations.Where(item => item.Info.Permission != ExternalPermission.None).Select(item => item.Info.Id).Order(),
            ExternalHttpRoutes.All.Select(route => route.OperationId).Order());

    /// <summary>每个对外的操作只属于一类权限。</summary>
    [Fact]
    public void Permissions_ShouldBeSingle()
        => Assert.All(Operations, item => Assert.True(item.Info.Permission == ExternalPermission.None || BitOperations.IsPow2((int)item.Info.Permission), item.Info.Id));

    /// <summary>地址和方法不能重复。</summary>
    [Fact]
    public void Routes_ShouldBeUnique()
        => Assert.Equal(ExternalHttpRoutes.All.Count, ExternalHttpRoutes.All.Select(route => route.Method + route.Pattern).Distinct().Count());

    /// <summary>地址中的参数必须是请求类型的属性，否则会被当作未知参数拒绝。</summary>
    [Fact]
    public void RouteParameters_ShouldExistOnRequest()
    {
        foreach (var route in ExternalHttpRoutes.All)
        {
            var method = Operations.Single(item => item.Info.Id == route.OperationId).Method;
            var requestType = GetRequestType(method);
            foreach (Match match in Regex.Matches(route.Pattern, @"\{(\w+)\}"))
            {
                if (match.Groups[1].Value == ExternalOperationDispatcher.AccountArgument)
                {
                    Assert.Contains(method.GetParameters(), parameter => parameter.ParameterType == typeof(ExternalAccount));
                    continue;
                }

                Assert.True(requestType?.GetProperty(match.Groups[1].Value, BindingFlags.IgnoreCase | BindingFlags.Public | BindingFlags.Instance) is not null,
                    $"{route.OperationId} 没有参数 {match.Groups[1].Value}");
            }
        }
    }

    /// <summary>GET 只用于查询，查询也只用 GET。</summary>
    [Fact]
    public void ReadOperations_ShouldUseGet()
    {
        foreach (var route in ExternalHttpRoutes.All)
        {
            var isRead = Operations.Single(item => item.Info.Id == route.OperationId).Info.Effect == ExternalEffect.Read;
            Assert.True(isRead == (route.Method == "GET"), route.OperationId);
        }
    }

    /// <summary>每个参数都有说明，供 MCP 客户端和接口文档使用。</summary>
    [Fact]
    public void Schemas_ShouldDescribeEveryProperty()
    {
        foreach (var (info, method) in Operations)
        {
            var schema = ExternalAccessJson.CreateSchema(GetRequestType(method));
            foreach (var (name, property) in schema["properties"]!.AsObject())
            {
                Assert.True(property?["description"] is not null, $"{info.Id} 的参数 {name} 没有说明");
            }
        }
    }

    /// <summary>工具名符合 MCP 的字符限制且不重复。</summary>
    [Fact]
    public void McpToolNames_ShouldBeValidAndUnique()
    {
        var names = Operations.Select(item => ExternalMcpTool.ToToolName(item.Info.Id)).ToArray();
        Assert.All(names, name => Assert.Matches("^[a-z_]{1,64}$", name));
        Assert.Equal(names.Length, names.Distinct().Count());
        Assert.Contains("quick_run_start", names);
    }

    /// <summary>图片的说明附在图片后面，没有说明时只返回图片。</summary>
    [Fact]
    public void McpImage_ShouldIncludeDescription()
    {
        var content = ExternalMcpTool.ToContent(new ExternalImage([1], "image/jpeg", "图片大小"));
        Assert.IsType<ImageContentBlock>(content[0]);
        Assert.Equal("图片大小", Assert.IsType<TextContentBlock>(content[1]).Text);
        Assert.Single(ExternalMcpTool.ToContent(new ExternalImage([1], "image/jpeg")));
    }
}
