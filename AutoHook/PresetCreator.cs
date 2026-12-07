using System;
using ECommons.ImGuiMethods;
using System.Collections.Generic;
using System.Linq;
using AutoHook.Classes;
using AutoHook.Configurations;
using AutoHook.Data;
using AutoHook.Enums;
using AutoHook.Fishing;
using AutoHook.Resources.Localization;
using AutoHook.Ui;
using AutoHook.Utils;
using Dalamud.Interface.Colors;
using Dalamud.Interface.Utility;
using Dalamud.Bindings.ImGui;


namespace AutoHook;

// ReSharper disable LocalizableElement
public class PresetCreator
{
    
    private readonly FishingPresets Presets = Service.Configuration.HookPresets;
    
    private string _newPresetName = "";
    private ImportedFish? _selectedTargetFish;
    private List<ImportedFish> _presetMoochList = [];
    private List<(ImportedFish, int)> _presetPrepList = [];
    private bool _includeTimers;
    private bool _includeIntPrep;
    private bool _fishEyes;
    private bool _createAnglersPreset;

    private void DrawHeader()
    {
        ImGui.PushTextWrapPos();
        ImGui.TextColored(ImGuiColors.DalamudYellow,
            "!!! Experimental Feature !!! \nThis is not optimized at the moment and its just a starting point\nJoin the discord and leave a suggestion on how to improve");
        ImGui.PopTextWrapPos();

        DrawUtil.TextV("Selected the target fish");
        DrawUtil.DrawComboSelector(
            GameRes.ImportedFishes.Where(f => !f.IsSpearFish).ToList(),
            item => item.Name,
            _selectedTargetFish?.Name ?? UIStrings.None,
            item => SetSelectedFish(item));

        DrawUtil.TextV("Preset Name: ");
        ImGui.SetNextItemWidth(220f.Scale());
        if (ImGui.InputTextWithHint("###input", $"Auto - {_selectedTargetFish?.Name ?? "Preset Name"}",
                ref _newPresetName, 64, ImGuiInputTextFlags.AutoSelectAll))
        {
        }
    }

    private void SetSelectedFish(ImportedFish fish)
    {
        ResetOptions();
        _selectedTargetFish = fish;
    }
    
    private void ResetOptions()
    {
        _newPresetName = string.Empty;
        _selectedTargetFish = null;
        _includeTimers = false;
        _includeIntPrep = false;
        _fishEyes = false;
        _createAnglersPreset = false;
        _presetMoochList = new List<ImportedFish>();
        _presetPrepList = new List<(ImportedFish, int)>();
    }

    public void DrawPresetGenerator()
    {
        try
        {
            DrawHeader();

            if (_selectedTargetFish == null)
                return;

            DrawUtil.SpacingSeparator();
            ImGui.TextWrapped(
                $"{UIStrings.InitialBait_} {MultiString.GetItemName(_selectedTargetFish.InitialBait)}");
            
            if (_selectedTargetFish.Mooches.Count > 0)
            {
                if (_presetMoochList.Count == 0)
                    _presetMoochList = FishPresetGenerator.ResolveMooches(_selectedTargetFish);
                
                DrawUtil.TextV(
                    $"Mooch order: {string.Join(" > ", _presetMoochList.Select(fish => $"{fish.Name} {GetBiteType(fish.BiteType)}"))}");
            }

            DrawUtil.Checkbox("Include fish hooking timers", ref _includeTimers,
                "The values are based on the info available on TeamCraft and are not 100% accurate");

            if (_selectedTargetFish.Predators.Count > 0)
            {
                DrawUtil.Checkbox("Include intuition preparation in the same preset > READ", ref _includeIntPrep,
                    "Even more experimental, works well with 1 fish requirement but 2 or more idk about that (will be improved)");
                
                if (_presetPrepList.Count == 0)
                    _presetPrepList = FishPresetGenerator.ResolvePredators(_selectedTargetFish);
                
                if (_includeIntPrep)
                {
                    DrawUtil.TextV($"Intuition Prep:\n{string.Join("\n", _presetPrepList.Select(fish
                        => $"{fish.Item2}x {fish.Item1.Name} {GetBiteType(fish.Item1.BiteType)} ({MultiString.GetItemName(fish.Item1.InitialBait)})"))}");
                }
            }

            DrawUtil.Checkbox("Setup Auto Casting for Fish Eyes", ref _fishEyes,
                "This is a simple setup, useful for catching old expansions big fishes");

            if (_fishEyes)
            {
                ImGui.Indent();
                ImGui.PushTextWrapPos();

                if (_presetMoochList.Count > 0)
                {
                    ImGui.TextColored(ImGuiColors.DalamudYellow,
                        "Since this fish requires mooching, its recommended to start with 10 Anglers Art for Makeshift Bait.");

                    DrawUtil.Checkbox("Create a Anglers Art stacking preset (versatile lure)",
                        ref _createAnglersPreset);
                }

                ImGui.PopTextWrapPos();
                ImGui.Unindent();
            }

            if (ImGui.Button(UIStrings.CreatePresetAndClose))
            {
                GeneratePreset(_presetMoochList, _presetPrepList);
            }
        }
        catch (Exception e)
        {
            Service.PluginLog.Error(e.Message);
        }
    }

    private void GeneratePreset(List<ImportedFish> moochList, List<(ImportedFish, int)> prepList)
    {
        if (_selectedTargetFish == null)
            return;

        if (_newPresetName == string.Empty)
            _newPresetName = $"Auto - {_selectedTargetFish.Name} {DateTime.Now}";

        var newPreset = FishPresetGenerator.Build(_selectedTargetFish, _newPresetName, moochList, prepList,
            new FishPresetGenerator.Options(_includeTimers, _includeIntPrep, _fishEyes));

        if (_createAnglersPreset)
        {
            var anglers = CreateAnglerPreset();
            anglers.ExtraCfg.AnglerStackQtd = 10;
            anglers.ExtraCfg.SwapBaitAnglersArt = true;
            anglers.ExtraCfg.BaitToSwapAnglersArt = new BaitFishClass(newPreset.ExtraCfg.ForcedBaitId);
            anglers.ExtraCfg.SwapPresetAnglersArt = true;
            anglers.ExtraCfg.PresetToSwapAnglersArt = newPreset.PresetName;
            
            Presets.CustomPresets.Add(anglers);
        }
        
        Service.Save();
        Presets.CustomPresets.Add(newPreset);
        
        ResetOptions();

        Service.Save();

        TabFishingPresets.OpenPresetGen = false;
    }

    private CustomPresetConfig CreateAnglerPreset()
    {
        CustomPresetConfig anglers = new($"Auto -  StackAngler {DateTime.Now}");

        var bait = new HookConfig(29717); // versatile lure
        
        anglers.ExtraCfg.Enabled = true;
        anglers.ExtraCfg.ForceBaitSwap = true;
        anglers.ExtraCfg.ForcedBaitId = 29717;
        
        anglers.AutoCastsCfg.EnableAll = true;
        anglers.AutoCastsCfg.CastLine.Enabled = true;
        anglers.AutoCastsCfg.CastPatience.Enabled = true;
        anglers.AutoCastsCfg.CastCordial.Enabled = true;
        anglers.AutoCastsCfg.DontCancelMooch = false;

        anglers.AddItem(bait);

        return anglers;
    }

    private CustomPresetConfig CreateAnglerPresetTest()
    {
        CustomPresetConfig anglers = new($"Auto - 600gp StackAngler {DateTime.Now}");

        var bait = new HookConfig(29717); // versatile lure
        bait.NormalHook.UseDoubleHook = true;
        bait.NormalHook.UseTripleHook = true;

        anglers.ExtraCfg.Enabled = true;
        anglers.ExtraCfg.ForceBaitSwap = true;
        anglers.ExtraCfg.ForcedBaitId = 29717;

        anglers.AutoCastsCfg.EnableAll = true;
        anglers.AutoCastsCfg.CastCordial.Enabled = true;
        anglers.AutoCastsCfg.CastPrizeCatch.Enabled = true;
        anglers.AutoCastsCfg.CastPrizeCatch.GpThreshold = 600;
        anglers.AutoCastsCfg.CastLine.Enabled = true;
        anglers.AutoCastsCfg.DontCancelMooch = false;
        
        anglers.AddItem(bait);

        return anglers;
    }

    private static string GetBiteType(BiteType bite)
        => bite switch
        {
            BiteType.Weak => "(!)",
            BiteType.Strong => "(!!)",
            BiteType.Legendary => "(!!!)",
            _ => "Error",
        };
}