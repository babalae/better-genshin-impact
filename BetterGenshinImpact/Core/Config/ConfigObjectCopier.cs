using System;
using System.Collections;
using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using BetterGenshinImpact.Service;

namespace BetterGenshinImpact.Core.Config;

/// <summary>
/// 把一份设置的内容写进另一份正在使用的设置：只修改不同的项，嵌套的设置对象保持不变，
/// 因此对它们的监听和界面绑定继续有效。只处理会保存到文件的属性。
/// </summary>
internal static class ConfigObjectCopier
{
    /// <summary>
    /// 复制内容。两个对象必须是同一种类型。
    /// </summary>
    /// <param name="source">新内容；复制后不能再使用，其中的列表会直接交给目标</param>
    /// <param name="target">正在使用的设置</param>
    public static void Copy(object source, object target)
    {
        foreach (var property in ConfigService.JsonOptions.GetTypeInfo(source.GetType()).Properties)
        {
            if (property.Get is not { } get)
            {
                continue;
            }

            var newValue = get(source);
            var oldValue = get(target);
            if (IsNested(newValue, oldValue))
            {
                Copy(newValue!, oldValue!);
            }
            else if (!HasSameContent(newValue, oldValue, property))
            {
                Set(property, target, newValue, oldValue);
            }
        }
    }

    /// <summary>
    /// 是否为需要逐项复制的嵌套设置：会通知变化、不是列表，且两边类型相同。
    /// </summary>
    private static bool IsNested(object? newValue, object? oldValue)
        => newValue is INotifyPropertyChanged and not IEnumerable && oldValue is not null && oldValue.GetType() == newValue.GetType();

    /// <summary>
    /// 内容是否相同；列表等引用类型比较写进文件的内容。
    /// </summary>
    private static bool HasSameContent(object? newValue, object? oldValue, JsonPropertyInfo property)
    {
        if (Equals(newValue, oldValue))
        {
            return true;
        }

        return newValue is not null && oldValue is not null && newValue is not (ValueType or string)
               && JsonSerializer.Serialize(newValue, property.PropertyType, ConfigService.JsonOptions)
               == JsonSerializer.Serialize(oldValue, property.PropertyType, ConfigService.JsonOptions);
    }

    /// <summary>
    /// 写入新值；没有写入方法的列表改为替换其中的内容。
    /// </summary>
    private static void Set(JsonPropertyInfo property, object target, object? newValue, object? oldValue)
    {
        if (property.Set is { } set)
        {
            set(target, newValue);
        }
        else if (oldValue is IList { IsReadOnly: false } targetList && newValue is IEnumerable items)
        {
            targetList.Clear();
            foreach (var item in items)
            {
                targetList.Add(item);
            }
        }
    }
}
