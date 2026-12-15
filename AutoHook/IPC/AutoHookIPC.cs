using System;
using AutoHook.Classes;
using AutoHook.Configurations;
using System.Collections.Generic;
using System.Linq;
using AutoHook.SeFunctions;
using AutoHook.Utils;
using System.Threading;
using System.Threading.Tasks;
using ECommons.EzIpcManager;

namespace AutoHook.IPC;

public class AutoHookIPC
{
    private Configuration _cfg = Service.Configuration;

    /// <summary>
    /// 匿名 preset／資料夾的名稱前綴。<see cref="DeleteAllAnonymousPresets"/> 靠它辨識該清掉誰，
    /// 所以**凡是由 IPC 建出來的東西都必須帶上它**，否則會永遠留在使用者的設定檔裡。
    /// </summary>
    private const string AnonPrefix = "anon_";

    /// <summary>
    /// <see cref="CreateAndSelectAnonymousFolder"/> 的合約版本，給呼叫端做能力探測用
    /// （形狀比照 AutoRetainer 的 <c>GetRetainerItemRetrieveApiVersion</c>）。
    /// <br/>🔴 <b>改變回傳語意或參數時一定要加號</b>——呼叫端是拿它決定「這個功能能不能用」的。
    /// </summary>
    private const int FolderImportApiVersion = 1;

    public AutoHookIPC()
    {
        EzIPC.Init(this, "AutoHook");
    }

    /// <summary>
    /// 資料夾匯入 IPC 的合約版本。**沒有這個 IPC 的舊版 AutoHook**：呼叫端帶
    /// <c>SafeWrapper.AnyException</c> 時例外會被吞掉並回傳 <c>default(int)</c> ＝ <b>0</b>，
    /// 所以 <b>0 一律代表「這版沒有這個功能」</b>，版本號從 1 起跳刻意不使用 0。
    /// </summary>
    [EzIPC]
    public int GetFolderImportApiVersion() => FolderImportApiVersion;

    /// <summary>
    /// 匯入 preset 能執行到哪一級（給呼叫端判斷「上游新版匯出的功能有沒有作用」）。0＝沒有這個 IPC 的舊版。
    /// 1＝技能條件、規則（Triggers）、熟練妙招、游動餌、換餌條件、MoochAvailableCD／IntuitionActiveCD。
    /// </summary>
    /// <remarks>🔴 加了新的可執行功能就加號；回傳型別維持 int（跨插件 IPC 不可同名改型別）。</remarks>
    [EzIPC]
    public int GetPresetFeatureLevel() => PresetFeatureLevel;

    private const int PresetFeatureLevel = 1;

    /// <summary>
    /// 這份匯出字串裡本插件吃不下的設定（匯入會成功，但這些行為不會發生）。空清單＝全部支援。
    /// 純讀字串，不碰設定、不必在 Framework 執行緒。
    /// </summary>
    [EzIPC]
    public List<string> GetUnsupportedPresetFeatures(string export) => PresetFeatureAudit.Audit(export);

    /// <summary>
    /// 讀取目前的啟用狀態。與 <see cref="SetPluginState"/> 讀寫同一個欄位（<c>Configuration.PluginEnabled</c>）。
    /// 回的是欄位值：別的插件借用中時回借用的值，不是使用者自己的值（後者只在存檔與 (IPC) 標記看得到）。
    /// </summary>
    /// <remarks>
    /// 🔴 <b>回傳型別必須維持 <c>bool</c></b>——消費端（Questionable 的 <c>External/AutoHookIpc.cs</c>）
    /// 宣告的是 <c>Func&lt;bool&gt;</c>。端點型別對不上時 Dalamud 擲的是 <c>IpcTypeMismatchError</c>，
    /// 而消費端常帶的 <c>SafeWrapper.IPCException</c> <b>只攔 <c>IpcNotReadyError</c></b>，攔不住型別不合，
    /// 會變成每次呼叫都擲例外。要改形狀請<b>開新端點名</b>，不要同名改型別。
    /// </remarks>
    [EzIPC]
    public bool GetPluginState() => _cfg.PluginEnabled;

    /// <summary>
    /// 借走使用者的「啟用 AutoHook」開關：<b>只改執行期的值，不寫進使用者的設定檔</b>。
    /// </summary>
    /// <remarks>
    /// 🔴 <b>刻意不呼叫 <c>Service.Save()</c></b>：借用端各自拍快照、各自還原，立刻存檔的話留在磁碟上的是
    /// <b>最後一個還原者的快照</b>，不是使用者本來的選擇（見 <see cref="IpcConfigOverrides"/>）。
    /// ⚠️ 改的仍然是同一個欄位，只是存檔時會換回使用者自己的值 ⇒ <b>借來的值不留到下次開遊戲</b>。
    /// <br/>📌 真的需要「永久寫進設定檔」的舊語意，請改用
    /// <see cref="SetPluginStatePersistent"/>（<b>新名字</b>，不是同名改語意：
    /// 端點不存在時呼叫端攔得住 <c>IpcNotReadyError</c>，會乾淨落回 fail-safe）。
    /// </remarks>
    [EzIPC]
    public void SetPluginState(bool state)
    {
        
        IpcConfigOverrides.Set(ref _cfg.PluginEnabled, state, IpcConfigOverrides.PluginEnabledKey);
    }

    /// <summary>
    /// 寫入使用者的「啟用 AutoHook」開關並<b>存進設定檔</b>（<see cref="SetPluginState"/> 的舊語意）。
    /// </summary>
    /// <remarks>
    /// 📌 存在的理由：使用者寫巨集（SomethingNeedDoing）呼叫時可能就是要它留到下次開遊戲，
    /// 而 <see cref="SetPluginState"/> 不持久。
    /// <br/>🔴 <b>刻意用新名字，不是同名改語意</b>：舊名字改語意的話呼叫端完全看不出差別；
    /// 新名字在舊版 AutoHook 上不存在，呼叫端會收到 <c>IpcNotReadyError</c> 並落回 fail-safe。
    /// <br/>⚠️ <b>不要拿它做「借用」</b>——借用端請一律用 <see cref="SetPluginState"/>，
    /// 否則又會回到「互相覆蓋、把別人的快照寫死在使用者設定檔裡」的老問題。
    /// </remarks>
    [EzIPC]
    public void SetPluginStatePersistent(bool state)
        => ForwardToFramework(nameof(SetPluginStatePersistent), () => SetPluginStatePersistentCore(state));

    /// <summary>
    /// <see cref="SetPluginStatePersistent"/> 的實體。<b>只在 Framework 執行緒上呼叫</b>
    /// （<c>Service.Save()</c> 會把整份設定序列化一次，等於從頭到尾走訪每一個 <c>List</c>）。
    /// </summary>
    private void SetPluginStatePersistentCore(bool state)
    {
        // 明確要求持久化 ⇒ 這就是新的權威值，丟掉任何借用中的覆寫。
        IpcConfigOverrides.Clear(IpcConfigOverrides.PluginEnabledKey);
        _cfg.PluginEnabled = state;
        Service.Save();
    }

    /// <summary>
    /// 借走「啟用自動魚叉」開關：<b>只改執行期的值，不寫進使用者的設定檔</b>。
    /// </summary>
    /// <remarks>與 <see cref="SetPluginState"/> 完全同一個形狀與理由。</remarks>
    [EzIPC]
    public void SetAutoGigState(bool state)
    {
        IpcConfigOverrides.Set(ref _cfg.AutoGigConfig.AutoGigEnabled, state,
            IpcConfigOverrides.AutoGigEnabledKey);
    }

    /// <summary>讀「啟用自動魚叉」的欄位值；別的插件借用中時回借用的值，語意同 <see cref="GetAutoStartFishing"/>。</summary>
    [EzIPC]
    public bool GetAutoGigState() => _cfg.AutoGigConfig.AutoGigEnabled;

    /// <summary>
    /// 讀取「沒在釣魚時自動拋竿」的開關（<see cref="Configuration.AutoStartFishing"/>）。
    /// </summary>
    /// <remarks>
    /// ⚠️ 消費端（Questionable 的 <c>External/AutoHookIpc.cs</c>）宣告的是 <c>Func&lt;bool&gt;</c> 訂閱。
    /// <br/>🔴 回傳型別必須維持 <c>bool</c>，理由同 <see cref="GetPluginState"/>。
    /// <br/>📌 這裡回的是<b>欄位本身</b>，與 <see cref="GetPluginState"/> 一致：別的插件借用中時回的是借用的值。
    /// 呼叫端拿它當「事後要還原成什麼」的快照時要知道這點；要使用者自己的值得另開新端點名，不改這支的語意。
    /// </remarks>
    [EzIPC]
    public bool GetAutoStartFishing() => _cfg.AutoStartFishing;

    /// <summary>
    /// 借走「沒在釣魚時自動拋竿」的開關：<b>只改執行期的值，不寫進使用者的設定檔</b>。
    /// </summary>
    /// <remarks>與 <see cref="SetPluginState"/> 完全同一個形狀與理由（見 <see cref="IpcConfigOverrides"/>）。</remarks>
    [EzIPC]
    public void SetAutoStartFishing(bool state)
    {
        IpcConfigOverrides.Set(ref _cfg.AutoStartFishing, state, IpcConfigOverrides.AutoStartFishingKey);
    }

    [EzIPC]
    public void SetPreset(string preset)
        => ForwardToFramework(nameof(SetPreset), () => SetPresetCore(preset));

    /// <summary><see cref="SetPreset"/> 的實體。<b>只在 Framework 執行緒上呼叫。</b></summary>
    private void SetPresetCore(string preset)
    {
        Service.Save();
        var found = _cfg.HookPresets.CustomPresets.FirstOrDefault(x => x.PresetName == preset);
        _cfg.HookPresets.SelectedPreset = found;
        Service.Save();

        // 要使用者回報的診斷：找不到時選取被清空、退回預設 preset，呼叫端看不到。
        if (found == null)
            Service.PluginLog.Information(@$"[IPC] SetPreset：找不到名為「{preset}」的 preset，已改用預設 preset。");
    }

    // 🔴 [EzIPC] 不能漏：消費端（ICE 的 IPC/AutoHookIPC.cs）帶的是 SafeWrapper.AnyException，
    //    端點沒註冊時呼叫只會被吞掉、回傳 default —— 完全靜默。
    [EzIPC]
    public void SetPresetAutogig(string preset)
        => ForwardToFramework(nameof(SetPresetAutogig), () => SetPresetAutogigCore(preset));

    /// <summary><see cref="SetPresetAutogig"/> 的實體。<b>只在 Framework 執行緒上呼叫。</b></summary>
    private void SetPresetAutogigCore(string preset)
    {
        Service.Save();
        _cfg.AutoGigConfig.SelectedPreset =
            _cfg.AutoGigConfig.Presets.FirstOrDefault(x => x.PresetName == preset);
        Service.Save();
    }

    /// <summary>目前選取的魚叉 preset 名稱；沒選回空字串，逾時回 <see langword="null"/>（＝不知道，呼叫端不要拿去還原）。</summary>
    [EzIPC]
    public string? GetSelectedGigPresetName()
        => ForwardToFramework<string?>(nameof(GetSelectedGigPresetName),
            () => _cfg.AutoGigConfig.SelectedPreset?.PresetName ?? string.Empty, null);

    /// <summary>
    /// 用這些道具 id 裡的魚叉魚（<c>fish_list.json</c> 的 <c>IsSpearFish</c>）建一個匿名魚叉 preset 並選取。
    /// 刺魚點篩選由 <c>AutoGig</c> 依目標的 GatheringPoint 列號自己做，呼叫端只給道具 id。
    /// </summary>
    /// <returns>preset 名稱（<c>anon_gig_</c> 開頭、不重複）；一條可用的魚都沒有、逾時或失敗回空字串，不擲例外。</returns>
    /// <remarks>收尾請用 <see cref="DeleteAnonymousGigPreset"/> 刪自己建的那一個；沒收尾就會留在使用者的設定檔裡。</remarks>
    [EzIPC]
    public string CreateAndSelectAnonymousGigPreset(uint[] itemIds)
        => ForwardToFramework(nameof(CreateAndSelectAnonymousGigPreset),
            () => CreateAndSelectAnonymousGigPresetCore(itemIds), string.Empty);

    /// <summary><see cref="CreateAndSelectAnonymousGigPreset"/> 的實體。<b>只在 Framework 執行緒上呼叫。</b></summary>
    private string CreateAndSelectAnonymousGigPresetCore(uint[]? itemIds)
    {
        try
        {
            var requested = (itemIds ?? Array.Empty<uint>()).Distinct().ToList();
            var gigs = new List<BaseGig>();
            var unknown = new List<uint>();
            foreach (var id in requested)
            {
                var fish = GameRes.ImportedFishes.FirstOrDefault(f => f.IsSpearFish && f.ItemId == id);
                if (fish == null)
                    unknown.Add(id);
                else
                    gigs.Add(new BaseGig(0) { Fish = fish });
            }

            if (gigs.Count == 0)
            {
                Service.PluginLog.Information(
                    $"[IPC] CreateAndSelectAnonymousGigPreset：{requested.Count} 個道具都不在魚叉魚資料裡（{string.Join(@",", requested)}），沒有建立 preset。");
                return string.Empty;
            }

            var gigCfg = _cfg.AutoGigConfig;
            var name = UniqueName(gigCfg.Presets.Select(p => p.PresetName),
                $"{AnonGigPrefix}{gigs[0].Fish!.Name}{(gigs.Count > 1 ? $" 等 {gigs.Count} 種" : "")}");
            var preset = new AutoGigConfig(name) { Gigs = gigs };

            gigCfg.Presets.Add(preset);
            gigCfg.SelectedPreset = preset;
            Service.Save();

            Service.PluginLog.Information(
                $"[IPC] CreateAndSelectAnonymousGigPreset：已建立並選取「{name}」，魚 {gigs.Count} 種（{string.Join(@",", gigs.Select(g => g.Fish!.ItemId))}）" +
                (unknown.Count > 0 ? $"，不在魚叉魚資料裡而略過 {unknown.Count} 個（{string.Join(@",", unknown)}）" : "") +
                $"；目前 AutoGig 開關＝{gigCfg.AutoGigEnabled}、全部都刺＝{gigCfg.CatchAll}。");
            return name;
        }
        catch (Exception e)
        {
            Service.PluginLog.Error(e, "[IPC] CreateAndSelectAnonymousGigPreset：建立魚叉 preset 失敗");
            return string.Empty;
        }
    }

    /// <summary>
    /// 刪掉<b>一個</b>指定名稱的匿名魚叉 preset；它正被選取時一併清掉選取。
    /// 名稱不帶 <see cref="AnonPrefix"/> 一律不刪（使用者自己的魚叉 preset 永遠碰不到）。
    /// </summary>
    /// <returns>真的刪掉了才回 <see langword="true"/>；找不到、不是匿名、逾時或失敗回 <see langword="false"/>，不擲例外。</returns>
    [EzIPC]
    public bool DeleteAnonymousGigPreset(string name)
        => ForwardToFramework(nameof(DeleteAnonymousGigPreset), () => DeleteAnonymousGigPresetCore(name), false);

    /// <summary><see cref="DeleteAnonymousGigPreset"/> 的實體。<b>只在 Framework 執行緒上呼叫。</b></summary>
    private bool DeleteAnonymousGigPresetCore(string name)
    {
        try
        {
            if (string.IsNullOrEmpty(name) || !name.StartsWith(AnonPrefix, StringComparison.Ordinal))
            {
                Service.PluginLog.Information($"[IPC] DeleteAnonymousGigPreset：「{name}」不是匿名魚叉 preset，不刪。");
                return false;
            }

            var gigCfg = _cfg.AutoGigConfig;
            var preset = gigCfg.Presets.FirstOrDefault(p => p.PresetName == name);
            if (preset == null)
                return false;

            if (gigCfg.SelectedPreset == preset)
                gigCfg.SelectedPreset = null;

            gigCfg.RemovePreset(preset.UniqueId);
            Service.PluginLog.Information($"[IPC] DeleteAnonymousGigPreset：已刪除「{name}」。");
            return true;
        }
        catch (Exception e)
        {
            Service.PluginLog.Error(e, $"[IPC] DeleteAnonymousGigPreset：刪除「{name}」失敗");
            return false;
        }
    }

    private const string AnonGigPrefix = AnonPrefix + "gig_";

    [EzIPC]
    public void CreateAndSelectAnonymousPreset(string preset)
        => ForwardToFramework(nameof(CreateAndSelectAnonymousPreset),
            () => CreateAndSelectAnonymousPresetCore(preset));

    /// <summary><see cref="CreateAndSelectAnonymousPreset"/> 的實體。<b>只在 Framework 執行緒上呼叫。</b></summary>
    private void CreateAndSelectAnonymousPresetCore(string preset)
    {
        var _import = Configuration.ImportPreset(preset);
        if (_import == null)
        {
            // 要使用者回報的診斷：呼叫端拿不到回傳值，這裡是唯一看得到「沒匯進去」的地方。
            Service.PluginLog.Information(@"[IPC] CreateAndSelectAnonymousPreset：字串解出來是空的，沒有匯入任何 preset。");
            return;
        }

        LogUnsupportedFeatures(@"CreateAndSelectAnonymousPreset", _import.PresetName, preset);
        var name = $"anon_{_import.PresetName}";
        _import.RenamePreset(name);
        Service.Save();
        _cfg.HookPresets.AddNewPreset(_import);
        _cfg.HookPresets.SelectedPreset =
            _cfg.HookPresets.CustomPresets.FirstOrDefault(x => x.PresetName == name);
        Service.Save();
    }

    /// <summary>
    /// 匯入一整包 <c>AHFOLDER_</c>／<c>AHFOLDER2_</c> 資料夾匯出，全部掛成匿名 preset，
    /// 並選取<b>第一筆</b>當進入點。
    /// </summary>
    /// <remarks>
    /// 🔴 <b>不是「逐筆丟給 <see cref="CreateAndSelectAnonymousPreset"/>」</b>（那樣只有最後一筆生效）：資料夾裡的多筆 preset
    /// 是一台<b>狀態機</b>，彼此用 <c>PresetToSwap</c>（<b>比對名稱字串</b>）互指 ⇒ 全部裝進去、只選進入點，之後由 AutoHook 自己換。
    /// <br/>🔴 <b>改名與轉指必須成對做</b>：匿名 preset 一律加 <see cref="AnonPrefix"/> 前綴（否則清不掉），
    /// 而 <c>PresetToSwap</c> 存的是改名前的字串 ⇒ 先轉指、再改名。指向資料夾<b>以外</b>的名稱一律不動。
    /// <br/>⚠️ preset 用 <c>CustomPresets.Add</c> 直接掛上去，<b>不走 <c>AddNewPreset</c></b>：後者會重新配發
    /// <c>UniqueId</c>，讓 <c>ImportFolder</c> 收好的 <c>PresetFolder.PresetIds</c> 全部對不上。
    /// </remarks>
    /// <returns>
    /// 實際掛上去的 preset 名稱（改名後），順序同資料夾；<b>第一筆就是被選取的那筆</b>。
    /// 匯入失敗（字串不是資料夾格式／解不開／空資料夾）回傳<b>空清單</b>。
    /// <br/>📌 呼叫端若收到 <c>null</c>，那不是這個函式回的——代表這版 AutoHook 根本沒有這個
    /// IPC，例外被呼叫端的 SafeWrapper 吞掉了。兩者要分開處理。
    /// </returns>
    [EzIPC]
    public List<string> CreateAndSelectAnonymousFolder(string folderExport)
        => ForwardToFramework(
            nameof(CreateAndSelectAnonymousFolder),
            () => CreateAndSelectAnonymousFolderCore(folderExport),
            new List<string>());

    /// <summary>
    /// <see cref="CreateAndSelectAnonymousFolder"/> 的實體。<b>只在 Framework 執行緒上呼叫。</b>
    /// </summary>
    /// <remarks>
    /// 📌 轉送逾時的回傳值刻意用<b>空清單</b>，與「匯入失敗」同一個值——呼叫端本來就要處理它，
    /// 不必為了逾時再多認一種回傳。
    /// </remarks>
    private List<string> CreateAndSelectAnonymousFolderCore(string folderExport)
    {
        var empty = new List<string>();

        var imported = Configuration.ImportFolder(folderExport);
        if (imported == null)
        {
            // 要使用者回報的診斷。
            Service.PluginLog.Information(
                "[IPC] CreateAndSelectAnonymousFolder：傳進來的字串不是可用的資料夾匯出" +
                "（需要 AHFOLDER_ 或 AHFOLDER2_ 前綴），沒有匯入任何 preset。");
            return empty;
        }

        var folder = imported.Value.Folder;
        var presets = imported.Value.Presets;
        LogUnsupportedFeatures(@"CreateAndSelectAnonymousFolder", folder.FolderName, folderExport);

        if (presets.Count == 0)
        {
            Service.PluginLog.Information(
                $"[IPC] CreateAndSelectAnonymousFolder：資料夾「{folder.FolderName}」解得開，但裡面沒有任何 preset。");
            return empty;
        }

        // ① 先建立「原名 → 匿名」對照表（改名前）。
        var renames = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var preset in presets)
            renames[preset.PresetName] = AnonPrefix + preset.PresetName;

        // ② 先轉指、再改名。順序反過來的話對照表就查不到原名了。
        foreach (var preset in presets)
        {
            RemapSwapTargets(preset, renames);
            preset.PresetName = renames[preset.PresetName];
        }

        // ③ 掛上去。folder.PresetIds 是 ImportFolder 依這些 UniqueId 收好的，這裡不能重配發。
        foreach (var preset in presets)
            _cfg.HookPresets.CustomPresets.Add(preset);

        folder.FolderName = AnonPrefix + folder.FolderName;
        _cfg.HookPresets.Folders.Add(folder);

        // ④ 選取進入點。必須在 Add 之後——SelectedPreset 的 getter 是去 PresetList 裡查 GUID 的。
        _cfg.HookPresets.SelectedPreset = presets[0];
        Service.Save();

        var names = presets.Select(p => p.PresetName).ToList();

        // 進入點判定的旁證：正常的資料夾狀態機裡，進入點是「沒有任何人指向它」的那一筆。
        // 這裡不拿它去改選擇（順序才是上游的意圖），只在對不上時把事實寫進 log，
        // 免得日後換了一份 preset 順序不同的資料夾時，症狀變成「就是不動」而查不出所以然。
        var pointedAt = new HashSet<string>(StringComparer.Ordinal);
        foreach (var preset in presets)
            foreach (var target in EnumerateSwapTargets(preset))
                pointedAt.Add(target);

        if (pointedAt.Contains(names[0]))
        {
            Service.PluginLog.Information(
                $"[IPC] 資料夾「{folder.FolderName}」選取的進入點「{names[0]}」被其他 preset 指向，" +
                "代表它可能不是這台狀態機的起點（本函式一律選第一筆）。若釣魚行為不如預期，這是第一個該看的地方。");
        }

        Service.PluginLog.Information(
            $"[IPC] 資料夾「{folder.FolderName}」已匯入 {names.Count} 個匿名 preset，選取「{names[0]}」為進入點。" +
            $"（其餘 {names.Count - 1} 筆等 PresetToSwap 條件成立時才會換過去。）");

        return names;
    }

    /// <summary>
    /// 把 preset 裡所有指向<b>同一個資料夾內</b>其他 preset 的名稱換成改名後的新名。
    /// 查不到的目標（指向資料夾外、或就是預設值 <c>"-"</c>）原樣保留。
    /// 只收 <see cref="Configuration.ImportFolder"/> 的結果：欄位與清單項目保證不是 null。
    /// </summary>
    private static void RemapSwapTargets(CustomPresetConfig preset, Dictionary<string, string> renames)
    {
        foreach (var fish in preset.ListOfFish)
            fish.PresetToSwap = Remap(fish.PresetToSwap, renames);

        var extra = preset.ExtraCfg;
        extra.PresetToSwapIntuitionGain = Remap(extra.PresetToSwapIntuitionGain, renames);
        extra.PresetToSwapIntuitionLost = Remap(extra.PresetToSwapIntuitionLost, renames);
        extra.PresetToSwapSpectralCurrentGain = Remap(extra.PresetToSwapSpectralCurrentGain, renames);
        extra.PresetToSwapSpectralCurrentLost = Remap(extra.PresetToSwapSpectralCurrentLost, renames);
        extra.PresetToSwapAnglersArt = Remap(extra.PresetToSwapAnglersArt, renames);

        foreach (var trigger in extra.Triggers)
        {
            if (trigger.SwapPreset)
                trigger.PresetToSwap = Remap(trigger.PresetToSwap, renames);
        }
    }

    /// <summary>匯入時把不支援的設定寫一行 Information（要使用者回報的診斷）。</summary>
    private static void LogUnsupportedFeatures(string endpoint, string? name, string export)
    {
        var missing = PresetFeatureAudit.Audit(export);
        if (missing.Count == 0)
            return;

        Service.PluginLog.Information(
            @$"[IPC] {endpoint}：「{name}」有 {missing.Count} 項設定本插件不支援，匯入後不會生效：{string.Join(@"；", missing)}");
    }

    /// <summary>列出 preset 裡所有的換 preset 目標名稱（僅供診斷用，不改任何狀態）。</summary>
    private static IEnumerable<string> EnumerateSwapTargets(CustomPresetConfig preset)
    {
        foreach (var fish in preset.ListOfFish)
            yield return fish.PresetToSwap;

        var extra = preset.ExtraCfg;
        yield return extra.PresetToSwapIntuitionGain;
        yield return extra.PresetToSwapIntuitionLost;
        yield return extra.PresetToSwapSpectralCurrentGain;
        yield return extra.PresetToSwapSpectralCurrentLost;
        yield return extra.PresetToSwapAnglersArt;

        foreach (var trigger in extra.Triggers)
        {
            if (trigger.SwapPreset)
                yield return trigger.PresetToSwap;
        }
    }

    private static string Remap(string target, Dictionary<string, string> renames)
        => renames.TryGetValue(target, out var renamed) ? renamed : target;

    [EzIPC]
    public void ImportAndSelectPreset(string preset)
        => ForwardToFramework(nameof(ImportAndSelectPreset), () => ImportAndSelectPresetCore(preset));

    /// <summary><see cref="ImportAndSelectPreset"/> 的實體。<b>只在 Framework 執行緒上呼叫。</b></summary>
    private void ImportAndSelectPresetCore(string preset)
    {
        var _import = Configuration.ImportPreset(preset);
        if (_import == null) return;
        var name = $"{_import.PresetName}";
        _import.RenamePreset(name);
        
        if (_import is CustomPresetConfig customPreset)
            _cfg.HookPresets.AddNewPreset(customPreset);
        else if (_import is AutoGigConfig gigPreset)
            _cfg.AutoGigConfig.AddNewPreset(gigPreset);

        Service.Save();
    }

    [EzIPC]
    public void DeleteSelectedPreset()
        => ForwardToFramework(nameof(DeleteSelectedPreset), DeleteSelectedPresetCore);

    /// <summary><see cref="DeleteSelectedPreset"/> 的實體。<b>只在 Framework 執行緒上呼叫。</b></summary>
    private void DeleteSelectedPresetCore()
    {
        var selected = _cfg.HookPresets.SelectedPreset;
        if (selected == null) return;
        _cfg.HookPresets.RemovePreset(selected.UniqueId);
        _cfg.HookPresets.SelectedPreset = null;
        Service.Save();
    }

    [EzIPC]
    public void DeleteAllAnonymousPresets()
        => ForwardToFramework(nameof(DeleteAllAnonymousPresets), DeleteAllAnonymousPresetsCore);

    /// <summary><see cref="DeleteAllAnonymousPresets"/> 的實體。<b>只在 Framework 執行緒上呼叫。</b></summary>
    private void DeleteAllAnonymousPresetsCore()
    {
        var removed = _cfg.HookPresets.CustomPresets.RemoveAll(p => p.PresetName.StartsWith(AnonPrefix));

        // 🔴 資料夾也要收。<see cref="CreateAndSelectAnonymousFolder"/> 會建一個 anon_ 前綴的資料夾，
        //    只刪 preset 的話那個（已經空掉的）資料夾會永遠留在使用者的設定檔裡，
        //    而 ICE 是**每接一次釣魚任務就呼叫一次**匯入 —— 那是會累積的。
        //    ⚠️ 只刪 anon_ 前綴的：使用者自己建的資料夾一個都不能碰。
        removed += _cfg.HookPresets.Folders.RemoveAll(f => f.FolderName != null && f.FolderName.StartsWith(AnonPrefix));

        // 沒刪到東西就不存：ICE 每交一個任務（不限釣魚）都會呼叫，整份設定重新序列化一次是數 MB 配置＋數十 ms。
        if (removed > 0)
            Service.Save();
    }

    /// <summary>
    /// 依魚資料（<c>fish_list.json</c>）替這條魚產生一個匿名 preset 並選取，內容與 preset 產生器
    /// （不勾魚眼、不建熟練妙招 preset）相同。
    /// </summary>
    /// <returns>建立的 preset 名稱（帶 <see cref="AnonPrefix"/>、每次不重複）；查不到魚、資料不全、逾時或任何失敗回空字串，不擲例外。</returns>
    /// <remarks>
    /// 收尾請用 <see cref="DeleteAnonymousPreset"/> 只刪自己建的那一個；<see cref="DeleteAllAnonymousPresets"/> 會連別的插件建的一起刪。
    /// 匿名 preset 會跟著設定存檔，沒收尾就會留到下一次有人清匿名 preset 為止。
    /// </remarks>
    [EzIPC]
    public string CreateAndSelectAnonymousPresetForFish(uint itemId, bool timers, bool intuitionPrep)
        => ForwardToFramework(nameof(CreateAndSelectAnonymousPresetForFish),
            () => CreateAndSelectAnonymousPresetForFishCore(itemId, timers, intuitionPrep), string.Empty);

    /// <summary><see cref="CreateAndSelectAnonymousPresetForFish"/> 的實體。<b>只在 Framework 執行緒上呼叫。</b></summary>
    private string CreateAndSelectAnonymousPresetForFishCore(uint itemId, bool timers, bool intuitionPrep)
    {
        try
        {
            var fish = GameRes.ImportedFishes.FirstOrDefault(f => f.ItemId == itemId && !f.IsSpearFish);
            if (fish == null)
            {
                Service.PluginLog.Information(
                    $"[IPC] CreateAndSelectAnonymousPresetForFish：魚資料裡沒有道具 {itemId}（或那是魚叉魚），沒有建立 preset。");
                return string.Empty;
            }

            var missing = FishPresetGenerator.FindMissingData(fish, intuitionPrep);
            if (missing.Count > 0)
            {
                Service.PluginLog.Information(
                    $"[IPC] CreateAndSelectAnonymousPresetForFish：道具 {itemId} 的魚資料不全，沒有建立 preset：{string.Join(@"；", missing)}");
                return string.Empty;
            }

            var mooches = FishPresetGenerator.ResolveMooches(fish);
            var predators = FishPresetGenerator.ResolvePredators(fish);
            var name = UniqueAnonPresetName($"{AnonPrefix}Auto - {fish.Name}");
            var preset = FishPresetGenerator.Build(fish, name, mooches, predators,
                new FishPresetGenerator.Options(timers, intuitionPrep, false));

            _cfg.HookPresets.CustomPresets.Add(preset);
            _cfg.HookPresets.SelectedPreset = preset;
            Service.Save();

            Service.PluginLog.Information(
                $"[IPC] CreateAndSelectAnonymousPresetForFish：已替道具 {itemId} 建立並選取「{name}」" +
                $"（起始釣餌 {fish.InitialBait}、以小釣大 {mooches.Count} 段、前置魚 {predators.Count} 種" +
                $"{(intuitionPrep && predators.Count > 0 ? "（含準備）" : "")}、計時 {(timers ? "開" : "關")}）。");
            return name;
        }
        catch (Exception e)
        {
            Service.PluginLog.Error(e, $"[IPC] CreateAndSelectAnonymousPresetForFish：替道具 {itemId} 建立 preset 失敗");
            return string.Empty;
        }
    }

    private string UniqueAnonPresetName(string baseName)
        => UniqueName(_cfg.HookPresets.CustomPresets.Select(p => p.PresetName), baseName);

    private static string UniqueName(IEnumerable<string> existing, string baseName)
    {
        var taken = existing.ToHashSet(StringComparer.Ordinal);
        if (!taken.Contains(baseName))
            return baseName;

        for (var i = 2; ; i++)
        {
            var candidate = $"{baseName} ({i})";
            if (!taken.Contains(candidate))
                return candidate;
        }
    }

    /// <summary>目前選取的 preset 名稱；沒選（用全域 preset）回空字串，逾時回 <see langword="null"/>（＝不知道，呼叫端不要拿去還原）。</summary>
    [EzIPC]
    public string? GetSelectedPresetName()
        => ForwardToFramework<string?>(nameof(GetSelectedPresetName),
            () => _cfg.HookPresets.SelectedPreset?.PresetName ?? string.Empty, null);

    /// <summary>
    /// 刪掉<b>一個</b>指定名稱的匿名 preset；它正被選取時一併清掉選取（退回全域 preset）。
    /// 名稱不帶 <see cref="AnonPrefix"/> 一律不刪（使用者自己的 preset 永遠碰不到）。
    /// </summary>
    /// <returns>真的刪掉了才回 <see langword="true"/>；找不到、不是匿名、逾時或失敗回 <see langword="false"/>，不擲例外。</returns>
    [EzIPC]
    public bool DeleteAnonymousPreset(string name)
        => ForwardToFramework(nameof(DeleteAnonymousPreset), () => DeleteAnonymousPresetCore(name), false);

    /// <summary><see cref="DeleteAnonymousPreset"/> 的實體。<b>只在 Framework 執行緒上呼叫。</b></summary>
    private bool DeleteAnonymousPresetCore(string name)
    {
        try
        {
            if (string.IsNullOrEmpty(name) || !name.StartsWith(AnonPrefix, StringComparison.Ordinal))
            {
                Service.PluginLog.Information($"[IPC] DeleteAnonymousPreset：「{name}」不是匿名 preset，不刪。");
                return false;
            }

            var preset = _cfg.HookPresets.CustomPresets.FirstOrDefault(p => p.PresetName == name);
            if (preset == null)
                return false;

            if (_cfg.HookPresets.SelectedPreset == preset)
                _cfg.HookPresets.SelectedPreset = null;

            _cfg.HookPresets.RemovePreset(preset.UniqueId);
            return true;
        }
        catch (Exception e)
        {
            Service.PluginLog.Error(e, $"[IPC] DeleteAnonymousPreset：刪除「{name}」失敗");
            return false;
        }
    }

    /// <summary>
    /// 換餌（依道具 ID）。<b>已經掛著同一個餌時也算成功</b>——呼叫端要的是
    /// 「餌對了沒」，不是「這一次有沒有真的送出換餌指令」。
    /// </summary>
    /// <remarks>
    /// 🔴🔴 <b>只在 Framework 執行緒上做事，不在的話直接回 <see langword="false"/>。</b>
    /// IPC 端點跑在<b>呼叫端的執行緒</b>上，而 <c>BaitManager.ChangeBait</c> 會呼叫遊戲的原生函式、沿路裸解參考
    /// 實例指標；跨執行緒踩下去是 <c>try/catch</c> 攔不到的 AccessViolationException。
    /// <br/>🔑 刻意<b>不</b>用 <c>RunOnFrameworkThread(...).GetAwaiter().GetResult()</c> 阻塞等下一幀：
    /// 那在「Framework 執行緒正好在等這個呼叫端」時是死鎖。回 <see langword="false"/> 是安全方向
    /// （呼叫端的合約本來就允許失敗），而且會留下一行 Information 說明為什麼。
    /// </remarks>
    /// <returns>餌已經是（或已成功要求換成）<paramref name="baitId"/>。</returns>
    [EzIPC]
    public bool SwapBaitById(uint baitId)
    {
        if (!EnsureFrameworkThread(nameof(SwapBaitById)))
            return false;

        return Service.BaitManager.ChangeBait(baitId)
            is BaitManager.ChangeBaitReturn.Success or BaitManager.ChangeBaitReturn.AlreadyEquipped;
    }

    /// <summary>換餌（依名稱或道具 ID 字串）。</summary>
    /// <remarks>
    /// ⚠️ 名稱比對用 <c>OrdinalIgnoreCase</c>，而 <c>BaitFishClass.Name</c> 是從遊戲資料表
    /// 拿的<b>當前語言</b>名稱 ⇒ 台服上要傳繁中名字才會命中。呼叫端手上有 ID 的話，
    /// <b>傳 ID 字串或直接用 <see cref="SwapBaitById"/> 才是可靠的</b>。
    /// <br/>📌 與上游一致：先試著把字串當成 <c>uint</c> ID 解，解得開就走 ID 路徑。
    /// </remarks>
    [EzIPC]
    public bool SwapBait(string baitNameOrId)
    {
        if (string.IsNullOrWhiteSpace(baitNameOrId))
            return false;

        if (uint.TryParse(baitNameOrId, out var parsedId))
            return SwapBaitById(parsedId);

        if (!EnsureFrameworkThread(nameof(SwapBait)))
            return false;

        var bait = GameRes.Baits.FirstOrDefault(
            b => string.Equals(b.Name, baitNameOrId, StringComparison.OrdinalIgnoreCase));

        if (bait == null || bait.Id <= 0)
            return false;

        return Service.BaitManager.ChangeBait((uint)bait.Id)
            is BaitManager.ChangeBaitReturn.Success or BaitManager.ChangeBaitReturn.AlreadyEquipped;
    }

    /// <summary>換泳餌槽位（索引 0、1、2）。</summary>
    /// <remarks>
    /// ⚠️ 索引大於 2、那一格沒有魚、身上有拍擊水面／專一垂釣時不送任何指令、回 <see langword="false"/>；
    /// 已選中那一格回 <see langword="true"/> 不重送。<see langword="true"/> 只代表指令送出，不代表伺服器接受。
    /// 執行緒閘門的理由同 <see cref="SwapBaitById"/>。
    /// </remarks>
    [EzIPC]
    public bool SwapSwimbaitByIndex(byte index)
    {
        if (!EnsureFrameworkThread(nameof(SwapSwimbaitByIndex)))
            return false;

        return Service.BaitManager.ChangeSwimbait(index)
            is BaitManager.ChangeBaitReturn.Success or BaitManager.ChangeBaitReturn.AlreadyEquipped;
    }

    /// <summary>已經回報過「不在 Framework 執行緒」的端點名。同一支只寫一次。</summary>
    private static readonly HashSet<string> OffThreadReported = new(StringComparer.Ordinal);

    /// <summary>只保護 <see cref="OffThreadReported"/>。</summary>
    private static readonly object OffThreadGate = new();

    /// <summary>
    /// 本次呼叫是不是在 Framework 執行緒上。不是的話寫一行 Information 並回 <see langword="false"/>。
    /// </summary>
    /// <remarks>
    /// 🔴 要使用者回報的診斷：這種失敗完全沒有其他徵兆（呼叫端只會看到「換餌一直不成功」）。
    /// 同一支端點只寫一次，不洗版。寫 <c>Service.PluginLog</c>（一次性的執行緒警告不需要占用除錯主控台）。
    /// <br/>🔴 <b>要送到遊戲聊天視窗的訊息一律走 <c>ChatQueue</c></b>，不要直接呼叫 <c>IChatGui.Print</c>。
    /// </remarks>
    private static bool EnsureFrameworkThread(string endpoint)
    {
        if (Service.Framework.IsInFrameworkUpdateThread)
            return true;

        bool first;
        lock (OffThreadGate)
            first = OffThreadReported.Add(endpoint);

        if (first)
            Service.PluginLog.Information(
                $"[IPC] {endpoint} 是從 Framework 以外的執行緒呼叫的，已拒絕並回傳 false。" +
                @"換餌會呼叫遊戲的原生函式，跨執行緒踩下去是 try/catch 攔不到的 AccessViolation。" +
                @"請在 Framework 執行緒（例如 IFramework.RunOnFrameworkThread）上呼叫。" +
                @"這行訊息每支端點只會出現一次。");

        return false;
    }

    // -- 暫停租約（見 Configurations/PluginEnabledLeases.cs）-------------------------
    // 🔑 用法：AcquireSuppression 拿一把 Guid 憑證（拿到就開始壓制，與 YesAlready／AutoRetainer 同形狀）→
    //    每 30 秒 RenewSuppression(憑證) 心跳 → 做完 ReleaseSuppression(憑證)。SetLeasedPluginState 是選配。
    // ⚠️ 租期上限 5 分鐘，續約間隔必須明顯短於租期；逾時自動還原成使用者的值並寫一行 Information 指名是誰。
    // 📌 全部端點回的都是不可為 null 的值型別，失敗回 Guid.Empty / false，永不回 null。

    /// <summary>拿一把預設長度（5 分鐘）的暫停租約。<see cref="Guid.Empty"/>＝沒拿到。</summary>
    /// <param name="owner">租用者名字（慣例是自己的 InternalName）。空白會被拒絕。</param>
    /// <remarks>
    /// 🔴 <b>拿到租約就已經開始壓制</b>（refcount），不需要再呼叫別的端點——
    /// 與 <c>YesAlready.AcquireSuppression</c>／<c>AutoRetainer.AcquireSuppressionFor</c> 同一個形狀。
    /// <see cref="SetLeasedPluginState"/> 是選配（不交回租約但暫時不壓制）。
    /// </remarks>
    [EzIPC]
    public Guid AcquireSuppression(string owner)
        => PluginEnabledLeases.Acquire(owner, PluginEnabledLeases.DefaultLeaseMilliseconds);

    /// <summary>拿一把指定長度的暫停租約（毫秒，夾在 1～300000）。</summary>
    /// <remarks>⚠️ 被夾時會對同一個租用者寫一次 Information，<b>不要假設拿到了要求的時長</b>。</remarks>
    [EzIPC]
    public Guid AcquireSuppressionFor(string owner, int milliseconds)
        => PluginEnabledLeases.Acquire(owner, milliseconds);

    /// <summary>交回一把租約。回 <see langword="false"/>＝這把不存在（已放開或已逾時）。</summary>
    [EzIPC]
    public bool ReleaseSuppression(Guid lease) => PluginEnabledLeases.Release(lease);

    /// <summary>續約（心跳）。回 <see langword="false"/>＝這把已經不在了，<b>必須重新 Acquire</b>。</summary>
    [EzIPC]
    public bool RenewSuppression(Guid lease) => PluginEnabledLeases.Renew(lease);

    /// <summary>續約並換一個時長。</summary>
    [EzIPC]
    public bool RenewSuppressionFor(Guid lease, int milliseconds) => PluginEnabledLeases.Renew(lease, milliseconds);

    /// <summary>
    /// 用這把租約押住啟用開關。<paramref name="enabled"/> 傳 <see langword="false"/>＝
    /// 「我這把要求 AutoHook 停手」；傳 <see langword="true"/>＝「我這把不再要求停手」。
    /// </summary>
    /// <remarks>
    /// 🔴 傳 <see langword="true"/> <b>不是「我要求啟用」</b>——使用者自己在設定頁取消勾選的
    /// 「Enable AutoHook」不會被 IPC 蓋掉。要真的幫使用者打開請用 <see cref="SetPluginState"/>。
    /// </remarks>
    [EzIPC]
    public bool SetLeasedPluginState(Guid lease, bool enabled) => PluginEnabledLeases.SetPluginEnabled(lease, enabled);

    /// <summary>
    /// <b>實際生效</b>的啟用狀態（使用者的值疊上目前的租約）。
    /// 問「AutoHook 現在會不會動」的人要問這支，不是 <see cref="GetPluginState"/>。
    /// </summary>
    /// <remarks>
    /// 🔴 <b>刻意另開新名字而不是改 <see cref="GetPluginState"/> 的語意。</b>
    /// Questionable 的 <c>DoFish</c> 是拿 <c>GetPluginState</c> 當「事後要還原成什麼」的快照
    /// （<c>_wasAutoHookEnabled</c>）；若那支改成回疊加後的值，它在有租約壓著的瞬間拍到 false，
    /// 之後就會把 false 「還」給使用者。這是本檔與 vnavmesh
    /// （那邊 <c>Path.GetMovementAllowed</c> 刻意回疊加後的值）的刻意的差異，<b>不是疏漏</b>。
    /// </remarks>
    [EzIPC]
    public bool GetEffectivePluginState() => _cfg.EffectivePluginEnabled;

    // -- 把「會改動設定」的工作轉送到 Framework 執行緒 ------------------------------

    /// <summary>轉送到 Framework 執行緒時，呼叫端最多等多久（毫秒）。</summary>
    /// <remarks>
    /// 🔴 <b>一定要有逾時。</b>無限等待在「Framework 執行緒正好被這個呼叫端擋住」的情況下就是死結，
    /// 而死結的表現是<b>整個遊戲凍結</b>。寧可讓這一次匯入失敗——呼叫端的合約本來就允許失敗。
    /// </remarks>
    private const int ForwardTimeoutMs = 5000;

    /// <summary>
    /// 把「會改動設定」的工作轉送到 Framework 執行緒上執行，並<b>同步等它做完</b>再回傳。
    /// </summary>
    /// <remarks>
    /// 🔴🔴 <b>為什麼需要它</b>：<c>[EzIPC]</c> 端點跑在<b>呼叫端外掛的執行緒</b>上，而
    /// <c>Configuration.HookPresets.CustomPresets</c>／<c>Folders</c>／<c>SpearFishingPresets.Presets</c>
    /// 都是裸的 <c>List&lt;T&gt;</c>，繪製執行緒每幀迭代、<c>FishingManager</c> 每幀在查；並行 <c>Add</c>／<c>RemoveAll</c>
    /// 的失敗形式不是「少一筆」而是清單本身壞掉。<c>Service.Save()</c>（整份序列化）也算在內。
    /// <para>
    /// 🔑 <b>這裡刻意不用鎖。</b>要保護的清單散在整個外掛（UI、FishingManager、序列化），
    /// 加鎖等於要在每一個讀取點都上鎖，而其中一部分讀取點就在 ImGui 繪製迴圈裡
    /// ——鎖內呼叫 ImGui 是另一條紅線。<b>把寫入端搬到既有的讀取執行緒上</b>才是零改動的解。
    /// </para>
    /// <para>
    /// 📌 <b>已經在 Framework 執行緒上就直接做</b>（從別的外掛的 UI 或 <c>Framework.Update</c> 處理器呼叫進來的
    /// 都走這條）。<c>RunOnFrameworkThread</c> 自己也會就地執行，開頭那個 <c>IsInFrameworkUpdateThread</c>
    /// 檢查是<b>刻意的重複</b>：讓「就地執行」不依賴 Dalamud 內部的實作細節。
    /// </para>
    /// <para>
    /// 🟢 <b>逾時之後那份工作會被取消</b>：工作開頭的 <c>Interlocked.CompareExchange</c>（<c>claim</c>）把
    /// 「宣告開跑」與「檢查有沒有被取消」合成同一個不可分割的動作。
    /// ⚠️ <b>已經開跑的工作取消不掉</b>，所以逾時訊息<b>分開寫</b>：取消成功時「直接重試是安全的」，
    /// 取消不掉時「重試有可能做兩次」。
    /// </para>
    /// </remarks>
    /// <param name="endpoint">端點名，只用在逾時訊息上。</param>
    /// <param name="work">實際要做的事。<b>整段都會在 Framework 執行緒上跑。</b></param>
    /// <param name="onTimeout">逾時或工作被取消時要回傳的值。</param>
    private static T ForwardToFramework<T>(string endpoint, Func<T> work, T onTimeout)
    {
        if (Service.Framework.IsInFrameworkUpdateThread)
            return work();

        // 取消旗標：0＝還沒開始、1＝已經在 Framework 執行緒上開跑（來不及取消）、
        // 2＝逾時那一方先拿到取消權（工作永遠不會跑）。
        var claim = 0;

        var task = Service.Framework.RunOnFrameworkThread(() =>
        {
            // 🔴 工作開頭的取消檢查。CAS 把「宣告開跑」與「檢查有沒有被取消」變成同一個
            //    不可分割的動作 —— 這就是「工作開頭檢查取消旗標」的無競態版本。
            //    刻意不另外帶 CancellationTokenSource：token 單獨使用時，「看旗標」與「開跑」
            //    之間仍有空隙，而且排在佇列裡的 lambda 可能很久之後才跑，沒有安全的 Dispose 時點。
            if (Interlocked.CompareExchange(ref claim, 1, 0) != 0)
                return onTimeout;

            return work();
        });

        // 🔴 刻意用 Task.WaitAny 而不是 task.Wait(逾時)：後者在工作擲例外時會就地把例外包成
        //    AggregateException 丟出來，呼叫端看到的例外型別就變了。
        //    WaitAny 只等「完成」、不看結果，例外統一交給下面的 GetAwaiter().GetResult() 原樣重擲。
        if (Task.WaitAny(new Task[] { task }, ForwardTimeoutMs) < 0)
        {
            // 逾時：先搶下取消權。搶到＝工作一行都還沒跑、之後也永遠不會跑（重試安全）；
            // 搶不到＝它已經在跑了，取消不掉（重試有可能做兩次）。兩種結尾必須分開告訴使用者。
            var cancelled = Interlocked.CompareExchange(ref claim, 2, 0) == 0;

            Service.PluginLog.Information(
                $"[IPC] {endpoint}：等 Framework 執行緒超過 {ForwardTimeoutMs} 毫秒，這一次放棄。" +
                @"通常代表遊戲主執行緒正被擋住；請把呼叫改到 Framework 執行緒上做。" +
                (cancelled
                    ? @"這份工作已經取消，一行都沒有跑到，直接重試是安全的。"
                    : @"這份工作已經開始跑了，取消不掉，之後仍會跑完 —— 直接重試有可能做兩次。"));
            return onTimeout;
        }

        if (task.IsCanceled)
        {
            Service.PluginLog.Information(
                $"[IPC] {endpoint}：轉送到 Framework 執行緒的工作被取消（通常是插件正在卸載），這一次什麼都沒做。");
            return onTimeout;
        }

        // 例外原樣往上拋給呼叫端（不包成 AggregateException）。
        return task.GetAwaiter().GetResult();
    }

    /// <summary>回傳型別是 <c>void</c> 的版本。逾時／取消時什麼都不做。</summary>
    private static void ForwardToFramework(string endpoint, Action work)
        => ForwardToFramework(endpoint, () =>
        {
            work();
            return true;
        }, false);
}