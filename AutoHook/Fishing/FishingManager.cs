using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using AutoHook.Classes;
using AutoHook.Configurations;
using AutoHook.Data;
using AutoHook.Enums;
using AutoHook.Resources.Localization;
using AutoHook.SeFunctions;
using AutoHook.Utils;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using ECommons.Throttlers;
using FFXIVClientStructs.FFXIV.Client.Game;


namespace AutoHook.Fishing;

public partial class FishingManager : IDisposable
{
    // todo: refactor this entire class
    private static readonly FishingPresets Presets = Service.Configuration.HookPresets;

    private double _timeout;
    private readonly Stopwatch _fishingTimer = new();

    private FishingState _lastState = FishingState.NotFishing;
    private FishingSteps _lastStep = 0;

    private BaitFishClass? _lastCatch;

    public static IntuitionStatus IntuitionStatus { get; private set; } = IntuitionStatus.NotActive;

    private SpectralCurrentStatus _spectralCurrentStatus = SpectralCurrentStatus.NotActive;

    private bool _isMooching;

    /// <summary>這一竿用的游動餌（拋竿當下記的魚 id）；一般餌與以小釣大＝null。到下一次拋竿前都用它查規則：拋出後遊戲欄位就不可靠了。</summary>
    private int? _castSwimbaitId;

    /// <summary>
    /// 「體型鎖定」旗標（LogMessage 5565／5569 那兩則三驚嘆號訊息）。
    /// ⚠️ 語意刻意維持原樣：**每拋一竿就在 <see cref="OnBeganFishing"/> 清掉**，
    ///    而且只有 <see cref="LureTarget.Any"/>／<see cref="LureTarget.NotSpecial"/> 時才會因為鎖定訊息而設起來。
    ///    要跨竿保留的是魚影，不是鎖定 —— 見 <see cref="_lureShadowFish"/>。
    /// </summary>
    private bool _lureSuccess;

    /// <summary>
    /// 目前**已觸發且尚未結束**的魚影（null＝沒有魚影）。
    /// 🔴 這個狀態刻意**跨拋竿**：<see cref="_lureSuccess"/> 每一竿都會被重設，只靠它的話魚影還在時釣起
    ///    **別的**魚，下一竿就會重新施放引誘，把已經觸發的魚影最高咬餌權重毀掉。
    /// 🔑 清除時機三個都要（缺一會卡死在「永遠不再引誘」）：①魚影消失訊息（<c>Unknown_70_2</c>）
    ///    ②釣起訊息（<c>Unknown_70_3</c>）③離開釣魚（<see cref="FishingState.Quit"/>／<see cref="FishingState.NotFishing"/>）當兜底。
    /// ⚠️ 「魚影跨竿持續」無法離線證明；假設不成立時（魚影只活一竿）靠①與③兜底，不會卡死。
    /// </summary>
    private BaitFishClass? _lureShadowFish;

    /// <summary>
    /// 「引誘的目的已經達成，不要再放引誘」＝ 體型鎖定（每竿）**或** 魚影已觸發（跨竿）。
    /// 魚影只在引誘目標認魚影時算數（NotSpecial 不算）；目標以施放當下的 preset 為準，換 preset 後跟著變。
    /// </summary>
    private bool LureStopRequested(LureTarget target)
        => _lureSuccess || (_lureShadowFish != null && HookDecisionRules.MatchesLureSuccess(target, false, true));

    /// <summary>記下魚影已觸發。<paramref name="source"/> 會進 log，用來事後判斷是哪條路徑設起來的。</summary>
    private void SetLureShadow(BaitFishClass fish, string source, bool pausesLures)
    {
        var previous = _lureShadowFish;
        _lureShadowFish = fish;

        if (previous != null && previous.Id == fish.Id)
        {
            Service.PrintInfo(
                @$"[魚影] 重複收到出現訊息：{fish.Name} (id {fish.Id})｜來源＝{source}" +
                (pausesLures ? @"（狀態不變，仍暫停引誘）" : @"（狀態不變；引誘目標是大型／小型魚，不暫停引誘）"));
            return;
        }

        var replaced = previous == null ? @"無" : @$"{previous.Name} (id {previous.Id})";
        Service.PrintInfo(
            @$"[魚影] 設定：{fish.Name} (id {fish.Id})｜來源＝{source}｜原本的魚影＝{replaced}" +
            (pausesLures
                ? @"｜在消失/釣起/離開釣魚之前都會暫停施放引誘（跨拋竿）"
                : @"｜引誘目標是大型／小型魚，魚影不暫停引誘（換成認魚影的 preset 才會暫停）"));
    }

    /// <summary>清除魚影狀態。已經是 null 時完全不做事，所以放在每幀路徑上也不會洗版。</summary>
    private void ClearLureShadow(string source)
    {
        var previous = _lureShadowFish;
        if (previous == null)
            return;

        _lureShadowFish = null;
        Service.PrintInfo(@$"[魚影] 清除：{previous.Name} (id {previous.Id})｜來源＝{source}｜恢復施放引誘");
    }

    /// <summary>
    /// 上一次咬鉤的力道，**純量測用**（<see cref="CosmicCatchLog"/>），不參與任何決策。
    /// ⚠️ 一定要在咬鉤當下存起來：<c>UpdateCatch</c> 觸發時魚已經上岸，
    ///    <see cref="SeTugType"/> 那個位址讀到的早就不是這一竿的值了。
    /// </summary>
    private BiteType _lastBiteType = BiteType.Unknown;

    /// <summary>純量測用（同 <see cref="_lastBiteType"/>）：拋竿／提鉤前的 GP 與狀態、這一竿決定用的提鉤。釣起時用完就清。</summary>
    private FishingSnapshot _castSnapshot;
    private FishingSnapshot _biteSnapshot;
    private HookType? _lastHookDecision;

    /// <summary>咬鉤當下的拋竿後秒數、引誘層數、撒餌（給 <see cref="CosmicMultiHookYield"/>）；釣起時用完就清。</summary>
    private (double Seconds, int LureStacks, bool Chum) _lastBiteContext = (double.NaN, 0, false);

    /// <summary>咬鉤當下的餌（道具 id）；以小釣大／游動餌＝0。給 <see cref="CosmicMultiHookYield"/> 樣本，釣起時用完就清。</summary>
    private uint _lastBiteBait;

    /// <summary>每竿量測欄位（拋竿／咬鉤快照、提鉤決定、咬鉤情境、咬鉤當下的餌）回到「這一竿還沒量到」。</summary>
    private void ClearCastMeasurement()
    {
        _castSnapshot = default;
        _biteSnapshot = default;
        _lastHookDecision = null;
        _lastBiteContext = (double.NaN, 0, false);
        _lastBiteBait = 0;
    }

    /// <summary>每拋一竿加一；給「同一竿只判一次」的判斷當鍵。</summary>
    internal static int CastSerial { get; private set; }

    private uint CurrentPlainBait()
        => _isMooching || Service.BaitManager.CurrentSwimBait != null ? 0u : Service.BaitManager.Current;

    private delegate bool UseActionDelegate(IntPtr manager, ActionType actionType, uint actionId, ulong targetId,
        uint a4, uint a5,
        uint a6, IntPtr a7);

    private Hook<UseActionDelegate>? _useActionHook;

    public delegate void UpdateCatchDelegate(IntPtr module, uint fishId, bool large, ushort size, byte amount,
        byte level, byte unk7, byte unk8, byte unk9, byte unk10,
        byte unk11, byte unk12);

    public Hook<UpdateCatchDelegate>? UpdateCatch = null!;

    public FishingManager()
    {
        try
        {
            Service.TaskManager.EnqueueDelay(200);
            Service.TaskManager.Enqueue(() => CreateDalamudHooks());
            //CreateDalamudHooks();
        }
        catch (Exception e)
        {
            Service.PluginLog.Error(@$"{e.Message}");
        }
    }

    public void Dispose()
    {
        Disable();
        _useActionHook?.Dispose();
        UpdateCatch?.Dispose();
    }

    private const string UpdateCatchSignature =
        @"48 89 6C 24 ?? 56 41 56 41 57 48 81 EC ?? ?? ?? ?? 48 8B 05 ?? ?? ?? ?? 48 33 C4 48 89 84 24 ?? ?? ?? ?? 48 8B 01";

    public const string UnavailableNotice =
        @"遊戲改版後有遊戲位址對不上：自動釣魚（自動提鉤、自動拋竿與技能、釣到魚之後的動作）整項停用，preset 編輯與自動刺魚照常。請等插件更新。";

    /// <summary>
    /// null＝可用（或載入後還沒判定）；非 null＝自動釣魚整項停用的原因。只在 <see cref="CreateDalamudHooks"/> 寫一次。
    /// </summary>
    public string? UnavailableReason { get; private set; }

    public unsafe void CreateDalamudHooks()
    {
        // 刻意三項缺一就整項不啟用（不訂閱每幀、不建 hook）：少了咬鉤力道會每一竿都放生，
        // 少了釣獲通知或拋竿偵測會拿錯的魚／餌去選 preset，停止條件也永遠不成立。
        var missing = new List<string>();

        if (Service.TugType is not { IsAvailable: true })
            missing.Add(@"咬鉤力道（TugType 的特徵碼）");

        if (!Service.SigScanner.TryScanText(UpdateCatchSignature, out var updateCatchPtr) || updateCatchPtr == IntPtr.Zero)
            missing.Add(@"釣獲通知（UpdateCatch 的特徵碼）");

        var useActionPtr = (IntPtr)ActionManager.MemberFunctionPointers.UseAction;
        if (useActionPtr == IntPtr.Zero)
            missing.Add(@"拋竿偵測（ActionManager.UseAction 的位址）");

        if (missing.Count > 0)
        {
            foreach (var item in missing)
                Service.PluginLog.Warning(@$"[HookManager] 遊戲改版後對不上：{item}");

            UnavailableReason = UnavailableNotice;
            Service.PluginLog.Warning(@$"[HookManager] {UnavailableNotice}");
            return;
        }

        UpdateCatch = CreateUpdateCatchHook(updateCatchPtr);
        _useActionHook = Service.GameInteropProvider.HookFromAddress<UseActionDelegate>(useActionPtr, OnUseAction);

        Enable();
    }

    private void Enable()
    {
        Service.Framework.Update += OnFrameworkUpdate;
        Service.Chat.CheckMessageHandled += OnMessageDelegate;
        UpdateCatch?.Enable();
        _useActionHook?.Enable();
    }

    private void Disable()
    {
        Service.Framework.Update -= OnFrameworkUpdate;
        Service.Chat.CheckMessageHandled -= OnMessageDelegate;
        _useActionHook?.Disable();
        UpdateCatch?.Disable();
    }

    /// <param name="automatic">自動重試的呼叫端傳 true：起始餌換不上時，同一個原因只提示一次。</param>
    public void StartFishing(bool automatic = false)
    {
        // 整項停用時不拋竿：拋了也沒有後續（不會提鉤），只會浪費魚餌。
        if (UnavailableReason is { } unavailable)
        {
            Service.PrintChat(@$"[AutoHook] {unavailable}");
            return;
        }

        // 被關或被暫停租約壓著時同理：拋出去之後沒有人提鉤。
        if (!Service.Configuration.EffectivePluginEnabled)
        {
            NotifyStartBlocked();
            return;
        }

        if (!PlayerRes.IsCastAvailable())
        {
            Service.PrintChat(@"[AutoHook] You can't cast right now.");
            return;
        }

        var extraCfg = GetExtraCfg();
        // 勾了強制起始餌卻沒選餌（id 0）＝沒有要強制的餌。
        if (extraCfg is { ForceBaitSwap: true, Enabled: true, ForcedBaitId: > 0 })
        {
            var baits = Service.BaitManager;
            var baitId = (uint)extraCfg.ForcedBaitId;
            // 換餌函式不可用時不呼叫 ChangeBait：它自己會另外印一則聊天提示。
            var result = baits.CanChangeBait || baits.IsBaitEquipped(baitId)
                ? baits.ChangeBait(baitId)
                : BaitManager.ChangeBaitReturn.Unavailable;

            if (result is BaitManager.ChangeBaitReturn.Success or BaitManager.ChangeBaitReturn.AlreadyEquipped)
            {
                _lastStartBaitFailure = null;
                LogBaitSwap(@"起始餌（ForcedBaitId）", extraCfg.ForcedBaitId, result);
            }
            else
            {
                // 刻意不擋宇宙任務：有時限，而且 ICE 每秒重送開始指令、等不到拋竿就卡到任務逾時。
                var castAnyway = CosmicMissionInfo.GetCurrentMissionId() != 0;
                NotifyStartBaitFailed(extraCfg.ForcedBaitId, result, castAnyway, automatic || castAnyway);
                if (!castAnyway)
                    return;
            }

            if (result == BaitManager.ChangeBaitReturn.Success)
            {
                Service.PrintChat(
                    @$"[AutoHook] Starting with bait: {MultiString.GetItemName(extraCfg.ForcedBaitId)}");
                Service.Save();
            }
        }

        _lastStep = FishingSteps.StartedCasting;
        UseAutoCasts();
        //Service.TaskManager.Enqueue(() => UseAutoCasts());
    }

    /// <summary>
    /// 出海垂釣自動化用的拋竿：preset 開了自動拋竿就走 <see cref="StartFishing"/>（以小釣大、游動餌、技能照 preset），
    /// 沒開就直接拋竿。拋不出去時安靜返回，由呼叫端的重試與停手條件處理。
    /// </summary>
    internal void TripCast()
    {
        if (UnavailableReason != null || !PlayerRes.IsCastAvailable())
            return;

        var acCfg = GetAutoCastCfg();
        if (acCfg.EnableAll && acCfg.CastLine.Enabled)
        {
            StartFishing(automatic: true);
            return;
        }

        _lastStep = FishingSteps.StartedCasting;
        PlayerRes.CastActionNoDelay(IDs.Actions.Cast, ActionType.Action, @"拋竿");
    }

    private (int BaitId, BaitManager.ChangeBaitReturn Result)? _lastStartBaitFailure;
    private long _nextStartBaitNoticeTick;

    /// <summary>
    /// 起始餌換不上時說明原因與這次有沒有拋竿。同一顆餌的同一個原因：<paramref name="once"/>（會自動重試）只說一次，
    /// 換上後重新計；手動則 5 秒內只說一次（巨集、其他插件連送不洗版）。
    /// </summary>
    private void NotifyStartBaitFailed(int baitId, BaitManager.ChangeBaitReturn result, bool castAnyway, bool once)
    {
        var name = MultiString.GetItemName(baitId);
        var reason = result switch
        {
            BaitManager.ChangeBaitReturn.NotInInventory => @$"背包裡沒有起始餌「{name}」",
            BaitManager.ChangeBaitReturn.InvalidBait => @"preset 設定的起始餌不是可以使用的釣餌",
            BaitManager.ChangeBaitReturn.Unavailable => @$"遊戲改版後換餌功能暫時不能用，換不上起始餌「{name}」",
            _ => @$"起始餌「{name}」更換失敗",
        };
        var outcome = castAnyway ? @"宇宙任務進行中，改用身上的餌拋竿" : @"這次沒有拋竿";
        var msg = @$"{reason}，{outcome}（preset「{SelectedPresetLabel}」）。";
        Service.Status = msg;

        var now = Environment.TickCount64;
        if (_lastStartBaitFailure == (baitId, result) && (once || now < _nextStartBaitNoticeTick))
            return;
        _lastStartBaitFailure = (baitId, result);
        _nextStartBaitNoticeTick = now + 5000;

        LogBaitSwap(@"起始餌（ForcedBaitId）", baitId, result);
        ChatQueue.Print(@"[AutoHook] " + msg);
    }

    private long _nextStartBlockedNoticeTick;

    /// <summary>開始釣魚被擋下時，聊天欄說明是誰擋的（5 秒內只說一次，巨集連送不洗版）。</summary>
    private void NotifyStartBlocked()
    {
        var now = Environment.TickCount64;
        if (now < _nextStartBlockedNoticeTick)
            return;
        _nextStartBlockedNoticeTick = now + 5000;

        string msg;
        if (!Service.Configuration.PluginEnabled)
            msg = @"AutoHook 目前是關閉的，這次開始釣魚沒有拋竿（/ahon 或設定視窗開啟後再試）。";
        else
        {
            var owners = string.Join(@"、", PluginEnabledLeases.Snapshot().Where(x => x.Suppressing).Select(x => x.Owner));
            msg = @$"AutoHook 正被其他插件暫停中（{(owners.Length == 0 ? @"?" : owners)}），這次開始釣魚沒有拋竿；暫停解除後再試。";
        }

        ChatQueue.Print(@"[AutoHook] " + msg);
        Service.PrintInfo(@"[HookManager] " + msg);
    }

    /// <summary>
    /// 每次換餌一行 Information，寫明由哪個設定觸發：聊天視窗那則會被 ShowChatLogs 關掉、也不進插件紀錄。
    /// 聊天視窗的行為不變。
    /// </summary>
    private void LogBaitSwap(string trigger, int baitId, BaitManager.ChangeBaitReturn result)
        => Service.PrintInfo(@$"[換餌] {trigger} → {MultiString.GetItemName(baitId)} (#{baitId})：{result}"
                             + @$"｜目前 preset「{SelectedPresetLabel}」");

    /// <summary>診斷行用的目前 preset 名稱；沒選取時寫「（未選取）」。</summary>
    private static string SelectedPresetLabel => Presets.SelectedPreset?.PresetName ?? @"（未選取）";

    private int GetCurrentBaitMoochId()
    {
        if (_isMooching)
            return _castSwimbaitId ?? _lastCatch?.Id ?? 0;

        if (Service.BaitManager.CurrentSwimBait is { } fishId)
            return (int)fishId;

        return (int)Service.BaitManager.Current;
    }

    // The current config is updates two times: When we began fishing (to get the config based on the mooch/bait) and when we hooked the fish (in case the user updated their configs).
    private void UpdateStatusAndTimer()
    {
        ResetAfkTimer();

        var selected = GetHookCfg();
        var hookset = selected.GetHookset();
        if (selected.Enabled)
        {
            _timeout = PlayerRes.HasStatus(IDs.Status.Chum)
                ? hookset.ChumTimeoutMax
                : hookset.TimeoutMax;
        }
        else
            _timeout = 0;

        if (Service.Configuration.ShowStatus)
        {
            string buffStatus = "";

            if (hookset.RequiredStatus != 0)
            {
                buffStatus = MultiString.GetStatusName(hookset.RequiredStatus);
                buffStatus = @$"({buffStatus})";
            }

            var hookCfgName = GetPresetName();

            string message = !selected.Enabled
                ? @$"No hooking option found. Make sure to add/enable your bait/mooch settings"
                : @$"Hooking with: {hookCfgName} {buffStatus}";

            Service.Status = message;
            Service.PrintDebug(@$"[HookManager] {message}");
        }
    }

    public string GetPresetName()
    {
        var customHook = Presets.SelectedPreset?.GetCfgById(GetCurrentBaitMoochId(), _isMooching);

        var globalHook = _isMooching
            ? Presets.DefaultPreset.ListOfMooch.FirstOrDefault()
            : Presets.DefaultPreset.ListOfBaits.FirstOrDefault();

        var presetName = customHook?.Enabled ?? false
            ? @$"{customHook.BaitFish.Name} ({Presets.SelectedPreset?.PresetName})"
            : GlobalFallbackDisabled ? @"None"
            : globalHook?.Enabled ?? false
                ? @$"{(_isMooching ? UIStrings.All_Mooches : UIStrings.All_Baits)} ({Presets.DefaultPreset.PresetName})"
                : @"None";

        return presetName;
    }

    /// <summary><see cref="CustomPresetConfig.NoGlobalHookFallback"/> 擋下退回全域時用的空規則：停用＝不提鉤。</summary>
    private static readonly HookConfig NoHookRule = new() { Enabled = false };

    private static bool GlobalFallbackDisabled => Presets.SelectedPreset is { NoGlobalHookFallback: true };

    private enum HookRuleSource { Custom, Global, NoGlobalFallback }

    public HookConfig GetHookCfg() => GetHookCfg(out _);

    private HookConfig GetHookCfg(out HookRuleSource source)
    {
        var custom = Presets.SelectedPreset?.GetCfgById(GetCurrentBaitMoochId(), _isMooching);

        var defaultHook = _isMooching
            ? Presets.DefaultPreset.ListOfMooch.FirstOrDefault()
            : Presets.DefaultPreset.ListOfBaits.FirstOrDefault();

        source = custom?.Enabled ?? false ? HookRuleSource.Custom
            : GlobalFallbackDisabled ? HookRuleSource.NoGlobalFallback
            : HookRuleSource.Global;

        return source switch
        {
            HookRuleSource.Custom => custom!,
            HookRuleSource.NoGlobalFallback => NoHookRule,
            _ => defaultHook!,
        };
    }

    private void OnFrameworkUpdate(IFramework _)
    {
        // 🔴 誇獎的跨外掛 IPC 一律在這裡送出：UpdateCatch 的 detour 只把理由排進佇列。
        //    放在所有 early return 之前 —— 租約壓制中／人已經離開釣魚，都不該讓已經判定成立的
        //    那一句卡在佇列裡（判準是在釣獲的當下成立的，跟現在還在不在釣魚無關）。
        FlushPendingPraises();

        // 讓 IPC 送出的游動餌切換也有確認紀錄；沒有待確認時不讀遊戲狀態。
        Service.BaitManager.PollSwimbaitConfirm();

        var currentState = Service.BaitManager.FishingState;

        // 要排在 CheckPluginActions 之前：補記的那一竿要趕上這一幀的釣到後動作（換餌、拍擊水面）。
        TrackCastForCatchFallback(currentState);
        if (_pendingChatCatch != null)
            ResolvePendingChatCatch(currentState);

        // 🔴 讀的是<b>疊加後</b>的值：別的外掛可以用暫停租約要求 AutoHook 先停手。
        //    見 Configurations/PluginEnabledLeases.cs。
        var enabled = Service.Configuration.EffectivePluginEnabled;

        if (!enabled || currentState == FishingState.NotFishing)
        {
            // 🔴 魚影是跨拋竿的狀態，只靠聊天訊息清除會有漏網（訊息被別的外掛吃掉、玩家直接收竿、
            //    切區、外掛中途被關掉…）。這裡是**兜底**：只要人不在釣魚就一定清掉，
            //    否則會永遠停在「不再施放引誘」。已經是 null 時 ClearLureShadow 直接返回，不會洗版。
            if (currentState == FishingState.NotFishing)
            {
                ClearLureShadow(@"離開釣魚 (NotFishing)");

                // 自動拋竿只在「外掛啟用中」時考慮（上面那個 if 有兩個進來的理由）。
                if (enabled)
                    TryAutoStartFishing();
            }

            return;
        }

        if (currentState != FishingState.Quit && _lastStep.HasFlag(FishingSteps.Quitting))
        {
            if (PlayerRes.IsCastAvailable())
            {
                PlayerRes.CastActionDelayed(IDs.Actions.Quit, ActionType.Action, @"Quit");
                currentState = FishingState.Quit;
            }
        }

        //CheckFishingState();

        if (!_lastStep.HasFlag(FishingSteps.Quitting) && currentState == FishingState.PoleReady)
            CheckPluginActions();

        if (currentState == FishingState.NormalFishing || currentState == FishingState.LureFishing)
        {
            CheckWhileFishingActions();
            CheckTimeout();
        }

        if (_lastState == currentState)
            return;
        
        _lastState = currentState;

        switch (currentState)
        {
            case FishingState.PullPoleIn: // If a hook is manually used before a bite, don't use auto cast
                if (_lastStep.HasFlag(FishingSteps.BeganFishing))
                    _lastStep = FishingSteps.None;
                else AnimationCancel();
                _fishingTimer.Reset();
                break;
            case FishingState.PoleOut:
                InitFinishing();
                break;
            case FishingState.Bite:
                if (!_lastStep.HasFlag(FishingSteps.FishBit)) Service.TaskManager.Enqueue(OnBite);
                break;
            case FishingState.Quit:
                OnFishingStop();
                break;
        }
    }

    /// <summary>一次自動拋竿嘗試與下一次之間的最短間隔（毫秒）。</summary>
    private const int AutoStartFishingIntervalMs = 1000;

    /// <summary>下一次可以嘗試自動拋竿的時刻（<see cref="Environment.TickCount64"/> 座標）。</summary>
    /// <remarks>
    /// 🔑 刻意<b>不</b>用 ECommons 的 <c>EzThrottler</c>：那是整個外掛共用的靜態字典、
    /// key 全域持久而且首次必放行；這裡只需要一個私有欄位，也不會跟別人撞 key。
    /// </remarks>
    private long _nextAutoStartTick;

    /// <summary>
    /// 「沒在釣魚時自動拋竿」（<see cref="Configuration.AutoStartFishing"/>，<b>預設關</b>）。
    /// </summary>
    /// <remarks>
    /// 🔴 <b>第一件事就是判旗標</b>：這是每幀都會走到的地方，關著的時候除了一次布林判斷之外零成本。
    /// <br/>⚠️ 三個前提都要成立才拋竿：遊戲現在真的讓你拋
    /// （<see cref="Utils.PlayerRes.IsCastAvailable"/> 讀的是遊戲自己的動作狀態，職業不對／
    /// 不在水邊時它就是 false，所以這裡不必自己判職業）、自動施放的總開關開著、
    /// 且「自動拋竿」這個動作本身可用（<c>IsAvailableToCast</c> 已經含 <c>Enabled</c> 判斷）。
    /// <br/>🔑 節流時刻在<b>旗標判完之後、其餘判斷之前</b>就推進：失敗的嘗試也要等。
    /// </remarks>
    private void TryAutoStartFishing()
    {
        if (!Service.Configuration.AutoStartFishing)
            return;

        var now = Environment.TickCount64;
        if (now < _nextAutoStartTick)
            return;
        _nextAutoStartTick = now + AutoStartFishingIntervalMs;

        if (!PlayerRes.IsCastAvailable())
            return;

        var autoCastCfg = GetAutoCastCfg();
        if (!autoCastCfg.EnableAll || !autoCastCfg.CastLine.IsAvailableToCast())
            return;

        if (CosmicCastTimeGate.ShouldHoldCast())
            return;

        StartFishing(automatic: true);
    }

    private void InitFinishing()
    {
        if (!_fishingTimer.IsRunning) 
            _fishingTimer.Start();
        
        UpdateStatusAndTimer();
    }

    FishConfig? lastCatchCfg = null;
    private void CheckPluginActions()
    {
        if (!EzThrottler.Throttle(@"CheckPluginActions", 500))
            return;
        
        if (!PlayerRes.IsCastAvailable())
            return;

        lastCatchCfg ??= GetLastCatchConfig();
       
        var extraCfg = GetExtraCfg();

        if (_lastStep.HasFlag(FishingSteps.FishCaught) && (_lastStep & (FishingSteps.None | FishingSteps.Quitting)) == 0)
            CheckStopCondition();

        // the order matters
        CheckExtraActions(extraCfg);

        var casted = false;
        var holdCast = CosmicCastTimeGate.ShouldHoldCast()
                       || CosmicStellarWait.ShouldHoldCast(GetHookCfg().GetHookset(), _lastCatch?.Id ?? 0)
                       || AutoHook.Plugin.OceanTrip?.HoldCast == true;
        if (_lastStep.HasFlag(FishingSteps.FishCaught) && !_lastStep.HasFlag(FishingSteps.Quitting))
        {
            if (!holdCast)
                casted = UseFishCaughtActions(lastCatchCfg);
            CheckFishCaughtSwap(lastCatchCfg);
        }
        
        FishingHelper.RemoveGuidQueue();

        if (!casted && !holdCast)
            UseAutoCasts();
    }

    private void OnBeganFishing(bool mooching)
    {
        if (_lastStep.HasFlag(FishingSteps.BeganFishing) &&
            (_lastState != FishingState.PoleReady || _lastState != FishingState.NotFishing))
            return;

        _isMooching = mooching;
        _castSwimbaitId = mooching ? null : (int?)Service.BaitManager.CurrentSwimBait;
        _lureSuccess = false;
        CastSerial++;

        ClearCastMeasurement();
        _castSnapshot = FishingSnapshot.Take();

        var baitname = MultiString.GetItemName(GetCurrentBaitMoochId());
        if (!_isMooching)
        {
            _isMooching = _castSwimbaitId != null;
            Service.PrintDebug(@$"Started fishing with {(_isMooching ? @"Swimbait" : @"normal bait")}: {baitname}");
        }
        else
            Service.PrintDebug(@$"Started mooching with {baitname}");

        _lastStep = FishingSteps.BeganFishing;
        lastCatchCfg = null;

        Service.TaskManager.EnqueueDelay(2500);
        Service.TaskManager.Enqueue(CastCollect);

        UpdateStatusAndTimer();
    }

    private void CheckTimeout()
    {
        if (!_fishingTimer.IsRunning)
            _fishingTimer.Start();

        double maxTime = Math.Truncate(_timeout * 100) / 100;

        var currentTime = Math.Truncate(_fishingTimer.ElapsedMilliseconds / 1000.0 * 100) / 100;

        if (!(maxTime > 0) || !(currentTime > maxTime) || _lastStep.HasFlag(FishingSteps.TimeOut) ||
            _lastStep.HasFlag(FishingSteps.Reeling))
            return;

        
        Service.Status = @$"Timeout reached - using Rest";
        PlayerRes.CastActionDelayed(IDs.Actions.Rest, ActionType.Action, UIStrings.Hook);
        _lastStep = FishingSteps.TimeOut;
    }

    private void OnBite()
    {
        UpdateStatusAndTimer();
        var currentHook = GetHookCfg(out var ruleSource);
        _fishingTimer.Stop();
        
        if (PlayerRes.HasStatus(IDs.Status.Salvage) && GetAutoCastCfg().ChumAnimationCancel)
            PlayerRes.CastAction(IDs.Actions.Salvage);

        _lastCatch = null;
        _lastStep = FishingSteps.FishBit;

        // 只讀一次 TugType，順手留一份給量測用（見 _lastBiteType）。
        _lastBiteType = Service.TugType?.Bite ?? BiteType.Unknown;
        _biteSnapshot = FishingSnapshot.Take();
        HookFish(_lastBiteType, currentHook, ruleSource);

    }

    private void HookFish(BiteType bite, HookConfig currentHook, HookRuleSource ruleSource)
    {
        var delay = new Random().Next(Service.Configuration.DelayBetweenHookMin,
            Service.Configuration.DelayBetweenHookMax);

        var timePassed = Math.Truncate(_fishingTimer.ElapsedMilliseconds / 1000.0 * 100) / 100;

        if (!currentHook.Enabled)
        {
            LogHookDecision(ruleSource == HookRuleSource.NoGlobalFallback
                    ? @"不處理（preset 沒有這個餌的啟用規則，且設定為不使用全域規則）"
                    : @"不處理（規則已停用）",
                bite, timePassed, ruleSource, null);
            return;
        }

        var (lureStacks, chum) = CosmicMultiHookYield.CurrentContext();
        _lastBiteContext = (timePassed, lureStacks, chum);
        _lastBiteBait = CurrentPlainBait();

        var hook = currentHook.GetHook(bite, timePassed, out var noHookReason);
        var newSpecies = false;
        if (hook is null or HookType.None
            && CosmicDistinctSpecies.TryHookInstead(currentHook, bite, timePassed, lureStacks, chum, _isMooching,
                (uint)Math.Max(_lureShadowFish?.Id ?? 0, 0), _lastBiteBait, noHookReason, out var newSpeciesHook))
        {
            hook = newSpeciesHook;
            newSpecies = true;
        }
        _lastHookDecision = hook ?? HookType.None;

        if (hook is null or HookType.None)
        {
            delay = new Random().Next(Service.Configuration.DelayBeforeCancelMin,
                Service.Configuration.DelayBeforeCancelMax);

            Service.TaskManager.EnqueueDelay(delay);
            Service.TaskManager.Enqueue(() => PlayerRes.CastAction(IDs.Actions.Rest), Service.BriefRetry());
            //_lastStep = FishingSteps.Reeling;
            LogHookDecision(@"歇竿 No hook found, using Rest", bite, timePassed, ruleSource, noHookReason ?? @"?");
            return;
        }

        if (hook == HookType.Stellar)
            CosmicStellarWait.RecordStellarHook();

        Service.TaskManager.EnqueueDelay(delay);
        Service.TaskManager.Enqueue(() =>
            PlayerRes.CastActionDelayed((uint)hook, ActionType.Action, @$"{hook.ToString()}"));
        Service.Status = (@$"Using {hook.ToString()} hook. (Bite: {bite})");
        LogHookDecision(FishingSnapshot.HookLabel(hook) + (newSpecies ? @"（湊種類：改提可能的新魚種）" : string.Empty),
            bite, timePassed, ruleSource, null);
    }

    /// <summary>
    /// 每次咬鉤一行 Information（只進記錄、不印聊天欄）：動作、咬鉤力道與秒數、查規則用的餌／以小釣大魚、規則來源、GP 與狀態、宇宙任務。
    /// 歇竿行必須保留「No hook found, using Rest｜咬鉤=X 拋竿後 T 秒｜…｜狀態 S」的順序：分析工具以此辨認與解析歇竿。
    /// </summary>
    /// <param name="noHookReason">只有歇竿時給；其餘為 null（不寫「原因」段）。</param>
    private void LogHookDecision(string action, BiteType bite, double timePassed, HookRuleSource source, string? noHookReason)
    {
        var baitId = GetCurrentBaitMoochId();
        var rule = source switch
        {
            HookRuleSource.Custom => @$"自訂 preset「{SelectedPresetLabel}」",
            HookRuleSource.NoGlobalFallback => @$"preset「{SelectedPresetLabel}」無此餌規則、不使用全域",
            _ => @$"全域「{Presets.DefaultPreset.PresetName}」",
        };

        var line = @$"[提鉤決策] {action}｜咬鉤={CosmicCatchLog.BiteLabel(bite)}" +
                   @$" 拋竿後 {timePassed.ToString(@"0.00", CultureInfo.InvariantCulture)} 秒" +
                   @$"｜{(_isMooching ? @"以小釣大" : @"餌")}={MultiString.GetItemName(baitId)}#{baitId}｜規則={rule}" +
                   (noHookReason == null ? string.Empty : @$"｜原因：{noHookReason}") +
                   @$"｜GP {_biteSnapshot.GpText}｜狀態 {_biteSnapshot.StatusText}";
        try
        {
            var mission = CosmicMissionInfo.GetCurrentMissionId();
            if (mission != 0)
            {
                var profile = CosmicMissionInfo.GetCurrentProfile();
                line += @$"｜任務#{mission} 計分={CosmicMissionInfo.ShortScoreLabel(profile)}" +
                        (profile.EveryFishCounts ? @"（每條魚都算分）" : string.Empty);
            }
        }
        catch (Exception e)
        {
            // 動作已經排進佇列；任務資訊讀不到只少這一段，不讓例外傳回提鉤流程。
            line += @$"｜任務資訊讀取失敗：{e.Message}";
        }

        Service.PrintInfo(line);
    }

    /// <param name="large">遊戲傳來的「大型」旗標。目前只給量測用，不影響任何決策。</param>
    /// <param name="size">遊戲傳來的尺寸。同上。</param>
    /// <param name="collectible">這一竿是不是以收藏品形式入手。同上。</param>
    /// <param name="fromChat">由聊天訊息補記（尺寸／大型不明）：不寫量測紀錄、不送誇獎，其餘照常。</param>
    private void OnCatch(uint fishId, uint amount, bool large, ushort size, bool collectible, bool fromChat = false)
    {
        // 🔴 純量測，零行為變化：只寫 log。放在最前面是為了「就算下面的既有邏輯出事也已經量到了」。
        //    這裡刻意不讀任何任務分數 —— 那是 ICE 的職權，見 CosmicCatchLog 的權威邊界說明。
        // ⚠️ 咬鉤力道**用完就清**：OnBite 不見得每一竿都跑得到（例如外掛在拋竿後才被開啟），
        //    不清的話這一竿會被貼上「上一竿的力道」——那正好會污染我們要量的那個相關性，
        //    而且完全看不出來。清成 Unknown 至少讓「不知道」在 log 裡看得見。
        var biteType = _lastBiteType;
        _lastBiteType = BiteType.Unknown;
        var castSnapshot = _castSnapshot;
        var biteSnapshot = _biteSnapshot;
        var hookDecision = _lastHookDecision;
        var biteContext = _lastBiteContext;
        var biteBait = _lastBiteBait;
        ClearCastMeasurement();
        if (!fromChat)
            CosmicCatchLog.Record(fishId, amount, large, size, collectible, biteType, castSnapshot, biteSnapshot, hookDecision);
        CosmicMultiHookYield.Record(biteType, biteContext.Seconds, biteContext.LureStacks, biteContext.Chum,
            hookDecision, fishId, amount, biteBait);

        _lastCatch = GameRes.Fishes.FirstOrDefault(fish => fish.Id == fishId) ?? new BaitFishClass(@"-", -1);
        var lastFishCatchCfg = GetLastCatchConfig();

        Service.LastCatch = _lastCatch;

        Service.PrintDebug(@$"[HookManager] Caught {_lastCatch.Name} (id {_lastCatch.Id})");

        _lastStep = FishingSteps.FishCaught;

        // 跨 preset 的「本次釣魚某魚 id 釣了幾條」。
        // ⚠️ 刻意用遊戲傳進來的 fishId 而不是 _lastCatch.Id —— 後者查不到魚時會是 -1，
        //    那會讓計數靜默落到一個不存在的鍵上。收藏品的 +500000 已經在 UpdateCatchDetour 扣掉了。
        // 這一份計數與下面的 per-FishConfig 計數**互不取代**，用途見 FishingHelper.SessionCatch。
        FishingHelper.AddSessionCatch((int)fishId, (int)amount);

        if (lastFishCatchCfg != null)
        {
            for (var i = 0; i < amount; i++)
            {
                FishingHelper.AddFishCount(lastFishCatchCfg.UniqueId);
            }
        }

        var hook = GetHookCfg();
        if (hook.Enabled)
            FishingHelper.AddFishCount(hook.UniqueId);

        // 🔴 刻意放在最後：上面每一行都是既有邏輯，先讓它們原封不動跑完，
        //    通知這一步就算整個爛掉也已經不可能影響換餌／換 preset／停手判斷。
        //    方法本身還有自己的 try/catch，這裡不需要再包一層。
        if (!fromChat)
            NotifyRareCatch(fishId, large, collectible, biteType);
    }

    private void CheckStopCondition()
    {
        var lastFishCatchCfg = GetLastCatchConfig();
        var currentHook = GetHookCfg();
        var hookset = currentHook.GetHookset();
        var extra = GetExtraCfg();

        if (lastFishCatchCfg?.StopAfterCaught ?? false)
        {
            var guid = lastFishCatchCfg.UniqueId;
            var total = FishingHelper.GetFishCount(guid);

            if (total >= lastFishCatchCfg.StopAfterCaughtLimit)
            {
                Service.PrintChat(string.Format(UIStrings.Caught_Limited_Reached_Chat_Message,
                    @$"{lastFishCatchCfg.Fish.Name}: {lastFishCatchCfg.StopAfterCaughtLimit}"));

                _lastStep |= lastFishCatchCfg.StopFishingStep;
                if (lastFishCatchCfg.StopAfterResetCount) FishingHelper.ToBeRemoved.Add(guid);
            }
        }

        if (currentHook.Enabled && hookset.StopAfterCaught)
        {
            var guid = currentHook.UniqueId;
            var total = FishingHelper.GetFishCount(guid);

            if (total >= hookset.StopAfterCaughtLimit)
            {
                Service.PrintChat(string.Format(UIStrings.Hooking_Limited_Reached_Chat_Message,
                    @$"{currentHook.BaitFish.Name}: {hookset.StopAfterCaughtLimit}"));

                _lastStep |= hookset.StopFishingStep;
                if (hookset.StopAfterResetCount) FishingHelper.ToBeRemoved.Add(guid);
            }
        }

        if (extra.StopAfterAnglersArt && extra.Enabled)
        {
            if (!PlayerRes.HasAnglersArtStacks(extra.AnglerStackQtd))
                return;

            _lastStep |= extra.AnglerStopFishingStep;
            Service.PrintChat(@$"[Extra] Angler's Stack Reached: Stopping fishing");
        }
    }

    private void OnFishingStop()
    {
        _lastStep = FishingSteps.None;

        // 魚影跨拋竿，但**不跨釣魚**：收竿就清（三個清除時機的第③個）。
        ClearLureShadow(@"離開釣魚 (Quit)");

        if (_fishingTimer.IsRunning)
            _fishingTimer.Reset();

        Service.Status = "";

        FishingHelper.Reset();

        PlayerRes.CastActionNoDelay(IDs.Actions.Quit);
        _ = PlayerRes.DelayNextCast(0);
    }

    private bool OnUseAction(IntPtr manager, ActionType actionType, uint actionId, ulong targetId, uint a4,
        uint a5, uint a6, IntPtr a7)
    {
        try
        {
            // 🔴 這是第二個<b>行為驅動</b>的讀取點（UseAction 的 hook detour，跑在遊戲自己的
            //    執行緒上）。漏掉它的話，租約壓制期間 OnBeganFishing 仍然會跑，
            //    _lastStep／_isMooching 被改掉 ⇒ 租約一放開 AutoHook 從錯的狀態接下去，
            //    而且完全靜默。兩個讀取點必須一起換。
            if (actionType == ActionType.Action && Service.Configuration.EffectivePluginEnabled &&
                PlayerRes.ActionTypeAvailable(actionId))
            {
                switch (actionId)
                {
                    case IDs.Actions.Rest:
                        // till call will make sure Collectors glove is off
                        if (PlayerRes.HasStatus(IDs.Status.CollectorsGlove)) AnimationCancel();
                        _lastStep = FishingSteps.Reeling;
                        break;
                    case IDs.Actions.Cast:
                        OnBeganFishing(false);
                        break;
                    case IDs.Actions.Mooch:
                    case IDs.Actions.Mooch2:
                        OnBeganFishing(true);
                        break;
                }
            }
        }
        catch (Exception e)
        {
            Service.PrintDebug(@$"[HookManager] Error: {e.Message}");
        }

        return _useActionHook!.OriginalDisposeSafe(manager, actionType, actionId, targetId, a4, a5, a6, a7);
    }

    /// <summary>
    /// detour 綁定建立它的那一個 hook 呼叫原函式，不經 <see cref="UpdateCatch"/> 欄位：
    /// 重新掛 hook 之後舊的就算沒停乾淨，也不會繞回新 hook 形成遞迴。
    /// </summary>
    private Hook<UpdateCatchDelegate> CreateUpdateCatchHook(IntPtr address)
    {
        Hook<UpdateCatchDelegate>? self = null;
        self = Service.GameInteropProvider.HookFromAddress<UpdateCatchDelegate>(address,
            (module, fishId, large, size, amount, level, unk7, unk8, unk9, unk10, unk11, unk12) =>
                UpdateCatchDetour(self!, module, fishId, large, size, amount, level, unk7, unk8, unk9, unk10, unk11, unk12));
        return self;
    }

    private void UpdateCatchDetour(Hook<UpdateCatchDelegate> hook, IntPtr module, uint fishId, bool large, ushort size,
        byte amount, byte level,
        byte unk7,
        byte unk8, byte unk9, byte unk10, byte unk11, byte unk12)
    {
        hook.OriginalDisposeSafe(module, fishId, large, size, amount, level, unk7, unk8, unk9, unk10, unk11, unk12);
        _lastUpdateCatchTick = Environment.TickCount64;

        // 原函式已在上面呼叫恰好一次。下面的插件邏輯擲出的例外不可穿回原生框架（＝遊戲崩潰）；
        // 位址判斷只讀三個靜態欄位，每一竿都走也不配置。
        if (!BaitManager.AddressesResolved)
        {
            ReportCatchFailure(null);
            return;
        }

        try
        {
            // Check against collectibles.
            var collectible = fishId > 500000;
            if (collectible)
                fishId -= 500000;

            OnCatch(fishId, amount, large, size, collectible);
        }
        catch (Exception ex)
        {
            ReportCatchFailure(ex);
        }
    }

    private static int _catchFailureReported;

    // 每次載入只記一次 Error、聊天說一次；detour 可能不在框架執行緒，聊天一律轉過去印（EzThrottler 不是執行緒安全的，不用它）。
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ReportCatchFailure(Exception? ex)
    {
        if (Interlocked.Exchange(ref _catchFailureReported, 1) != 0)
            return;

        try
        {
            Service.PluginLog.Error(ex, ex == null
                ? "[改版防護] 釣魚狀態／釣餌的遊戲位址解不出：釣到魚之後的處理停用，遊戲本身照常。"
                : "[改版防護] 釣到魚之後的處理擲出例外，已攔下；遊戲本身照常，之後同一項不再記錄。");
            _ = Service.Framework.Run(() => Service.Chat.PrintError(
                "[AutoHook] 釣到魚之後的處理（換餌、換預設組合、停手條件、計數）暫停，遊戲本身照常。若遊戲剛改版，請等插件更新。"));
        }
        catch
        {
            // 回報本身也不可以把例外送回原生框架。
        }
    }
}