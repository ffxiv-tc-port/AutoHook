using AutoHook.Data;
using ECommons.ImGuiMethods;
using AutoHook.Resources.Localization;
using AutoHook.Spearfishing.Struct;
using AutoHook.Utils;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Windowing;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Dalamud.Bindings.ImGui;
using System;
using System.Linq;
using System.Numerics;
using AutoHook.Classes;
using AutoHook.Configurations;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Interface.Colors;
using ECommons.Automation;
using ECommons.Automation.NeoTaskManager;
using InteropGenerator.Runtime;

namespace AutoHook.Spearfishing;

internal class AutoGig : Window, IDisposable
{
    private const ImGuiWindowFlags WindowFlags = ImGuiWindowFlags.NoDecoration
                                                 | ImGuiWindowFlags.NoInputs
                                                 | ImGuiWindowFlags.AlwaysAutoResize
                                                 | ImGuiWindowFlags.NoFocusOnAppearing
                                                 | ImGuiWindowFlags.NoNavFocus
                                                 | ImGuiWindowFlags.NoBackground;

    private float _uiScale = 1;
    private Vector2 _uiPos = Vector2.Zero;
    private Vector2 _uiSize = Vector2.Zero;
    private unsafe SpearfishWindow* _addon = null;
    private bool checkForNullAddon = false;

    private int currentNode = 0;

    private readonly SpearFishingPresets _gigCfg = Service.Configuration.AutoGigConfig;
    
    public static string Gig = "Gig";
    
    private TaskManager _taskManager = TaskTimeoutLog.Attach(new TaskManager()
    {
        DefaultConfiguration = { TimeLimitMS = 10000, ShowDebug = false }
    }, "AutoGig");

    public AutoGig() : base(@"SpearfishingHelper", WindowFlags, true)
    {
        Service.WindowSystem.AddWindow(this);
        IsOpen = true;
        Service.Condition.ConditionChange += Condition_ConditionChange;
        Gig = MultiString.GetActionName(IDs.Actions.Gig);
    }

    private void Condition_ConditionChange(Dalamud.Game.ClientState.Conditions.ConditionFlag flag, bool value)
    {
        if (flag == (Dalamud.Game.ClientState.Conditions.ConditionFlag)85)
        {
            if (value)
                checkForNullAddon = false;
        }
    }

    public void Dispose()
    {
        Service.WindowSystem.RemoveWindow(this);
        Service.Condition.ConditionChange -= Condition_ConditionChange;
        Service.Save();
    }

    public override void Draw()
    {
        if (!_gigCfg.AutoGigHideOverlay || _gigCfg.AutoGigEnabled)
            DrawFishOverlay();
    }

    public unsafe void DrawSettings()
    {
        if (ImGui.Checkbox(UIStrings.Enable_AutoGig, ref _gigCfg.AutoGigEnabled))
        {
            // 使用者自己動了這個設定 ⇒ 他的選擇重新成為權威。
            IpcConfigOverrides.Clear(IpcConfigOverrides.AutoGigEnabledKey);
            Service.Save();
        }

        DrawUtil.DrawIpcOverrideMarker(IpcConfigOverrides.AutoGigEnabledKey);
        
        var selectedPreset = _gigCfg.SelectedPreset;
        
        ImGui.SameLine();

        if (DrawUtil.Checkbox(UIStrings.CatchEverything, ref _gigCfg.CatchAll, UIStrings.IgnoresPresets))
            Service.Save();

        DrawUtil.DrawComboSelector(
            _gigCfg.Presets,
            preset => preset.PresetName,
            _gigCfg.SelectedPreset?.PresetName ?? UIStrings.None,
            gig => _gigCfg.SelectedPreset = gig);
        
        ImGui.SetNextItemWidth(90f.Scale());
        if (selectedPreset != null)
        {
            ImGui.SameLine();
            ImGui.SetNextItemWidth(90f.Scale());
            if (ImGui.InputInt(UIStrings.Hitbox + @" ", ref selectedPreset.HitboxSize))
            {
                selectedPreset.HitboxSize = Math.Max(0, Math.Min(selectedPreset.HitboxSize, 300));
                Service.Save();
            }
        }
        
        ImGui.SameLine();

        if (_gigCfg.CatchAll)
            ImGui.TextColored(ImGuiColors.DalamudYellow, UIStrings.CatchAllGigWindow);
    }

    private unsafe void DrawFishOverlay()
    {
        _addon = (SpearfishWindow*)Service.GameGui.GetAddonByName("SpearFishing", 1).Address;

        if (!checkForNullAddon && (_addon == null || _addon->Base.WindowNode == null))
        {
            // 🔴 上面的條件是 (_addon == null || _addon->Base.WindowNode == null)：_addon 為 null 時也會進到這個區塊，
            //    所以兩種情況用 if／else if 分開報（對 null 解參考是 try/catch 攔不到的 AccessViolation）。
            //    checkForNullAddon 的語意是「只報一次、下次開始叉魚才重置」。
            if (_addon == null)
            {
                ChatQueue.PrintError(
                    $"AutoHook has detected a null addon whilst spearfishing. Please let us know in the Discord this happened.");
            }
            else if (_addon->Base.WindowNode == null)
            {
                ChatQueue.PrintError(
                    $"AutoHook has detected a null window whilst spearfishing. Please let us know in the Discord this happened.");
            }

            checkForNullAddon = true;
            return;
        }

        bool isOpen = _addon != null && _addon->Base.WindowNode != null;

        if (!isOpen)
            return;

        ImGui.SetNextWindowPos(new Vector2(_addon->Base.X + 5, _addon->Base.Y - 65));
        // ImGui 契約：不論 Begin 回什麼都要 End 一次。
        var settingsOpen = ImGui.Begin("gig###gig", ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoTitleBar);
        try
        {
            if (settingsOpen)
                DrawSettings();
        }
        finally
        {
            ImGui.End();
        }


        if (_gigCfg is { AutoGigEnabled: true, } && !IsSuppressedByLease())
        {
            if (!PlayerRes.HasStatus(IDs.Status.NaturesBounty) && _gigCfg.NatureBountyBeforeFish)
                PlayerRes.CastActionDelayed(IDs.Actions.NaturesBounty);
            
            GigFish(_addon->Fish1, _addon->Fish1Node);
            GigFish(_addon->Fish2, _addon->Fish2Node);
            GigFish(_addon->Fish3, _addon->Fish3Node);
        }
    }

    private bool _leaseNoticeLogged;

    /// <summary>
    /// 別的插件用暫停租約要 AutoHook 停手時（例：全艦隊急停），自動刺魚也停。
    /// 刻意只看租約、不看 <c>PluginEnabled</c>：<c>/ahoff</c> 不停刺魚是上游語意。
    /// </summary>
    private bool IsSuppressedByLease()
    {
        if (!PluginEnabledLeases.AnySuppressing)
        {
            _leaseNoticeLogged = false;
            return false;
        }

        if (!_leaseNoticeLogged)
        {
            _leaseNoticeLogged = true;
            var owners = string.Join(@"、", PluginEnabledLeases.Snapshot().Where(x => x.Suppressing).Select(x => x.Owner));
            Service.PrintInfo(@$"[自動刺魚] 被暫停租約壓制中（{(owners.Length == 0 ? @"?" : owners)}），這段期間不自動刺魚；租約解除後自動恢復。");
        }

        return true;
    }

    private unsafe void GigFish(SpearfishWindow.Info info, AtkResNode* node)
    {
        var drawList = ImGui.GetWindowDrawList();

        var gigHitbox = _gigCfg.SelectedPreset?.HitboxSize ?? 0;

        DrawGigHitbox(drawList, gigHitbox);

        if (_gigCfg.ThaliaksFavor.IsAvailableToCast())
            PlayerRes.CastActionDelayed(_gigCfg.ThaliaksFavor.Id, _gigCfg.ThaliaksFavor.ActionType,
                UIStrings.Thaliaks_Favor);

        if (!info.Available)
            return;

        var fish = _gigCfg.CatchAll ? GetCatchAllGig() : CheckFish(info);

        if (fish == null || !fish.Enabled)
            return;

        if (!PlayerRes.HasStatus(IDs.Status.NaturesBounty) && fish.UseNaturesBounty)
            PlayerRes.CastActionDelayed(IDs.Actions.NaturesBounty);

        // 🔴 node 來自 _addon->FishNNode,也就是同一份 UldManager 節點清單,同樣可能是 null。
        //    底下 node->X / node->Width / node->ScaleX 都會解參考它。
        //    ⚠️ 判斷刻意放在這裡而不是函式開頭:上面那些施法(塔利亞克斯的恩惠、自然的恩惠)
        //    與節點無關,提早返回會把它們一起停掉 —— 那是回退既有行為。
        if (node == null)
            return;

        var centerX = (_uiSize.X / 2);

        float fishHitbox = 0;

        // Im so tired of trying to figure this out someone help
        /*if (!info.InverseDirection)
            fishHitbox = (node->X * _uiScale) + (node->Width * node->ScaleX * _uiScale * 0.8f);
        else*/

        // did i fucking do it?
        if (info.InverseDirection)
            fishHitbox = (node->X * _uiScale) + (node->Width * node->ScaleX * _uiScale * (0.5f + (fish.RightOffset / 10)));
        else
            fishHitbox = (node->X * _uiScale) + (node->Width * node->ScaleX * _uiScale * (0.4f - (fish.LeftOffset / 10)));
        
        DrawFishHitbox(drawList, fishHitbox);

        if (fishHitbox >= (centerX - gigHitbox) && fishHitbox <= (centerX + gigHitbox))
        {
            _taskManager.Enqueue(() => { Chat.Instance.ExecuteCommand($"/ac \"{Gig}\""); });
        }
    }

    private BaseGig? CheckFish(SpearfishWindow.Info info)
    {
        var fishes = _gigCfg.SelectedPreset?.GetGigCurrentNode(currentNode);

        if (fishes is null || fishes.Count == 0)
            return null;

        return fishes.FirstOrDefault(f => f.Fish?.Speed == info.Speed && f.Fish?.Size == info.Size);
    }

    private BaseGig? GetCatchAllGig()
    {
        return new BaseGig(0) { Enabled = true, UseNaturesBounty = _gigCfg.CatchAllNaturesBounty };
    }

    private unsafe void DrawGigHitbox(ImDrawListPtr drawList, int gigHitbox)
    {
        if (!_gigCfg.AutoGigDrawGigHitbox)
            return;

        // 🔴 _addon 到這裡已經被 Draw() 的 isOpen 閘門守住,但 FishLines 是 UldManager 節點清單
        //    裡的一格,它自己還是可能是 null(視窗剛開、節點清單還沒配置好的那幾幀)。解參考 null 是
        //    try/catch 攔不到的 AccessViolation。取不到就這一幀不畫,下一幀再試。
        var fishLines = _addon->FishLines;
        if (fishLines == null)
            return;

        int space = gigHitbox;

        float startX = _uiSize.X / 2;
        float centerY = fishLines->Y * _uiScale;
        float endY = fishLines->Height * _uiScale;

        //Hitbox left
        var lineStart = _uiPos + new Vector2(startX - space, centerY);
        var lineEnd = lineStart + new Vector2(0, endY);
        drawList.AddLine(lineStart, lineEnd, 0xFF0000C0, 1 * ImGuiHelpers.GlobalScale);

        //Hitbox right
        lineStart = _uiPos + new Vector2(startX + space, centerY);
        lineEnd = lineStart + new Vector2(0, endY);
        drawList.AddLine(lineStart, lineEnd, 0xFF0000C0, 1 * ImGuiHelpers.GlobalScale);
    }

    private unsafe void DrawFishHitbox(ImDrawListPtr drawList, float fishHitbox)
    {
        if (!_gigCfg.AutoGigDrawFishHitbox)
            return;

        // 同 DrawGigHitbox:FishLines 可能是 null,解參考它是攔不到的 AccessViolation。
        var fishLines = _addon->FishLines;
        if (fishLines == null)
            return;

        var lineStart = _uiPos + new Vector2(fishHitbox, fishLines->Y * _uiScale);
        var lineEnd = lineStart + new Vector2(0, fishLines->Height * _uiScale);
        drawList.AddLine(lineStart, lineEnd, 0xFF20B020, 1 * ImGuiHelpers.GlobalScale);
    }

    private bool _isOpen = false;

    public override unsafe bool DrawConditions()
    {
        var lastOpen = _isOpen;

        _addon = (SpearfishWindow*)Service.GameGui.GetAddonByName(@"SpearFishing").Address;
        _isOpen = _addon != null && _addon->Base.WindowNode != null;

        if (!_isOpen)
            return false;

        if (_isOpen != lastOpen)
            SetFishTargets();

        return true;
    }

    private void SetFishTargets()
    {
        currentNode = 0;

        var tm = Service.TargetManager;

        if (tm.Target == null)
            return;

        if (tm.Target.ObjectKind != ObjectKind.GatheringPoint)
            return;

        currentNode = (int)tm.Target.BaseId;
    }

    public override unsafe void PreDraw()
    {
        if (_addon is null) return;
        _uiScale = _addon->Base.Scale;
        _uiPos = new Vector2(_addon->Base.X, _addon->Base.Y);
        _uiSize = new Vector2(_addon->Base.WindowNode->AtkResNode.Width * _uiScale,
            _addon->Base.WindowNode->AtkResNode.Height * _uiScale);

        Position = _uiPos;
        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = _uiSize,
            MaximumSize = Vector2.One * 10000,
        };
    }
}
