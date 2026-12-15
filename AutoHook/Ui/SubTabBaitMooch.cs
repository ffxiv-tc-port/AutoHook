using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using AutoHook.Classes;
using AutoHook.Configurations;
using AutoHook.Fishing;
using AutoHook.Resources.Localization;
using AutoHook.SeFunctions;
using AutoHook.Utils;
using Dalamud.Interface;
using Dalamud.Interface.Components;
using Dalamud.Interface.Utility.Raii;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using Dalamud.Bindings.ImGui;

namespace AutoHook.Ui;

public class SubTabBaitMooch
{
    private static CustomPresetConfig _preset = null!;

    public static void DrawHookTab(CustomPresetConfig preset)
    {
        _preset = preset;
        using var mainTab = ImRaii.TabBar(@"TabBarHooking", ImGuiTabBarFlags.NoTooltip);
        if (!mainTab)
            return;

        using (var tabBait = ImRaii.TabItem(UIStrings.Bait))
        {
            DrawUtil.HoveredTooltip(UIStrings.BaitTabHelpText);
            if (tabBait)
                DrawBody(preset.ListOfBaits, false);
        }

        using (var tabMooch = ImRaii.TabItem(UIStrings.Mooch))
        {
            DrawUtil.HoveredTooltip(UIStrings.MoochTabHelpText);
            if (tabMooch)
                DrawBody(preset.ListOfMooch, true);
        }
    }

    private static void DrawBody(List<HookConfig> list, bool isMooch)
    {
        if (!_preset.IsGlobal)
        {
            ImGui.Spacing();

            if (ImGui.Button(UIStrings.Add))
            {
                if (list.All(x => x.BaitFish.Id != -1))
                {
                    list.Add(new HookConfig(new BaitFishClass()));
                    Service.Save();
                }
            }

            var bait = isMooch ? UIStrings.Add_new_mooch : UIStrings.Add_new_bait;

            ImGui.SameLine();
            ImGui.Text(@$"{bait} ({list.Count})");
            ImGui.SameLine();
            ImGuiComponents.HelpMarker(UIStrings.TabPresets_DrawHeader_CorrectlyEditTheBaitMoochName);

            DrawUtil.Checkbox(@"找不到對應規則時不使用全域 preset", ref _preset.NoGlobalHookFallback,
                @"關閉（出廠）：這份 preset 沒有目前釣餌或以小釣大的啟用規則時，改用全域 preset 的「全部」規則提鉤。"
                + "\n" + @"開啟：改成不提鉤。釣餌與以小釣大兩頁共用同一個設定，會跟著 preset 一起匯出。");
            ImGui.Spacing();
        }
        
        using (var items = ImRaii.Child($"###BaitMoochItems", Vector2.Zero, false))
        {
            for (int idx = 0; idx < list?.Count; idx++)
            {
                var hook = list[idx];
                ImGui.PushID(@$"id###{idx}");

                string baitName = !_preset.IsGlobal ? hook.BaitFish.Name :
                    isMooch ? UIStrings.All_Mooches : UIStrings.All_Baits;

                var count = FishingManager.FishingHelper.GetFishCount(hook.UniqueId);
                var hookCounter = count > 0 ? @$"({UIStrings.Hooked_Counter} {count})" : "";

                if (DrawUtil.Checkbox($"###checkbox{idx}", ref hook.Enabled, UIStrings.EnabledConfigArrowhelpMarker,
                        true))
                    Service.Save();

                ImGui.SameLine(0, 6);
                var x = ImGui.GetCursorPosX();
                if (ImGui.CollapsingHeader(@$"{baitName} {hookCounter}###{idx}"))
                {
                    ImGui.SetCursorPosX(x);
                    ImGui.BeginGroup();
                    if (!_preset.IsGlobal)
                    {
                        ImGui.Spacing();
                        DrawInputSearchBar(hook, isMooch);
                        ImGui.SameLine();
                        DrawDeleteButton(hook);
                        ImGui.Spacing();
                    }

                    //rewrite TabBarsBaitMooch using ImRaii
                    using (var tabBarsBaitMooch = ImRaii.TabBar(@"TabBarsBaitMooch", ImGuiTabBarFlags.NoTooltip))
                    {
                        if (tabBarsBaitMooch)
                        {
                            using (var tabDefault = ImRaii.TabItem($"{UIStrings.DefaultSubTab}###Default"))
                            {
                                if (tabDefault)
                                    hook.NormalHook.DrawOptions();
                            }

                            using (var tabIntuition = ImRaii.TabItem($"{UIStrings.Intuition}###Intuition"))
                            {
                                if (tabIntuition)
                                    hook.IntuitionHook.DrawOptions();
                            }
                        }
                    }

                    ImGui.EndGroup();
                }

                DrawUtil.SpacingSeparator();

                ImGui.PopID();
            }
        }
    }

    private static readonly ChoiceCache BaitChoices = new(GameRes.AllBaitsId);
    private static readonly ChoiceCache MoochChoices = new(GameRes.AllMoochesId);

    /// <summary>下拉清單＝「全部」項＋GameRes 原清單。原清單載入後不再變動，依來源參照與筆數決定要不要重建。</summary>
    private sealed class ChoiceCache(int allId)
    {
        private List<BaitFishClass>? _source;
        private int _sourceCount = -1;
        private List<BaitFishClass> _choices = new();

        public List<BaitFishClass> Get(List<BaitFishClass> source)
        {
            if (!ReferenceEquals(source, _source) || source.Count != _sourceCount)
            {
                var choices = new List<BaitFishClass>(source.Count + 1) { new(allId) };
                choices.AddRange(source);
                _choices = choices;
                _source = source;
                _sourceCount = source.Count;
            }

            return _choices;
        }
    }

    private static void DrawInputSearchBar(HookConfig hookConfig, bool isMooch)
    {
        var list = isMooch ? MoochChoices.Get(GameRes.Fishes) : BaitChoices.Get(GameRes.Baits);

        // 「全部」項是快取共用的實例；選到時照舊給這筆設定一個自己的實例，不讓多筆設定共用同一個物件。
        DrawUtil.DrawComboSelector(
            list,
            item => item.Name,
            hookConfig.BaitFish.Name,
            item => hookConfig.BaitFish = item.Id is GameRes.AllBaitsId or GameRes.AllMoochesId
                ? new BaitFishClass(item.Id)
                : item);

        if (isMooch)
            return;

        ImGui.SameLine();

        if (ImGuiComponents.IconButton(FontAwesomeIcon.ArrowLeft))
        {
            unsafe
            {
                var p = PlayerState.Instance();
                if (p != null && p->FishingBait > 0) // just make sure bait is bait
                {
                    hookConfig.BaitFish = list.Single(x => x.Id == p->FishingBait);
                }
            }
        }

        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(UIStrings.UIUseCurrentBait);
    }

    private static void DrawDeleteButton(HookConfig hookConfig)
    {
        if (_preset.IsGlobal)
            return;

        using (ImRaii.Disabled(!ImGui.GetIO().KeyShift))
        {
            if (ImGuiComponents.IconButton(FontAwesomeIcon.Trash))
            {
                _preset.RemoveItem(hookConfig.UniqueId);
                Service.Save();
            }
        }

        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(UIStrings.HoldShiftToDelete);
    }
}