using System.Text;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Core.Script.Repositories;
using BetterGenshinImpact.GameTask.AutoPathing.Model;
using BetterGenshinImpact.GameTask.Cultivation;
using BetterGenshinImpact.Pulonia.Executors;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.QuickRun;
using BetterGenshinImpact.Pulonia.Services;
using BetterGenshinImpact.Service;
using BetterGenshinImpact.UnitTest.GameTaskTests.ResinPlanTests;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace BetterGenshinImpact.UnitTest.Pulonia.QuickRun;

/// <summary>快速运行测试的环境：临时目录、离线脚本仓库、真实存储与任务服务，只替换实际执行；不访问游戏和网络。</summary>
internal sealed class QuickRunTestEnvironment : IAsyncDisposable
{
    /// <summary>本测试的临时根目录。</summary>
    private readonly string _root = Path.Combine(Path.GetTempPath(), "bgi-" + BetterGenshinImpact.Helpers.ShortId.Create(null, 8));

    /// <summary>计划与设置存储。</summary>
    public PuloniaTaskStore Store { get; private set; } = null!;

    /// <summary>账户服务。</summary>
    public PuloniaAccountService Accounts { get; private set; } = null!;

    /// <summary>脚本仓库资源目录。</summary>
    public PuloniaTaskResourceCatalog Resources { get; private set; } = null!;

    /// <summary>任务服务。</summary>
    public PuloniaTaskService Tasks { get; private set; } = null!;

    /// <summary>快速运行服务，尚未读取设置和索引。</summary>
    public QuickRunService Service { get; private set; } = null!;

    /// <summary>受控的执行器。</summary>
    public RouteExecutor Executor { get; } = new();

    /// <summary>任务服务写入的日志。</summary>
    public RunLogger Logger { get; } = new();

    /// <summary>
    /// 建立环境。仓库中“幽光星星”有三条路线，其中一条需要纳西妲，但标签没有写，只有读取正文才知道；“琉璃袋”有两位作者的方案。
    /// </summary>
    /// <returns>环境。</returns>
    public static async Task<QuickRunTestEnvironment> CreateAsync()
    {
        var environment = new QuickRunTestEnvironment();
        var root = environment._root;
        var source = Path.Combine(root, "repos", "source");
        Write(source, "repo.json", """
            {"indexes":[{"name":"js","type":"directory","children":[{"name":"示例","type":"directory","version":"1","description":"示例脚本~|~说明"}]},
            {"name":"pathing","type":"directory","children":[{"name":"地方特产","type":"directory","children":[{"name":"枫丹","type":"directory","children":[
            {"name":"幽光星星","type":"directory","children":[{"name":"01-幽光星星-东-3个.json","type":"file"},{"name":"02-幽光星星-西-4个.json","type":"file"},
            {"name":"03-幽光星星-水下-5个.json","type":"file"}]}]},{"name":"璃月","type":"directory","children":[{"name":"琉璃袋","type":"directory","children":[
            {"name":"琉璃袋@甲","type":"directory","children":[{"name":"01-琉璃袋-9个.json","type":"file"}]},
            {"name":"琉璃袋@乙","type":"directory","children":[{"name":"01-琉璃袋-2个.json","type":"file"}]}]}]}]}]}]}
            """);
        Write(source, "repo/pathing/地方特产/枫丹/幽光星星/01-幽光星星-东-3个.json", """{"positions":[{"action":""}]}""");
        Write(source, "repo/pathing/地方特产/枫丹/幽光星星/02-幽光星星-西-4个.json", """{"positions":[{"action":"nahida_collect"}]}""");
        Write(source, "repo/pathing/地方特产/枫丹/幽光星星/03-幽光星星-水下-5个.json", """{"positions":[]}""");
        Write(source, "repo/pathing/地方特产/璃月/琉璃袋/琉璃袋@甲/01-琉璃袋-9个.json", """{"positions":[]}""");
        Write(source, "repo/pathing/地方特产/璃月/琉璃袋/琉璃袋@乙/01-琉璃袋-2个.json", """{"positions":[]}""");
        Write(source, "repo/js/示例/manifest.json", """{"manifest_version":1,"name":"示例脚本","version":"1","main":"main.js"}""");
        var repositories = new ScriptRepositoryStore(Path.Combine(root, "resources"), Path.Combine(root, "repos"));
        await repositories.RegisterAsync(source);

        environment.Store = new PuloniaTaskStore(Path.Combine(root, "state"));
        environment.Accounts = new PuloniaAccountService(environment.Store, new PuloniaInstanceKeyProvider(PuloniaInstanceKey.Primary));
        environment.Tasks = new PuloniaTaskService(environment.Store, new PuloniaTaskBuilder(environment.Store, repositories), [environment.Executor],
            new PuloniaGameTaskCoordinator(null!), new TaskStopService(NullLogger<TaskStopService>.Instance), logger: environment.Logger, accountService: environment.Accounts)
        {
            GameLeaseFactory = _ => Task.FromResult(new PuloniaGameTaskLease(null!, () => { }))
        };
        environment.Resources = new PuloniaTaskResourceCatalog(repositories);
        var cultivation = new CultivationCatalog(new ResinEventCalendarTests.StubClientFactory(null), new ResinEventCalendarTests.PassThroughCache(),
            NullLogger<CultivationCatalog>.Instance);
        environment.Service = new QuickRunService(environment.Store, environment.Tasks, environment.Accounts, environment.Resources, cultivation, new AllConfig());
        return environment;
    }

    /// <summary>停止服务并清理临时目录。</summary>
    public async ValueTask DisposeAsync()
    {
        await Tasks.DisposeAsync();
        Store.Dispose();
        Directory.Delete(_root, true);
    }

    /// <summary>写入仓库文件。</summary>
    private static void Write(string root, string relative, string content)
    {
        var path = Path.Combine(root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content, new UTF8Encoding(false));
    }

    /// <summary>收集日志文字，供断言用户在日志窗口看到的内容。</summary>
    internal sealed class RunLogger : ILogger<PuloniaTaskService>
    {
        /// <summary>按顺序写入的日志；由任务服务的执行线程写入，运行结束后读取。</summary>
        public List<(LogLevel Level, string Text)> Entries { get; } = [];

        /// <inheritdoc />
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        /// <inheritdoc />
        public bool IsEnabled(LogLevel logLevel) => true;

        /// <inheritdoc />
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Entries.Add((logLevel, formatter(state, exception)));
    }

    /// <summary>受控执行器：使用真实的能力定义和结果转换，只替换实际执行。</summary>
    internal sealed class RouteExecutor : IPuloniaTaskExecutor
    {
        /// <summary>每条路线的结果；默认成功。</summary>
        public Func<PuloniaTaskPreparedTask, PathingResult> Result { get; set; } = _ => new PathingResult(true);

        /// <summary>开始执行前等待的任务，用于停在运行中。</summary>
        public Task Gate { get; set; } = Task.CompletedTask;

        /// <summary>实际执行过的任务。</summary>
        public List<PuloniaTaskPreparedTask> Executed { get; } = [];

        /// <inheritdoc />
        public IReadOnlyList<PuloniaTaskDefinition> Definitions { get; } =
            [.. new PuloniaPathingTaskExecutor(new AllConfig()).Definitions, .. new PuloniaJavaScriptTaskExecutor().Definitions, PuloniaSoloTestDefinitions.AutoBoss()];

        /// <inheritdoc />
        public async Task<PuloniaTaskOutcome> ExecuteAsync(PuloniaTaskPreparedTask task, PuloniaTaskExecutionContext context, CancellationToken ct)
        {
            await Gate.WaitAsync(ct);
            Executed.Add(task);
            return PuloniaPathingTaskExecutor.CreateOutcome(Result(task));
        }
    }
}
