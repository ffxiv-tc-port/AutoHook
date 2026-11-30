using System.Collections.Generic;
using System.Linq;
using AutoHook.Classes;
using AutoHook.Configurations;
using AutoHook.Data;
using AutoHook.Enums;
using AutoHook.Fishing;
using AutoHook.Utils;

namespace AutoHook;

/// <summary>
/// 依 <c>fish_list.json</c> 的一列組出釣魚 preset。不碰 UI、不掛進設定（加入清單與選取由呼叫端做）。
/// UI 的 <see cref="PresetCreator"/> 與 IPC 共用：同輸入必須同輸出。
/// </summary>
internal static class FishPresetGenerator
{
    internal readonly record struct Options(bool IncludeTimers, bool IncludeIntPrep, bool FishEyes);

    /// <summary>以小釣大鏈（魚資料裡查不到的會被略過，判資料齊不齊用 <see cref="FindMissingData"/>）。</summary>
    internal static List<ImportedFish> ResolveMooches(ImportedFish target)
        => target.Mooches
            .Select(mooch => GameRes.ImportedFishes.FirstOrDefault(f => f.ItemId == mooch)).OfType<ImportedFish>()
            .ToList();

    /// <summary>前置魚與數量（魚資料裡查不到的會被略過）。</summary>
    internal static List<(ImportedFish, int)> ResolvePredators(ImportedFish target)
    {
        var list = new List<(ImportedFish, int)>();
        foreach (var predator in target.Predators)
        {
            var fish = GameRes.ImportedFishes.FirstOrDefault(f => f.ItemId == predator.itemId);
            if (fish != null)
                list.Add((fish, predator.qtd));
        }

        return list;
    }

    /// <summary>
    /// 產生 preset 需要、但魚資料裡缺的東西。空清單＝齊全。
    /// 前置魚查不到一律算缺（會改變是否走直感提鉤）；前置魚自己的餌與鏈只在要準備前置魚時才檢查。
    /// </summary>
    internal static List<string> FindMissingData(ImportedFish target, bool includeIntPrep)
    {
        var missing = new List<string>();
        CheckCatchable(target, "目標魚", missing);

        var predators = ResolvePredators(target);
        if (predators.Count != target.Predators.Count)
            missing.Add($"前置魚有 {target.Predators.Count - predators.Count} 種不在魚資料裡");

        if (includeIntPrep)
        {
            foreach (var (fish, _) in predators)
                CheckCatchable(fish, $"前置魚 {fish.ItemId}", missing);
        }

        return missing;
    }

    private static void CheckCatchable(ImportedFish fish, string label, List<string> missing)
    {
        if (fish.InitialBait <= 0)
            missing.Add($"{label}沒有起始釣餌");

        if (!HasBiteAndHook(fish))
            missing.Add($"{label}沒有咬鉤力道或提鉤種類");

        var chain = ResolveMooches(fish);
        if (chain.Count != fish.Mooches.Count)
            missing.Add($"{label}的以小釣大鏈有 {fish.Mooches.Count - chain.Count} 條魚不在魚資料裡");

        foreach (var mooch in chain.Where(m => !HasBiteAndHook(m)))
            missing.Add($"{label}的以小釣大鏈 {mooch.ItemId} 沒有咬鉤力道或提鉤種類");
    }

    private static bool HasBiteAndHook(ImportedFish fish)
        => fish.BiteType is BiteType.Weak or BiteType.Strong or BiteType.Legendary
           && fish.HookType is not (HookType.None or HookType.Unknown);

    internal static CustomPresetConfig Build(ImportedFish target, string presetName,
        List<ImportedFish> moochList, List<(ImportedFish, int)> prepList, Options opt)
    {
        // 有前置魚＝目標魚只在直感狀態下咬鉤，所以不論要不要準備前置魚都設直感提鉤。
        var isInt = prepList.Count > 0;

        var newPreset = new CustomPresetConfig(presetName);

        SetupBaitAndMooch(newPreset, target.InitialBait, target, moochList, opt.IncludeTimers, isInt);

        newPreset.ExtraCfg.Enabled = true;
        newPreset.ExtraCfg.ForceBaitSwap = true;
        newPreset.ExtraCfg.ForcedBaitId = target.InitialBait;

        if (opt.IncludeIntPrep)
            SetupIntPrep(newPreset, prepList, opt.IncludeTimers);

        if (opt.FishEyes)
            SetupFishEyes(newPreset, target);
        else
        {
            ref var ac = ref newPreset.AutoCastsCfg;
            ac.EnableAll = true;
            ac.CastLine.Enabled = true;
            ac.CastCordial.Enabled = true;
            ac.CastCollect.Enabled = true;

            if (moochList.Count > 0)
            {
                ac.CastPatience.Enabled = true;
                newPreset.AutoCastsCfg.CastMakeShiftBait.Enabled = true;
            }
            else
            {
                ac.CastPrizeCatch.Enabled = true;
                ac.CastThaliaksFavor.Enabled = true;
            }
        }

        newPreset.AddItem(new FishConfig(target.ItemId));
        return newPreset;
    }

    private static void SetupFishEyes(CustomPresetConfig newPreset, ImportedFish target)
    {
        newPreset.AutoCastsCfg.EnableAll = true;
        newPreset.AutoCastsCfg.CastLine.Enabled = true;
        newPreset.AutoCastsCfg.CastLine.OnlyCastWithFishEyes = true;
        newPreset.AutoCastsCfg.CastCordial.Enabled = true;
        newPreset.AutoCastsCfg.CastFishEyes.Enabled = true;
        newPreset.AutoCastsCfg.CastFishEyes.IgnoreMooch = true;

        if (target.Mooches.Count > 0)
        {
            newPreset.AutoCastsCfg.CastFishEyes.OnlyWhenMakeShiftUp = true;
            newPreset.AutoCastsCfg.CastPatience.Enabled = true;
            newPreset.AutoCastsCfg.CastPatience.Id = IDs.Actions.Patience;
            newPreset.AutoCastsCfg.CastPatience.GpThreshold = 770;
            newPreset.AutoCastsCfg.CastMakeShiftBait.Enabled = true;
        }
    }

    private static void SetupIntPrep(CustomPresetConfig newPreset, List<(ImportedFish, int)> prepList, bool includeTimers)
    {
        foreach (var fishPrep in prepList)
        {
            var fish = fishPrep.Item1;
            SetupBaitAndMooch(newPreset, fish.InitialBait, fish, ResolveMooches(fish), includeTimers);
            var fishConfig = new FishConfig(fishPrep.Item1.ItemId);
            fishConfig.IgnoreOnIntuition = true;

            newPreset.ExtraCfg.ForcedBaitId = fish.InitialBait;
            newPreset.AddItem(fishConfig);
        }
    }

    private static void SetupBaitAndMooch(CustomPresetConfig newPreset, int bait, ImportedFish fishTarget,
        List<ImportedFish>? moochList, bool includeTimers, bool isIntuition = false)
    {
        var initBaitCfg = newPreset.ListOfBaits.FirstOrDefault(f => f.BaitFish.Id == bait);

        if (initBaitCfg == null)
        {
            initBaitCfg = new HookConfig(bait);
            initBaitCfg.ResetAllHooksets();
        }

        if (isIntuition)
            initBaitCfg.IntuitionHook.UseCustomStatusHook = true;

        // if theres no mooch, set the bait to hook the Tug from the target fish
        if (moochList == null || moochList.Count == 0)
        {
            initBaitCfg.SetBiteAndHookType(fishTarget.BiteType, fishTarget.HookType, isIntuition);

            if (fishTarget.IsLureFish)
            {
                ref var cl = ref initBaitCfg.NormalHook.CastLures;
                cl.Enabled = true;
                cl.CancelAttempt = true;
                cl.LureTarget = LureTarget.Special;
                cl.OnlyCastLarge = true;
                cl.Id = fishTarget.HookType == HookType.Powerful
                    ? IDs.Actions.AmbitiousLure
                    : IDs.Actions.ModestLure;
            }

            if (includeTimers)
            {
                var timer = GameRes.BiteTimers.FirstOrDefault(b => b.itemId == fishTarget.ItemId) ?? new BiteTimers();
                initBaitCfg.SetHooksetTimer(fishTarget.BiteType, timer.min, timer.max, isIntuition);
            }

            newPreset.ReplaceBaitConfig(initBaitCfg);
            return;
        }

        // 倒過來排比較好設：清單第一條是最後一段以小釣大（咬的是目標魚），最後一條是吃起始釣餌的那條。
        // 複製一份再倒：呼叫端的清單不被改動。
        moochList = moochList.ToList();
        moochList.Reverse();

        foreach (var mooch in moochList)
        {
            // check if the mooch is already included in the list
            var newMooch = newPreset.ListOfMooch.FirstOrDefault(f => f.BaitFish.Id == mooch.ItemId);

            if (newMooch == null)
            {
                newMooch = new HookConfig(mooch.ItemId);
                newMooch.ResetAllHooksets();
            }

            if (isIntuition)
                newMooch.IntuitionHook.UseCustomStatusHook = true;

            // Add the fish to the Fish Caught tab and enable Auto Mooch I/II
            var fishConfig = new FishConfig(mooch.ItemId);
            fishConfig.Mooch.Enabled = true;
            fishConfig.Mooch.Mooch2.Enabled = true;
            newPreset.AddItem(fishConfig);

            ImportedFish nextFish;

            // 每一段要設的是「下一條」魚的咬鉤；清單已倒過來，所以下一條是清單裡的前一條。
            if (mooch == moochList.First())
                nextFish = fishTarget;
            else if (mooch == moochList.Last())
                nextFish = moochList[^2];
            else
                nextFish = moochList[moochList.IndexOf(mooch) - 1];

            newMooch.SetBiteAndHookType(nextFish.BiteType, nextFish.HookType, isIntuition);

            if (includeTimers)
            {
                var timer = GameRes.BiteTimers.FirstOrDefault(b => b.itemId == nextFish.ItemId) ?? new BiteTimers();
                newMooch.SetHooksetTimer(nextFish.BiteType, timer.min, timer.max, isIntuition);
            }

            newPreset.ReplaceMoochConfig(newMooch);

            // the last fish in the list is the first one being hooked
            if (mooch == moochList.Last())
            {
                initBaitCfg.SetBiteAndHookType(mooch.BiteType, mooch.HookType, isIntuition);
                if (includeTimers)
                {
                    var timer = GameRes.BiteTimers.FirstOrDefault(b => b.itemId == mooch.ItemId) ?? new BiteTimers();
                    initBaitCfg.SetHooksetTimer(mooch.BiteType, timer.min, timer.max, isIntuition);
                }

                newPreset.ReplaceBaitConfig(initBaitCfg);
            }
        }
    }
}
