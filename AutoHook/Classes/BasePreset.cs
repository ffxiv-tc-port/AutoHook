using System;
using System.Collections.Generic;
using System.Linq;
using ECommons.Throttlers;
using Newtonsoft.Json;

namespace AutoHook.Classes;

public abstract class BasePreset
{
    public string SelectedGuid { get; set; } = "";
    
    [JsonIgnore] public virtual BasePresetConfig? SelectedPreset
    {
        get
        {
            // 每幀從 Draw 與 Update 讀：走即時檢視＋免配置比對，結果仍是第一個 ToString 相符者。
            var presets = ViewPresets();
            for (var i = 0; i < presets.Count; i++)
            {
                if (GuidTextEquals(SelectedGuid, presets[i].UniqueId))
                    return presets[i];
            }

            return null;
        }
        set
        {
            Service.Status = string.Empty;
            if (value != null)
            {
                OnSelectedPreset(value, SelectedPreset);
                SelectedGuid = value.UniqueId.ToString();
            } else 
                SelectedGuid = "";
        }
    }

    public Guid UniqueId { get; protected set; } = Guid.NewGuid();

    public abstract void AddNewPreset(string presetName);

    public abstract void AddNewPreset(BasePresetConfig preset);

    public abstract void RemovePreset(Guid value);

    public virtual void RenamePreset(Guid value, string newName)
    {
        var preset = PresetList.Find(p => p.UniqueId == value);
        if (preset == null)
            return;

        preset.PresetName = newName;
        Service.Save();
    }

    public virtual void OnSelectedPreset(BasePresetConfig newPreset, BasePresetConfig? oldPreset)
    {
        Service.Save();
    }

    public abstract void SwapIndex(int itemIndex, int targetIndex);
    
    public virtual BasePresetConfig? GetPreset(Guid value)
    {
        return PresetList.Find(p => p.UniqueId == value);
    }

    [JsonIgnore] public abstract List<BasePresetConfig> PresetList { get; }

    /// <summary>
    /// 預設集清單的唯讀即時檢視：不複製、與底層清單同步（<see cref="PresetList"/> 每次讀都複製一份）。
    /// 寫成方法而不是屬性，免得被序列化進設定檔。
    /// </summary>
    public abstract IReadOnlyList<BasePresetConfig> ViewPresets();

    /// <summary>與 <c>guid.ToString() == text</c> 逐字等價（"D" 格式、序數比對），但不配置字串。</summary>
    public static bool GuidTextEquals(string? text, Guid guid)
    {
        if (text is not { Length: 36 })
            return false;

        Span<char> buf = stackalloc char[36];
        return guid.TryFormat(buf, out var written) && text.AsSpan().SequenceEqual(buf[..written]);
    }

}