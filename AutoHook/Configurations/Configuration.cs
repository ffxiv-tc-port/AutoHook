using Dalamud.Configuration;
using Newtonsoft.Json;
using Newtonsoft.Json.Serialization;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO.Compression;
using System.IO;
using System.Linq;
using System.Text;
using AutoHook.Classes;
using AutoHook.Configurations.old_config;
using AutoHook.Fishing;
using AutoHook.Resources.Localization;
using AutoHook.Spearfishing;
using AutoHook.Utils;

namespace AutoHook.Configurations;

[Serializable]
public class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 5;
    // TC fork: default to Traditional Chinese; users can switch in settings
    public string CurrentLanguage { get; set; } = @"zh-Hant";

    public bool HideLocButtonn = true;

    /// <summary>
    /// 使用者的「啟用 AutoHook」開關。<b>執行期真值</b>——所有讀取端都讀這個欄位。
    /// </summary>
    /// <remarks>
    /// ⚠️ 這個欄位<b>不直接序列化</b>；寫進設定檔的是 <see cref="PluginEnabledPersisted"/>。
    /// 別的外掛用 <c>AutoHook.SetPluginState</c> 借走這個開關時，磁碟上要保留<b>使用者自己的值</b>
    /// ——理由與機制見 <see cref="IpcConfigOverrides"/>。
    /// </remarks>
    [JsonIgnore]
    [DefaultValue(true)] public bool PluginEnabled = true;

    /// <summary>
    /// <see cref="PluginEnabled"/> 的序列化替身。JSON 鍵名維持 <c>PluginEnabled</c> 不變，
    /// 既有設定檔照樣讀得回來、寫出去也還是同一個鍵。
    /// </summary>
    /// <remarks>
    /// 🔑 這裡刻意<b>不</b>用「存檔前把欄位換成使用者的值、存完再換回來」：那會留下一段
    /// 欄位值不對的時間窗，而 <c>FishingManager</c> 每幀都在讀它（<c>Service.Save()</c> 又可能
    /// 從非 Framework 執行緒進來）。改成序列化替身之後，執行期欄位<b>完全不被碰</b>。
    /// </remarks>
    [JsonProperty(nameof(PluginEnabled))]
    public bool PluginEnabledPersisted
    {
        get => IpcConfigOverrides.ValueForSave(IpcConfigOverrides.PluginEnabledKey, PluginEnabled);
        set => PluginEnabled = value;
    }

    /// <summary>
    /// 「沒在釣魚時自動拋竿」。<b>執行期真值</b>——讀取端讀這個欄位。
    /// </summary>
    /// <remarks>
    /// 📌 <b>預設 <see langword="false"/>，與上游一致</b>：
    /// 既有使用者的設定檔裡沒有這個鍵 ⇒ 吃這裡的初值 ⇒ <b>行為零改變</b>。
    /// <br/>⚠️ 這個欄位<b>不直接序列化</b>；寫進設定檔的是 <see cref="AutoStartFishingPersisted"/>。
    /// 別的外掛用 <c>AutoHook.SetAutoStartFishing</c> 借走這個開關時，磁碟上要保留<b>使用者自己的值</b>
    /// ——理由與機制見 <see cref="IpcConfigOverrides"/>。
    /// </remarks>
    [JsonIgnore]
    public bool AutoStartFishing = false;

    /// <summary>
    /// <see cref="AutoStartFishing"/> 的序列化替身。JSON 鍵名維持 <c>AutoStartFishing</c> 不變。
    /// </summary>
    [JsonProperty(nameof(AutoStartFishing))]
    public bool AutoStartFishingPersisted
    {
        get => IpcConfigOverrides.ValueForSave(IpcConfigOverrides.AutoStartFishingKey, AutoStartFishing);
        set => AutoStartFishing = value;
    }

    /// <summary>
    /// <b>實際生效</b>的啟用狀態：使用者的值疊上目前的暫停租約。
    /// <b>所有「要不要動作」的判斷都讀這個</b>，不要直接讀 <see cref="PluginEnabled"/>。
    /// </summary>
    /// <remarks>
    /// 🔴 談「使用者自己的意思」的地方（勾選框、<c>/ahtg</c> 反向切換、序列化、
    /// <c>AutoHook.GetPluginState</c>）<b>必須繼續讀 <see cref="PluginEnabled"/></b>：
    /// 那些地方拿到被壓制過的值會把別人的值寫回使用者身上。
    /// <br/>⚠️ <c>[JsonIgnore]</c> 是必要的：<c>SavePluginConfig</c> 會序列化所有公開屬性，
    /// 不標的話設定檔裡會多一個沒人讀的鍵。
    /// </remarks>
    [JsonIgnore]
    public bool EffectivePluginEnabled => PluginEnabledLeases.ResolveEnabled(PluginEnabled);

    public FishingPresets HookPresets = new();

    public SpearFishingPresets AutoGigConfig = new();

    public OceanTripConfig OceanTrip = new();

    public bool ShowDebugConsole = false;

    [DefaultValue(true)] public bool ShowChatLogs = true;

    public int DelayBetweenCastsMin = 600;
    public int DelayBetweenCastsMax = 1000;

    public int DelayBetweenHookMin = 100;
    public int DelayBetweenHookMax = 200;

    public int DelayBeforeCancelMin = 1500;
    public int DelayBeforeCancelMax = 2000;

    [DefaultValue(true)] public bool ShowStatus = true;
    public bool ShowPresetsAsSidebar = false;

    public bool HideTabDescription = false;

    public bool SwapToButtons = false;
    public int SwapType;

    [DefaultValue(true)] public bool DontHideOptionsDisabled = true;

    [DefaultValue(true)] public bool ResetAfkTimer = true;

    // ── 塔塔露誇獎（TataruPraise）通知 ────────────────────────────────────────
    // 掛機釣魚時被「有聲音」叫回電腦前用的。純通知：不換餌、不換 preset、不停手，
    // 對方沒安裝時整條路徑是 no-op。判準的取捨寫在 FishingManager.Praise.cs。
    // ⚠️ 新欄位對既有使用者是「設定檔裡沒有這個鍵」⇒ 吃這裡的初值，不必寫遷移。

    /// <summary>總開關。關掉之後連判準都不會算。</summary>
    [DefaultValue(true)] public bool TataruPraiseEnabled = true;

    /// <summary>
    /// 大魚（需要漁人的直覺／需要天氣轉換／魚影魚）。<b>唯一預設開的判準</b>——
    /// 離線量測非魚叉魚 1869 條裡只有 135 條（7.2%）符合。
    /// </summary>
    [DefaultValue(true)] public bool TataruPraiseBigFish = true;

    /// <summary>遊戲自己的「大物」旗標。頻率沒有實機數據，預設關。</summary>
    public bool TataruPraiseLargeFlag = false;

    /// <summary>傳說咬「!!!」。某些餌／釣場是常態，預設關。</summary>
    public bool TataruPraiseLegendaryBite = false;

    /// <summary>收藏品。收藏品釣魚時每一條都是，預設關。</summary>
    public bool TataruPraiseCollectible = false;

    /// <summary>兩次出聲之間的本機最短間隔（秒）。判準寫壞時的保險絲，不是功能本身。</summary>
    public int TataruPraiseMinIntervalSeconds = 60;

    /// <summary>宇宙探索尺寸計分任務的耐心策略（見 <see cref="CosmicPatience"/>）。</summary>
    public CosmicPatienceMode CosmicPatienceMode = CosmicPatienceMode.Auto;

    /// <summary>自動放耐心II之前，除了 560 GP 之外還要留多少給耐心期間的精準／強力提鉤（每竿 50）。</summary>
    public int CosmicPatienceHookGpReserve = CosmicPatience.DefaultHookGpReserve;

    /// <summary>
    /// 任務說明講明「任意／每條魚都算分」（WKSMissionText 115、121）時，preset 完全沒開的咬鉤力道改用一般提鉤、不歇竿。
    /// 只放寬咬鉤篩選（可逆，最壞損失效率）；條件不符、GP 不足放掉魚、身上有大魚獵手／大魚知識時照舊。
    /// </summary>
    [DefaultValue(true)] public bool HookUnconfiguredBitesWhenEveryFishCounts = true;

    /// <summary>
    /// 任務要湊幾種不同的魚（WKSMissionText 113、116）時，preset 要放雙重／三重提鉤的咬鉤改用一般提鉤。
    /// 只換提鉤種類、不改咬鉤篩選；條件不符照舊歇竿。
    /// </summary>
    [DefaultValue(true)] public bool NoMultiHookWhenDistinctSpecies = true;

    /// <summary>
    /// 任務要湊幾種不同的魚（WKSMissionText 113、116）時：preset 要歇竿的咬鉤，依內建魚池資料可能是還沒釣到的魚種就照提；
    /// 還有不需要魚影的魚種沒釣到時，引誘放滿沒出魚影也不收竿（見 <see cref="CosmicDistinctSpecies"/>）。
    /// </summary>
    [DefaultValue(true)] public bool HookNewSpeciesWhenDistinctSpecies = true;

    /// <summary>
    /// 每條魚都算分的任務（WKSMissionText 115、121）：依實測的時間窗魚種與起獲數決定這一咬放不放雙重／三重提鉤
    /// （見 <see cref="CosmicMultiHookYield"/>）。時間窗內沒有樣本時照 preset。
    /// </summary>
    [DefaultValue(true)] public bool MultiHookByObservedYield = true;

    /// <summary>只算條數的任務（WKSMissionText 115）不放「任何魚」的引誘；鎖定特殊魚影的引誘照舊。</summary>
    [DefaultValue(true)] public bool SkipLuresWhenAnyFishCounts = true;

    /// <summary>宇宙探索任務剩餘時間不夠一竿時不再拋竿（見 <see cref="CosmicCastTimeGate"/>）。讀不到剩餘時間照常拋竿，已讀到不夠一竿之後讀不到＝時間到。</summary>
    [DefaultValue(true)] public bool HoldCastWhenCosmicTimeShort = true;

    // old config
    public List<BaitPresetConfig> BaitPresetList = new();

    /// <summary>只要求存檔：回來時檔案還沒寫，合流後在框架執行緒序列化、背景寫入（見 <see cref="ConfigSaveQueue"/>）。</summary>
    public void Save() => ConfigSaveQueue.Request(this);

    public void UpdateVersion()
    {
        if (Version == 1)
        {
            Version = 2;
        }

        if (Version == 2)
        {
            try
            {
                foreach (var preset in BaitPresetList)
                {
                    var newPreset = ConvertOldPreset(preset);
                    if (newPreset != null)
                        HookPresets.CustomPresets.Add(newPreset);
                }

                Version = 3;
            }
            catch (Exception e)
            {
                Service.PrintDebug(@$"[Configuration] {e.Message}");
            }
        }

        if (Version == 3)
        {
            Service.PrintDebug(@$"[Configuration] Updating to v4");

            Save();
            Version = 4;
        }

        if (Version == 4)
        {
            Service.PrintDebug(@$"[Configuration] Updating to v5");

            foreach (var gig in AutoGigConfig.Presets)
            {
                Service.PrintDebug($"Renaming {gig.PresetName} to {gig.Name}");
                gig.PresetName = gig.Name;
            }

            HookPresets.DefaultPreset.PresetName = Service.GlobalPresetName;

            Save();
            Version = 5;
        }
    }

    private static void SetFieldNewClass(HookConfig newOne, BaitConfig old)
    {
        var oldType = old.GetType();
        var newType = newOne.GetType();

        var oldFields = oldType.GetFields();
        var newFields = newType.GetFields();

        foreach (var sourceField in oldFields)
        {
            var targetField =
                newFields.FirstOrDefault(f => f.Name == sourceField.Name && f.FieldType == sourceField.FieldType);
            if (targetField != null)
            {
                var value = sourceField.GetValue(old);
                targetField.SetValue(newOne, value);
            }
        }
    }

    /// <returns>有補上預設項（內容被改過）時為 true。</returns>
    public bool Initiate()
    {
        if (HookPresets.DefaultPreset.ListOfBaits.Count != 0)
            return false;

        var bait = new BaitFishClass(UIStrings.All_Baits, 0);
        var mooch = new BaitFishClass(UIStrings.All_Mooches, 0);

        HookPresets.DefaultPreset.ListOfBaits.Add(new HookConfig(bait));
        HookPresets.DefaultPreset.ListOfMooch.Add(new HookConfig(mooch));
        return true;
    }

    public static Configuration Load()
    {
        // 載入設定檔＝重新確立「使用者的值」，任何殘留的 IPC 覆寫都作廢。
        IpcConfigOverrides.ClearAll();

        try
        {
            if (Service.PluginInterface.GetPluginConfig() is Configuration config)
            {
                // 只在載入過程改過內容時寫回：舊版遷移（版本號變了；v4→v5 靠這次存檔落地 Version）或補了預設項。
                var loadedVersion = config.Version;
                var initiated = config.Initiate();
                config.UpdateVersion();
                if (initiated || config.Version != loadedVersion)
                    config.Save();
                return config;
            }

            config = new Configuration();
            config.Initiate();
            config.Save();
            return config;
        }
        catch (Exception e)
        {
            Service.PluginLog.Error(@$"[Configuration] {e.Message}");
            throw;
        }
    }

    public static void ResetConfig()
    {
    }

    // Got the export/import function from the UnknownX7's ReAction repo
    /*public static string ExportPreset(CustomPresetConfig preset)
    {
        return CompressString(JsonConvert.SerializeObject(preset,
            new JsonSerializerSettings { DefaultValueHandling = DefaultValueHandling.Ignore }));
    }*/

    // null 照舊不寫：舊版插件匯入明寫 null 的欄位會出錯。
    private static readonly JsonSerializerSettings ExportSettings = new()
    {
        NullValueHandling = NullValueHandling.Ignore,
        ContractResolver = new ExportContractResolver(),
    };

    /// <summary>
    /// 匯出只省略「缺鍵匯入後仍是同一個值」的欄位：匯入時缺鍵吃的是建構子設的值（例：自動拋竿預設開、動作優先順序非零），
    /// 跟 Newtonsoft 認定的預設值（零／false／<see cref="DefaultValueAttribute"/>）不同的欄位一律寫出。
    /// 不全部寫出是為了長度：分享字串會超過聊天軟體的單則上限。
    /// </summary>
    private sealed class ExportContractResolver : DefaultContractResolver
    {
        protected override JsonObjectContract CreateObjectContract(Type objectType)
        {
            var contract = base.CreateObjectContract(objectType);
            var imported = JsonConvert.DeserializeObject("{}", objectType, ImportSettings);
            foreach (var property in contract.Properties)
            {
                if (property.Ignored || property.ValueProvider == null || property.PropertyType is not { } type)
                    continue;

                var omitted = property.DefaultValue ?? (type.IsValueType ? Activator.CreateInstance(type) : null);
                property.DefaultValueHandling = imported != null && Equals(property.ValueProvider.GetValue(imported), omitted)
                    ? DefaultValueHandling.Ignore
                    : DefaultValueHandling.Include;
            }

            return contract;
        }
    }

    public static string ExportPreset(BasePresetConfig preset)
    {
        var exported = CompressString(JsonConvert.SerializeObject(preset, ExportSettings));

        // check if preset is type of AutoGigConfig or CustomPresetConfig
        if (preset is AutoGigConfig)
            return ExportPrefixSf + exported;
        else if (preset is CustomPresetConfig)
            return ExportPrefixV4 + exported;

        return "Something went wrong while exporting the preset";
    }

    public class FolderExport
    {
        public string FolderName { get; set; }
        public List<CustomPresetConfig> Presets { get; set; } = new();

        /// <summary>
        /// AHFOLDER2_ 才有的巢狀子資料夾。AHFOLDER_（我們自己匯出的那版）的 JSON 裡沒有這個鍵，
        /// 反序列化後就是空清單 ⇒ 舊格式的匯入行為完全沒變。
        /// ⚠️ 我們的 <see cref="PresetFolder"/> 沒有 ParentFolderId，**表達不了階層**，
        /// 所以匯入時是攤平的，見 <see cref="CollectFolderPresets"/>。
        /// </summary>
        public List<FolderExport> ChildFolders { get; set; } = new();

        public FolderExport(string name)
        {
            FolderName = name;
        }
    }

    public static string ExportFolder(PresetFolder folder, List<CustomPresetConfig> presets)
    {
        var folderExport = new FolderExport(folder.FolderName);

        foreach (var presetId in folder.PresetIds)
        {
            var preset = presets.FirstOrDefault(p => p.UniqueId == presetId);
            if (preset != null)
            {
                folderExport.Presets.Add(preset);
            }
        }

        var exported = CompressString(JsonConvert.SerializeObject(folderExport, ExportSettings));

        return ExportPrefixFolder + exported;
    }

    public static (PresetFolder Folder, List<CustomPresetConfig> Presets)? ImportFolder(string import)
    {
        import = import.Trim();

        if (!import.StartsWith(ExportPrefixFolder) && !import.StartsWith(ExportPrefixFolderV2))
            return null;

        try
        {
            var folderData = DeserializeImport<FolderExport>(import);

            if (folderData == null)
                return null;

            var folder = new PresetFolder(folderData.FolderName ?? string.Empty);
            var presets = new List<CustomPresetConfig>();
            var nestedFolders = 0;

            CollectFolderPresets(folderData, folder, presets, ref nestedFolders, string.Empty, 0);

            // 要使用者回報的診斷。
            if (nestedFolders > 0)
                Service.PluginLog.Information(
                    $"[ImportFolder] 這份匯入含 {nestedFolders} 個子資料夾。本插件的資料夾沒有階層，" +
                    $"已攤平成單一資料夾（共 {presets.Count} 個 preset）；子資料夾裡的 preset 名稱前面補上了來源路徑。");

            return (folder, presets);
        }
        catch (Exception e)
        {
            Service.PluginLog.Error($"Failed to import folder: {e.Message}");
            return null;
        }
    }

    /// <summary>
    /// 上限只是為了擋掉手工捏出來的病態巢狀 —— 遞迴爆掉是 StackOverflowException，
    /// 那是**攔不到**的、直接把行程帶走。正常匯出不可能接近這個深度。
    /// </summary>
    private const int MaxFolderImportDepth = 16;

    /// <summary>
    /// 把 <see cref="FolderExport"/> 這棵樹上的 preset 全部收進單一資料夾（攤平）。
    /// 階層資訊改用「子資料夾名/」前綴留在 preset 名稱上 —— 匯入對話框本來就每個 preset
    /// 都有可編輯的名稱欄，使用者看得到也改得掉。
    /// 🔑 攤平只損失「分組」，**不會少匯任何一個 preset**。
    /// </summary>
    private static void CollectFolderPresets(FolderExport data, PresetFolder target,
        List<CustomPresetConfig> presets, ref int nestedFolders, string namePrefix, int depth)
    {
        data.Presets.RemoveAll(p => p is null);
        foreach (var preset in data.Presets)
        {
            NormalizeImported(preset);

            // Generate new GUIDs for all presets to avoid conflicts
            preset.UniqueId = Guid.NewGuid();

            if (namePrefix.Length > 0)
                preset.PresetName = namePrefix + preset.PresetName;

            target.AddPreset(preset.UniqueId);
            presets.Add(preset);
        }

        data.ChildFolders.RemoveAll(c => c is null);
        if (data.ChildFolders.Count == 0)
            return;

        if (depth >= MaxFolderImportDepth)
        {
            Service.PluginLog.Information(
                $"[ImportFolder] 子資料夾巢狀深度超過 {MaxFolderImportDepth} 層，更深的部分沒有匯入。");
            return;
        }

        foreach (var child in data.ChildFolders)
        {
            nestedFolders++;
            CollectFolderPresets(child, target, presets, ref nestedFolders,
                $"{namePrefix}{child.FolderName}/", depth + 1);
        }
    }

    /// <summary>匯入的唯一解碼處：明寫成 null 的欄位一律當作沒寫（留欄位初始值），下游不必再判 null。</summary>
    private static T? DeserializeImport<T>(string import) where T : class
        => JsonConvert.DeserializeObject<T>(DecompressString(import), ImportSettings);

    private static readonly JsonSerializerSettings ImportSettings = new()
    {
        ObjectCreationHandling = ObjectCreationHandling.Replace,
        NullValueHandling = NullValueHandling.Ignore,
    };

    /// <summary>匯入出口的保證：名稱不是 null，清單裡沒有 null 項目。</summary>
    private static void NormalizeImported(BasePresetConfig preset)
    {
        preset.PresetName ??= string.Empty;
        switch (preset)
        {
            case CustomPresetConfig fishing:
                fishing.ListOfBaits.RemoveAll(x => x is null);
                fishing.ListOfMooch.RemoveAll(x => x is null);
                fishing.ListOfFish.RemoveAll(x => x is null);
                fishing.ExtraCfg.Triggers.RemoveAll(x => x is null);
                break;
            case AutoGigConfig gig:
                gig.Gigs.RemoveAll(x => x is null);
                break;
        }
    }

    public static BasePresetConfig? ImportPreset(string import)
    {
        var preset = DecodePreset(import);
        if (preset != null)
            NormalizeImported(preset);
        return preset;
    }

    private static BasePresetConfig? DecodePreset(string import)
    {
        // 一定要跟 DecompressString 用同一個字串：那邊已經 Trim 過，這邊的 StartsWith
        // 若拿沒 Trim 的原字串去比，開頭帶空白時會選錯分支（例如 " AH_" 會漏掉舊版轉換）。
        import = import.Trim();

        if (import.StartsWith(ExportPrefixV2))
        {
            return ConvertOldPreset(DeserializeImport<BaitPresetConfig>(import));
        }

        if (import.StartsWith(ExportPrefixV3))
        {
            return ConvertOldPresetV3(DeserializeImport<OldPresetConfig>(import));
        }

        // AHSF2_ 是 AHSF1_ 的 Brotli 版，對應的 C# 型別一樣是 AutoGigConfig
        // （上游 ImportPreset 也是把兩個前綴併在同一條分支）。
        if (import.StartsWith(ExportPrefixSf) || import.StartsWith(ExportPrefixSf2))
        {
            return DeserializeImport<AutoGigConfig>(import);
        }

        return DeserializeImport<CustomPresetConfig>(import);
    }

    [NonSerialized] private const string ExportPrefixV2 = "AH_";
    [NonSerialized] private const string ExportPrefixV3 = "AH3_";
    [NonSerialized] private const string ExportPrefixV4 = "AH4_";

    /// <summary>
    /// 上游較新版本匯出的 preset 前綴。**只收不發** —— <see cref="ExportPreset"/> 仍然輸出
    /// <see cref="ExportPrefixV4"/>。酬載與型別跟 AH4_ 相同（base64(gzip(utf8 json))、<see cref="CustomPresetConfig"/>），
    /// 所以走 <see cref="ImportPreset"/> 末尾那條共用路徑。⚠️ **AH6_ 的 schema 比 AH4_ 大一圈**：
    /// 我們只接了提鉤的 <c>ConditionSet</c> 與 <c>SwapPresetConditionSet</c>，其餘沒有宣告的屬性
    /// （<c>NamedConditions</c>、<c>ExtraCfg.Triggers</c>、<c>ListOfFish[*].Multihook</c> 等）Newtonsoft 直接忽略
    /// —— **不丟例外，但那些行為沒有生效**；AH4_ 才有的計數式欄位在 AH6_ 已不存在，匯入後落在型別預設值上。
    /// </summary>
    [NonSerialized] private const string ExportPrefixV6 = "AH6_";

    /// <summary>
    /// 上游後來改用的匯出前綴，酬載是 <b>base64(brotli(utf8 json))</b>，不是 gzip。同樣**只收不發** ——
    /// <see cref="ExportPreset"/>／<see cref="ExportFolder"/> 仍舊輸出 <see cref="ExportPrefixV4"/>／
    /// <see cref="ExportPrefixFolder"/>（gzip）。
    /// 🔴 **Brotli 沒有 gzip 的 ISIZE trailer**：把「最後四個位元組」當成解壓後長度會去要一塊上百 MB 的緩衝區
    /// （OutOfMemoryException／OverflowException），所以**必須**走不依賴長度的串流路徑，見 <see cref="BrotliExportPrefixes"/>。
    /// ⚠️ schema 落差與 AH6_ 同性質、而且更大：沒有宣告的屬性靜默忽略，那些條件不會生效。
    /// </summary>
    [NonSerialized] private const string ExportPrefixV7 = "AH7_";

    [NonSerialized] private const string ExportPrefixSf = "AHSF1_";

    /// <inheritdoc cref="ExportPrefixV7"/>
    [NonSerialized] private const string ExportPrefixSf2 = "AHSF2_";

    [NonSerialized] private const string ExportPrefixFolder = "AHFOLDER_";

    /// <inheritdoc cref="ExportPrefixV7"/>
    [NonSerialized] private const string ExportPrefixFolderV2 = "AHFOLDER2_";


    // ⚠️ 順序有意義：DecompressString 用 First(s.StartsWith) 取前綴。
    // 目前沒有任何一個前綴是另一個的前綴，所以怎麼排都不會誤判。
    // 🔴 之後要加新前綴時請重新確認這一點 —— 前綴互為前綴時，選錯的那個會讓
    //    BrotliExportPrefixes 的判斷跟著選錯，結果是拿 gzip 去解 brotli（或反之）。
    [NonSerialized] private static readonly List<string> ExportPrefixes =
    [
        ExportPrefixV2, ExportPrefixV3, ExportPrefixV4, ExportPrefixV6, ExportPrefixV7,
        ExportPrefixSf, ExportPrefixSf2, ExportPrefixFolder, ExportPrefixFolderV2
    ];

    // 走 Brotli 而非 gzip 的前綴（上游同一份清單叫 BroccoliExportPrefixes，是個雙關，
    // 跨檔比對上游碼時用那個名字搜）。
    [NonSerialized] private static readonly List<string> BrotliExportPrefixes =
    [
        ExportPrefixV7, ExportPrefixSf2, ExportPrefixFolderV2
    ];

    public static string CompressString(string s)
    {
        var bytes = Encoding.UTF8.GetBytes(s);
        using var ms = new MemoryStream();
        using (var gs = new GZipStream(ms, CompressionMode.Compress))
            gs.Write(bytes, 0, bytes.Length);

        return Convert.ToBase64String(ms.ToArray());
    }

    public static string DecompressString(string s)
    {
        // 使用者是從 wiki／Discord 貼過來的，前後常帶換行。
        // （尾端空白其實無所謂 —— Convert.FromBase64String 本來就忽略空白字元 ——
        //  但**開頭**的空白會讓下面的 StartsWith 對不上，變成「無效的匯入資料」。）
        s = s.Trim();

        if (!ExportPrefixes.Any(s.StartsWith))
            throw new ApplicationException(UIStrings.DecompressString_Invalid_Import);

        var prefix = ExportPrefixes.First(s.StartsWith);
        var data = Convert.FromBase64String(s[prefix.Length..]);

        // 🔴 Brotli 串流沒有 gzip 的 ISIZE trailer，所以**不能**走下面那條
        // 「讀末四位元組當解壓後長度」的路徑（見 ExportPrefixV7 的註解），這裡用不依賴長度的串流複製。
        if (BrotliExportPrefixes.Contains(prefix))
        {
            using var brotliInput = new MemoryStream(data);
            using var brotli = new BrotliStream(brotliInput, CompressionMode.Decompress);
            using var brotliOutput = new MemoryStream();
            brotli.CopyTo(brotliOutput);
            return Encoding.UTF8.GetString(brotliOutput.ToArray());
        }

        var lengthBuffer = new byte[4];
        Array.Copy(data, data.Length - 4, lengthBuffer, 0, 4);
        var uncompressedSize = BitConverter.ToInt32(lengthBuffer, 0);

        var buffer = new byte[uncompressedSize];
        using (var ms = new MemoryStream(data))
        {
            using var gzip = new GZipStream(ms, CompressionMode.Decompress);
            var totalRead = 0;
            while (totalRead < uncompressedSize)
            {
                var read = gzip.Read(buffer, totalRead, uncompressedSize - totalRead);
                if (read == 0)
                    break;
                totalRead += read;
            }
        }

        return Encoding.UTF8.GetString(buffer);
    }

    public static string DecompressBase64(string base64)
    {
        try
        {
            var bytes = Convert.FromBase64String(base64);
            using var compressedStream = new MemoryStream(bytes);
            using var zipStream = new GZipStream(compressedStream, CompressionMode.Decompress);
            using var resultStream = new MemoryStream();
            zipStream.CopyTo(resultStream);
            bytes = resultStream.ToArray();
            return Encoding.UTF8.GetString(bytes, 1, bytes.Length - 1);
        }
        catch (Exception e)
        {
            Service.PluginLog.Error(@$"Failed to DecompressBase64: {e.Message}");
            return "";
        }
    }

    private static CustomPresetConfig? ConvertOldPreset(BaitPresetConfig? preset)
    {
        if (preset == null)
            return null;

        var filteredBaits = new List<HookConfig>();
        var filteredMooch = new List<HookConfig>();
        foreach (var old in preset.ListOfBaits)
        {
            var matchingBait = GameRes.Baits.FirstOrDefault(b => b.Name == old.BaitName);
            var matchingFish = GameRes.Fishes.FirstOrDefault(f => f.Name == old.BaitName);

            if (matchingBait != null)
            {
                var newOne = new HookConfig(matchingBait);
                SetFieldNewClass(newOne, old);
                filteredBaits.Add(newOne);
            }
            else if (matchingFish != null)
            {
                var newOne = new HookConfig(matchingFish);
                SetFieldNewClass(newOne, old);
                filteredMooch.Add(newOne);
            }
        }

        CustomPresetConfig newPreset = new(@$"[Old Version] {preset.PresetName}");
        newPreset.ListOfBaits = filteredBaits;
        newPreset.ListOfMooch = filteredMooch;
        return newPreset;
    }

    private static CustomPresetConfig? ConvertOldPresetV3(OldPresetConfig? old)
    {
        if (old == null)
            return null;

        var newPreset = new CustomPresetConfig(old.PresetName);

        Service.PrintDebug($"Converting v3 to v4: {old.PresetName}");
        foreach (var bait in old.ListOfBaits)
        {
            bait.ConvertV3ToV4();

            var newBait = new HookConfig(bait.BaitFish);

            newBait.Enabled = bait.Enabled;
            newBait.NormalHook = bait.NormalHook;
            newBait.IntuitionHook = bait.IntuitionHook;
            newBait.IntuitionHook.UseCustomStatusHook = bait.UseCustomIntuitionHook;

            newPreset.AddItem(newBait);
        }

        foreach (var mooch in old.ListOfMooch)
        {
            mooch.ConvertV3ToV4();
            var newMooch = new HookConfig(mooch.BaitFish);

            newMooch.Enabled = mooch.Enabled;
            newMooch.NormalHook = mooch.NormalHook;
            newMooch.IntuitionHook = mooch.IntuitionHook;
            newMooch.IntuitionHook.UseCustomStatusHook = mooch.UseCustomIntuitionHook;

            newPreset.AddItem(newMooch);
        }

        newPreset.ListOfFish = old.ListOfFish;
        newPreset.ExtraCfg = old.ExtraCfg;
        newPreset.AutoCastsCfg = old.AutoCastsCfg;

        return newPreset;
    }
}