using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.GameTask.QuestVoice.Core.TTS;
using BetterGenshinImpact.GameTask.QuestVoice.Core.Routing;
using BetterGenshinImpact.GameTask.QuestVoice.Features.Routing;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BetterGenshinImpact.ViewModel.Pages.QuestVoiceSettings;

/// <summary>角色目录草稿的防抖与串行保存；不替换正在编辑的对象或运行快照。</summary>
public partial class QuestVoiceCatalogViewModel
{
    /// <summary>同一编辑器的保存及显式文件操作串行执行。</summary>
    private readonly SemaphoreSlim _saveGate = new(1, 1);
    /// <summary>UI 线程防抖，不在按键事件同步写盘。</summary>
    private readonly DispatcherTimer _saveTimer = new() { Interval = TimeSpan.FromMilliseconds(750) };
    /// <summary>每次编辑都递增，保存期间的新输入不能被清除。</summary>
    private long _draftRevision;
    /// <summary>异步保存状态，保存时仍允许继续输入。</summary>
    [ObservableProperty] private string _saveStatus = "尚未加载";

    /// <summary>首次打开设置窗口才加载，避免运行页面自动产生目录。</summary>
    public async Task EnsureLoadedAsync()
    {
        if (IsLoaded || IsWorking) return;
        if (!_store.Exists(_factory.RoutingCatalogPath))
        {
            try { await _factory.EnsureResourcesAsync(default); }
            catch (Exception exception) { Report(exception); SaveStatus = "加载失败"; return; }
        }
        await LoadAsync();
        SaveStatus = IsLoaded ? "已保存" : "加载失败，请在「高级」页检查目录文件";
    }

    /// <summary>登记防抖保存；目录路径改变时停止保存旧草稿。</summary>
    private void InitializeAutoSave()
    {
        _saveTimer.Tick += async (_, _) => { _saveTimer.Stop(); await FlushAutoSaveAsync(); };
        _owner.Config.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(QuestVoiceConfig.RoutingCatalogPath)) return;
            _saveTimer.Stop();
            if (IsLoaded) SaveStatus = "目录路径已改变：请重新加载，或先导出当前修改";
        };
    }

    /// <summary>每次有效编辑重新安排保存，不依赖 HasChanges 首次改变的通知。</summary>
    private void MarkDraftChanged()
    {
        if (_loading) return;
        HasChanges = true;
        _draftRevision++;
        SaveStatus = "正在等待保存…";
        _saveTimer.Stop();
        _saveTimer.Start();
        NotifyVoiceChoices();
    }

    /// <summary>
    /// 把目录校验的字段路径（如 Voices[0].Name: Nonempty text is required.）转成指向具体声线或角色的中文说明。
    /// 索引与草稿列表一致，因为目录由草稿按顺序构造。
    /// </summary>
    private string Describe(string message)
    {
        var match = Regex.Match(message, @"^(?:(Voices|Speakers)\[(\d+)\]\.)?(\w+)(?:\[\d+\])?: (.*)$", RegexOptions.Singleline);
        if (!match.Success) return message;
        var index = match.Groups[2].Success ? int.Parse(match.Groups[2].Value) : -1;
        var owner = match.Groups[1].Value switch
        {
            "Voices" when index >= 0 && index < Profiles.Count => $"声线“{Profiles[index].Name}”的",
            "Speakers" when index >= 0 && index < Speakers.Count => $"角色“{Speakers[index].DisplayName}”的",
            _ => ""
        };
        var field = match.Groups[3].Value switch
        {
            "Id" => "ID", "Name" or "Names" => "名称", "Aliases" => "别名", "Corrections" => "常被识别错的写法",
            "VoiceId" => "声线", "ProviderVoiceId" => "声音 ID", "InstanceId" => "服务", "PlayerNames" => "旅行者昵称",
            "ProtagonistId" => "旅行者", "NarratorVoiceId" => "旁白声线", "FallbackVoiceId" => "“其他角色”的声线",
            var other => other
        };
        var detail = match.Groups[4].Value switch
        {
            "Nonempty text is required." => "不能为空",
            "Duplicate or ambiguous normalized value." => "与其他项重复",
            "At least one name is required." => "至少需要一个",
            "This speaker identity is reserved." or "The configured voice ID is reserved." => "是保留值，请换一个",
            "Unknown or unavailable service instance." => "不可用",
            var text when text.StartsWith("Undefined reference", StringComparison.Ordinal) => "引用的项目已不存在",
            var text => text
        };
        return $"{owner}{field}{detail}。";
    }

    /// <summary>退出和关闭窗口前可立即排空；失败保留草稿并返回 false，供关闭守卫阻止数据丢失。</summary>
    public async Task<bool> FlushAutoSaveAsync()
    {
        _saveTimer.Stop();
        await _saveGate.WaitAsync();
        try
        {
            if (!HasChanges) return true;
            if (!IsLoaded || _loadedPath is null) return false;
            if (!string.Equals(Path.GetFullPath(_loadedPath), Path.GetFullPath(_factory.RoutingCatalogPath), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("目录路径已改变：请重新加载，或先导出当前修改；不会写入新路径。");
            var revision = _draftRevision;
            var catalog = BuildCatalog();
            // 只校验结构（身份、名称、引用）；未填写完整或文件缺失的声线照常保存，并在“声线”页提示，运行时按“声线失效时”处理。
            try { _store.Validate(catalog); }
            catch (VoiceException exception) { throw new InvalidOperationException(Describe(exception.Message), exception); }
            SaveStatus = "正在保存…";
            // 提交前再次核对路径，不把旧草稿写到错误目标。
            if (!string.Equals(Path.GetFullPath(_loadedPath), Path.GetFullPath(_factory.RoutingCatalogPath), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("目录路径已改变：请重新加载，或先导出当前修改。");
            var saved = await _store.SaveAsync(_loadedPath, catalog, _expectedSha256, serverSidePaths: _factory.RoutingServerSidePaths);
            _expectedSha256 = saved.CatalogSha256;
            if (revision == _draftRevision)
            {
                HasChanges = false;
                SaveStatus = "已保存";
                // 保存成功说明之前的输入问题已解决，清除旧提示。
                EditStatus = "";
                _owner.CommandError = "";
            }
            else { SaveStatus = "正在等待保存…"; _saveTimer.Start(); }
            return !HasChanges;
        }
        catch (Exception exception)
        {
            SaveStatus = exception.Message.Contains("其他操作修改", StringComparison.Ordinal) ? "文件已被其他程序修改：请导出当前修改或重新加载"
                : exception is IOException or UnauthorizedAccessException || exception.Message.Contains("保存失败", StringComparison.Ordinal)
                    ? "保存失败，修改仍保留" : "未保存：请按提示修正输入";
            Report(exception);
            return false;
        }
        finally { _saveGate.Release(); }
    }
}
