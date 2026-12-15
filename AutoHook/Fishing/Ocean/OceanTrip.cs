using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using AutoHook.Configurations;
using AutoHook.SeFunctions;
using AutoHook.Utils;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using FishingState = AutoHook.Enums.FishingState;

// 本檔假設與契約：OceanTripMachine 的遊戲端轉接。只在框架執行緒跑（Framework.Update、指令、設定視窗），
// 原生指標只在讀取當下用、不留到下一拍；跨拍只存數值（座標、列號、GUID 字串）。
// 不按任何原生視窗（報名、結算畫面一律不碰），只拋竿、換 preset／釣餌、透過 vnavmesh 走路。
namespace AutoHook.Fishing.Ocean;

internal sealed class OceanTrip : IOceanTripEffects, IDisposable
{
    private const uint FisherJobId = 18;
    private const long StepIntervalMs = 100;
    private const long BaitVerifyDelayMs = 1000;
    private const long MovingWindowMs = 300;
    private const float MoveEpsilon = 0.03f;
    private const string NavOwner = @"AutoHook.OceanTrip";
    private const string LogPrefix = @"[出海垂釣] ";

    // 船邊可拋竿的範圍（兩艘船同一套甲板），座標取自上游 AutoHook 的 ValidFishingRegions。
    private const float DeckY = 6.711f;
    private static readonly (float X, float MinZ, float MaxZ)[] Rails =
    [
        (7.1f, -12f, -4f),
        (7.1f, -2f, 3f),
        (-7.1f, -11f, 3.5f),
    ];

    private static OceanTripConfig Cfg => Service.Configuration.OceanTrip;

    private readonly OceanTripMachine _machine;
    private long _nextStepAt;
    private bool _hasPos;
    private Vector3 _lastPos;
    private long _lastMovedAt;
    private Vector3 _walkTarget;
    private string? _presetBefore;
    private bool _presetChanged;
    private int _verifyBaitId;
    private long _verifyAfter;
    private bool _verifyResent;

    public OceanTripView View { get; private set; }
    public OceanTripPhase Phase => _machine.Phase;
    public string LastNote => _machine.LastNote;

    /// <summary>
    /// 自動拋竿要先等出海垂釣：幻海流規則還沒套、或規則的釣餌到了該確認的時候。
    /// 竿子收回時下一拍（或當幀）就處理掉，所以最多擋一拍；沒在執行時恆 false。
    /// </summary>
    internal bool HoldCast => _machine.Phase != OceanTripPhase.Idle
                              && (_machine.RulePending || BaitVerifyDue(Environment.TickCount64));

    private bool BaitVerifyDue(long now) => _verifyBaitId != 0 && now >= _verifyAfter;

    public OceanTrip()
    {
        _machine = new OceanTripMachine(this);
        Service.Framework.Update += OnUpdate;
    }

    public void Dispose()
    {
        Service.Framework.Update -= OnUpdate;
        RequestStop(@"AutoHook 正在卸載");
    }

    public void RequestStart()
    {
        try
        {
            var now = Environment.TickCount64;
            _hasPos = false;
            var inputs = Read(now);
            if (!_machine.Start(inputs, now, out var reason))
            {
                ChatQueue.Print(@$"[AutoHook] 出海垂釣沒有開始：{reason}");
                Service.PrintInfo(LogPrefix + @$"沒有開始：{reason}");
                return;
            }

            _presetBefore = Service.Configuration.HookPresets.SelectedGuid;
            _presetChanged = false;
            ChatQueue.Print(@"[AutoHook] 出海垂釣自動化已開始（/ahocean stop 或設定視窗的停止鈕可隨時停下）");
        }
        catch (Exception e)
        {
            Service.PluginLog.Warning(e, LogPrefix + @"開始時擲出例外");
            ChatQueue.Print(@$"[AutoHook] 出海垂釣沒有開始：內部錯誤（{e.GetType().Name}）");
        }
    }

    public void RequestStop(string reason)
    {
        try
        {
            _machine.Stop(reason);
        }
        catch (Exception e)
        {
            Service.PluginLog.Warning(e, LogPrefix + @"停止時擲出例外");
        }
    }

    private void OnUpdate(IFramework _)
    {
        if (_machine.Phase == OceanTripPhase.Idle)
            return;

        var now = Environment.TickCount64;
        // 有規則或換餌確認等著時，竿子一收回就當幀處理：本處理器排在自動釣魚前面，換餌會早於自動拋竿。
        if (now < _nextStepAt && !(HoldCast && Service.BaitManager.FishingState is FishingState.PoleReady or FishingState.NotFishing))
            return;
        _nextStepAt = now + StepIntervalMs;

        // 同一插件的 Framework.Update 共用一個 try/catch：這裡擲出去會讓排在後面的自動釣魚整幀跳過。
        try
        {
            // 讀取畫面裡 LocalPlayer 會短暫為 null：跳過這一拍，只有 IsLoggedIn 為假才當成登出。
            if (Service.ClientState.IsLoggedIn && Service.Objects.LocalPlayer == null)
                return;

            var inputs = Read(now);
            VerifyBait(inputs, now);
            _machine.Step(inputs, now);
        }
        catch (Exception e)
        {
            Service.PluginLog.Warning(e, LogPrefix + @"每拍處理擲出例外，停止出海垂釣自動化");
            try
            {
                _machine.Stop(@$"內部錯誤（{e.GetType().Name}），已停止");
            }
            catch (Exception inner)
            {
                Service.PluginLog.Warning(inner, LogPrefix + @"停止時又擲出例外");
            }
        }
    }

    private OceanTripInputs Read(long now)
    {
        var player = Service.Objects.LocalPlayer;
        var i = new OceanTripInputs
        {
            LoggedIn = Service.ClientState.IsLoggedIn && player != null,
            PluginEnabled = Service.Configuration.EffectivePluginEnabled,
            UnavailableReason = AutoHook.Plugin.HookManager.UnavailableReason,
            TerritoryId = Service.ClientState.TerritoryType,
            WalkToRailing = Cfg.WalkToRailing,
            HookBusy = Service.TaskManager.IsBusy,
        };
        i.OnBoatTerritory = OceanData.IsBoatTerritory(i.TerritoryId);
        if (i.UnavailableReason == null && !DirectorResolved)
            i.UnavailableReason = @"遊戲改版後讀不到出海垂釣的狀態（遊戲位址對不上），請等插件更新";

        if (player != null)
        {
            i.IsFisher = player.ClassJob.RowId == FisherJobId;
            var pos = player.Position;
            if (!_hasPos || Vector3.Distance(pos, _lastPos) > MoveEpsilon)
            {
                if (_hasPos)
                    _lastMovedAt = now;
                _lastPos = pos;
                _hasPos = true;
            }

            i.IsMoving = now - _lastMovedAt < MovingWindowMs;
            i.DistanceToWalkTarget = Vector2.Distance(new Vector2(pos.X, pos.Z), new Vector2(_walkTarget.X, _walkTarget.Z));
        }

        View = ReadView();
        i.OceanActive = View.OceanActive;
        i.Route = View.Route;
        i.Status = View.Status;
        i.Zone = View.Zone;
        i.Spectral = View.Spectral;
        i.TimeLeft = View.TimeLeft;

        var line = Service.BaitManager.FishingState;
        i.Line = line switch
        {
            FishingState.NotFishing => OceanLineState.NotFishing,
            FishingState.PoleReady => OceanLineState.LineIn,
            _ => OceanLineState.Busy,
        };
        i.CastAvailable = i.LoggedIn && PlayerRes.IsCastAvailable();
        if (_machine.Phase == OceanTripPhase.Walking)
            i.WalkRunning = NavIsRunning();

        return i;
    }

    // 改版後特徵碼沒解到時，呼叫這個函式指標＝存取違規（try/catch 攔不到）⇒ 先判。
    private static unsafe bool DirectorResolved => EventFramework.MemberFunctionPointers.GetInstanceContentDirector != null;

    /// <summary>船上狀態的數值快照（不在船上＝OceanActive false）。設定視窗沒在跑時也用它顯示。</summary>
    public static unsafe OceanTripView ReadView()
    {
        if (!DirectorResolved)
            return default;

        var eventFramework = EventFramework.Instance();
        var ocean = eventFramework == null ? null : eventFramework->GetInstanceContentOceanFishing();
        if (ocean == null)
            return default;

        var route = ocean->CurrentRoute;
        var zone = ocean->CurrentZone;
        var left = ocean->InstanceContentDirector.ContentDirector.ContentTimeLeft - ocean->TimeOffset;
        var (spot, time) = OceanData.Stop(route, zone);
        return new OceanTripView(true, route, (OceanStatus)(uint)ocean->Status, zone, spot, time,
            ocean->SpectralCurrentActive, left is >= 0f and <= 3600f ? left : null);
    }

    void IOceanTripEffects.Log(string message) => Service.PrintInfo(LogPrefix + message);

    void IOceanTripEffects.Warn(string message)
    {
        Service.PrintInfo(LogPrefix + message);
        ChatQueue.Print(@"[AutoHook] 出海垂釣：" + message);
    }

    void IOceanTripEffects.Cast(string reason)
    {
        Service.PrintInfo(LogPrefix + reason);
        AutoHook.Plugin.HookManager.TripCast();
    }

    bool IOceanTripEffects.StartWalk()
    {
        var player = Service.Objects.LocalPlayer;
        if (player == null)
            return false;

        var from = player.Position;
        var target = PickRailPoint(from, player.EntityId);
        var approach = new Vector3(target.X > 0 ? target.X - 1.1f : target.X + 1.1f, DeckY, target.Z);
        _walkTarget = target;
        try
        {
            Service.PluginInterface.GetIpcSubscriber<List<Vector3>, bool, string, object>(@"vnavmesh.Path.MoveToOwned")
                .InvokeAction([approach, target], false, NavOwner);
        }
        catch (Exception e)
        {
            Service.PrintInfo(LogPrefix + @$"vnavmesh 走路要求送不出去（{e.GetType().Name}：{e.Message}）");
            return false;
        }

        Service.PrintInfo(LogPrefix + @$"走向船邊 {target.X:F1}, {target.Z:F1}（目前 {from.X:F1}, {from.Z:F1}）");
        return true;
    }

    void IOceanTripEffects.StopWalk()
    {
        try
        {
            Service.PluginInterface.GetIpcSubscriber<string, bool>(@"vnavmesh.Path.StopIfOwner").InvokeFunc(NavOwner);
        }
        catch (Exception e)
        {
            Service.PrintInfo(LogPrefix + @$"停止 vnavmesh 走路失敗（{e.GetType().Name}）");
        }
    }

    private static bool NavIsRunning()
    {
        try
        {
            return Service.PluginInterface.GetIpcSubscriber<string, bool>(@"vnavmesh.Path.IsRunningOwned").InvokeFunc(NavOwner);
        }
        catch (Exception)
        {
            return false;
        }
    }

    // 選離其他玩家最遠（夠遠就好）的船邊點，平手時選離自己近的，避免和別人疊在同一格。
    private static Vector3 PickRailPoint(Vector3 from, uint selfId)
    {
        var me = new Vector2(from.X, from.Z);
        var others = Service.Objects.OfType<IPlayerCharacter>()
            .Where(p => p.EntityId != selfId)
            .Select(p => new Vector2(p.Position.X, p.Position.Z))
            .ToList();

        var best = new Vector3(Rails[0].X, DeckY, (Rails[0].MinZ + Rails[0].MaxZ) / 2);
        var bestClear = -1f;
        var bestDist = float.MaxValue;
        foreach (var (x, minZ, maxZ) in Rails)
        {
            for (var k = 0; k <= 4; k++)
            {
                var z = minZ + (maxZ - minZ) * k / 4f;
                var p = new Vector2(x, z);
                var clear = others.Count == 0 ? 3f : Math.Min(3f, others.Min(o => Vector2.Distance(o, p)));
                var dist = Vector2.Distance(me, p);
                if (clear > bestClear + 0.01f || (Math.Abs(clear - bestClear) <= 0.01f && dist < bestDist))
                {
                    bestClear = clear;
                    bestDist = dist;
                    best = new Vector3(x, DeckY, z);
                }
            }
        }

        return best;
    }

    void IOceanTripEffects.ApplyRule(uint zone, bool spectral)
    {
        var (spot, time) = OceanData.Stop(View.Route, zone);
        var routeName = OceanData.RouteName(View.Route);
        var where = @$"{routeName} 第 {zone + 1} 站 {OceanData.SpotName(spot)}（{OceanData.TimeName(time)}）{(spectral ? @"幻海流" : @"一般")}";
        var rule = OceanStopRule.Match(Cfg.Rules, routeName, spot, time);
        _verifyBaitId = 0;
        if (rule == null)
        {
            Service.PrintInfo(LogPrefix + @$"{where}：沒有設定規則，維持目前的 preset 與釣餌");
            return;
        }

        var parts = new List<string>();
        var presetName = spectral ? rule.SpectralPreset : rule.Preset;
        if (!string.IsNullOrEmpty(presetName) && presetName != @"-")
            parts.Add(SwapPreset(presetName));

        var baitId = spectral ? rule.SpectralBaitId : rule.BaitId;
        if (baitId > 0)
        {
            var result = Service.BaitManager.ChangeBait((uint)baitId);
            parts.Add(@$"釣餌 → {MultiString.GetItemName(baitId)}：{result}");
            if (result == BaitManager.ChangeBaitReturn.Success)
            {
                _verifyBaitId = baitId;
                _verifyAfter = Environment.TickCount64 + BaitVerifyDelayMs;
                _verifyResent = false;
            }
        }

        Service.PrintInfo(LogPrefix + @$"{where}：" + (parts.Count == 0 ? @"規則設定為不切換" : string.Join(@"；", parts)));
    }

    private string SwapPreset(string name)
    {
        var presets = Service.Configuration.HookPresets;
        var preset = presets.CustomPresets.FirstOrDefault(p => p.PresetName == name);
        if (preset == null)
            return @$"找不到 preset「{name}」，沒有切換";
        if (presets.SelectedPreset == preset)
            return @$"preset 已經是「{name}」";

        presets.SelectedPreset = preset;
        _presetChanged = true;
        Service.Save();
        return @$"preset → 「{name}」";
    }

    /// <summary>
    /// 規則換餌只看本機函式回傳；竿子下一次收著時再看一次身上的餌，沒換上就重送一次。
    /// 只比底餌：底餌已是規則的餌就不重送（不因為選了游動餌而重送、把游動餌選取洗掉）。
    /// </summary>
    private void VerifyBait(in OceanTripInputs i, long now)
    {
        if (!BaitVerifyDue(now) || i.Line == OceanLineState.Busy)
            return;

        var want = _verifyBaitId;
        var current = Service.BaitManager.Current;
        if (current == (uint)want)
        {
            _verifyBaitId = 0;
            return;
        }

        var wantName = MultiString.GetItemName(want);
        var currentName = MultiString.GetItemName((int)current);
        if (_verifyResent)
        {
            _verifyBaitId = 0;
            Service.PrintInfo(LogPrefix + @$"重送後身上仍是 {currentName}（#{current}），不是規則的 {wantName}（#{want}），不再重送");
            ChatQueue.Print(@$"[AutoHook] 出海垂釣：規則指定的釣餌「{wantName}」換不上去，先沿用目前的「{currentName}」");
            return;
        }

        _verifyResent = true;
        _verifyAfter = now + BaitVerifyDelayMs;
        var result = Service.BaitManager.ChangeBait((uint)want);
        Service.PrintInfo(LogPrefix + @$"規則的釣餌沒有換上（身上是 {currentName} #{current}），重送一次 → {wantName}：{result}");
        if (result != BaitManager.ChangeBaitReturn.Success)
            _verifyBaitId = 0;
    }

    void IOceanTripEffects.Ended(string reason, bool finished)
    {
        _verifyBaitId = 0;
        Service.PrintInfo(LogPrefix + (finished ? @"完成：" : @"停止：") + reason);
        ChatQueue.Print(@$"[AutoHook] 出海垂釣自動化{(finished ? @"結束" : @"已停止")}：{reason}");

        if (!_presetChanged || !Cfg.RestorePresetAfterTrip)
            return;

        _presetChanged = false;
        var presets = Service.Configuration.HookPresets;
        var before = presets.CustomPresets.FirstOrDefault(p => p.UniqueId.ToString() == _presetBefore);
        presets.SelectedPreset = before;
        Service.Save();
        Service.PrintInfo(LogPrefix + @$"preset 換回開始前的「{before?.PresetName ?? Service.GlobalPresetName}」");
    }
}

internal readonly record struct OceanTripView(
    bool OceanActive,
    uint Route,
    OceanStatus Status,
    uint Zone,
    uint SpotId,
    uint TimeId,
    bool Spectral,
    float? TimeLeft);
