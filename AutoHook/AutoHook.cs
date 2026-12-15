using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using AutoHook.Configurations;
using AutoHook.Fishing;
using AutoHook.Fishing.Ocean;
using AutoHook.IPC;
using AutoHook.Resources.Localization;
using AutoHook.SeFunctions;
using AutoHook.Spearfishing;
using AutoHook.Utils;
using Dalamud.Game.Command;
using Dalamud.Plugin;
using ECommons;
using ECommons.Automation.NeoTaskManager;
using PunishLib;

namespace AutoHook;

public class AutoHook : IDalamudPlugin
{
    public string Name => UIStrings.AutoHook;

    internal static AutoHook Plugin = null!;

    //todo: - Spearfishing rework
    private const string CmdAhCfg = "/ahcfg";
    private const string CmdAh = "/autohook";
    private const string CmdAhOn = "/ahon";
    private const string CmdAhOff = "/ahoff";
    private const string CmdAhtg = "/ahtg";
    private const string CmdAhPreset = "/ahpreset";
    private const string CmdAhStart = "/ahstart";
    private const string CmdAhBait = "/ahbait";
    private const string CmdBait = "/bait";
    private const string CmdAgPreset = "/agpreset";
    private const string CmdAhOcean = "/ahocean";

    private static readonly Dictionary<string, string> CommandHelp = new()
    {
        { CmdAhOff, UIStrings.Disables_AutoHook },
        { CmdAhOn, UIStrings.Enables_AutoHook },
        { CmdAhCfg, UIStrings.Opens_Config_Window },
        { CmdAh, UIStrings.Opens_Config_Window },
        { CmdAhtg, UIStrings.Toggles_AutoHook_On_Off },
        { CmdAhPreset, UIStrings.Set_preset_command },
        { CmdAhStart, UIStrings.Starts_AutoHook },
        { CmdAhBait, UIStrings.SwitchFishBait },
        { CmdBait, UIStrings.SwitchFishBait },
        { CmdAgPreset, UIStrings.Set_agpreset_command },
        { CmdAhOcean, @"出海垂釣整趟自動化：/ahocean start 開始、/ahocean stop 停止（每趟都要手動開始）" }
    };

    private static PluginUi _pluginUi = null!;

    private static AutoGig _autoGig = null!;

    private readonly WeatherWatcher _weatherWatcher;

    public readonly FishingManager HookManager;

    public AutoHookIPC AutoHookIpc;

    internal readonly OceanTrip OceanTrip;

    public AutoHook(IDalamudPluginInterface pluginInterface)
    {
        ECommonsMain.Init(pluginInterface, this, Module.DalamudReflector, Module.ObjectFunctions);
        Service.Initialize(pluginInterface);

        // 🔴 聊天輸出一律先排進 ChatQueue，由這裡註冊的每幀排乾送出。
        //    註冊要早於任何一則訊息（本建構子底下的 Loc.ReportEmptyResourceKeys 等等）。
        ChatQueue.Initialize();

        PunishLibMain.Init(pluginInterface, "AutoHook",
            new AboutPlugin()
            {
                Developer = "InitialDet",
                IconPath = LocalIconPath(pluginInterface)
            });
        Plugin = this;
        Service.BaitManager = new BaitManager();
        Service.TugType = new SeTugType(Service.SigScanner);
        Service.PluginInterface.UiBuilder.Draw += Service.WindowSystem.Draw;
        Service.PluginInterface.UiBuilder.OpenConfigUi += OnOpenConfigUi;
        Service.Language = Service.ClientState.ClientLanguage;

        GameRes.Initialize();

        ConfigSaveQueue.Initialize();
        Service.Configuration = Configuration.Load();
        UIStrings.Culture = new CultureInfo(Service.Configuration.CurrentLanguage);

        // 資源檔裡「鍵存在但值是空字串」的條目，在被畫出來的那一刻會讓遊戲當場崩潰
        // （空字串 → ImU8String 零長度 → 原生邊界拿到空指標 → igFindRenderedTextEnd 從位址 0 開始掃）。
        // 在被踩到之前先列出來，寫 Information 讓使用者回報得出來。
        Loc.ReportEmptyResourceKeys();

        _pluginUi = new PluginUi();
        _autoGig = new AutoGig();

        foreach (var (command, help) in CommandHelp)
        {
            Service.Commands.AddHandler(command, new CommandInfo(OnCommand)
            {
                HelpMessage = help
            });
        }
        
        HookManager = new FishingManager();
        OceanTrip = new OceanTrip();

        // 「前一個時段的天氣」問不到遊戲（負 offset 會靜默算錯、API13 沒有 GetPreviousWeather），
        // 只能趁它還是「目前時段」的時候抄下來。每幀先比一次 TickCount64 就返回，
        // 真正的取樣最多 5 秒一次。
        _weatherWatcher = new WeatherWatcher();

        // IPC 端點最後才註冊：之前任何一步擲例外都不會留下半建好的端點給別的插件呼叫。
        AutoHookIpc = new AutoHookIPC();

#if (DEBUG)
        OnOpenConfigUi();
#endif
    }

    /// <summary>
    /// 出貨包裡的 images/Fishy.png（外觀與外掛庫圖示相同）；不存在時回 null（關於分頁沿用 manifest 的 IconUrl）。
    /// 路徑字串與設定視窗左側 logo 的相同，兩處共用同一份貼圖快取。
    /// </summary>
    private static string? LocalIconPath(IDalamudPluginInterface pluginInterface)
    {
        var dir = pluginInterface.AssemblyLocation.DirectoryName;
        if (dir is null) return null;
        var path = System.IO.Path.Combine(dir, "images/Fishy.png");
        return System.IO.File.Exists(path) ? path : null;
    }

    private void OnCommand(string command, string args)
    {
        switch (command.Trim())
        {
            case CmdAhCfg:
            case CmdAh:
                OnOpenConfigUi();
                break;
            // 這四個 case 都是使用者親自下的指令 ⇒ 丟掉別的外掛借走開關時記下的 IPC 覆寫，
            // 他的值重新成為權威（見 IpcConfigOverrides）。
            case CmdAhOn:
                ChatQueue.Print(UIStrings.AutoHook_Enabled);
                IpcConfigOverrides.Clear(IpcConfigOverrides.PluginEnabledKey);
                Service.Configuration.PluginEnabled = true;
                break;
            case CmdAhOff:
                ChatQueue.Print(UIStrings.AutoHook_Disabled);
                IpcConfigOverrides.Clear(IpcConfigOverrides.PluginEnabledKey);
                Service.Configuration.PluginEnabled = false;
                break;
            case CmdAhtg when Service.Configuration.PluginEnabled:
                ChatQueue.Print(UIStrings.AutoHook_Disabled);
                IpcConfigOverrides.Clear(IpcConfigOverrides.PluginEnabledKey);
                Service.Configuration.PluginEnabled = false;
                break;
            case CmdAhtg:
                ChatQueue.Print(UIStrings.AutoHook_Enabled);
                IpcConfigOverrides.Clear(IpcConfigOverrides.PluginEnabledKey);
                Service.Configuration.PluginEnabled = true;
                break;
            case CmdAhPreset:
                SetPreset(args);
                break;
            case CmdAhStart:
                HookManager.StartFishing();
                break;
            case CmdBait:
            case CmdAhBait:
                SwapBait(args);
                break;
            case CmdAgPreset:
                SetGigPreset(args);
                break;
            case CmdAhOcean:
                OnOceanCommand(args);
                break;
        }
    }

    private void OnOceanCommand(string args)
    {
        switch (args.Trim().ToLowerInvariant())
        {
            case @"start":
                OceanTrip.RequestStart();
                break;
            case @"stop":
                OceanTrip.RequestStop(@"你下了 /ahocean stop");
                break;
            default:
                ChatQueue.Print(@$"[AutoHook] 出海垂釣：{(OceanTrip.Phase == OceanTripPhase.Idle ? @"沒有在執行" : @"執行中")}。用法：/ahocean start｜/ahocean stop");
                break;
        }
    }

    private static void SwapBait(string args)
    {
        if (string.IsNullOrWhiteSpace(args))
        {
            ChatQueue.Print(@"[AutoHook] 用法：/bait <釣餌名稱或道具 ID>（/ahbait 相同）");
            return;
        }

        var bait = GameRes.Baits.FirstOrDefault(f => f.Name.ToLower() == args.ToLower() || f.Id.ToString() == args);
        if (bait == null)
        {
            ChatQueue.Print(@$"[AutoHook] 找不到釣餌「{args}」：請輸入完整的釣餌名稱或道具 ID。");
            return;
        }

        // 成功與已裝備不印：遊戲自己會顯示換餌結果，巨集反覆下 /bait 時也不洗版。
        // Unavailable 也不印：BaitManager 已印過節流的停用說明，這裡再印就是同一件事兩則。
        var reason = Service.BaitManager.ChangeBait((uint)bait.Id) switch
        {
            BaitManager.ChangeBaitReturn.Success or BaitManager.ChangeBaitReturn.AlreadyEquipped
                or BaitManager.ChangeBaitReturn.Unavailable => null,
            BaitManager.ChangeBaitReturn.NotInInventory => @"背包裡沒有這個釣餌（換區／傳送途中也會讀成沒有，請稍後再試）。",
            BaitManager.ChangeBaitReturn.InvalidBait => @"這個道具不是可以使用的釣餌。",
            _ => @"遊戲沒有接受換餌指令，可能是目前的狀態不能更換釣餌（例如拋竿中）。",
        };

        if (reason != null)
            ChatQueue.Print(@$"[AutoHook] 沒有換成「{bait.Name}」：{reason}");
    }

    private static void SetPreset(string presetName)
    {
        var preset = Service.Configuration.HookPresets.CustomPresets.FirstOrDefault(x => x.PresetName == presetName);
        if (preset == null)
        {
            ChatQueue.Print(UIStrings.Preset_not_found);
            return;
        }

        Service.Save();
        Service.Configuration.HookPresets.SelectedPreset = preset;
        ChatQueue.Print(@$"{UIStrings.Preset_set_to_} {preset.PresetName}");
        Service.Save();
    }

    private static void SetGigPreset(string presetName)
    {
        var preset = Service.Configuration.AutoGigConfig.Presets.FirstOrDefault(x => x.PresetName == presetName);
        if (preset == null)
        {
            ChatQueue.Print(UIStrings.Preset_not_found);
            ChatQueue.Print(presetName);
            return;
        }

        Service.Save();
        Service.Configuration.AutoGigConfig.SelectedPreset = preset;
        ChatQueue.Print(@$"{UIStrings.Gig_preset_set_to_} {preset.PresetName}");
        Service.Save();
    }

    public void Dispose()
    {
        _weatherWatcher.Dispose();
        WikiPresets.Shutdown();
        _pluginUi.Dispose();
        _autoGig.Dispose();
        OceanTrip.Dispose();
        HookManager.Dispose();
        Service.Save();
        ConfigSaveQueue.Shutdown();
        Service.PluginInterface.UiBuilder.Draw -= Service.WindowSystem.Draw;
        Service.PluginInterface.UiBuilder.OpenConfigUi -= OnOpenConfigUi;

        foreach (var (command, _) in CommandHelp)
        {
            Service.Commands.RemoveHandler(command);
        }

        // 🔴 租約表是靜態的，外掛重載後不清掉的話舊租約會活到逾時為止，
        //    而新的實例根本不知道那些持有者是誰。
        PluginEnabledLeases.ReleaseAll(@"AutoHook 正在卸載");

        // 停止每幀排乾；還在佇列裡的訊息由 Shutdown 自己決定要送出還是丟掉
        //（只有確定在 Framework 執行緒上才送）。
        ChatQueue.Shutdown();

        ECommonsMain.Dispose();
    }

    private static void OnOpenConfigUi() => _pluginUi.Toggle();
}