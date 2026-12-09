using ECommons.ImGuiMethods;
using AutoHook.Conditions;
using AutoHook.Data;
using AutoHook.Utils;
using Dalamud.Interface.Colors;
using Dalamud.Interface.Utility;
using FFXIVClientStructs.FFXIV.Client.Game;
using Dalamud.Bindings.ImGui;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Numerics;
using AutoHook.Resources.Localization;
using Dalamud.Interface.Utility.Raii;
using ECommons.Throttlers;
using TcUiKit;

namespace AutoHook.Classes;

public abstract class BaseActionCast
{
    // GP 按鈕欄的起點：上游舊公式在出廠字級排出 266.67，保留這個寬度，只改成照字級放大一次（舊式把 GlobalScale 乘了兩次）。
    private static float GpColumnX => (200f * 4f / 3f).Scale();

    protected BaseActionCast(string name, uint id, ActionType actionType = ActionType.Action)
    {
        Name = name;
        Id = id;
        Enabled = false;

        ActionType = actionType;

        if (actionType == ActionType.Action && id != IDs.Actions.ThaliaksFavor)
            GpThreshold = (int)PlayerRes.CastActionCost(Id, ActionType);
    }

    [NonSerialized] public string Name;

    [NonSerialized] public string HelpText = @"";

    [DefaultValue(false)] public bool Enabled;

    public uint Id;

    public int GpThreshold;

    [NonSerialized] public bool IsSpearFishing;

    [DefaultValue(true)] public bool GpThresholdAbove { get; set; } = true;

    public virtual bool DoesCancelMooch() => false;

    [DefaultValue(true)] public bool DontCancelMooch = true;

    public virtual bool RequiresAutoCastAvailabl() => false;

    public virtual bool RequiresTimeWindow() => false;

    public virtual int Priority { get; set; }

    [NonSerialized] public ActionType ActionType;

    /// <summary>
    /// 上游 config v6 起「什麼時候放」寫成條件（AH6_／AH7_／資料夾匯出才有）。
    /// null／空群組＝不參與，既有 preset 行為不變；含不認得的條件＝不放（多放一次會耗 GP、打斷以小釣大）。
    /// </summary>
    public ConditionSet? ConditionSet { get; set; }

    /// <summary>上游這幾種技能本來就不看條件（以小釣大II、食物、全部放生）。</summary>
    protected virtual bool HonorsConditionSet => true;

    protected virtual ConditionContext ActionConditionContext() => ConditionContext.ForAction();

    private bool ConditionSetAllows()
    {
        if (!HonorsConditionSet || !ConditionEvaluator.HasGroups(ConditionSet))
            return true;

        return ConditionEvaluator.Passes(ConditionSet, ActionConditionContext(), unconfiguredResult: true,
            unsupportedResult: false, where: @$"自動施放 {GetName()}");
    }

    public virtual void SetThreshold(int newCost)
    {
        var actionCost = Id == IDs.Actions.ThaliaksFavor ? 0 : (int)PlayerRes.CastActionCost(Id, ActionType);

        GpThreshold = (newCost < 0) ? 0 : Math.Max(newCost, actionCost);

        Service.Save();
    }

    public bool IsAvailableToCast(bool ignoreCurrentMooch = false)
    {
        if (!Enabled)
            return false;

        if (DoesCancelMooch() && PlayerRes.IsMoochAvailable() && DontCancelMooch && !ignoreCurrentMooch)
        {
            return false;
        }

        var condition = CastCondition() && ConditionSetAllows();

        var currentGp = PlayerRes.GetCurrentGp();

        bool hasGp;

        if (GpThresholdAbove)
            hasGp = currentGp >= GpThreshold;
        else
            hasGp = currentGp <= GpThreshold;

        var actionAvailable = PlayerRes.ActionTypeAvailable(Id, ActionType);

        if (EzThrottler.Throttle("LogActions",1000))
            Service.PrintVerbose(
                @$"[BaseAction] {Name} - GpCheck:{hasGp}, ActionAvailable: {actionAvailable}, OtherConditions: {condition}");

        return hasGp && actionAvailable && condition;
    }

    public abstract bool CastCondition();

    public virtual string GetName() => "";

    public virtual int GetPriority() => Priority;

    protected delegate void DrawOptionsDelegate();

    protected virtual DrawOptionsDelegate? DrawOptions => null;

    public abstract bool IsExcludedPriority { get; set; }

    public virtual void DrawConfig(List<BaseActionCast>? availableActs = null)
    {
        ImGui.PushID(@$"{GetName()}_cfg");
        
        if (DrawOptions != null)
        {
            if (DrawUtil.Checkbox(@$"###{GetName()}", ref Enabled, HelpText, true))
            {
                Service.PrintDebug(@$"[BaseAction] {Name} - {(Enabled ? @"Enabled" : @"Disabled")}");
                Service.Save();
            }

            ImGui.SameLine(0,3);
            
            var x = ImGui.GetCursorPosX();
            if (ImGui.TreeNodeEx(@$"{GetName()}", ImGuiTreeNodeFlags.FramePadding))
            {
                ImGui.SameLine(GpColumnX);
                DrawGpThreshold();
                DrawUpDownArrows(availableActs);
                ImGui.SetCursorPosX(x);
                ImGui.BeginGroup();
                DrawOptions?.Invoke();
                ImGui.Separator();
                ImGui.EndGroup();
                ImGui.TreePop();
            }
            else
            {
                ImGui.SameLine(GpColumnX);
                DrawGpThreshold();
                DrawUpDownArrows(availableActs);
            }
        }
        else
        {
            if (DrawUtil.Checkbox(@$"###{GetName()}", ref Enabled, HelpText, true))
            {
                Service.PrintDebug(@$"[BaseAction] {Name} - {(Enabled ? @"Enabled" : @"Disabled")}");
                Service.Save();
            }

            ImGui.SameLine(0, 28f.Scale());
            ImGui.Text(@$"{GetName()}");
            ImGui.SameLine(GpColumnX);
            DrawGpThreshold();
            DrawUpDownArrows(availableActs);
        }
        ImGui.PopID();
    }

    public virtual void DrawConfigOptions()
    {
        DrawOptions?.Invoke();
    }
    
    private void DrawUpDownArrows(List<BaseActionCast>? availableActs)
    {
        if (availableActs is null || IsExcludedPriority) return;

        if (GetPriority() == 0) //failsafe I guess
        {
            Priority = availableActs.MaxBy(x => x.Priority)!.Priority + 1;
        }

        ImGui.NextColumn();

        ImGui.SameLine();

        // 按下箭頭會在中間交換優先序；EndDisabled 必須照推入當下的判定，不能重算。
        var upDisabled = !availableActs.Any(x => x.Priority < Priority && !x.IsExcludedPriority);
        if (upDisabled)
            ImGui.BeginDisabled();

        if (ImGui.ArrowButton(@"###UpArrow", ImGuiDir.Up))
        {
            if (availableActs.Any(x => x.Priority < Priority && !x.IsExcludedPriority))
            {
                var nextAct = availableActs.Where(x => x.Priority < Priority && !x.IsExcludedPriority)
                    .OrderByDescending(x => x.Priority).First();
                nextAct.Priority = this.Priority;
                this.Priority--;
            }
        }

        if (upDisabled)
            ImGui.EndDisabled();
        TcUi.HoverTip(UIStrings.Auto_Cast_Sort_Notice);

        ImGui.SameLine();

        var downDisabled = !availableActs.Any(x => x.Priority > Priority && !x.IsExcludedPriority);
        if (downDisabled)
            ImGui.BeginDisabled();

        if (ImGui.ArrowButton(@"###DownArrow", ImGuiDir.Down))
        {
            if (availableActs.Any(x => x.Priority > Priority && !x.IsExcludedPriority))
            {
                var lastAct = availableActs.Where(x => x.Priority > Priority && !x.IsExcludedPriority)
                    .OrderBy(x => x.Priority).First();
                lastAct.Priority = this.Priority;
                this.Priority++;
            }
        }

        if (downDisabled)
            ImGui.EndDisabled();
        TcUi.HoverTip(UIStrings.Auto_Cast_Sort_Notice);
    }

    public virtual void DrawGpThreshold()
    {
        ImGui.PushID(@$"{GetName()}_gp");
        if (ImGui.Button($"GP"))
        {
            ImGui.OpenPopup(strId: @"gp_cfg");
        }

        if (ImGui.BeginPopup(@"gp_cfg"))
        {
            using (var item = ImRaii.Child("###gp_cfg2", new Vector2(175, 125).Scale(), true))
            {
                if (ImGui.Button(@" X "))
                    ImGui.CloseCurrentPopup();
                ImGui.SameLine();
                ImGui.TextColored(ImGuiColors.DalamudYellow, @$"GP - {GetName()}");

                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip(
                        @$"{GetName()} {UIStrings.WillBeUsedWhenYourGPIsEqualOr} {(GpThresholdAbove ? UIStrings.Above : UIStrings.Below)} {GpThreshold}");

                ImGui.Separator();
                if (ImGui.RadioButton(UIStrings.Above, GpThresholdAbove))
                {
                    GpThresholdAbove = true;
                    Service.Save();
                }

                //ImGui.SameLine();

                if (ImGui.RadioButton(UIStrings.Below, GpThresholdAbove == false))
                {
                    GpThresholdAbove = false;
                    Service.Save();
                }

                //ImGui.SameLine();

                ImGui.SetNextItemWidth(100f.Scale());
                if (ImGui.InputInt(UIStrings.GP, ref GpThreshold, 1, 1))
                {
                    GpThreshold = Math.Max(GpThreshold, 0);
                    SetThreshold(GpThreshold);
                    Service.Save();
                }
            }

            ImGui.EndPopup();
        }

        ImGui.PopID();
    }
}