namespace BetterGenshinImpact.Service.Interface;

/// <summary>打开“快速查找”窗口，供标题栏按钮和快捷键共用。</summary>
public interface ICommandPaletteService
{
    /// <summary>显示主窗口并打开“快速查找”；已经打开时切换到它。可以在任意线程调用。</summary>
    void Open();
}
