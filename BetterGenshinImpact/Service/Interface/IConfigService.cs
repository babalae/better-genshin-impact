using System;
using BetterGenshinImpact.Core.Config;

namespace BetterGenshinImpact.Service.Interface
{
    public interface IConfigService
    {
        /// <summary>
        /// 当前账号的配置，供界面使用；始终是同一个实例，切换账号时更换其中的账号部分
        /// </summary>
        AllConfig Get();

        /// <summary>
        /// 触发器和任务使用的配置；没有任务时与当前账号相同，任务运行期间固定为任务所属的账号。
        /// 与注入的 <see cref="AllConfig"/>、<c>ConfigService.Config</c> 是同一个实例
        /// </summary>
        AllConfig Runtime { get; }

        /// <summary>
        /// 任意配置项变化后触发，在触发变化的线程上执行
        /// </summary>
        event Action? Changed;

        /// <summary>
        /// 立即同步写盘
        /// </summary>
        void Save();

        /// <summary>
        /// 有未保存的改动时立即同步写盘（退出、重启、启动其他实例前调用）
        /// </summary>
        void Flush();

        /// <summary>
        /// 从磁盘重新读取一份独立的配置，用于取得其他实例刚保存的内容；修改它不会保存
        /// </summary>
        AllConfig Read();
    }
}
